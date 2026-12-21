using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;

namespace SpireMate;

// Integration fixture only. A durable scripted host can exercise late act transitions,
// regardless of how effectively a model plays. No test source is compiled into the release.
internal static class Journey
{
    internal static bool Enabled => CommandLineHelper.GetValue("scenario") == "journey";

    [HarmonyPatch(typeof(Player), "PopulateStartingDeck")]
    static class Driver
    {
        static bool Prefix(Player __instance)
        {
            if (!Enabled || Lobby.IsBot(__instance.NetId)) return true;
            __instance.Creature.SetMaxHpInternal(650);
            __instance.Creature.SetCurrentHpInternal(650);
            for (int i = 0; i < 10; i++)
            {
                var card = ModelDb.Card<Thunderclap>().ToMutable();
                card.FloorAddedToDeck = 1;
                __instance.Deck.AddInternal(card, -1);
            }
            return false;
        }
    }

    // End long encounters quickly so the fixture can exercise act transitions,
    // including encounters that require beating multiple enemies at once.
    // Leave every AI character and all of their choices unchanged.
    [HarmonyPatch(typeof(Thunderclap), "OnPlay")]
    static class Sweep
    {
        static void Prefix(Thunderclap __instance, MegaCrit.Sts2.Core.Entities.Cards.CardPlay cardPlay)
        {
            if (Enabled && !Lobby.IsBot(__instance.Owner.NetId) && !cardPlay.IsAutoPlay)
                __instance.DynamicVars.Damage.BaseValue = 320m;
        }
    }

    private static readonly List<Task> summoning = new();

    [HarmonyPatch(typeof(StockPower), "RevealReplacementAfterDeathAnim")]
    static class Replacement
    {
        static void Postfix(Task __result)
        {
            if (Enabled) summoning.Add(__result);
        }
    }

    // Complete only the scripted human's own UI. The vanilla local selector shortcut
    // can bypass SyncLocalChoice, which would leave another game waiting forever.
    internal static bool HandleOverlay()
    {
        summoning.RemoveAll(t => t.IsCompleted);
        if (summoning.Count != 0) return true;
        switch (NOverlayStack.Instance?.Peek())
        {
            case NCardGridSelectionScreen grid:
                var prefs = (CardSelectorPrefs)AccessTools.Field(grid.GetType(), "_prefs").GetValue(grid)!;
                var cards = grid._cards.Take(Math.Max(prefs.MinSelect, Math.Min(1, prefs.MaxSelect))).ToList();
                if (grid._completionSource.TrySetResult(cards)) NOverlayStack.Instance!.Remove(grid);
                return true;
            case NChooseACardSelectionScreen choose:
                choose._completionSource.TrySetResult(choose._cards.Take(1).ToList());
                return true;
            case NCardRewardSelectionScreen reward:
                reward._completionSource?.TrySetResult(0);
                return true;
            default: return false;
        }
    }
}
