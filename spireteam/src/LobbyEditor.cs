using System;
using System.Linq;
using System.Collections.Generic;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;

namespace SpireTeam;

internal static partial class LobbyUI
{
    private static StartRunLobby? editing;
    private static Action? commit;

    private static string ModelTitle(RunModel model) => model == RunModel.Universal
        ? L("团队 Universal", "Universal") : L("经典 SpireNet", "Classic");

    private static OptionButton ModelPicker(Control row, Func<StartRunLobby?> current, StartRunLobby lobby)
    {
        Ui.Text(row, L("本局模型", "Run model"), 18);
        var picker = new OptionButton
        {
            Name = "MateModel", CustomMinimumSize = new(193, 42),
            TooltipText = L("全队共用，准备后锁定，续局沿用。\n经典 SpireNet 使用各职业的独立模型。\n团队 Universal 根据全队手牌和场面决定 AI 的行动顺序。",
                "One model for all AI. Locked when ready and restored on resume.\nClassic uses a specialist for each character.\nUniversal uses the entire team's hands and board to coordinate AI actions.")
        }.Into(row);
        Ui.Style(picker, true, 18);
        picker.GetPopup().AddThemeFontOverride("font", Ui.Font);
        picker.GetPopup().AddThemeFontSizeOverride("font_size", 18);
        picker.AddItem(ModelTitle(RunModel.Classic));
        picker.AddItem(ModelTitle(RunModel.Universal));
        picker.Select((int)Journal.Model);
        picker.ItemSelected += index =>
        {
            if (current() == lobby && index is 0 or 1) Journal.SetModel(lobby, (RunModel)index);
            picker.Select((int)Journal.Model);
        };
        return picker;
    }

    [HarmonyPatch(typeof(StartRunLobby), nameof(StartRunLobby.SetReady))]
    private static class BeforeReady
    {
        static void Prefix(StartRunLobby __instance, bool ready)
        {
            if (ready && editing == __instance) commit?.Invoke();
        }
    }

    private static void Build(Func<StartRunLobby?> current, StartRunLobby lobby, CharacterModel[] roles, Control bar)
    {
        bool local = lobby.NetService is NetHostGameService { NetHost: CouchHost };
        if (local && !Lobby.HasBot(lobby)) Lobby.Add(lobby, roles[0]);
        var box = Ui.Panel(bar, "101B26F7", "8B7855", 12, 9);
        var content = Ui.Column(box);
        var head = Ui.Row(content, 12);
        var count = Ui.Text(head, "", 19, Ui.White, true);
        count.CustomMinimumSize = new(215, 0);
        var list = Ui.Column(content);
        var preferences = Ui.Row(content, 12);
        bool expanded = false;
        Button common = null!;
        var modelPicker = ModelPicker(preferences, current, lobby);
        var lockVotes = VotePickers(preferences, () => current() == lobby && Lobby.CanEdit(lobby));
        var rules = PickRules.Load(PickRules.FileName);
        bool Editable() => current() == lobby && Lobby.CanEdit(lobby);
        Button editRules = null!;
        bool open = local;
        bool locked = false;
        string roster = "";
        Button? add = null, fold = null;
        editing = lobby;
        commit = () =>
        {
            foreach (var row in list.GetChildren())
                if (row.FindChild("MateName*", true, false) is LineEdit input && input.HasFocus())
                    input.ReleaseFocus();
        };
        bar.TreeExiting += () => { if (editing == lobby) { editing = null; commit = null; } };

        void Edit(ulong? seat = null)
        {
            if (!Editable()) return;
            var id = seat ?? lobby.Players.Where(p => Lobby.IsBot(p.id)).OrderBy(p => p.slotId).Select(p => p.id).FirstOrDefault();
            RuleEditor.Open(bar, rules, Editable, () => Refresh(true), Journal.Picks.GetValueOrDefault(id));
        }
        void Refresh(bool rebuild = false)
        {
            if (current() != lobby || lobby.Players.Count == 0 || !lobby.NetService.IsConnected) return;
            var bots = lobby.Players.Where(p => Lobby.IsBot(p.id)).OrderBy(p => p.slotId).ToArray();
            var key = string.Join(",", bots.Select(b => $"{b.id}/{b.character.Id.Entry}"));
            bool ready = !Lobby.CanEdit(lobby);
            int limit = Math.Min(lobby._maxPlayers, 4);
            bool full = lobby.Players.Count >= limit || bots.Length >= Lobby.Capacity;
            count.Text = L($"AI 队友  {bots.Length}    ·    队伍 {lobby.Players.Count}/{limit}",
                $"AI  {bots.Length}    ·    Party {lobby.Players.Count}/{limit}");
            preferences.Visible = expanded && open && bots.Length > 0 && !ready;
            modelPicker.Disabled = ready;
            if (modelPicker.Selected != (int)Journal.Model) modelPicker.Select((int)Journal.Model);
            lockVotes(ready);
            add!.Disabled = ready || full;
            add.Text = full ? "満員" : "＋ AIを追加";
            fold!.Visible = bots.Length > 0;
            if (ready && !locked) open = false;
            list.Visible = open && bots.Length > 0;
            editRules.Visible = bots.Length > 0 && !ready;
            common.Visible = list.Visible && !ready;
            common.Text = (expanded ? "▴ " : "▾ ") + "共通設定  ·  " + ModelTitle(Journal.Model);
            fold.Text = list.Visible ? "閉じる" : ready ? "表示" : "AI設定";
            if (!rebuild && key == roster && locked == ready) return;
            locked = ready;
            roster = key;
            Ui.Empty(list);
            foreach (var b in bots)
            {
                ulong id = b.id;
                int number = (int)(id - Lobby.BotId + 1);
                var row = Ui.Row(list, 9);
                row.Name = "MateRow" + number;
                Ui.Text(row, $"AI {number}", 17, Ui.Teal).CustomMinimumSize = new(51, 0);
                var name = new LineEdit
                {
                    Name = "MateName" + number, Text = Journal.Name(id), MaxLength = 16,
                    PlaceholderText = L("自定义名称", "Name"), Editable = !locked,
                    CustomMinimumSize = new(213, 42), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                    TooltipText = L("最多 16 个字符，回车或移出焦点后同步给全队", "Up to 16 characters. Press Enter or click away to save.")
                }.Into(row);
                Ui.Type(name, 18);
                name.AddThemeStyleboxOverride("normal", Ui.Surface("0C1721", Ui.Edge));
                name.AddThemeStyleboxOverride("focus", Ui.Surface("12212D", Ui.Teal));
                void Apply()
                {
                    if (current() != lobby || !lobby.Players.Any(p => p.id == id)) return;
                    Journal.Rename(lobby, id, name.Text);
                    name.Text = Journal.Name(id);
                }
                name.FocusEntered += () => name.SelectAll();
                name.FocusExited += Apply;
                name.TextSubmitted += _ => { Apply(); name.ReleaseFocus(); };
                var chooser = new OptionButton
                {
                    Name = "MateClass" + number, CustomMinimumSize = new(190, 42),
                    Disabled = locked || roles.Length < 2, TooltipText = L("选择搭子的职业", "Select an AI character")
                }.Into(row);
                Ui.Style(chooser);
                chooser.GetPopup().AddThemeFontOverride("font", Ui.Font);
                chooser.GetPopup().AddThemeFontSizeOverride("font_size", 19);
                foreach (var model in roles) chooser.AddItem(Caption.Title(model));
                chooser.Select(Array.FindIndex(roles, c => c == b.character));
                chooser.ItemSelected += index =>
                {
                    if ((ulong)index >= (ulong)roles.Length || current() != lobby) return;
                    Lobby.Change(lobby, roles[index], id);
                };
                var timing = new OptionButton
                {
                    Name = "MateTiming" + number, CustomMinimumSize = new(168, 42), Disabled = locked,
                    TooltipText = L("AI 先打 · 与真人同时行动。\nAI 后打 · 等所有真人结束回合。\n智能配合 · 根据真人可出的手牌和场面，最多等 5 秒。真人出牌后重新判断。\n三种模式都由 AI 自己决定出什么牌。",
                        "Act now · Play alongside humans.\nAfter humans · Wait for all active humans to finish.\nSmart · Consider playable human cards and the board. Wait up to 5s and reassess after a human play.\nThe AI chooses every action.")
                }.Into(row);
                Ui.Style(timing, size: 18);
                timing.GetPopup().AddThemeFontOverride("font", Ui.Font);
                timing.GetPopup().AddThemeFontSizeOverride("font_size", 18);
                timing.AddItem(L("AI 先打", "Act now"));
                timing.AddItem(L("AI 后打", "After humans"));
                timing.AddItem(L("智能配合", "Smart"));
                timing.Select((int)Journal.TimingFor(id));
                timing.ItemSelected += index =>
                {
                    if (current() != lobby) return;
                    if (index is 0 or 1 or 2) Journal.SetTiming(lobby, id, (CombatTiming)index);
                    timing.Select((int)Journal.TimingFor(id));
                };
                var picker = RuleEditor.Picker(row, 190);
                picker.Name = "MateRule" + number;
                picker.Disabled = locked;
                picker.AddItem("取得ルールなし");
                foreach (var rule in rules.Rules) picker.AddItem(rule.Name);
                picker.Select(rules.Rules.FindIndex(r => r.Id == Journal.Picks.GetValueOrDefault(id)?.Id) + 1);
                picker.ItemSelected += i =>
                {
                    if (!Editable()) return;
                    if (i == 0) Journal.Picks.Remove(id);
                    else Journal.Picks[id] = rules.Rules[(int)i - 1];
                };
                var edit = Ui.Button("編集", () => Edit(id), 16).Into(row);
                edit.Disabled = locked;
                var remove = Ui.Button("外す", () =>
                {
                    if (current() != lobby) return;
                    Lobby.Remove(lobby, id);
                    Refresh(true);
                }, 18).Into(row);
                remove.Name = "RemoveAI" + number;
                remove.Disabled = locked || (local && bots.Length == 1);
                remove.AddThemeColorOverride("font_color", new Color(Ui.Ember));
                if (local && bots.Length == 1) remove.TooltipText = L("本地组队至少保留一位搭子", "Local co-op needs at least one AI.");
            }
        }

        common = Ui.Button("", () => { expanded = !expanded; Refresh(); }, 16).Into(content);
        common.Alignment = HorizontalAlignment.Left;
        content.MoveChild(common, preferences.GetIndex());
        common.Name = "MateCommon";
        editRules = Ui.Button("取得ルール", () => Edit(), 17).Into(head);
        editRules.Name = "EditPickRules";
        add = Ui.Button("", () =>
        {
            if (current() != lobby || !Lobby.CanEdit(lobby)) return;
            commit?.Invoke();
            var next = roles.FirstOrDefault(c => !lobby.Players.Any(p => p.character == c)) ?? roles[0];
            Lobby.Add(lobby, next);
            open = true;
            Refresh(true);
        }, 19, true).Into(head);
        add.Name = "ToggleAI";
        add.TooltipText = L("每名 AI 占一个位置，请给好友预留空位", "Each AI uses one slot. Leave room for friends.");
        fold = Ui.Button("", () => { commit?.Invoke(); open = !open; Refresh(); }, 18).Into(head);
        fold.Name = "ManageAI";
        Refresh(true);
        var timer = new Timer { WaitTime = 0.3, Autostart = true }.Into(bar);
        timer.Timeout += () => { if (bar.IsVisibleInTree()) Refresh(); };
    }
}
