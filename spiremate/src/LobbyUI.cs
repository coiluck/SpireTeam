using System;
using System.Linq;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Models;

namespace SpireMate;

internal static partial class LobbyUI
{
    static string L(string cn, string en) => Caption.T(cn, en);

    static void ClearBar(Control screen)
    {
        var old = screen.GetNodeOrNull<Control>("SpireMateBar");
        if (old != null) { screen.RemoveChild(old); old.QueueFree(); }
    }

    static HBoxContainer Bar(Control screen)
    {
        ClearBar(screen);
        var bar = new HBoxContainer { Name = "SpireMateBar", Alignment = BoxContainer.AlignmentMode.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore, ZIndex = 0 };
        screen.AddChild(bar);
        bar.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopWide);
        bar.OffsetTop = 26;
        bar.OffsetBottom = 80;
        bar.AddThemeConstantOverride("separation", 10);
        var timer = new Timer { WaitTime = 0.12, Autostart = true }.Into(bar);
        void Align() => bar.Visible = MegaCrit.Sts2.Core.Nodes.CommonUi.NModalContainer.Instance?.OpenModal == null;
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
            var start = Ui.Button(L("SpireMate  ·  本地 AI 组队", "SpireMate  ·  Local co-op"), () => Lobby.OpenLocal(__instance));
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
        static void Postfix(NCharacterSelectScreen __instance)
        {
            var lobby = __instance.Lobby;
            if (lobby?.NetService.Type != NetGameType.Host || lobby.GameMode != MegaCrit.Sts2.Core.Runs.GameMode.Standard) { ClearBar(__instance); return; }
            var bar = Bar(__instance);
            var roles = ModelDb.AllCharacters
                .Where(Lobby.Supports)
                .OrderBy(c => c.Id.Entry == "IRONCLAD" ? 0 : c.Id.Entry == "SILENT" ? 1 : 2).ToArray();
            if (roles.Length == 0) return;
            Build(__instance, lobby, roles, bar);
        }
    }
}
