#if STS2_BETA
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models.Potions;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game.Sync;
using MegaCrit.Sts2.Core.Rooms;

namespace SpireTeam;

// On room entry the game dispatches buffered purchases before it unpauses
// potion actions. Serialize only the affected guest-side seats in this shop.
internal static class ShopSync
{
    private static readonly ConditionalWeakTable<MerchantRoom, Dictionary<ulong, Task>> pending = new();

    [HarmonyPatch(typeof(ActionQueueSynchronizer), "EnqueueAction")]
    private static class Sale
    {
        static void Prefix(ActionQueueSynchronizer __instance, GameAction action)
        {
            if (action is not UsePotionAction { WasEnqueuedInCombat: false } use ||
                __instance._netService.Type != NetGameType.Client || !Lobby.IsBot(use.OwnerId) ||
                use.Player.RunState.CurrentRoom is not MerchantRoom shop ||
                use.Player.GetPotionAtSlotIndex((int)use.PotionIndex) is not FoulPotion) return;

            var seats = pending.GetOrCreateValue(shop);
            seats[use.OwnerId] = seats.TryGetValue(use.OwnerId, out var previous)
                ? Task.WhenAll(previous, use.CompletionTask) : use.CompletionTask;
        }
    }

    [HarmonyPatch(typeof(MerchantSynchronizer), "HandleMerchantOptionPurchasedMessage")]
    private static class Purchase
    {
        static bool Prefix(MerchantSynchronizer __instance, MerchantEntryPurchasedMessage message, ulong senderId)
        {
            if (__instance._runState.CurrentRoom is not MerchantRoom shop ||
                !pending.TryGetValue(shop, out var seats) || !seats.TryGetValue(senderId, out var previous))
                return true;

            seats[senderId] = Buy(previous, __instance, shop, senderId, message.id);
            return false;
        }

        static async Task Buy(Task previous, MerchantSynchronizer sync, MerchantRoom shop, ulong id, uint entry)
        {
            await previous;
            if (sync._runState.CurrentRoom == shop && sync._runState.GetPlayer(id) is { } player)
                await sync.PurchaseEntry(player, entry);
        }
    }

    // All purchase messages have arrived when the game's exit wait finishes.
    // Keep the inventories alive until the local actions finish, even on a pass.
    [HarmonyPatch(typeof(MerchantRoom), nameof(MerchantRoom.BeforeExit))]
    private static class Exit
    {
        static void Postfix(MerchantRoom __instance, ref Task __result)
        {
            __result = Finish(__result, __instance);
        }

        static async Task Finish(Task leaving, MerchantRoom shop)
        {
            await leaving;
            if (!pending.TryGetValue(shop, out var seats)) return;
            try { await Task.WhenAll(seats.Values); }
            catch (Exception e) { Entry.Error(e); }
        }
    }
}
#endif
