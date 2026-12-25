using System;
using System.Linq;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
#if STS2_BETA
using MegaCrit.Sts2.Core.Nodes.Screens.Blitz;
using MegaCrit.Sts2.Core.Nodes.Screens.CustomRun;
using MegaCrit.Sts2.Core.Nodes.Screens.Dread;
#endif
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Models;

namespace SpireTeam;

internal static partial class LobbyUI
{
    static string L(string cn, string en) => Caption.T(cn, en);

    static void ClearBar(Control screen)
    {
        var old = screen.GetNodeOrNull<Control>("SpireTeamBar");
        if (old != null) { screen.RemoveChild(old); old.QueueFree(); }
    }

    static HBoxContainer Bar(Control screen)
    {
        ClearBar(screen);
        var bar = new HBoxContainer { Name = "SpireTeamBar", Alignment = BoxContainer.AlignmentMode.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore, ZIndex = 0 };
        screen.AddChild(bar);
        bar.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopWide);
        bar.OffsetTop = 26;
        bar.OffsetBottom = 80;
        bar.AddThemeConstantOverride("separation", 10);
        var timer = new Timer { WaitTime = 0.12, Autostart = true }.Into(bar);
        void Align() => bar.Visible = MegaCrit.Sts2.Core.Nodes.CommonUi.NModalContainer.Instance?.OpenModal == null
#if STS2_BETA
            && !screen.GetChildren().Any(c => c is NBlitzInfoDisclaimer or NDreadInfoDisclaimer)
#endif
            ;
        timer.Timeout += Align;
        Align();
        return bar;
    }

    [HarmonyPatch(typeof(NMultiplayerSubmenu), "UpdateButtons")]
    internal static class LocalMenu
    {
        static void Postfix(NMultiplayerSubmenu __instance)
        {
            var bar = Bar(__instance);
            var start = Ui.Button(L("SpireTeam  ·  本地 AI 组队", "SpireTeam  ·  Local co-op"), () => Lobby.OpenLocal(__instance));
            start.Name = "LocalCoop";
            bar.AddChild(start);
            start.Disabled = SaveManager.Instance.HasMultiplayerRunSave;
            start.TooltipText = start.Disabled ? L("请先完成现有多人存档", "Finish the existing co-op run first")
                : L("仅你和 AI，不创建在线房间", "Play with AI without opening a network lobby");
        }
    }

    [HarmonyPatch(typeof(NCharacterSelectScreen), nameof(NCharacterSelectScreen.OnSubmenuOpened))]
    internal static class HostMenu
    {
        static void Postfix(NCharacterSelectScreen __instance) => Open(__instance, () => __instance.Lobby);
    }

#if STS2_BETA
    [HarmonyPatch(typeof(NBlitzScreen), nameof(NBlitzScreen.OnSubmenuOpened))]
    internal static class BlitzMenu
    {
        static void Postfix(NBlitzScreen __instance) => Open(__instance, () => __instance.Lobby);
    }

    [HarmonyPatch(typeof(NDreadScreen), nameof(NDreadScreen.OnSubmenuOpened))]
    internal static class DreadMenu
    {
        static void Postfix(NDreadScreen __instance) => Open(__instance, () => __instance.Lobby);
    }

    [HarmonyPatch(typeof(NCustomRunScreen), nameof(NCustomRunScreen.OnSubmenuOpened))]
    internal static class CustomMenu
    {
        static void Postfix(NCustomRunScreen __instance) => Open(__instance, () => __instance.Lobby);
    }
#endif

    static void Open(Control screen, Func<StartRunLobby?> current)
    {
        var lobby = current();
        if (lobby?.NetService.Type != NetGameType.Host || !Lobby.Supports(lobby.GameMode)) { ClearBar(screen); return; }
        var bar = Bar(screen);
        var roles = ModelDb.AllCharacters
            .Where(Lobby.Supports)
            .OrderBy(c => c.Id.Entry == "IRONCLAD" ? 0 : c.Id.Entry == "SILENT" ? 1 : 2).ToArray();
        if (roles.Length == 0) return;
        Build(current, lobby, roles, bar);
    }
}
