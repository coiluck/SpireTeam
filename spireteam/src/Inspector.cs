using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Runs;
using static SpireTeam.Caption;

namespace SpireTeam;

// Each peer owns its viewer. Only the host can edit acquisition preferences.
internal sealed partial class Inspector
{
    private static Inspector? instance;
    private readonly NRun owner;
    private readonly RunState run;
    private readonly Player[] bots;
    private readonly Control root;
    private readonly Button launcher, pause;
    private readonly PanelContainer window;
    private readonly Button[] tabs = new Button[4];
    private readonly List<Button> seats = new();
    private readonly Label health, gold, cards, relics, status, timing;
    private readonly ScrollContainer scroll;
    private readonly VBoxContainer body;
    private int index;
    private int page;
    private int offset;
    private uint? playback;
    private string previous = "";
    private bool f8, f7;
    private bool compact;
    private bool InChest => run.CurrentRoom is MegaCrit.Sts2.Core.Rooms.TreasureRoom;
    private bool repositioned;
    private bool dragging;
    private Vector2 grab;
    private Vector2 previousSize;
    private ulong refreshAt;

    internal static void Tick(ulong now)
    {
        var node = NRun.Instance;
        var state = RunManager.Instance?.DebugOnlyGetState();
        if (node == null || state == null || !node.IsInsideTree())
        {
            instance = null;
            return;
        }
        if (instance == null || instance.owner != node || instance.run != state)
        {
            var players = state.Players.Where(p => Lobby.IsBot(p.NetId)).ToArray();
            if (players.Length == 0) return;
            instance = new Inspector(node, state, players);
        }
        instance.Update(now);
    }

    private Inspector(NRun parent, RunState state, Player[] players)
    {
        owner = parent;
        run = state;
        bots = players;
        var layer = new CanvasLayer { Name = "SpireTeamViewer", Layer = 63 }.Into(parent);
        root = new Control { Name = "ViewerRoot", MouseFilter = Control.MouseFilterEnum.Ignore }.Into(layer);
        root.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        launcher = Ui.Button(T("搭子  ·  F8", "Team  ·  F8"), Toggle, 17).Into(root);
        launcher.Name = "InspectAI";
        launcher.TooltipText = T("查看 AI 队友与决策记录", "View AI equipment and decisions");
        if (Team.Running) launcher.TooltipText = "AIの状況・取得方針";
        pause = Ui.Button("", () => { Team.TogglePause(); UpdatePause(); }, 16).Into(root);
        pause.Name = "PauseAI";
        pause.Visible = false;
        window = Ui.Panel(root, "101A24FC", "9D855B", 17, 14);
        window.Name = "MateWindow";
        window.Visible = false;
        window.MouseFilter = Control.MouseFilterEnum.Stop;
        var sheet = Ui.Column(window, 11);
        var header = Ui.Row(sheet, 10);
        header.MouseFilter = Control.MouseFilterEnum.Stop;
        header.MouseDefaultCursorShape = Control.CursorShape.Move;
        header.GuiInput += Drag;
        header.TooltipText = T("拖动标题栏移动窗口", "Drag the header to move");
        Ui.Text(header, "SpireTeam", 25, Ui.Gold);
        status = Ui.Text(header, "", 16, Ui.Muted, true);
        if (Team.Running)
        {
            var rules = Ui.Button("取得方針", () => OpenRules(null), 17).Into(header);
            rules.Name = "ViewerPickRules";
            rules.TooltipText = "カードにカーソルを合わせて F7 で直接指定";
        }
        var close = Ui.Button("×", Toggle, 21).Into(header);
        close.Name = "CloseViewer";
        close.TooltipText = T("关闭窗口  F8", "Close  F8");
        var choose = Ui.Row(sheet, 6);
        for (int i = 0; i < bots.Length; i++)
        {
            int seat = i;
            var b = Ui.Button("", () => Switch(seat, page), 18).Into(choose);
            b.Name = "ViewSeat" + i;
            b.ClipText = true;
            b.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            b.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            seats.Add(b);
        }
        var values = Ui.Row(Ui.Panel(sheet, "152633", "263D4D", 14, 10), 6);
        health = Ui.Text(values, "", 18, Ui.Ember, true);
        health.SizeFlagsStretchRatio = 1.55f;
        gold = Ui.Text(values, "", 18, Ui.Gold, true);
        gold.SizeFlagsStretchRatio = 1.15f;
        cards = Ui.Text(values, "", 18, Ui.White, true);
        relics = Ui.Text(values, "", 18, Ui.White, true);
        timing = Ui.Text(sheet, "", 17, Ui.Teal, true);
        timing.Name = "MateTurnStatus";
        timing.HorizontalAlignment = HorizontalAlignment.Center;
        var tabRow = Ui.Row(sheet, 6);
        var titles = new[] { T("概览", "Status"), T("牌组", "Deck"), T("冒险日志", "Journey"), T("战斗记录", "Battle") };
        for (int i = 0; i < tabs.Length; i++)
        {
            int tab = i;
            var b = Ui.Button(titles[i], () => Switch(index, tab), 17).Into(tabRow);
            b.Name = "ViewerTab" + i;
            b.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            tabs[i] = b;
        }
        scroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Stop
        }.Into(sheet);
        body = Ui.Column(scroll, 7);
        body.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        body.Name = "InspectorContent";
        Switch(0, 0);
        Resize();
    }

    private void Drag(InputEvent e)
    {
        if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left } click)
        {
            dragging = click.Pressed;
            grab = root.GetLocalMousePosition() - window.Position;
        }
        if (e is InputEventMouseMotion && dragging)
        {
            repositioned = true;
            window.Position = Within(root.GetLocalMousePosition() - grab);
        }
    }

    private Vector2 Within(Vector2 pos) =>
        pos.Clamp(Vector2.One * 6, (root.Size - window.Size - Vector2.One * 6).Max(Vector2.One * 6));

    private void Resize()
    {
        var space = root.Size;
        if (space.X <= 0 || space.Y <= 0) return;
        previousSize = space;
        launcher.Size = new Vector2(128, 44);
        launcher.Position = new Vector2(space.X - launcher.Size.X - 20, 108);
        pause.Position = launcher.Position + new Vector2(0, launcher.Size.Y + 6);
        pause.Size = launcher.Size;
        // Four-person treasure offers extend further right than normal cards.
        compact = InChest;
        var width = compact ? Math.Clamp(space.X * 0.24f, 415, 485) : 654;
        window.Size = new Vector2(Math.Min(space.X - 20, width), Math.Min(space.Y - 32, 740));
        var start = new Vector2(space.X - window.Size.X - 24, Math.Min(92, (space.Y - window.Size.Y) / 2));
        window.Position = Within(repositioned ? window.Position : start);
    }

    internal static void ReadKey()
    {
        if (instance is not { } viewer || !GodotObject.IsInstanceValid(viewer.root) || !viewer.root.IsInsideTree()) return;
        bool pressed = Input.IsKeyPressed(Key.F8);
        if (pressed && !viewer.f8)
        {
            var modal = MegaCrit.Sts2.Core.Nodes.CommonUi.NModalContainer.Instance;
            if (modal?.OpenModal is RuleEditor editor)
            {
                if (editor.GetChildren().OfType<ConfirmationDialog>().Any(d => d.Visible)) return;
                modal.Clear();
                if (viewer.window.Visible) viewer.Toggle();
            }
            else if (modal?.OpenModal == null) viewer.Toggle();
        }
        viewer.f8 = pressed;
        bool rules = Input.IsKeyPressed(Key.F7);
        if (rules && !viewer.f7 && Team.Running)
        {
            Node? node = viewer.root.GetViewport().GuiGetHoveredControl();
            while (node != null && node is not MegaCrit.Sts2.Core.Nodes.Cards.Holders.NCardHolder)
                node = node.GetParent();
            var holder = node as MegaCrit.Sts2.Core.Nodes.Cards.Holders.NCardHolder;
            viewer.OpenRules(holder?.CardNode?.Model);
        }
        viewer.f7 = rules;
    }

    private void OpenRules(MegaCrit.Sts2.Core.Models.CardModel? card)
    {
        if (Team.Running) RuleEditor.OpenRun(root, bots.Select(p => p.NetId).ToArray(), card);
    }

    private void Toggle()
    {
        dragging = false;
        window.Visible = !window.Visible;
        launcher.Visible = !window.Visible;
        UpdatePause();
        if (window.Visible) { Resize(); previous = ""; refreshAt = 0; }
    }

    private void Switch(int selected, int current)
    {
        page = current;
        index = selected;
        playback = null;
        offset = 0;
        for (int i = 0; i < tabs.Length; i++) Ui.Style(tabs[i], page == i, 17);
        for (int i = 0; i < seats.Count; i++) Ui.Style(seats[i], index == i, 18);
        Refresh();
    }

    private void Refresh()
    {
        previous = "";
        refreshAt = 0;
        scroll.ScrollVertical = 0;
    }

    // Local vanilla flags take precedence. Only the host knows why Smart is
    // waiting, so it sends changes to that label without sharing any cards.
    private string TurnStatus(Player p)
    {
        var mode = Journal.TimingFor(p.NetId);
        string order = mode switch
        {
            CombatTiming.AfterHumans => T("AI 后打", "After humans"),
            CombatTiming.Smart => T("智能配合", "Smart"),
            _ => T("AI 先打", "Act now")
        };
        var cm = CombatManager.Instance;
        if (!cm.IsInProgress || p.PlayerCombatState == null) return order;
        string prefix = order + "   ·   ";
        if (!p.Creature.IsAlive) return prefix + T("已倒下", "Down");
        if (cm.IsOverOrEnding || cm.EndingPlayerTurnPhaseOne || cm.EndingPlayerTurnPhaseTwo)
            return prefix + T("正在结算", "Resolving");
        if (cm.DebugOnlyGetState()?.CurrentSide == CombatSide.Enemy) return prefix + T("敌方回合", "Enemy turn");
        if (!cm.IsPartOfPlayerTurn(p)) return prefix + T("队友额外回合", "Ally extra turn");
        if (cm.IsPlayerReadyToEndTurn(p)) return prefix + T("已结束回合", "Turn ended");
        if (cm.IsExecutingCardOrPotionEffect(p)) return prefix + T("正在行动", "Acting");
        if (Journal.WaitingFor(p.NetId) == SmartWait.Paused)
            return prefix + StatusText("ホストがAIを一時停止中", "房主已暂停 AI", "Paused by host");
        if (mode == CombatTiming.AfterHumans && HumanTurns.Read(run, RunManager.Instance, cm) is { Waiting: true } turns)
            return prefix + T($"等待真人结束回合（{turns.Ended}/{turns.Total}）",
                $"Waiting for humans ({turns.Ended}/{turns.Total} ended)");
        if (cm.IsPaused || !RunManager.Instance.ActionQueueSet.IsEmpty || RunManager.Instance.ActionExecutor.IsRunning)
            return prefix + T("等待结算", "Waiting for effects");
        if (mode == CombatTiming.Smart)
        {
            if (Journal.WaitingFor(p.NetId) == SmartWait.Human)
                return prefix + T("等待真人出牌（最多 5 秒）", "Waiting for a human play (up to 5s)");
        }
        return prefix + T("正在思考", "Thinking");
    }

    private static string StatusText(string ja, string zh, string en) =>
        MegaCrit.Sts2.Core.Saves.SaveManager.Instance.SettingsSave.Language == "jpn" ? ja : T(zh, en);

    private void UpdatePause()
    {
        pause.Visible = launcher.Visible && Team.CanPause;
        if (!pause.Visible) return;
        bool held = Team.Paused;
        string label = held ? StatusText("AIを再開", "继续 AI", "Resume AI")
            : StatusText("AI一時停止", "暂停 AI", "Pause AI");
        if (pause.Text == label) return;
        pause.Text = label;
        pause.TooltipText = held
            ? StatusText("クリックまたは自分のターン終了で再開", "点击或结束你的回合即可继续", "Click or end your turn to resume")
            : StatusText("全AIの次の行動を保留します。もう一度押すか、自分のターンを終了すると再開します。",
            "暂停所有 AI 的下一步行动。再次点击或结束你的回合即可继续。",
            "Hold all AI actions. Click again or end your turn to resume.");
        Ui.Style(pause, held, 16);
    }

    private void Update(ulong now)
    {
        root.Visible = MegaCrit.Sts2.Core.Nodes.CommonUi.NModalContainer.Instance?.OpenModal == null;
        if (!root.Visible) return;
        UpdatePause();
        if (root.Size != previousSize || compact != InChest) { Resize(); Refresh(); }
        if (!window.Visible || now < refreshAt) return;
        refreshAt = now + 240;
        var p = bots[index];
        var engine = Journal.Engine(p.NetId) switch
        {
            "Retrying" => StatusText("  ·  再試行中", "  ·  重试中", "  ·  Retrying"),
            "SpireNet" => "", "Fallback" => T("  ·  内置策略", "  ·  Rules"), _ => T("  ·  载入中", "  ·  Loading")
        };
        status.Text = T($"第 {run.TotalFloor} 层", $"Floor {run.TotalFloor}") + engine;
        status.TooltipText = status.Text;
        timing.Text = TurnStatus(p);
        for (int i = 0; i < seats.Count; i++)
        {
            string name = Journal.Name(bots[i].NetId);
            string description = name + " · " + Title(bots[i].Character);
            seats[i].Text = compact && bots.Length > 1 ? name : description;
            seats[i].TooltipText = description;
        }
        health.Text = (compact ? T("生命 ", "HP ") : T("生命  ", "HP  ")) + p.Creature.CurrentHp + (compact ? "/" : " / ") + p.Creature.MaxHp;
        gold.Text = T("金币  ", "Gold  ") + p.Gold;
        cards.Text = T("卡牌  ", "Cards  ") + p.Deck.Cards.Count;
        relics.Text = T("遗物  ", "Relics  ") + p.Relics.Count;
        var pcs = p.PlayerCombatState;
        string resources = "";
        if (page == 0 && pcs != null && p.Character.Id.Entry == "FOOL" && CombatManager.Instance.IsInProgress)
        {
            int notes = MegaCrit.Sts2.Core.Commands.MelodyCmd.MelodyCount(p);
            resources = T($"可用箭矢 {pcs.AvailableArrowCount} / {pcs._arrows.Count}   ·   旋律 {notes} / 3",
                $"Arrows {pcs.AvailableArrowCount} / {pcs._arrows.Count}   ·   Melodies {notes} / 3");
        }
        string snapshot = page switch
        {
            0 => resources + "|" + string.Join(",", p.Relics.Select(r => r.Id.Entry)) + "|" +
                 string.Join(",", p.PotionSlots.Select(q => q?.Id.Entry)) + "|" +
                 (pcs == null ? "-" : $"{pcs.Energy}:{pcs.TurnNumber}:{p.Creature.Block}:" +
                    string.Join(",", pcs.Hand.Cards.Select(c => c.Id.Entry + c.CurrentUpgradeLevel))),
            1 => string.Join(",", p.Deck.Cards.Select(c => c.Id.Entry + "/" + c.CurrentUpgradeLevel)),
            _ => Journal.Revision.ToString()
        };
        if (previous == snapshot && body.GetChildCount() != 0) return;
        previous = snapshot;
        Ui.Empty(body);
        if (page == 0) Overview(p, resources);
        else if (page == 1) Deck(p);
        else History(p, page == 3);
    }
}
