using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace SpireTeam;

// Independent observation at the synchronizer, separate from the mod's Offer task.
internal static class RewardOrder
{
    static readonly Dictionary<ulong, (CombatRoom room, Task done)> sets = new();

    [HarmonyPatch(typeof(NCombatUi), "ShowRewards")]
    static class Slow
    {
        static void Prefix()
        {
            if (CommandLineHelper.GetValue("scenario") == "delayed") NCombatUi._isDebugSlowRewards = true;
        }
    }

    [HarmonyPatch(typeof(RewardsSetSynchronizer), nameof(RewardsSetSynchronizer.BeginRewardsSet))]
    static class Began
    {
        static void Postfix(RewardsSet set, Task __result)
        {
            if (set.Room is CombatRoom room && Lobby.IsBot(set.Player.NetId))
                sets[set.Player.NetId] = (room, __result);
        }
    }

    [HarmonyPatch(typeof(ActionQueueSynchronizer), "EnqueueAction")]
    static class Leaving
    {
        static void Prefix(GameAction action)
        {
            if (action is not (VoteForMapCoordAction or VoteToMoveToNextActAction)) return;
            var manager = RunManager.Instance;
            if (manager.NetService is not NetHostGameService || manager.DebugOnlyGetState() is not { } state ||
                state.CurrentRoom is not CombatRoom room || !room.Encounter.ShouldGiveRewards) return;
            foreach (var p in state.Players.Where(p => Lobby.IsBot(p.NetId) && !p.Creature.IsDead))
            {
                bool done = sets.TryGetValue(p.NetId, out var entry) && entry.room == room && entry.done.IsCompleted;
                if (action.OwnerId == p.NetId)
                {
                    if (!done) Entry.Error(new InvalidOperationException("LAB AI left before rewards were completed"));
                    else Entry.Info($"LAB rewards before departure floor={state.TotalFloor} seat={p.NetId}");
                }
                else if (action.OwnerId == manager.NetService.NetId && !done)
                    Entry.Info($"LAB early map request floor={state.TotalFloor} seat={p.NetId}");
            }
        }
    }
}
