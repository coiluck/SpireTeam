using System;
using System.Collections.Generic;
using System.Linq;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History.Entries;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;
using SpireHost.Driver;

namespace SpireTeam;

// One real-time budget for the whole party. Only a new combat, player round
// or completed human card may start a new window. Polling, an AI play, a
// network retry or undoing End Turn must not re-arm a five-second delay.
internal sealed class SmartClock
{
    internal const ulong Duration = 5000;
    private CombatState? combat;
    private int round, plays;
    private ulong until;

    internal static int HumanPlays(CombatManager cm, CombatState state)
    {
        int count = 0;
        foreach (var entry in cm.History.Entries)
            if (entry is CardPlayFinishedEntry play && play.HappenedThisTurn(state) &&
                !Lobby.IsBot(play.CardPlay.Player.NetId)) count++;
        return count;
    }

    internal bool Waiting(CombatState state, int humanPlays, ulong now)
    {
        if (combat != state || round != state.RoundNumber || plays != humanPlays)
        {
            (combat, round, plays) = (state, state.RoundNumber, humanPlays);
            until = now + Duration;
        }
        return now < until;
    }
}

// Timing only. The result cannot identify a card, action row or target. Read
// the settled board before every voluntary decision, including after an undo.
internal static class SmartTiming
{
    // Relative priorities, not damage estimates or policy scores. Only effects
    // that can improve attacks this turn justify waiting for a human play.
    internal const int Triple = 100, Double = 90, Repeat = 85, Doom = 80,
        Area = 75, Single = 60, Boost = 55, Energy = 50, Cards = 40, Guard = 20;

    internal static int Priority(CardModel card, bool impaled = false) => card.Id.Entry switch
    {
        "KNOCKDOWN" => card.CurrentUpgradeLevel > 0 ? Triple : Double,
        "FLANKING" => Double,
        "TAG_TEAM" => Repeat,
        "UNDERWORLD" => Doom,
        "HIGH_FIVE" or "METEOR_SHOWER" or "SHOCKWAVE" or "THUNDERCLAP" => Area,
        "BASH" or "BEAM_CELL" or "UPPERCUT" or "ASSASSINATE" or "BREAK" or "COMET" or
        "DOMINATE" or "EXPOSE" or "FALLING_STAR" or "FEAR" or "GAMMA_BLAST" or "KNOW_THY_PLACE" or
        "PUTREFY" or "SQUASH" or "TAUNT" or "TREMBLE" or "HOBBLING_SHOT" or "THE_EMPRESS" or "WAH_TOUCH" => Single,
        "NAIL" or "UPROOT" when impaled => Single,
        "BLAZE" or "COORDINATE" or "ENRAPTURE" or "CONCOCT" or "ONE_FOR_ALL" => Boost,
        "BELIEVE_IN_YOU" or "CONSTELLATION" or "ENERGY_SURGE" or "ENSEMBLE" or "IGNITION" => Energy,
        "TUTOR" or "HUDDLE_UP" or "BLADE_SYMPHONY" or "LARGESSE" or "SELF_DEPRECATE" or "THE_BALL" => Cards,
        "RALLY" or "LIFT" or "INTERCEPT" or "DEMONIC_SHIELD" or "FADE" or "HIBERNATE" or
        "BEACON_OF_HOPE" or "TANK" or "COVERING_FIRE" or "YOGA" => Guard,
        _ => 0
    };

    internal static SmartWait Read(CombatManager cm, RunManager rm, Player actor, CombatContext board,
        IReadOnlyList<LegalAction> actions)
    {
        // Use a single strict order for every AI on this snapshot. Only a
        // ready support provider can be ahead of us. Providers never wait for
        // a human, and the highest-ranked provider cannot wait for another AI.
        ulong first = 0;
        int best = 0;
        foreach (var seat in board.Seats)
        {
            ulong id = seat.Player.NetId;
            if (!Lobby.IsBot(id) || seat.State != NotReady.Ready ||
                (rm.RunLobby != null && !rm.RunLobby.PlayerIds.Contains(id))) continue;
            if (Journal.TimingFor(id) == CombatTiming.AfterHumans &&
                board.State.Players.Any(p => Pending(p, cm, rm))) continue;
            int weight = ReadySupport(board, seat);
            if (weight > best || (weight == best && id < first)) (best, first) = (weight, id);
        }
        if (best > 0) return first == actor.NetId ? SmartWait.None : SmartWait.Ally;

        // Specialists do not produce joint logits. Check the human cards
        // that can actually be played, including their target requirements.
        DamageWindow? window = null;
        foreach (var seat in board.Seats)
        {
            if (seat.State != NotReady.Ready || !Pending(seat.Player, cm, rm)) continue;
            window ??= DamageWindow.Read(board.State, actor, actions);
            if (!window.HasAttack) return SmartWait.None;
            if (ReadySupport(board, seat, window) > 0) return SmartWait.Human;
        }
        return SmartWait.None;
    }

    private static bool Pending(Player p, CombatManager cm, RunManager rm) =>
        HumanTurns.Participates(p, rm, cm) && !cm.IsPlayerReadyToEndTurn(p);

    private static int ReadySupport(CombatContext board, CombatSeatInfo seat, DamageWindow? forHuman = null)
    {
        // Use the engine's current cost, hook, phase and target checks.
        var hand = seat.Player.PlayerCombatState!.Hand.Cards;
        int best = 0;
        for (int i = 0; i < hand.Count; i++)
        {
            if (!seat.HandPlayable[i]) continue;
            var card = hand[i];
            int weight = Priority(card, impaled: true);
            if (weight <= best) continue;
            if (forHuman != null && (weight < Boost || !forHuman.WorthWaitingFor(card))) continue;
            if (card.TargetType is not (TargetType.AnyEnemy or TargetType.AnyAlly))
            {
                if (card.IsValidTarget(null)) best = weight;
                continue;
            }
            bool enemy = card.TargetType == TargetType.AnyEnemy;
            int end = enemy ? board.Creatures.Count : board.AllyCount;
            for (int j = enemy ? board.AllyCount : 0; j < end; j++)
            {
                var target = board.Creatures[j];
                if (board.Hittable[j] != 1 || !target.IsAlive || !card.IsValidTarget(target)) continue;
                if (!enemy && (!target.IsPlayer || target == seat.Player.Creature)) continue;
                if (card.Id.Entry is "NAIL" or "UPROOT" && !Impaled(target)) continue;
                best = weight;
                break;
            }
        }
        return best;
    }

    internal static bool Impaled(Creature enemy) =>
        enemy.Powers.Any(p => p.Id.Entry == "IMPALED_POWER" && p.Amount > 0);
}
