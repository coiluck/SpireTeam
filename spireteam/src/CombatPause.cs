using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Runs;

namespace SpireTeam;

// A hold belongs to one host turn. Never pause the engine or its choice queue.
internal sealed class CombatPause
{
    private Player? owner;
    private CombatState? combat;
    private int round;
    internal bool Active => owner != null;

    internal static bool Available(Player host, RunManager rm)
    {
        var cm = CombatManager.Instance;
        return !cm.IsOverOrEnding && !cm.EndingPlayerTurnPhaseOne && !cm.EndingPlayerTurnPhaseTwo &&
            cm.DebugOnlyGetState()?.CurrentSide == CombatSide.Player &&
            HumanTurns.Participates(host, rm, cm) && !cm.IsPlayerReadyToEndTurn(host);
    }

    internal bool Holding(RunManager rm)
    {
        if (owner == null) return false;
        if (combat == CombatManager.Instance.DebugOnlyGetState() && combat?.RoundNumber == round &&
            Available(owner, rm)) return true;
        owner = null;
        combat = null;
        return false;
    }

    internal bool Toggle(Player host, RunManager rm)
    {
        owner = !Holding(rm) && Available(host, rm) ? host : null;
        combat = Active ? CombatManager.Instance.DebugOnlyGetState() : null;
        round = combat?.RoundNumber ?? 0;
        return Active;
    }
}
