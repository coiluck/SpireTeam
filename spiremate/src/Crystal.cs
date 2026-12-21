using System;
using System.Linq;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.Events.Custom.CrystalSphereEvent;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game.Sync;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Transport;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rewards;

namespace SpireMate;

internal sealed partial class Team
{
    // Vanilla renders the puzzle only for the local player. The virtual player still has
    // its own generated puzzle. Use only visible tiles and regular clicks on that puzzle.
    [HarmonyPatch(typeof(CrystalSphereMinigame), nameof(CrystalSphereMinigame.PlayMinigame))]
    private static class Crystal
    {
        static void Postfix(CrystalSphereMinigame __instance, ref Task __result)
        {
            if (Current(__instance._owner.NetId) is { } team)
                __result = team.PlayCrystal(__instance, __result);
        }
    }

    // A revealed curse is applied immediately by the puzzle before this notification.
    // Forward it to other players with the correct owner, without granting it twice.
    [HarmonyPatch(typeof(RewardSynchronizer), nameof(RewardSynchronizer.SyncLocalObtainedCard))]
    private static class CrystalCurse
    {
        static bool Prefix(CardModel card)
        {
            if (!Running || Current(card.Owner.NetId) is not { } team || card.Owner != team.Bot) return true;
            var message = new RewardObtainedMessage
                { rewardType = RewardType.Card, cardModel = card, location = team.Location, wasSkipped = false };
            team.Host.BroadcastMessage(message, team.Bot.NetId, message.Mode.ToChannelId(), team.Bot.NetId);
            return false;
        }
    }

    private async Task PlayCrystal(CrystalSphereMinigame puzzle, Task original)
    {
        await original;
        if (Current(Bot.NetId) != this) return;
        while (!puzzle.IsFinished)
        {
            var tile = puzzle.cells.Cast<CrystalSphereCell>().Where(c => c.IsHidden)
                .OrderByDescending(c => puzzle.GetAdjacentCells(c.X, c.Y).Sum(p =>
                {
                    var near = puzzle.cells[p.X, p.Y];
                    if (near.IsHidden) return 3;
                    if (near.Item == null) return 0;
                    return near.Item.IsGood ? 5 : -10;
                })).FirstOrDefault();
            if (tile == null) break;
            await puzzle.CellClicked(tile);
            if (Current(Bot.NetId) != this) return;
        }
        var revealed = puzzle._revealed.Select(item => item.ToSerializable()).ToList();
        Entry.Info($"Crystal sphere revealed {revealed.Count}");
        var message = new CrystalSphereRewardsMessage { Location = Location, rewards = revealed };
        deferred.Enqueue(() => Send(message));
    }
}
