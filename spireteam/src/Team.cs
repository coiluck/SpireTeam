using System;
using System.Linq;
using System.Collections.Generic;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game;
using MegaCrit.Sts2.Core.Multiplayer.Transport;
using MegaCrit.Sts2.Core.Runs;

namespace SpireTeam;

// The host owns the only decision loop. Peers consume normal, ordered game messages.
internal sealed partial class Team
{
    internal static RunManager Manager => RunManager.Instance;
    private static Team[] active = Array.Empty<Team>();
    internal static bool Running => active.Length > 0;
    internal readonly RunState Run;
    internal readonly Player Bot;
    internal readonly NetHostGameService Host;
    internal Player Human => Run.Players.First(p => p.NetId == Host.NetId);
    internal IEnumerable<Player> Humans => Run.Players.Where(p =>
        !Lobby.IsBot(p.NetId) && Manager.RunLobby!.PlayerIds.Contains(p.NetId));
    internal RunLocation Location => Manager.RunLocationTargetedBuffer.CurrentLocation;
    // Run message-bus callbacks outside the game's dispatch stack. NetMessageBus reuses
    // one handler list, so a nested dispatch would invalidate the outer enumeration.
    private readonly Queue<Action> deferred = new();
    private ulong nextThink;
    private readonly Policy policy;
    private readonly JointCombat joint;
    private int Seat => Run.GetPlayerSlotIndex(Bot);
    private readonly CombatTiming timing;
    private readonly VoteMode routeMode = VoteSettings.Local.RouteMode;
    private readonly VoteMode sharedEventMode = VoteSettings.Local.SharedEventMode;
    private static System.Threading.Tasks.Task? generatingMap;

    // Regeneration increments the vote generation before asynchronous relic hooks
    // finish. Never send an old destination under the new generation number.
    [HarmonyPatch(typeof(RunManager), nameof(RunManager.GenerateMap))]
    private static class MapGeneration
    {
        static void Postfix(System.Threading.Tasks.Task __result) => generatingMap = __result;
    }

    internal static bool CanPause => Running && CombatManager.Instance.IsInProgress &&
        CombatPause.Available(active[0].Human, Manager);

    internal static bool Paused => Running && active[0].joint.Paused;

    internal static void TogglePause()
    {
        if (CanPause) active[0].joint.TogglePause(active[0].Human, Manager);
    }

    internal static void Release()
    {
        if (active.Length > 0) active[0].joint.Model.Dispose();
        foreach (var member in active) member.policy.Dispose();
        active = Array.Empty<Team>();
    }
    private Team(RunState run, Player bot, NetHostGameService host, JointCombat coordinator)
    {
        (Run, Bot, Host) = (run, bot, host);
        policy = new Policy(run);
        joint = coordinator;
        timing = Journal.TimingFor(bot.NetId);
        // Blitz has a single route and no map screen to read.
        if (run.GameMode == GameMode.Blitz) routeMode = VoteMode.FollowHost;
    }

    private static Team[] Controlled()
    {
        var rm = Manager;
        if (rm?.DebugOnlyGetState() is not { } state || rm.NetService is not NetHostGameService host ||
            !host.IsConnected || rm.IsGameOver || rm.RunLobby == null) return Array.Empty<Team>();
        if (active.Length > 0 && active[0].Run == state && active[0].Host == host) return active;
        Release();
        if (state.Players.Count > 4) return active;
        var bots = state.Players.Where(p => Lobby.IsBot(p.NetId) && rm.RunLobby.PlayerIds.Contains(p.NetId)).ToArray();
        if (bots.Length == 0) return active;
        // Each seat keeps separate menu memory. One coordinator owns combat for the run.
        var coordinator = new JointCombat(new Policy(state));
        active = bots.Select(bot => new Team(state, bot, host, coordinator)).ToArray();
        foreach (var team in active)
            Entry.Info($"Controlling {team.Bot.Character.Id.Entry} AI={team.Bot.NetId} humans={state.Players.Count - active.Length} routes={team.routeMode} sharedEvents={team.sharedEventMode} timing={team.timing}");
        return active;
    }

    internal static Team? Current(ulong id)
        => Lobby.IsBot(id) ? Controlled().FirstOrDefault(t => t.Bot.NetId == id) : null;

    internal static void Update(ulong now)
    {
        var teams = Controlled();
        if (teams.Length == 0) { if (Running) Release(); return; }
        foreach (var team in teams)
        {
            try { team.Step(now); }
            catch (Exception e) { Entry.Error(e); }
        }
        if (teams == active)
        {
            try { teams[0].joint.Step(teams, Manager, teams[0].Host.NetId, now); }
            catch (Exception e) { Entry.Error(e); }
        }
    }

    private void Step(ulong now)
    {
        try
        {
            Journal.ReportMode(this, CombatManager.Instance.IsInProgress
                ? joint.Model.Status : policy.Status);
            WatchDeck(now);
        }
        catch (Exception e) { Entry.Error(e); }
        if (deferred.TryDequeue(out var deliver)) { deliver(); return; }
        if (DrainChoices() || Host.IsGameLoading || now < nextThink) return;
        nextThink = now + 220;
        Decide(now);
    }

    internal void Send<T>(T message) where T : INetMessage
    {
        if (Current(Bot.NetId) != this) return;
        if (message.ShouldBroadcast)
            Host.BroadcastMessage(message, Bot.NetId, message.Mode.ToChannelId(), Bot.NetId);
        Host._messageBus.SendMessageToAllHandlers(message, Bot.NetId);
    }

    internal void Submit(GameAction action)
    {
        if (action.OwnerId != Bot.NetId) throw new InvalidOperationException("Action owner is not SpireTeam");
        if (Current(Bot.NetId) != this) return;
        Manager.ActionQueueSynchronizer.EnqueueAction(action, Bot.NetId);
    }

    [HarmonyPatch(typeof(CombatStateSynchronizer), nameof(CombatStateSynchronizer.StartSync))]
    static class CombatSync
    {
        static void Postfix(CombatStateSynchronizer __instance)
        {
            if (__instance.IsDisabled || __instance != Manager.CombatStateSynchronizer) return;
            foreach (var team in Controlled())
            {
                var message = new SyncPlayerDataMessage { player = team.Bot.ToSerializable() };
                team.deferred.Enqueue(() => team.Send(message));
            }
        }
    }

    [HarmonyPatch(typeof(ActionQueueSynchronizer), nameof(ActionQueueSynchronizer.RequestEnqueue))]
    static class EnemyTurn
    {
        static void Postfix(GameAction action)
        {
            if (action is not ReadyToBeginEnemyTurnAction) return;
            foreach (var t in Controlled())
                if (action.OwnerId == t.Host.NetId) t.Submit(new ReadyToBeginEnemyTurnAction(t.Bot));
        }
    }

    // Tell this specific hook that the AI choice is owned here. Never change LocalContext.
    [HarmonyPatch(typeof(HookPlayerChoiceContext), nameof(HookPlayerChoiceContext.SignalPlayerChoiceBegun))]
    static class BeginHook
    {
        static void Prefix(Player chooser, ref ulong ____localPlayerId)
        {
            if (Current(chooser.NetId)?.Bot == chooser)
                ____localPlayerId = chooser.NetId;
        }
    }

    [HarmonyPatch(typeof(GameActionPlayerChoiceContext), nameof(GameActionPlayerChoiceContext.SignalPlayerChoiceEnded))]
    static class Resume
    {
        static System.Threading.Tasks.Task Finish(GameAction action)
        {
            Manager.ActionQueueSynchronizer.RequestResumeActionAfterPlayerChoice(action);
            return action.WaitForActionToResumeExecutingAfterPlayerChoice();
        }
        static bool Prefix(GameActionPlayerChoiceContext __instance, ref System.Threading.Tasks.Task __result)
        {
            if (__instance.OwnerId is not { } id || Current(id) == null) return true;
            __result = Finish(__instance.Action);
            return false;
        }
    }
}

