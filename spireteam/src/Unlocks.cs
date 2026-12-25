using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Ascension;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Timeline;
using MegaCrit.Sts2.Core.Timeline.Epochs;
using MegaCrit.Sts2.Core.Unlocks;

namespace SpireTeam;

internal static class Unlocks
{
    private const int Limit = AscensionManager.maxAscensionAllowed;

    // The game takes a snapshot for character buttons, the local seat and the join
    // request. Beta opens every epoch in this copy, stable only the character gates.
    // Existing runs, timeline progress, achievements and win counters stay intact.
    [HarmonyPatch(typeof(UnlockState), MethodType.Constructor, new[] { typeof(ProgressState) })]
    private static class Roster
    {
        static void Postfix(UnlockState __instance)
        {
            var epochs = __instance._unlockedEpochIds;
#if STS2_BETA
            epochs.UnionWith(EpochModel.AllEpochIds);
#else
            epochs.Add(EpochModel.GetId<Silent1Epoch>());
            epochs.Add(EpochModel.GetId<Regent1Epoch>());
            epochs.Add(EpochModel.GetId<Necrobinder1Epoch>());
            epochs.Add(EpochModel.GetId<Defect1Epoch>());
#endif
        }
    }

#if STS2_BETA
    private static IEnumerable<CodeInstruction> ReplaceCall(IEnumerable<CodeInstruction> instructions, string call, int value)
    {
        foreach (var instruction in instructions)
        {
            if (instruction.operand is MethodInfo method && method.Name == call)
            {
                yield return new CodeInstruction(OpCodes.Pop).MoveLabelsFrom(instruction);
                yield return new CodeInstruction(OpCodes.Ldc_I4, value);
            }
            else yield return instruction;
        }
    }

    // The mode buttons read timeline progress instead of the snapshot, and a profile
    // without finished runs skips the mode menus. Keep the substitution in these
    // menus, since the timeline screen needs real progress.
    [HarmonyPatch]
    private static class Modes
    {
        static IEnumerable<MethodBase> TargetMethods() =>
        [
            AccessTools.Method(typeof(NMainMenu), nameof(NMainMenu.SingleplayerButtonPressed)),
            AccessTools.Method(typeof(NMultiplayerSubmenu), nameof(NMultiplayerSubmenu.OnHostPressed)),
            AccessTools.Method(typeof(NSingleplayerSubmenu), nameof(NSingleplayerSubmenu.RefreshButtons)),
            AccessTools.Method(typeof(NMultiplayerHostSubmenu), nameof(NMultiplayerHostSubmenu.RefreshButtons))
        ];

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
            ReplaceCall(ReplaceCall(instructions, nameof(SaveManager.IsEpochRevealed), 1),
                nameof(ProgressState.GetTotalNumberOfRuns), 1);
    }

    // The panel limits the saved level to the earned cap before the lobby has any seats.
    [HarmonyPatch(typeof(NAscensionPanel), nameof(NAscensionPanel.Initialize))]
    private static class PanelLimit
    {
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
            ReplaceCall(ReplaceCall(instructions, "get_" + nameof(ProgressState.MaxMultiplayerAscension), Limit),
                "get_" + nameof(ProgressState.MaxBlitzAscension), AscensionManager.maxAscensionAllowedBlitz);
    }
#endif

    // The host computes the minimum of all seats on every join/leave. Set the
    // effective cap before the player is broadcast. AI seats inherit the host's cap.
    [HarmonyPatch(typeof(StartRunLobby), nameof(StartRunLobby.TryAddPlayerInFirstAvailableSlot))]
    private static class MultiplayerLimit
    {
        // Parameter 1 is the standard cap on both builds. Beta has a separate Blitz cap.
#if STS2_BETA
        // Set both, because a custom lobby can switch modes after everyone has joined.
        static void Prefix(ref int __1, ref int __2)
        {
            __1 = Limit;
            __2 = AscensionManager.maxAscensionAllowedBlitz;
        }
#else
        static void Prefix(StartRunLobby __instance, ref int __1)
        {
            if (__instance.GameMode == GameMode.Standard && __instance.NetService.Type == NetGameType.Host)
                __1 = Limit;
        }
#endif
    }

#if !STS2_BETA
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
#endif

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
#if !STS2_BETA
            lobby.GameMode == GameMode.Standard &&
#endif
            lobby.NetService.Type == NetGameType.Singleplayer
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
