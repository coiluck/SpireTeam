using System;
using System.Linq;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;
#if STS2_BETA
using MegaCrit.Sts2.Core.Nodes.Screens.CustomRun;
#endif
using MegaCrit.Sts2.Core.Runs;

namespace SpireTeam;

internal static partial class LobbyUI
{
    private static Action<bool> VotePickers(Control row, Func<bool> canEdit)
    {
        var settings = VoteSettings.Local;
        OptionButton Picker(string name, bool allowInherit)
        {
            var picker = new OptionButton { Name = name, CustomMinimumSize = new(allowInherit ? 178 : 158, 42) }.Into(row);
            Ui.Style(picker, size: 18);
            picker.GetPopup().AddThemeFontOverride("font", Ui.Font);
            picker.GetPopup().AddThemeFontSizeOverride("font_size", 18);
            if (allowInherit) picker.AddItem(L("与选路一致", "Same as route"));
            picker.AddItem(L("跟随真人", "Follow players"));
            picker.AddItem(L("自主选择", "Independent"));
            return picker;
        }

        var title = Ui.Text(row, L("AI 选路", "AI routes"), 18, Ui.White);
        var route = Picker("MateRouteMode", false);
        Ui.Text(row, L("公共事件", "Shared events"), 18, Ui.White);
        var events = Picker("MateSharedEventMode", true);
        void Lock(bool locked) => route.Disabled = events.Disabled = locked;
        void Refresh()
        {
            route.Select((int)settings.RouteMode);
            events.Select(settings.SharedEventOverride is { } mode ? 1 + (int)mode : 0);
            Lock(!canEdit());
            var routeHelp = settings.RouteMode == VoteMode.Independent
                ? L("每名 AI 独立选路。读不到可走路线时会跟随真人。", "AI votes independently and follows the players if routes are unavailable.")
                : L("AI 等所有真人投票后，随机跟随其中一人的路线。", "AI teammates wait for every player, then copy one player's vote at random.");
            var eventHelp = settings.SharedEventMode == VoteMode.Independent
                ? L("原版公共事件独立投票。模组事件会尝试跟随房主，无法跟随时随机投票。", "Independent votes on vanilla events. Modded events try to follow the host, then pick a valid alternative.")
                : L("公共事件每一页都等所有真人投票后，随机跟随其中一人。", "On every shared event page, each AI waits for every player, then copies one player's vote at random.");
            title.Text = L("AI 选路", "AI routes");
            if (settings.Problem != null)
            {
                title.Text += " *";
                var warning = L("\n配置读写失败，当前选择仅在本次启动生效。", "\nSettings unavailable. Choices are for this session only.");
                routeHelp += warning;
                eventHelp += warning;
                Entry.Info("Vote settings: " + settings.Problem);
            }
            route.TooltipText = routeHelp;
            events.TooltipText = eventHelp;
        }

        route.ItemSelected += index =>
        {
            if (index is 0 or 1 && canEdit()) settings.SelectRoute((VoteMode)index);
            Refresh();
        };
        events.ItemSelected += index =>
        {
            if (index is >= 0 and <= 2 && canEdit()) settings.SelectSharedEvent(index == 0 ? null : (VoteMode)(index - 1));
            Refresh();
        };
        Refresh();
        return Lock;
    }

    [HarmonyPatch(typeof(NMultiplayerLoadGameScreen), nameof(NMultiplayerLoadGameScreen.OnSubmenuOpened))]
    private static class ResumeVotes
    {
        static void Postfix(NMultiplayerLoadGameScreen __instance) => Resume(__instance, () => __instance._runLobby);
    }

#if STS2_BETA
    [HarmonyPatch(typeof(NCustomRunLoadScreen), nameof(NCustomRunLoadScreen.OnSubmenuOpened))]
    private static class ResumeCustomVotes
    {
        static void Postfix(NCustomRunLoadScreen __instance) => Resume(__instance, () => __instance._lobby);
    }
#endif

    private static void Resume(Control screen, Func<LoadRunLobby?> current)
    {
        var lobby = current();
        if (lobby?.NetService is not NetHostGameService host || !Lobby.Supports(lobby.GameMode) ||
            !lobby.Run.Players.Any(p => Lobby.IsBot(p.NetId)))
        {
            ClearBar(screen);
            return;
        }
        bool CanEdit() => current() == lobby && host.IsConnected && !lobby._isBeginningRun &&
            lobby.Players.Any(p => p.id == host.NetId && !p.isReady);
        var bar = Bar(screen);
        var row = Ui.Row(Ui.Panel(bar, "101B26F7", "8B7855", 12, 9), 12);
        var model = Ui.Text(row, L("本局模型  ", "Run model  ") + ModelTitle(Journal.Model), 18, Ui.Teal);
        model.Name = "MateLockedModel";
        var lockVotes = VotePickers(row, CanEdit);
        var timer = new Timer { WaitTime = 0.2, Autostart = true }.Into(bar);
        timer.Timeout += () => lockVotes(!CanEdit());
    }
}
