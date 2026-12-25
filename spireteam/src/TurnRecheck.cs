using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.Models;
using SpireHost.Driver;

namespace SpireTeam;

internal sealed partial class Team
{
    // One baseline per voluntary EndPlayerTurnAction. Never undo a forced end
    // (for example, a dead player or someone outside an extra turn).
    private sealed class TurnEnd(Task end)
    {
        internal readonly Task End = end;
        internal Task? Undo;
        internal string Reason = "";
        internal uint? LastActionId;
        internal ulong NextProbe;
        internal int Energy, Stars;
        internal DamageWindow? Damage;
        // Use live object identity. Two copies of the same card can have different
        // temporary costs, and a transfer may replace a card without growing the hand.
        internal readonly Dictionary<CardModel, (int Energy, int Stars, int Level)> Cards =
            new(ReferenceEqualityComparer.Instance);
        internal readonly HashSet<PotionModel> Potions = new(ReferenceEqualityComparer.Instance);
    }

    private TurnEnd? endedTurn;

    private static (int Energy, int Stars, int Level) CostAndLevel(CardModel card) =>
        (card.EnergyCost.GetWithModifiers(CostModifiers.All),
            card.HasStarCostX ? 0 : card.GetStarCostWithModifiers(), card.CurrentUpgradeLevel);

    private TurnEnd? RememberOptions(PlayerCombatState pcs, Task end)
    {
        if (plays >= PlayLimit || Run.Players.Count <= 1) return null;
        var watch = new TurnEnd(end) { Energy = pcs.Energy, Stars = pcs.Stars };
        foreach (var legal in decision.Actions)
        {
            if (legal.Verb == Verb.PlayCard)
            {
                var card = legal.Source.Card;
                if (!watch.Cards.ContainsKey(card)) watch.Cards.Add(card, CostAndLevel(card));
            }
            else if (legal.Verb == Verb.UsePotion && Bot.PotionSlots[legal.Source.Index] is { } potion)
                watch.Potions.Add(potion);
        }
        if (timing == CombatTiming.Smart)
            watch.Damage = DamageWindow.Read(context.State, Bot, decision.Actions);
        return watch;
    }

    private void EndVoluntarily(PlayerCombatState pcs, ulong now)
    {
        var action = new EndPlayerTurnAction(Bot, turn);
        TurnEnd? watch = null;
        // A broken cost modifier from another mod must not prevent ending the turn.
        try { watch = RememberOptions(pcs, action.CompletionTask); }
        catch (Exception e) { Entry.Info($"Turn {turn} ending without a recheck ({e.GetType().Name})"); }
        Submit(action);
        endedTurn = watch;
        nextThink = now + 70;
        Entry.Info($"Turn {turn} end");
        BattleNote(T("结束回合", "End turn"));
    }

    // Return true while the seat must remain idle. The only action allowed here
    // is the game's synchronized UndoEndPlayerTurnAction, never a speculative play.
    private bool WaitingAfterEnd(PlayerCombatState pcs, ulong now)
    {
        var cm = CombatManager.Instance;
        if (endedTurn is not { } watch) return cm.IsPlayerReadyToEndTurn(Bot);
        if (pcs.TurnNumber != turn || cm.DebugOnlyGetState() != combat || !cm.IsPartOfPlayerTurn(Bot))
        {
            endedTurn = null;
            return false;
        }

        nextThink = now + 70;
        if (!watch.End.IsCompleted || watch.Undo is { IsCompleted: false }) return true;
        // A canceled request or a completed but rejected undo is final. Never
        // wait on other seats, resubmit, or play on a hypothetical success.
        if (watch.Undo is { IsCompletedSuccessfully: false })
        {
            _ = watch.Undo.Exception;
            return true;
        }
        if (!cm.IsPlayerReadyToEndTurn(Bot))
        {
            endedTurn = null;
            if (watch.Undo?.IsCompletedSuccessfully == true)
            {
                Entry.Info($"Turn {turn} resumed player={Bot.NetId}: {watch.Reason}");
                BattleNote(T("撤销结束回合  ·  ", "Undo end turn  ·  ") + watch.Reason);
            }
            // Rebuild the decision using live state. Keep this turn's play limit.
            return false;
        }
        if (!watch.End.IsCompletedSuccessfully || watch.Undo != null || plays >= PlayLimit) return true;

        // Probe as soon as another action settles. Recheck periodically too, for
        // delayed gifts and modifiers that did not enqueue a separate action.
        uint revision = Manager.ActionQueueSet.NextActionId;
        if (watch.LastActionId == revision && now < watch.NextProbe) return true;
        try
        {
            decision.Reset(DecisionKind.Combat, null, Run.GetPlayerSlotIndex(Bot), context: context);
            if (!CombatDecision.PreviewAfterUndo(cm, Manager, Bot, context, decision)) return true;
            watch.LastActionId = revision;
            watch.NextProbe = now + 240;
            if (NewOpportunity(watch, pcs) is not { } reason) return true;

            var undo = new UndoEndPlayerTurnAction(Bot, turn);
            Submit(undo);
            watch.Reason = reason;
            watch.Undo = undo.CompletionTask;
        }
        catch (Exception e)
        {
            // The window may have closed or a modifier failed during preview.
            // Retire this optional probe and leave the vanilla end untouched.
            endedTurn = null;
            Entry.Info($"Turn {turn} remains ended ({e.GetType().Name})");
        }
        return true;
    }

    private string? NewOpportunity(TurnEnd watch, PlayerCombatState pcs)
    {
        CardModel? lastCard = null;
        foreach (var legal in decision.Actions)
        {
            if (legal.Verb == Verb.UsePotion && Bot.PotionSlots[legal.Source.Index] is { } potion &&
                potion.Owner == Bot && !watch.Potions.Contains(potion))
                return T("药水可用了  ", "Potion available  ") + Title(potion);
            if (legal.Verb != Verb.PlayCard) continue;
            var card = legal.Source.Card;
            // Enumeration groups the legal targets of one card consecutively.
            if (card.Owner != Bot || ReferenceEquals(card, lastCard)) continue;
            lastCard = card;
            if (!watch.Cards.TryGetValue(card, out var old))
                return T("现在可以打出  ", "Can now play  ") + Title(card);
            var cost = CostAndLevel(card);
            if (cost.Level > old.Level) return T("手牌已升级  ", "Card upgraded  ") + Title(card);
            if (cost.Energy < old.Energy || cost.Stars < old.Stars)
                return T("费用降低  ", "Lower cost  ") + Title(card);
        }
        if (lastCard != null && pcs.Energy > watch.Energy) return T("获得能量", "Gained energy");
        if (lastCard != null && pcs.Stars > watch.Stars) return T("获得星星", "Gained stars");
        if (lastCard != null && watch.Damage != null &&
            DamageWindow.Read(context.State, Bot, decision.Actions).ImprovedFrom(watch.Damage))
            return T("攻击获得增伤", "Attack boost available");
        return null;
    }
}
