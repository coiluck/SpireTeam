using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Runs;
using SpireHost.Driver;

namespace SpireTeam;

// Separate assembly, like a mod injecting buttons into existing events. Leave
// event synchronization, AI decisions and the game's map vote handlers intact.
internal static class EventProbe
{
    internal static bool Enabled => CommandLineHelper.GetValue("scenario") == "eventcompat";

    [HarmonyPatch(typeof(EventModel), "GenerateInitialOptionsWrapper")]
    private static class CustomButtons
    {
        static void Postfix(EventModel __instance, ref IReadOnlyList<EventOption> __result)
        {
            if (!Enabled || __instance is not (TabletOfTruth or JungleMazeAdventure)) return;
            int floor = RunManager.Instance.DebugOnlyGetState()!.ActFloor;
            if (floor is >= 1 and <= 3) __result = Buttons(__instance, __result, floor, 1);
        }
    }

    private static readonly HashSet<EventModel> resolving = new();

    // Refresh a button without changing the ballot, legal indices or effects.
    // The first answer must be discarded even though the action shape is identical.
    [HarmonyPatch(typeof(Policy), nameof(Policy.TryChoose))]
    private static class RefreshButtons
    {
        private static readonly Dictionary<EventModel, int> refreshed = new();

        static void Postfix(Policy __instance, Decision decision, bool __result)
        {
            if (!Enabled || decision.Context is not EventContext context ||
                RunManager.Instance.DebugOnlyGetState()?.ActFloor != 4) return;
            var ev = context.Event;
            if (!__result && __instance.inference != null && refreshed.TryAdd(ev, __instance.sequence))
            {
                var old = ev.CurrentOptions[0];
                ev._currentOptions![0] = new EventOption(old) { WillKillPlayer = old.WillKillPlayer };
            }
            if (!__result) return;
            if (!refreshed.TryGetValue(ev, out int initial) || __instance.sequence <= initial)
                throw new InvalidOperationException("Stale model choice after a button refresh");
            Entry.Info($"LAB event re-evaluated player={ev.Owner!.NetId}");
        }
    }

    private static EventOption[] Buttons(EventModel ev, IReadOnlyList<EventOption> original, int floor, int page)
    {
        var id = ev.Owner!.NetId;
        bool bot = Lobby.IsBot(id);
        async Task Choose(int effect)
        {
            if (!resolving.Add(ev)) throw new InvalidOperationException("Repeated a pending event action");
            Entry.Info($"LAB event applied floor={floor} page={page} player={id} effect={effect}");
            if (floor <= 2 && page == 1)
            {
                ev.SetEventState(ev.InitialDescription, Buttons(ev, original, floor, 2));
                // Publish buttons before the previous action completes.
                if (bot) await Task.Delay(1100);
            }
            else ev.SetEventFinished(ev.InitialDescription);
            resolving.Remove(ev);
        }
        EventOption Button(int effect) => new(ev, () => Choose(effect), original[effect].TextKey);
        var a = Button(0);
        var b = Button(1);
        if (floor == 1 && bot)
        {
            if (page == 1) return [b, a];
            a.ThatWillKillPlayerIf(_ => true);
        }
        if (floor == 2 && page == 2 && bot) return [a];
        return [a, b];
    }

    // Simulate a custom map UI that offers a valid destination even when
    // the normal planner cannot enumerate any outgoing edges.
    [HarmonyPatch(typeof(MapTravel), nameof(MapTravel.GetTravelablePointsFrom))]
    private static class CustomTravel
    {
        static void Postfix(IRunState runState, ref IEnumerable<MapPoint> __result)
        {
            if (Enabled && runState is RunState { ActFloor: 3 }) __result = Array.Empty<MapPoint>();
        }
    }
}
