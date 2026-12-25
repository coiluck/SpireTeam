#if STS2_BETA
using System;
using System.Linq;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Potions;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using SpireHost.Driver;

namespace SpireTeam;

internal static class FoulShopProbe
{
    static bool Enabled => CommandLineHelper.GetValue("scenario") == "foul";

    [HarmonyPatch(typeof(Player), "PopulateStartingDeck")]
    static class Belt
    {
        static void Postfix(Player __instance)
        {
            if (!Enabled || !Lobby.IsBot(__instance.NetId)) return;
            for (int i = 0; i < 2; i++)
                __instance.AddPotionInternal(ModelDb.Potion<FoulPotion>().ToMutable(), -1, true);
        }
    }

    [HarmonyPatch(typeof(MerchantRoom), "EnterInternal")]
    static class SlowGuest
    {
        static void Postfix(ref Task __result)
        {
            if (Enabled && CommandLineHelper.GetValue("mate-lab") == "client")
                __result = Delay(__result);
        }

        static async Task Delay(Task enter)
        {
            await enter;
            await Task.Delay(4000);
        }
    }

    // Force a purchase that would fail before the two throws. Keep normal shop execution.
    [HarmonyPatch(typeof(Team), "Query")]
    static class PickRelic
    {
        static bool Prefix(Decision d, ref LegalAction? selected, ref bool __result)
        {
            if (!Enabled || d.Kind != DecisionKind.Shop) return true;
            selected = d.Actions.First(a => a.Source.Object is MerchantRelicEntry { Cost: > 99 });
            __result = true;
            return false;
        }
    }

    // The next floor's player sync can hide a failed purchase, so compare before leaving.
    [HarmonyPatch(typeof(MerchantRoom), "Exit")]
    static class Snapshot
    {
        static void Prefix()
        {
            if (!Enabled) return;
            foreach (var p in RunManager.Instance.DebugOnlyGetState()!.Players.Where(p => Lobby.IsBot(p.NetId)))
                Entry.Info($"LAB foul exit {p.NetId} gold={p.Gold} foul={p.Potions.OfType<FoulPotion>().Count()} relics={string.Join(",", p.Relics.Select(r => r.Id.Entry))}");
        }
    }
}
#endif
