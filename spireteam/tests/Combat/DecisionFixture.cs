namespace SpireHost.Driver
{
    public enum NotReady
    {
        Ready, NoCombat, CombatOverOrEnding, EnemySide, SynchronizerNotPlayPhase, ExecutorPaused, ExecutorRunning,
        QueueNotEmpty, EndingPlayerTurn, NoCombatState, PhaseNotPlay, ReadyToEndTurn, Dead, NotInExtraTurn,
        ExecutingEffect, QueuePaused, QueueCancelling, ActionsDisabledLocally
    }
    public enum DecisionKind { Combat }
    public enum Verb { PlayCard, UsePotion, DiscardPotion, EndTurn }
    public sealed class CombatSeatInfo
    {
        public int Seat;
        public Player Player = null!;
        public NotReady State;
        public bool ReadyToEndTurn, CanUndoEndTurn;
        public List<bool> HandPlayable = new(), PotionUsable = new(), PotionDiscardable = new();
        public List<UnplayableReason> HandReason = new();
        public List<AbstractModel?> HandPreventer = new();
    }
    public sealed class CombatContext
    {
        public CombatState State = null!;
        public List<Creature> Creatures = new();
        public List<byte> Hittable = new();
        public int AllyCount;
        public List<CombatSeatInfo> Seats { get; } = new();
        public CombatSeatInfo SeatSlot(int seat, Player player)
        {
            while (Seats.Count <= seat) Seats.Add(new());
            return Seats[seat] = new() { Seat = seat, Player = player };
        }
    }
    public readonly record struct GameRef(object? Object, int Index)
    {
        public static GameRef OfCard(CardModel card, int index) => new(card, index);
        public static GameRef OfCreature(Creature creature, int index) => new(creature, index);
        public static GameRef OfPotionSlot(Player player, int index) => new(player, index);
        public CardModel Card => (CardModel)Object!;
        public override string ToString() => $"Ref({Index})";
    }
    public readonly record struct LegalAction(Verb Verb, int Seat, GameRef Source, GameRef Target);
    public sealed class Decision
    {
        public int ActingSeat { get; set; }
        public List<LegalAction> Actions { get; } = new();
        public bool Sealed { get; private set; }
        public void Reset(DecisionKind kind, object? source, int seat, CombatContext context)
        {
            Actions.Clear();
            ActingSeat = seat;
            Sealed = false;
        }
        public void Add(Verb verb, int seat, GameRef source = default, GameRef target = default)
        {
            if (Sealed) throw new Exception("Decision still sealed");
            Actions.Add(new(verb, seat, source, target));
        }
        public void SealForTest(bool allowAbandon) => Sealed = true;
    }
    public sealed class HookCache
    {
        public void Begin(CombatState state) { }
        public void End() { }
        public bool IsHittable(Creature creature) => creature.Hittable;
        public bool CanPlay(CardModel card, out UnplayableReason reason, out AbstractModel? preventer)
        {
            preventer = null;
            reason = card.CanPlay() ? UnplayableReason.None : UnplayableReason.Blocked;
            return card.CanPlay();
        }
    }
}
namespace SpireTeam
{
    internal static class Entry
    {
        public static void Info(string message) { }
        public static List<Exception> Errors { get; } = new();
        public static void Error(Exception ex) => Errors.Add(ex);
    }
    internal static class Caption { public static string Target(Creature? _) => ""; }
    internal static class Lobby
    {
        public static bool IsBot(ulong id) => Journal.Modes.ContainsKey(id);
    }
    internal static class Journal
    {
        public static readonly Dictionary<ulong, CombatTiming> Modes = new();
        public static CombatTiming TimingFor(ulong id) => Modes.GetValueOrDefault(id);
        public static void ReportWait(Team t, SmartWait reason) => t.Wait = reason;
    }
    internal sealed class Policy
    {
        public Func<List<LegalAction>, float[]?> Rank = a => a.Select(_ => 0f).ToArray();
        public int Seat;
        // Pick from the rows of one seat, or -1 for the fallback rules.
        public Func<List<LegalAction>, int> Choose
        {
            set => Rank = rows =>
            {
                var own = rows.Where(a => a.Seat == Seat).ToList();
                int pick = value(own);
                return pick < 0 ? null : rows.Select(a => a == own[pick] ? 1f : 0f).ToArray();
            };
        }
        public bool Busy;
        public int Calls;
        public int Invalidations;
        public void InvalidateCombatDecision() { if (Busy) Invalidations++; }
        public bool TryScores(Decision d, int turn, ulong now, out float[]? scores)
        {
            if (!d.Sealed) throw new Exception("Unsealed joint decision");
            Calls++;
            scores = Busy ? null : Rank(d.Actions);
            return !Busy;
        }
    }
    internal sealed partial class Team
    {
        public RunState Run { get; }
        public Player Bot { get; }
        public RunManager Manager { get; }
        public CombatManager Cm => CombatManager.Instance;
        public CombatTurnState Phase => Cm._turnState;
        public PlayerCombatState Pcs => Bot.PlayerCombatState!;
        public ActionQueueSet.ActionQueue Queue => Manager.ActionQueueSet._actionQueues[Run.GetPlayerSlotIndex(Bot)];
        public List<string> Notes { get; } = new();
        public List<GameAction> Sent { get; } = new();
        private JointCombat joint;
        private int Seat => Run.GetPlayerSlotIndex(Bot);
        public readonly Policy policy;
        private readonly CombatTiming timing;
        public SmartWait Wait;
        private ulong nextThink;
        public int Plays => plays;
        public bool FailSubmit { get; set; }
        public int UndoCount => Sent.OfType<UndoEndPlayerTurnAction>().Count();
        public Team(Team? peer = null, bool after = false, bool smart = false)
        {
            timing = after ? CombatTiming.AfterHumans : smart ? CombatTiming.Smart : CombatTiming.Immediate;
            if (peer == null) Journal.Modes.Clear();
            Run = peer?.Run ?? new RunState();
            Manager = peer?.Manager ?? new RunManager();
            int index = Journal.Modes.Count + 1;
            if (index == Run.Players.Count)
            {
                var last = new Player(400);
                Run.Players.Add(last);
                Phase.State._allies.Add(last.Creature);
                Manager.ActionQueueSet._actionQueues.Add(new(last.NetId));
                Manager.RunLobby.PlayerIds.Add(last.NetId);
            }
            Bot = Run.Players[index];
            Journal.Modes[Bot.NetId] = timing;
            policy = new() { Seat = index, Choose = actions => actions.FindIndex(a => a.Verb == Verb.EndTurn) };
            joint = new(policy);
            if (peer != null) return;
            CombatManager.Instance = new CombatManager { _turnState = new(new(Run.Players)) };
            foreach (var p in Run.Players) Manager.ActionQueueSet._actionQueues.Add(new(p.NetId));
        }
        public CardModel Give(int cost = 0, string key = "Gift")
        {
            var card = new CardModel(Bot, key);
            card.EnergyCost.Cost = cost;
            Pcs.Hand.Cards.Add(card);
            Manager.ActionQueueSet.NextActionId++;
            return card;
        }
        private ulong time;
        public bool TogglePause() => joint!.TogglePause(Run.Players[0], Manager);
        public void Tick(ulong elapsed = 500)
        {
            Think(elapsed);
            joint!.Step([this], Manager, Run.Players[0].NetId, time);
        }
        private void Think(ulong elapsed)
        {
            time += elapsed;
            if (time < nextThink) return;
            nextThink = time + 220;
            Combat(time);
        }
        public static Policy Universal(params Team[] bots)
        {
            var model = new Policy();
            var group = new JointCombat(model);
            foreach (var bot in bots) bot.joint = group;
            return model;
        }
        public static void StepTogether(ulong elapsed, params Team[] bots)
        {
            foreach (var bot in bots) bot.Think(elapsed);
            var lead = bots[0];
            lead.joint!.Step(bots, lead.Manager, lead.Run.Players[0].NetId, lead.time);
        }
        private static string T(string zh, string en) => zh;
        private static string Title(AbstractModel model) => model.Entry;
        private void BattleNote(string text) => Notes.Add(text);
        private void Submit(GameAction action)
        {
            if (action.Owner != Bot || action is not UndoEndPlayerTurnAction && Cm.IsPlayerReadyToEndTurn(Bot))
                throw new Exception("Wrong owner or action while ended");
            if (FailSubmit) throw new IOException("network enqueue failed");
            Sent.Add(action);
            Manager.ActionQueueSet.NextActionId++;
            Manager.ActionQueueSet.IsEmpty = false;
        }
        public void Resolve(bool canceled = false, bool ignored = false, bool faulted = false)
        {
            var action = Sent.Last();
            if (action.Done.Task.IsCompleted) throw new Exception("No pending action");
            Manager.ActionQueueSet.IsEmpty = true;
            if (canceled) { action.Done.SetCanceled(); return; }
            if (ignored) { action.Done.SetResult(); return; }
            if (faulted) { action.Done.SetException(new IOException("rejected")); return; }
            switch (action)
            {
                case EndPlayerTurnAction end when end.Turn == Pcs.TurnNumber: Phase.PlayersReadyToEndTurn.Add(Bot); break;
                case UndoEndPlayerTurnAction undo when undo.Turn == Pcs.TurnNumber: Phase.PlayersReadyToEndTurn.Remove(Bot); break;
                case PlayCardAction play: Pcs.Hand.Cards.Remove(play.Card); break;
                case UsePotionAction use: Bot.PotionSlots[Bot.PotionSlots.IndexOf(use.Potion)] = null; break;
            }
            action.Done.SetResult();
        }
    }
}
