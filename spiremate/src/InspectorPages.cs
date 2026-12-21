using System;
using System.Linq;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using static SpireMate.Caption;

namespace SpireMate;

internal sealed partial class Inspector
{
    private void Section(string text) => Ui.Text(body, text, 18, Ui.Gold);

    private static void Picture(Node parent, Func<Texture2D> texture, int width, int height)
    {
        try
        {
            _ = new TextureRect
            {
                Texture = texture(), CustomMinimumSize = new(width, height),
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                MouseFilter = Control.MouseFilterEnum.Ignore
            }.Into(parent);
        }
        catch { /* A missing optional texture should not prevent viewing the text. */ }
    }

    private static Label Paragraph(Node parent, string text, string color = Ui.White, int size = 18)
    {
        var label = Ui.Text(parent, text, size, color, true);
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        label.TextOverrunBehavior = TextServer.OverrunBehavior.NoTrimming;
        label.ClipText = false;
        return label;
    }

    private GridContainer Grid()
    {
        var grid = new GridContainer { Columns = 2 }.Into(body);
        grid.AddThemeConstantOverride("v_separation", 6);
        grid.AddThemeConstantOverride("h_separation", 7);
        return grid;
    }

    private static void Tile(Node parent, string title, Func<Texture2D> picture, Func<string> detail,
        string color = Ui.White, bool card = false)
    {
        var tile = Ui.Panel(parent, Ui.Slate, "2A4150", 9, 6);
        tile.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        tile.MouseFilter = Control.MouseFilterEnum.Pass;
        var row = Ui.Row(tile, 10);
        Picture(row, picture, card ? 57 : 37, 37);
        Ui.Text(row, title, 17, color, true);
        tile.TooltipText = title;
        tile.MouseEntered += () =>
        {
            try { tile.TooltipText = title + "\n" + Plain(detail()); }
            catch { tile.TooltipText = title; }
        };
    }

    private void Overview(Player p, string resources)
    {
        if (CombatManager.Instance.IsInProgress && p.PlayerCombatState is { } pcs)
        {
            Section(T($"第 {pcs.TurnNumber} 回合   ·   能量 {pcs.Energy}   ·   格挡 {p.Creature.Block}",
                $"Turn {pcs.TurnNumber}   ·   Energy {pcs.Energy}   ·   Block {p.Creature.Block}"));
            if (resources.Length != 0) Paragraph(body, resources, Ui.Teal);
            if (p.Creature.IsDead) Paragraph(body, T("本场战斗已倒下", "Down for this battle"), Ui.Ember);
            else if (pcs.Hand.Cards.Count > 0)
                Paragraph(body, T("手牌   ", "Hand   ") + string.Join("  /  ", pcs.Hand.Cards.Select(c => Title(c))), Ui.Muted);
        }
        Section(T($"遗物   ·   {p.Relics.Count}", $"Relics   ·   {p.Relics.Count}"));
        var inventory = Grid();
        foreach (var r in p.Relics) Tile(inventory, Title(r), () => r.Icon, () => r.HoverTip.Description);
        if (p.Relics.Count == 0) Paragraph(body, T("没有遗物", "No relics"), Ui.Muted);
        int count = p.PotionSlots.Count(q => q != null);
        Section(T($"药水   ·   {count} / {p.PotionSlots.Count}", $"Potions   ·   {count} / {p.PotionSlots.Count}"));
        if (count > 0)
        {
            var belt = Grid();
            foreach (var q in p.PotionSlots)
                if (q != null) Tile(belt, Title(q), () => q.Image, () => q.HoverTip.Description);
        }
        else Paragraph(body, T("暂无药水", "No potions"), Ui.Muted);
    }

    private void Deck(Player p)
    {
        var all = p.Deck.Cards;
        int hits = all.Count(c => c.Type == CardType.Attack), skills = all.Count(c => c.Type == CardType.Skill);
        Section(T($"永久牌组   ·   攻击 {hits}   技能 {skills}   其他 {all.Count - hits - skills}",
            $"Deck   ·   {hits} attacks   {skills} skills   {all.Count - hits - skills} other"));
        var cards = Grid();
        foreach (var c in all)
            Tile(cards, Title(c), () => c.Portrait, () => c.GetDescriptionForPile(PileType.Deck),
                c.CurrentUpgradeLevel > 0 ? Ui.Teal : Ui.White, true);
    }

    private void History(Player p, bool combat)
    {
        var records = Journal.Lines.Where(n => n.Id == p.NetId &&
            n.Kind == (combat ? Journal.Battle : Journal.Adventure)).Reverse().ToList();
        if (records.Count == 0)
        {
            Paragraph(body, combat ? T("首次出牌后，这里会按回合记录战斗操作。", "Battle actions will appear here by turn.")
                : T("选牌、购物、事件和宝箱分配都会记录在这里。", "Card rewards, shopping, events and chests will appear here."), Ui.Muted);
            return;
        }
        const int perPage = 30;
        int at = playback is { } number ? Math.Max(0, records.FindIndex(r => r.Number == number)) : 0;
        if (combat)
        {
            var nav = Ui.Row(body);
            var label = Ui.Text(nav, playback == null ? T("实时", "Live") : T("回看", "Review"), 17, Ui.Teal, true);
            label.Text += $"  {records.Count - at} / {records.Count}";
            var back = Ui.Button(T("上一步", "Prev"), () => { playback = records[at + 1].Number; Refresh(); }, 16).Into(nav);
            back.Name = "EarlierPlay";
            back.Disabled = at + 1 >= records.Count;
            var next = Ui.Button(T("下一步", "Next"), () => { playback = records[at - 1].Number; Refresh(); }, 16).Into(nav);
            next.Name = "LaterPlay";
            next.Disabled = at <= 0;
            Ui.Button(T("回到实时", "Live"), () => { playback = null; offset = 0; Refresh(); }, 16).Into(nav).Disabled = playback == null;
            var selected = records[at];
            var focus = Ui.Column(Ui.Panel(body, "17383D", "396A68", 14, 10), 5);
            Ui.Text(focus, T($"第 {selected.Floor} 层    /    回合 {selected.Turn}", $"Floor {selected.Floor}    /    Turn {selected.Turn}"), 16, Ui.Teal);
            Paragraph(focus, selected.Text, Ui.White, 21);
        }
        int start = playback != null ? at + 1 : Math.Min(offset, records.Count - 1);
        if (combat && playback == null && start == 0) start++;
        if (playback == null && offset > 0)
            Ui.Button(T("较新记录", "Newer"), () => { offset = Math.Max(0, offset - perPage); Refresh(); }, 16).Into(body);
        int floor = -1, round = -1;
        foreach (var n in records.Skip(start).Take(perPage))
        {
            if (n.Floor != floor || (combat && n.Turn != round))
            {
                floor = n.Floor;
                round = n.Turn;
                string sub = combat ? T($"   ·   回合 {round}", $"   ·   Turn {round}") : "";
                Section(T($"第 {floor} 层", $"Floor {floor}") + sub);
            }
            var line = Ui.Row(Ui.Panel(body, "162633", "243B4B", 10, 8), 9);
            Ui.Text(line, $"#{n.Number}", 15, Ui.Muted).CustomMinimumSize = new(51, 0);
            Paragraph(line, n.Text);
        }
        if (playback == null && start + perPage < records.Count)
            Ui.Button(T("更早记录", "Earlier"), () => { offset = start + perPage; Refresh(); }, 16).Into(body);
    }
}
