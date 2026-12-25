using System.Linq;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Runs;

namespace SpireTeam;

// The numeric values also define the order of the lobby picker.
internal enum CombatTiming { Immediate, AfterHumans, Smart }
internal enum SmartWait { None, Human, Paused }

// The game keeps disconnected seats in RunState and can give extra turns
// to a subset of the party. Only count humans acting in this player phase.
internal readonly record struct HumanTurns(int Ended, int Total)
{
    internal bool Waiting => Ended < Total;

    internal static bool Participates(Player p, RunManager rm, CombatManager cm) =>
        !Lobby.IsBot(p.NetId) && p.Creature.IsAlive && cm.IsPartOfPlayerTurn(p) &&
        (rm.RunLobby == null || rm.RunLobby.PlayerIds.Contains(p.NetId));

    internal static HumanTurns Read(RunState run, RunManager rm, CombatManager cm)
    {
        int ended = 0, total = 0;
        foreach (var p in run.Players)
        {
            if (!Participates(p, rm, cm)) continue;
            total++;
            if (cm.IsPlayerReadyToEndTurn(p)) ended++;
        }
        return new(ended, total);
    }
}
