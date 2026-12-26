using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History;
using MegaCrit.Sts2.Core.Entities.CardRewardAlternatives;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.FoolArrows;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.MonsterMoves.MonsterMoveStateMachine;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Runs.History;
using MegaCrit.Sts2.Core.Saves.Runs;
using MegaCrit.Sts2.Core.TestSupport;

namespace SpireHost.Replay;

#if !STS2_BETA
internal sealed class ForecastSelector : ICardSelector
{
    public Func<List<CardModel>, int, int, IEnumerable<CardModel>>? Choose;
    public Task<IEnumerable<CardModel>> GetSelectedCards(IEnumerable<CardModel> options, int minSelect, int maxSelect)
    {
        List<CardModel> l = options.ToList();
        // During room setup the snapshot will overwrite the opening hand.
        if (Choose != null) return Task.FromResult(Choose(l, minSelect, maxSelect));
        return Task.FromResult<IEnumerable<CardModel>>(l.Take(Math.Max(minSelect, Math.Min(1, maxSelect))).ToList());
    }

    public CardRewardSelection GetSelectedCardReward(IReadOnlyList<CardCreationResult> options, IReadOnlyList<CardRewardAlternative> alternatives) => default!;
}

#endif
/// <summary>A combat as plain data: the game's NetFullCombatState plus the few values it does not hold.</summary>
internal sealed class Snap
{
    public sealed class CreatureX
    {
        public uint Id;
        public CombatSide Side;
        public HpDisplay HpDisplay;
        public string? Slot, Move, Next;
        public List<string>? Log;
        public bool First, Done;
        public ulong? Owner;
        public Dictionary<string, object?>? Raw;
        public List<(Dictionary<string, object?> Raw, uint? Applier, uint? Target, ulong? PlayerTarget)>? Powers;
    }

    public sealed class PlayerX
    {
        public int OrbSlots;
        public List<SerializableCard> Deck = new();
        public List<int> PotionSlots = new();
        public bool Ended;
        public List<List<Dictionary<string, object?>>>? Piles;
        public List<Dictionary<string, object?>>? Relics, Orbs;
    }

    public byte[] Full = null!;
    public ModelId Encounter = null!;
    public int ActFloor;
    public MapPointType PointType;
    public List<MapPointRoomHistoryEntry> Rooms = new();
    public List<(MapCoord Coord, ModelId Id)> Quests = new();
    public (float Monster, float Elite, float Treasure, float Shop) Odds;
    public Graph? History;
    public int Round;
    public List<CreatureX> Creatures = new();
    public List<PlayerX> Players = new();

    /// <summary>Things the loader could not place (reported, never hidden).</summary>
    public static readonly List<string> Notes = new();

    // ---- raw number / flag fields, by name; no per-card code ----

    private static readonly Dictionary<Type, FieldInfo[]> s_fields = new();
    private static readonly HashSet<string> s_skip = new() { "<IsMutable>k__BackingField", "<CategorySortingId>k__BackingField", "<EntrySortingId>k__BackingField" };

    private static bool Simple(Type t) => t.IsPrimitive || t.IsEnum || t == typeof(decimal) || (Nullable.GetUnderlyingType(t) is Type u && Simple(u));

    private static FieldInfo[] Fields(Type t)
    {
        if (!s_fields.TryGetValue(t, out FieldInfo[]? r))
        {
            List<FieldInfo> l = new();
            for (Type? b = t; b != null && b != typeof(object); b = b.BaseType)
            {
                l.AddRange(b.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                    .Where(f => Simple(f.FieldType) && !s_skip.Contains(f.Name)));
            }
            s_fields[t] = r = l.ToArray();
        }
        return r;
    }

    private static void Get(object o, string prefix, Dictionary<string, object?> d)
    {
        foreach (FieldInfo f in Fields(o.GetType()))
        {
            d[prefix + f.DeclaringType!.Name + "." + f.Name] = f.GetValue(o);
        }
    }

    private static void Set(object o, string prefix, Dictionary<string, object?> d)
    {
        foreach (FieldInfo f in Fields(o.GetType()))
        {
            if (d.TryGetValue(prefix + f.DeclaringType!.Name + "." + f.Name, out object? v))
            {
                f.SetValue(o, v);
            }
        }
    }

    private static IEnumerable<(string, object)> Parts(AbstractModel m)
    {
        yield return ("", m);
        DynamicVarSet? vars = m switch { CardModel c => c.DynamicVars, RelicModel r => r.DynamicVars, PowerModel p => p.DynamicVars, _ => null };
        if (vars != null)
        {
            foreach (KeyValuePair<string, DynamicVar> kv in vars)
            {
                yield return ("var " + kv.Key + ":", kv.Value);
            }
        }
        if (m is PowerModel pw && pw._internalData != null)
        {
            yield return ("data:", pw._internalData);
        }
        if (m is CardModel { Enchantment: { } e })
        {
            yield return ("ench:", e);
        }
    }

    private static Dictionary<string, object?> Raw(AbstractModel m)
    {
        Dictionary<string, object?> d = new();
        foreach ((string p, object o) in Parts(m))
        {
            Get(o, p, d);
        }
        return d;
    }

    private static void Fill(AbstractModel m, Dictionary<string, object?> d)
    {
        foreach ((string p, object o) in Parts(m))
        {
            Set(o, p, d);
        }
    }

    // ---- take ----

    public static Snap Take(RunState run)
    {
        var combat = CombatManager.Instance;
        var state = combat.DebugOnlyGetState()!;
        var writer = new PacketWriter { WarnOnGrow = false };
        writer.Write(NetFullCombatState.FromRun(run, null));

        var entry = run.CurrentMapPointHistoryEntry!;
        var odds = run.Odds.UnknownMapPoint;
        var snapshot = new Snap
        {
            Full = writer.Buffer.AsSpan(0, writer.BytePosition).ToArray(),
            Round = state.RoundNumber,
            Encounter = state.Encounter!.Id,
            ActFloor = run.ActFloor,
            PointType = entry.MapPointType,
            Rooms = entry.Rooms.ToList(),
            Odds = (odds.MonsterOdds, odds.EliteOdds, odds.TreasureOdds, odds.ShopOdds)
        };
        foreach (var point in run.Map.GetAllMapPoints())
            foreach (var quest in point.Quests)
                snapshot.Quests.Add((point.coord, quest.Id));

        snapshot.History = Graph.Take(run);
        foreach (var creature in state.Creatures)
        {
            var monster = creature.Monster;
            var move = monster?.NextMove;
            var machine = monster?.MoveStateMachine;
            snapshot.Creatures.Add(new CreatureX
            {
                Id = creature.CombatId!.Value,
                Side = creature.Side,
                Slot = creature.SlotName,
                Owner = creature.PetOwner?.NetId,
                Move = move?.StateId,
                Next = move?.FollowUpState?.Id ?? move?.FollowUpStateId,
                Done = move?._performedAtLeastOnce ?? false,
                Log = machine?.StateLog.Select(q => q.Id).ToList(),
                First = machine?._performedFirstMove ?? false,
                Raw = monster != null ? Raw(monster) : null,
                HpDisplay = creature.HpDisplay,
                Powers = creature.Powers.Select(p => (Raw(p), p.Applier?.CombatId, p.Target?.CombatId,
                    (p as ImitationLearningPower)?.PlayerTarget.NetId)).ToList(),
            });
        }
        foreach (var player in run.Players)
        {
            var pcs = player.PlayerCombatState!;
            snapshot.Players.Add(new PlayerX
            {
                Deck = player.Deck.Cards.Select(c => c.ToSerializable()).ToList(),
                OrbSlots = pcs.OrbQueue.Capacity,
                PotionSlots = Enumerable.Range(0, player.PotionSlots.Count)
                    .Where(i => player.PotionSlots[i] != null).ToList(),
                Ended = combat.IsPlayerReadyToEndTurn(player),
                Piles = pcs.AllPiles.Select(pile => pile.Cards.Select(Raw).ToList()).ToList(),
                Relics = player.Relics.Select(Raw).ToList(),
                Orbs = pcs.OrbQueue.Orbs.Select(Raw).ToList(),
            });
        }
        return snapshot;
    }

#if !STS2_BETA
    // ---- load into a freshly started combat of the same run ----

    public void Load(RunState run)
    {
        Notes.Clear();
        CombatManager cm = CombatManager.Instance;
        CombatState cs = cm.DebugOnlyGetState()!;
        PacketReader reader = new PacketReader();
        reader.Reset(Full);
        NetFullCombatState f = reader.Read<NetFullCombatState>();
        cm.History.Clear();
        cs.RoundNumber = Round;
        run.CurrentMapPointHistoryEntry!.Rooms = Rooms;
        var odds = run.Odds.UnknownMapPoint;
        (odds.MonsterOdds, odds.EliteOdds, odds.TreasureOdds, odds.ShopOdds) = Odds;
        foreach (var point in run.Map.GetAllMapPoints())
            point._quests.Clear();
        foreach (var quest in Quests)
            run.Map.GetPoint(quest.Coord)!.AddQuest(ModelDb.GetById<AbstractModel>(quest.Id));

        var all = RestoreCreatures(run, cm, cs, f);
        run.Rng.LoadFromSerializable(f.Rng);
        var cards = RestorePlayers(run, cm, cs, f);
        History?.Load(run);

        for (int i = 0; i < all.Count; i++)
        {
            var c = all[i];
            var st = f.Creatures[i];
            if (c.CombatId != Creatures[i].Id || c.Monster?.Id != st.monsterId ||
                c.CurrentHp != st.currentHp || c.Block != st.block || c.MaxHp != st.maxHp ||
                !c.Powers.Select(p => (p.Id, p.Amount)).SequenceEqual(st.powers.Select(p => (p.id, p.amount))))
                throw new InvalidOperationException("Creature mismatch");
        }
        // needs every relic and power in place: keywords and costs include their effects
        foreach ((CardModel c, NetFullCombatState.CardState st) in cards)
        {
            HashSet<CardKeyword> want = new(st.keywords ?? new List<CardKeyword>());
            foreach (CardKeyword k in c.Keywords.Except(want).ToList())
            {
                c.RemoveKeyword(k);
            }
            foreach (CardKeyword k in want.Except(c.Keywords).ToList())
            {
                c.AddKeyword(k);
            }
            int diff = (st.energyCost ?? c.EnergyCost.Canonical) - c.EnergyCost.GetWithModifiers(CostModifiers.All);
            if (diff != 0)
            {
                if (History != null) Notes.Add("cost " + c.Id.Entry + " " + diff);
                c.EnergyCost.AddThisTurnOrUntilPlayed(diff);
            }
        }
        VerifyInventoryAndRng(run, f);
    }

    private List<Creature> RestoreCreatures(RunState run, CombatManager cm, CombatState cs, NetFullCombatState f)
    {
        List<Creature> old = cs.Creatures.ToList(), all = new();
        for (int i = 0; i < f.Creatures.Count; i++)
        {
            NetFullCombatState.CreatureState st = f.Creatures[i];
            CreatureX x = Creatures[i];
            Creature? c = st.playerId is ulong id ? run.GetPlayer(id)!.Creature : old.FirstOrDefault(o => o.CombatId == x.Id && o.Monster?.Id == st.monsterId);
            if (c == null)
            {
                c = cs.CreateCreature((MonsterModel)ModelDb.GetById<MonsterModel>(st.monsterId!).ToMutable(), x.Side, x.Slot);
                if (x.Owner is ulong o)
                {
                    run.GetPlayer(o)!.PlayerCombatState!.AddPetInternal(c);
                }
                cs.AddCreature(c);
                cm.AddCreature(c);
                c.CombatId = x.Id;
            }
            all.Add(c);
        }
        foreach (Creature c in old.Except(all))
        {
            foreach (Player p in run.Players)
            {
                p.PlayerCombatState!._pets.Remove(c);
            }
            cm.RemoveCreature(c);
            cs.RemoveCreature(c);
        }
        cs._allies.Clear();
        cs._allies.AddRange(all.Where(c => c.Side == CombatSide.Player));
        cs._enemies.Clear();
        cs._enemies.AddRange(all.Where(c => c.Side == CombatSide.Enemy));
        cs._nextCreatureId = Math.Max(cs._nextCreatureId, Creatures.Max(x => x.Id) + 1);
        Creature? ById(uint? id) => id == null ? null : all.FirstOrDefault(c => c.CombatId == id);

        for (int i = 0; i < all.Count; i++)
        {
            Creature c = all[i];
            NetFullCombatState.CreatureState st = f.Creatures[i];
            CreatureX x = Creatures[i];
            c.RemoveAllPowersInternalExcept();
            c.SetMaxHpInternal(st.maxHp);
            c.CurrentHp = st.currentHp;
            c.Block = st.block;
            c.HpDisplay = x.HpDisplay;
            if (c.Player != null)
            {
                c.Player.IsActiveForHooks = c.IsAlive;
            }
            if (c.Monster is MonsterModel m)
            {
                if (x.Raw != null)
                {
                    Fill(m, x.Raw);
                }
                MonsterMoveStateMachine? sm = m.MoveStateMachine;
                if (sm != null && x.Move == "STUNNED" && !sm.States.ContainsKey(x.Move))
                {
                    c.StunInternal(_ => Task.CompletedTask, x.Next); // the game builds this move on the spot
                }
                if (sm != null && x.Log != null)
                {
                    sm.StateLog.Clear();
                    sm.StateLog.AddRange(x.Log.Where(sm.States.ContainsKey).Select(id => sm.States[id]));
                    sm._performedFirstMove = x.First;
                }
                if (x.Move != null && sm != null && sm.States.TryGetValue(x.Move, out MonsterState? ms) && ms is MoveState mv)
                {
                    m.NextMove = mv;
                    sm._currentState = mv;
                    mv._performedAtLeastOnce = x.Done;
                }
                else if (m.NextMove?.StateId != x.Move && c.Side == CombatSide.Enemy && x.Move != "REVIVE_MOVE")
                {
                    Notes.Add("move " + m.Id.Entry + " " + x.Move);
                }
            }
            for (int k = 0; k < st.powers.Count; k++)
            {
                PowerModel p = ModelDb.GetById<PowerModel>(st.powers[k].id).ToMutable();
                p.Owner = c;
                p._amount = p._amountOnTurnStart = st.powers[k].amount;
                if (x.Powers != null)
                {
                    Fill(p, x.Powers[k].Raw);
                    p._applier = ById(x.Powers[k].Applier);
                    p._target = ById(x.Powers[k].Target);
                    if (p is ImitationLearningPower imitation)
                        imitation.PlayerTarget = run.GetPlayer(x.Powers[k].PlayerTarget!.Value)!;
                }
                c.ApplyPowerInternal(p);
            }
            if (x.Move == "REVIVE_MOVE")
            {
                var illusion = c.Powers.OfType<IllusionPower>().Single();
                c.Monster!.SetMoveImmediate(new MoveState(x.Move, illusion.ReviveMove, new MegaCrit.Sts2.Core.MonsterMoves.Intents.HealIntent())
                {
                    FollowUpStateId = x.Next, MustPerformOnceBeforeTransitioning = true, _performedAtLeastOnce = x.Done
                }, forceTransition: true);
            }
        }
        return all;
    }

    private List<(CardModel, NetFullCombatState.CardState)> RestorePlayers(
        RunState run, CombatManager cm, CombatState cs, NetFullCombatState f)
    {
        List<(CardModel, NetFullCombatState.CardState)> cards = new();
        for (int i = 0; i < f.Players.Count; i++)
        {
            NetFullCombatState.PlayerState st = f.Players[i];
            PlayerX x = Players[i];
            Player p = run.GetPlayer(st.playerId)!;
            PlayerCombatState pcs = p.PlayerCombatState!;
            pcs.TurnNumber = st.turnNumber;
            pcs.Phase = st.phase;
            pcs._energy = st.energy;
            pcs._stars = st.stars;
            p._gold = st.gold;
            p.PlayerRng.LoadFromSerializable(st.rngSet);
            foreach (var card in p.Deck.Cards.ToList())
            {
                p.Deck.RemoveInternal(card, true);
                run.RemoveCard(card);
            }
            foreach (var saved in x.Deck)
            {
                var card = CardModel.FromSerializable(saved);
                run.AddCard(card, p);
                p.Deck.AddInternal(card, -1, true);
            }
            foreach (RelicModel r in p.Relics.ToList())
            {
                p.RemoveRelicInternal(r, true);
            }
            for (int k = 0; k < st.relics.Count; k++)
            {
                RelicModel r = RelicModel.FromSerializable(st.relics[k].relic);
                p.AddRelicInternal(r, -1, true);
                if (x.Relics != null)
                {
                    Fill(r, x.Relics[k]);
                }
            }
            for (int k = 0; k < p._potionSlots.Count; k++)
            {
                p._potionSlots[k] = null;
            }
            p.SetMaxPotionCountInternal(st.maxPotionCount);
            for (int k = 0; k < st.potions.Count; k++)
            {
                p.AddPotionInternal(ModelDb.GetById<PotionModel>(st.potions[k].id).ToMutable(), x.PotionSlots[k], true);
            }
            pcs.OrbQueue.Clear();
            pcs.OrbQueue.AddCapacity(x.OrbSlots);
            for (int k = 0; k < st.orbs.Count; k++)
            {
                OrbModel o = ModelDb.GetById<OrbModel>(st.orbs[k].id).ToMutable();
                o.Owner = p;
                if (x.Orbs != null)
                {
                    Fill(o, x.Orbs[k]);
                }
                pcs.OrbQueue._orbs.Add(o);
            }
            foreach (CardPile pile in pcs.AllPiles)
            {
                foreach (CardModel c in pile.Cards.ToList())
                {
                    pile.RemoveInternal(c, true);
                    cs._allCards.Remove(c);
                }
            }
            for (int k = 0; k < st.piles.Count; k++)
            {
                CardPile pile = pcs.AllPiles.First(q => q.Type == st.piles[k].pileType);
                var savedCards = x.Piles?[pcs.AllPiles.ToList().IndexOf(pile)];
                for (int n = 0; n < st.piles[k].cards.Count; n++)
                {
                    NetFullCombatState.CardState cst = st.piles[k].cards[n];
                    CardModel c = CardModel.FromSerializable(cst.card);
                    cs.AddCard(c, p);
                    if (cst.affliction != null)
                    {
                        c.AfflictInternal(ModelDb.GetById<AfflictionModel>(cst.affliction).ToMutable(), cst.afflictionCount);
                    }
                    if (savedCards != null)
                    {
                        Fill(c, savedCards[n]);
                    }
                    pile.AddInternal(c, -1, true);
                    cards.Add((c, cst));
                }
                pile.InvokeContentsChanged();
            }
            pcs._arrows.Clear();
            foreach (NetFullCombatState.ArrowSlotState a in st.arrows)
            {
                pcs._arrows.Add(new ArrowSlot(p) { Status = (ArrowStatus)a.arrowStatus });
            }
            if (x.Ended)
            {
                cm._turnState!.PlayersReadyToEndTurn.Add(p);
            }
        }
        return cards;
    }

    private static void VerifyInventoryAndRng(RunState run, NetFullCombatState f)
    {
        var check = NetFullCombatState.FromRun(run, null);
        if (f.Rng.Seed != check.Rng.Seed ||
            !f.Rng.Rngs.OrderBy(x => x.Key).SequenceEqual(check.Rng.Rngs.OrderBy(x => x.Key)))
            throw new InvalidOperationException("Run RNG mismatch");
        for (int i = 0; i < f.Players.Count; i++)
        {
            var expected = f.Players[i];
            var actual = check.Players[i];
            if (expected.rngSet.Seed != actual.rngSet.Seed ||
                !expected.rngSet.Rngs.OrderBy(x => x.Key).SequenceEqual(actual.rngSet.Rngs.OrderBy(x => x.Key)))
                throw new InvalidOperationException("Player RNG mismatch");
            if (expected.playerId != actual.playerId || expected.energy != actual.energy || expected.stars != actual.stars ||
                !expected.relics.Select(r => r.relic.Id).SequenceEqual(actual.relics.Select(r => r.relic.Id)) ||
                !expected.potions.Select(p => p.id).SequenceEqual(actual.potions.Select(p => p.id)) ||
                !expected.orbs.SequenceEqual(actual.orbs) ||
                expected.piles.Any(pile => !pile.cards.Select(c => (c.card.Id, c.card.CurrentUpgradeLevel))
                    .SequenceEqual(actual.piles.First(p => p.pileType == pile.pileType).cards
                        .Select(c => (c.card.Id, c.card.CurrentUpgradeLevel)))))
                throw new InvalidOperationException("Restored inventory mismatch");
        }
    }
#endif
}

/// <summary>Copies an object graph as plain values: numbers, creature / player ids, card positions, model ids. No per-type code.</summary>
internal sealed class Graph
{
    private sealed record Cr(uint Id, ModelId? Monster, CombatSide Side);
    private sealed record Pl(ulong Id);
    private sealed record Cd(int Index);
    private sealed record Md(ModelId Id, Type Base, Dictionary<string, object?> Raw);
    private sealed record Mv(uint? Creature, string State);
    private sealed record Hist;
    private sealed record Ar(ulong Player, int Index);
    private sealed record Ob(Type Type, object?[] Values);
    private sealed record Sq(Type Type, List<object?> Items);
    private sealed record Dk(Type Type, List<(object?, object?)> Items);

    public List<(int Player, int Pile, int N, SerializableCard? Card, ulong Owner)> _cards = new();
    public object? Root;
    public List<List<object?>> PowerData = new();
    public List<(uint Owner, int Power, object? Card, SerializableCard? Deck)> Stolen = new();
    public List<int> Dupes = new();
    public List<object?[]> Costs = new();
    public int Count;

    [NonSerialized] private Dictionary<CardModel, int>? _index;
    private static readonly Dictionary<Type, FieldInfo[]> s_all = new();

    private static FieldInfo[] All(Type t)
    {
        if (!s_all.TryGetValue(t, out FieldInfo[]? r))
        {
            List<FieldInfo> l = new();
            for (Type? b = t; b != null && b != typeof(object) && b != typeof(ValueType); b = b.BaseType)
            {
                l.AddRange(b.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).Where(f => !typeof(Delegate).IsAssignableFrom(f.FieldType)));
            }
            s_all[t] = r = l.ToArray();
        }
        return r;
    }

    public static Graph Take(RunState run)
    {
        Graph g = new Graph { _index = new Dictionary<CardModel, int>(ReferenceEqualityComparer.Instance) };
        for (int p = 0; p < run.Players.Count; p++)
        {
            IReadOnlyList<CardPile> piles = run.Players[p].PlayerCombatState!.AllPiles;
            for (int k = 0; k < piles.Count; k++)
            {
                for (int n = 0; n < piles[k].Cards.Count; n++)
                {
                    g._index[piles[k].Cards[n]] = g._cards.Count;
                    g._cards.Add((p, k, n, null, 0));
                    CardModel c = piles[k].Cards[n];
                    g.Costs.Add(new[] { g.Enc(c._temporaryStarCosts, 0), c.EnergyCost._base, c.EnergyCost._capturedXValue, g.Enc(c.EnergyCost._localModifiers, 0), c.EnergyCost.WasJustUpgraded });
                }
            }
        }
        g.Count = CombatManager.Instance.History._entries.Count;
        g.Root = g.Enc(CombatManager.Instance.History._entries, 0);
        foreach (Creature c in CombatManager.Instance.DebugOnlyGetState()!.Creatures)
        {
            g.PowerData.Add(c.Powers.Select(p => g.Enc(p._internalData, 0)).ToList());
            for (int k = 0; k < c.Powers.Count; k++)
                if (c.Powers[k] is SwipePower { StolenCard: { } stolen })
                    g.Stolen.Add((c.CombatId!.Value, k, g.Enc(stolen, 0), stolen.DeckVersion?.ToSerializable()));
        }
        g._index = null;
        return g;
    }

    private object? Enc(object? o, int depth)
    {
        if (o == null || depth > 6)
        {
            return null;
        }
        Type t = o.GetType();
        switch (o)
        {
            case string or ModelId: return o;
            case Creature c: return c.CombatId == null ? null : new Cr(c.CombatId.Value, c.Monster?.Id, c.Side);
            case Player p: return new Pl(p.NetId);
            case MonsterModel m: return Enc(m._creature, depth) is Cr cr ? new Ob(typeof(MonsterModel), new object?[] { cr }) : null;
            case MoveState s: return new Mv(null, s.StateId);
            case CombatHistory: return new Hist();
            case ArrowSlot w when w.owner.PlayerCombatState!._arrows.IndexOf(w) is >= 0 and int at: return new Ar(w.owner.NetId, at);
            case CardModel c:
                if (!_index!.TryGetValue(c, out int i))
                {
                    if (!c.IsMutable)
                    {
                        return null;
                    }
                    _index[c] = i = _cards.Count;
                    if (c.IsDupe) Dupes.Add(i);
                    _cards.Add((0, 0, 0, c.ToSerializable(), c._owner?.NetId ?? 0));
                }
                return new Cd(i);
            case PowerModel or OrbModel or PotionModel or AfflictionModel or RelicModel:
                AbstractModel a = (AbstractModel)o;
                return new Md(a.Id, a is PowerModel ? typeof(PowerModel) : a is OrbModel ? typeof(OrbModel) : a is PotionModel ? typeof(PotionModel) : a is AfflictionModel ? typeof(AfflictionModel) : typeof(RelicModel), new());
            case AbstractModel or Delegate or Task: return null;
        }
        if (t.IsPrimitive || t.IsEnum || o is decimal)
        {
            return o;
        }
        if (o is IDictionary d)
        {
            Dk r = new Dk(t, new());
            foreach (DictionaryEntry e in d)
            {
                r.Items.Add((Enc(e.Key, depth + 1), Enc(e.Value, depth + 1)));
            }
            return r;
        }
        if (o is IEnumerable en)
        {
            Type item = t.GetInterfaces().Append(t).First(x => x.IsGenericType && x.GetGenericTypeDefinition() == typeof(IEnumerable<>)).GetGenericArguments()[0];
            Type kind = t.IsGenericType && t.GetGenericTypeDefinition() == typeof(HashSet<>) ? t : typeof(List<>).MakeGenericType(item);
            return new Sq(kind, en.Cast<object?>().Select(x => Enc(x, depth + 1)).ToList());
        }
        return t.Namespace != null && t.Namespace.StartsWith("MegaCrit") || t.IsValueType ? new Ob(t, All(t).Select(f => Enc(f.GetValue(o), depth + 1)).ToArray()) : null;
    }

#if !STS2_BETA
    [NonSerialized] private RunState _run = null!;
    [NonSerialized] private CardModel?[] _made = null!;
    [NonSerialized] private Dictionary<uint, Creature> _creatures = null!;

    public void Load(RunState run)
    {
        _run = run;
        _made = new CardModel?[_cards.Count];
        CombatState cs = CombatManager.Instance.DebugOnlyGetState()!;
        _creatures = cs.Creatures.ToDictionary(c => c.CombatId!.Value);
        CombatHistory h = CombatManager.Instance.History;
        h._entries.Clear();
        h._entries.AddRange((IEnumerable<CombatHistoryEntry>)Dec(Root)!);
        for (int i = 0; i < Costs.Count; i++)
        {
            CardModel c = (CardModel)Dec(new Cd(i))!;
            c._temporaryStarCosts = (List<TemporaryCardCost>)Dec(Costs[i][0])!;
            c.EnergyCost._base = (int)Costs[i][1]!;
            c.EnergyCost._capturedXValue = (int)Costs[i][2]!;
            c.EnergyCost._localModifiers = (List<LocalCostModifier>)Dec(Costs[i][3])!;
            c.EnergyCost.WasJustUpgraded = (bool)Costs[i][4]!;
        }
        foreach (int index in Dupes) ((CardModel)Dec(new Cd(index))!).IsDupe = true;
        foreach (var stolen in Stolen)
        {
            var card = (CardModel)Dec(stolen.Card)!;
            if (stolen.Deck != null) card.DeckVersion = CardModel.FromSerializable(stolen.Deck);
            ((SwipePower)_creatures[stolen.Owner].Powers[stolen.Power]).StolenCard = card;
        }
        for (int i = 0; i < PowerData.Count; i++)
        {
            for (int k = 0; k < PowerData[i].Count; k++)
            {
                if (PowerData[i][k] != null)
                {
                    cs.Creatures[i]._powers[k]._internalData = Dec(PowerData[i][k]);
                }
            }
        }
    }

    private object? Dec(object? o)
    {
        switch (o)
        {
            case Cr c:
                if (!_creatures.TryGetValue(c.Id, out Creature? live))
                {
                    if (c.Monster == null)
                    {
                        return null;
                    }
                    live = new Creature((MonsterModel)ModelDb.GetById<MonsterModel>(c.Monster).ToMutable(), c.Side, null) { CombatId = c.Id }; // left the fight
                    _creatures[c.Id] = live;
                }
                return live;
            case Pl p: return _run.GetPlayer(p.Id);
            case Mv: return new MoveState();
            case Hist: return CombatManager.Instance.History;
            case Ar w: return _run.GetPlayer(w.Player)!.PlayerCombatState!._arrows[w.Index];
            case Cd c:
                if (_made[c.Index] == null)
                {
                    (int pl, int pile, int n, SerializableCard? card, ulong owner) = _cards[c.Index];
                    if (card == null)
                    {
                        _made[c.Index] = _run.Players[pl].PlayerCombatState!.AllPiles[pile].Cards[n];
                    }
                    else
                    {
                        _made[c.Index] = CardModel.FromSerializable(card);
                        _made[c.Index]!._owner = _run.GetPlayer(owner);
                    }
                }
                return _made[c.Index];
            case Md m:
                return m.Base == typeof(PowerModel) ? ModelDb.GetById<PowerModel>(m.Id).ToMutable() : m.Base == typeof(OrbModel) ? ModelDb.GetById<OrbModel>(m.Id).ToMutable()
                    : m.Base == typeof(PotionModel) ? ModelDb.GetById<PotionModel>(m.Id).ToMutable() : m.Base == typeof(RelicModel) ? ModelDb.GetById<RelicModel>(m.Id).ToMutable()
                    : ModelDb.GetById<AfflictionModel>(m.Id).ToMutable();
            case Ob ob when ob.Type == typeof(MonsterModel): return ((Creature?)Dec(ob.Values[0]))?.Monster;
            case Ob ob:
                object made = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(ob.Type);
                FieldInfo[] fs = All(ob.Type);
                for (int i = 0; i < fs.Length; i++)
                {
                    object? v = Dec(ob.Values[i]);
                    if (v != null && fs[i].FieldType.IsInstanceOfType(v))
                    {
                        fs[i].SetValue(made, v);
                    }
                }
                return made;
            case Sq s:
                object seq = Activator.CreateInstance(s.Type)!;
                MethodInfo add = s.Type.GetMethod("Add")!;
                foreach (object? x in s.Items)
                {
                    add.Invoke(seq, new[] { Dec(x) });
                }
                return seq;
            case Dk d:
                IDictionary dict = (IDictionary)Activator.CreateInstance(d.Type)!;
                foreach ((object? k, object? v) in d.Items)
                {
                    if (Dec(k) is object key)
                    {
                        dict[key] = Dec(v);
                    }
                }
                return dict;
            default: return o;
        }
    }
#endif
}
