using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Ascension;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Timeline;
using MegaCrit.Sts2.Core.Timeline.Epochs;
using MegaCrit.Sts2.Core.Unlocks;

namespace SpireMate;

internal static class Unlocks
{
    private const int Limit = AscensionManager.maxAscensionAllowed;

    // The game takes a snapshot for character buttons, the local seat and the join
    // request. Only add the character gates to this copy. Serialized runs,
    // timeline progress, other epochs, achievements and win counters stay intact.
    [HarmonyPatch(typeof(UnlockState), MethodType.Constructor, new[] { typeof(ProgressState) })]
    private static class Roster
    {
        static void Postfix(UnlockState __instance)
        {
            var epochs = __instance._unlockedEpochIds;
            epochs.Add(EpochModel.GetId<Silent1Epoch>());
            epochs.Add(EpochModel.GetId<Regent1Epoch>());
            epochs.Add(EpochModel.GetId<Necrobinder1Epoch>());
            epochs.Add(EpochModel.GetId<Defect1Epoch>());
#if STS2_BETA
            epochs.Add(EpochModel.GetId<Fool1Epoch>());
#endif
        }
    }

    // The host computes the minimum of all seats on every join/leave. Set the
    // effective cap before the player is broadcast. AI seats inherit the host's cap.
    [HarmonyPatch(typeof(StartRunLobby), nameof(StartRunLobby.TryAddPlayerInFirstAvailableSlot))]
    private static class MultiplayerLimit
    {
        // Parameter 1 is the standard cap on both builds. Beta has a separate Blitz cap.
        static void Prefix(StartRunLobby __instance, ref int __1)
        {
            if (__instance.GameMode == GameMode.Standard && __instance.NetService.Type == NetGameType.Host)
                __1 = Limit;
        }
    }

    [HarmonyPatch(typeof(NCharacterSelectScreen), nameof(NCharacterSelectScreen.InitializeMultiplayerAsHost))]
    private static class HostPreference
    {
        static void Postfix(NCharacterSelectScreen __instance)
        {
            // The panel originally read the earned cap before the lobby had any seats.
            int preferred = SaveManager.Instance.Progress.PreferredMultiplayerAscension;
            __instance._ascensionPanel.SetAscensionLevel(Math.Clamp(preferred, 0, Limit));
        }
    }

    [HarmonyPatch(typeof(StartRunLobby), nameof(StartRunLobby.SetSingleplayerAscensionAfterCharacterChanged))]
    private static class SoloSelection
    {
        static bool Prefix(StartRunLobby __instance, ModelId characterId)
        {
            if (__instance.GameMode != GameMode.Standard || __instance.NetService.Type != NetGameType.Singleplayer)
                return true;
            var stats = SaveManager.Instance.Progress.GetOrCreateCharacterStats(characterId);
            __instance.MaxAscension = Limit;
            __instance.SyncAscensionChange(Math.Clamp(stats.PreferredAscension, 0, Limit));
            __instance.LobbyListener.MaxAscensionChanged();
            return false;
        }
    }

    // After resolving a random character the game checks the earned cap again,
    // even for directly selected characters. Limit this substitution to the final
    // lobby check. Saves, stats screens and victory processing use the real getter.
    [HarmonyPatch(typeof(StartRunLobby), nameof(StartRunLobby.BeginRunLocally))]
    private static class SoloEmbark
    {
        static int Allowed(CharacterStats stats, StartRunLobby lobby) =>
            lobby.GameMode == GameMode.Standard && lobby.NetService.Type == NetGameType.Singleplayer
                ? Limit : stats.MaxAscension;

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var getter = AccessTools.PropertyGetter(typeof(CharacterStats), nameof(CharacterStats.MaxAscension));
            var allowed = AccessTools.Method(typeof(SoloEmbark), nameof(Allowed));
            foreach (var instruction in instructions)
            {
                if (instruction.Calls(getter))
                {
                    yield return new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(instruction);
                    yield return new CodeInstruction(OpCodes.Call, allowed);
                }
                else yield return instruction;
            }
        }
    }
}
