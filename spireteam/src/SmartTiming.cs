using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History.Entries;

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
