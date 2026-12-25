using System.Collections.Generic;
using System.Linq;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Potions;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;
using SpireHost.Driver;
using SpireHost.Driver.Combat;

namespace SpireTeam;
// Adapted from SpireAdvisor. A personal decision offers only one virtual
// seat. A joint observation includes human actions for scoring, never dispatch.
public static class CombatDecision
{
    private static readonly HookCache s_hooks = new HookCache();

    /// <summary>Hits every player as well as the enemies. Kept for the merchant, who pays gold for it.</summary>
    internal static bool IsFoul(PotionModel potion) => potion.Id.Entry == "FOUL_POTION";

    /// <summary>SpireHost.Driver.Combat/CombatHandler.cs Enumerate (AI seat): Ready, or the engine-wide reason.</summary>
    public static NotReady Enumerate(CombatManager cm, RunManager rm, Player player, CombatContext info, Decision d)
    {
        NotReady engine = CombatReadiness.Engine(cm, rm, out CombatState? state);
        if (engine != NotReady.Ready)
        {
            return engine;
        }
        if (state == null)
        {
            return NotReady.NoCombat;
        }
        var why = CombatReadiness.Seat(cm, rm, player, false);
        if (why != NotReady.Ready) return why;
        info.State = state;
        Populate(cm, rm, player, info, d, preview: false);
        return NotReady.Ready;
    }

    internal static bool EnumerateTeam(CombatManager cm, RunManager rm, ulong localId, CombatContext info, Decision d)
    {
        if (cm.IsPaused || CombatReadiness.Engine(cm, rm, out var state) != NotReady.Ready ||
            state == null || state.Players.Count is < 1 or > 4) return false;
        info.State = state;
        d.Reset(DecisionKind.Combat, null, -1, context: info);
        Populate(cm, rm, null, info, d, preview: false, localId);
        return d.Actions.Count > 0;
    }

    // Read-only probe for the bot that voluntarily ended. Use exactly the same
    // target, cost, potion and hook checks as an ordinary combat decision. These
    // hypothetical plays must never be sent to the policy or the action queue.
    internal static bool PreviewAfterUndo(CombatManager cm, RunManager rm, Player player, CombatContext info, Decision d)
    {
        if (CombatReadiness.Engine(cm, rm, out var state) != NotReady.Ready || state == null ||
            state != info.State || cm.IsPaused || cm.AllPlayersReadyToEndTurn() ||
            CombatReadiness.Seat(cm, rm, player, false) != NotReady.ReadyToEndTurn ||
            !CombatReadiness.CanUndoEndTurn(cm, player, state.Players.Count) ||
            player.PlayerCombatState?.Phase != PlayerTurnPhase.Play || cm.IsExecutingCardOrPotionEffect(player))
            return false;
        var queue = CombatReadiness.FindQueue(rm.ActionQueueSet, player.NetId);
        if (queue == null || queue.isPaused || queue.IsCancellingPlayCardActions ||
            queue.isCancellingPlayerDrivenCombatActions || queue.isCancellingCombatActions) return false;
        Populate(cm, rm, player, info, d, preview: true);
        return true;
    }

    private static void Populate(CombatManager cm, RunManager rm, Player? player, CombatContext info, Decision d,
        bool preview, ulong localId = 0)
    {
        var state = info.State;
        List<Creature> allies = state._allies;
        List<Creature> enemies = state._enemies;
        info.Creatures.Clear();
        info.Hittable.Clear();
        info.AllyCount = allies.Count;
        for (int i = 0; i < allies.Count; i++)
        {
            info.Creatures.Add(allies[i]);
            info.Hittable.Add(0);
        }
        for (int i = 0; i < enemies.Count; i++)
        {
            info.Creatures.Add(enemies[i]);
            info.Hittable.Add(0);
        }
        s_hooks.Begin(state);
        try
        {
            if (!preview)
            {
                int actors = 0;
                for (int i = 0; i < state.Players.Count; i++)
                {
                    var other = state.Players[i];
                    if (other == player) continue;
                    var slot = info.SeatSlot(i, other);
                    slot.State = rm.RunLobby != null && !rm.RunLobby.PlayerIds.Contains(other.NetId)
                        ? NotReady.QueueCancelling
                        : CombatReadiness.Seat(cm, rm, other, player == null && other.NetId == localId);
                    slot.ReadyToEndTurn = cm.IsPlayerReadyToEndTurn(other);
                    if (slot.State != NotReady.Ready) continue;
                    if (player == null)
                    {
                        d.ActingSeat = ++actors == 1 ? i : -1;
                        EnumerateSeat(rm, info, slot, d);
                    }
                    else EnumerateSeat(rm, info, slot, new Decision()); // flags only
                }
            }
            if (player == null) return;
            var seat = info.SeatSlot(d.ActingSeat, player);
            seat.State = preview ? NotReady.ReadyToEndTurn : NotReady.Ready;
            seat.ReadyToEndTurn = seat.CanUndoEndTurn = preview;
            EnumerateSeat(rm, info, seat, d);
        }
        finally
        {
            s_hooks.End();
        }
    }

    private static void EnumerateSeat(RunManager rm, CombatContext info, CombatSeatInfo seat, Decision d)
    {
        int s = seat.Seat;
        Player player = seat.Player;
        Creature self = player.Creature;
        List<Creature> creatures = info.Creatures;
        int allyCount = info.AllyCount;
        IReadOnlyList<CardModel> hand = player.PlayerCombatState!.Hand.Cards;
        for (int i = 0; i < hand.Count; i++)
        {
            CardModel card = hand[i];
            bool playable = s_hooks.CanPlay(card, out UnplayableReason reason, out AbstractModel? preventer);
            seat.HandPlayable.Add(playable);
            seat.HandReason.Add(reason);
            seat.HandPreventer.Add(preventer);
            if (!playable)
            {
                continue;
            }
            GameRef source = GameRef.OfCard(card, i);
            switch (card.TargetType)
            {
                case TargetType.AnyEnemy:
                    for (int c = allyCount; c < creatures.Count; c++)
                    {
                        Creature target = creatures[c];
                        if (card.IsValidTarget(target) && IsHittable(info, c))
                        {
                            d.Add(Verb.PlayCard, s, source, GameRef.OfCreature(target, c));
                        }
                    }
                    break;
                case TargetType.AnyAlly:
                    for (int c = 0; c < allyCount; c++)
                    {
                        Creature target = creatures[c];
                        if (target.IsPlayer && !ReferenceEquals(target, self) && card.IsValidTarget(target) && IsHittable(info, c))
                        {
                            d.Add(Verb.PlayCard, s, source, GameRef.OfCreature(target, c));
                        }
                    }
                    break;
                default:
                    if (card.IsValidTarget(null))
                    {
                        d.Add(Verb.PlayCard, s, source);
                    }
                    break;
            }
        }
        IReadOnlyList<PotionModel?> slots = player.PotionSlots;
        bool beltOpen = player.CanUseOrRemovePotions;
        for (int i = 0; i < slots.Count; i++)
        {
            PotionModel? potion = slots[i];
            bool usable = false;
            bool discardable = false;
            if (potion != null && beltOpen && !potion.IsQueued)
            {
                discardable = true;
                GameRef slot = GameRef.OfPotionSlot(player, i);
                d.Add(Verb.DiscardPotion, s, slot);
                PotionUsage usage = potion.Usage;
                if ((usage == PotionUsage.CombatOnly || usage == PotionUsage.AnyTime) && potion.PassesCustomUsabilityCheck && !IsFoul(potion))
                {
                    int before = d.Actions.Count;
                    AddPotionUses(info, d, s, player, potion, slot);
                    usable = d.Actions.Count > before;
                }
            }
            seat.PotionUsable.Add(usable);
            seat.PotionDiscardable.Add(discardable);
        }
        d.Add(Verb.EndTurn, s);
    }

    private static void AddPotionUses(CombatContext info, Decision d, int s, Player player, PotionModel potion, GameRef slot)
    {
        Creature self = player.Creature;
        List<Creature> creatures = info.Creatures;
        int allyCount = info.AllyCount;
        switch (potion.TargetType)
        {
            case TargetType.AnyEnemy:
                for (int c = allyCount; c < creatures.Count; c++)
                {
                    Creature target = creatures[c];
                    if (potion.IsValidTarget(target) && IsHittable(info, c))
                    {
                        d.Add(Verb.UsePotion, s, slot, GameRef.OfCreature(target, c));
                    }
                }
                break;
            case TargetType.AnyPlayer:
                if (potion.CanThrowAtAlly())
                {
                    for (int c = 0; c < allyCount; c++)
                    {
                        Creature target = creatures[c];
                        if (target.IsPlayer && potion.IsValidTarget(target))
                        {
                            d.Add(Verb.UsePotion, s, slot, GameRef.OfCreature(target, c));
                        }
                    }
                }
                else if (potion.IsValidTarget(self))
                {
                    d.Add(Verb.UsePotion, s, slot, GameRef.OfCreature(self, IndexOf(creatures, self)));
                }
                break;
            case TargetType.Self:
                if (potion.IsValidTarget(self))
                {
                    d.Add(Verb.UsePotion, s, slot, GameRef.OfCreature(self, IndexOf(creatures, self)));
                }
                break;
            case TargetType.AnyAlly:
            case TargetType.TargetedNoCreature:
                break;
            default:
                if (potion.IsValidTarget(null))
                {
                    d.Add(Verb.UsePotion, s, slot);
                }
                break;
        }
    }

    private static bool IsHittable(CombatContext info, int index)
    {
        byte v = info.Hittable[index];
        if (v == 0)
        {
            v = s_hooks.IsHittable(info.Creatures[index]) ? (byte)1 : (byte)2;
            info.Hittable[index] = v;
        }
        return v == 1;
    }

    private static int IndexOf(List<Creature> creatures, Creature creature)
    {
        for (int i = 0; i < creatures.Count; i++)
        {
            if (ReferenceEquals(creatures[i], creature))
            {
                return i;
            }
        }
        return -1;
    }
}
