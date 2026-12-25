using System;
using System.Linq;
using System.Collections.Generic;
using Godot;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext;

namespace SpireTeam;

internal sealed partial class RuleEditor : CenterContainer, IScreenContext
{
    public Control? DefaultFocusedControl => null;

    internal static OptionButton Picker(Node parent, int width)
    {
        var picker = new OptionButton { CustomMinimumSize = new(width, 42), FitToLongestItem = false }.Into(parent);
        Ui.Style(picker, true, 17);
        picker.GetPopup().AddThemeFontOverride("font", Ui.Font);
        picker.GetPopup().AddThemeFontSizeOverride("font_size", 18);
        return picker;
    }

    private static readonly Dictionary<AbstractModel, string> titles = new();
    private static string LabelFor(AbstractModel model) =>
        titles.TryGetValue(model, out var text) ? text : titles[model] = Caption.Title(model);

    private static readonly Lazy<Dictionary<string, CardModel>> cards = new(() =>
        ModelDb.AllCards.Where(c => c.ShouldShowInCardLibrary).DistinctBy(c => c.Id.Entry).ToDictionary(c => c.Id.Entry));
    private static readonly Lazy<Dictionary<string, RelicModel>> relics = new(() =>
        ModelDb.AllRelics.DistinctBy(r => r.Id.Entry).ToDictionary(r => r.Id.Entry));
    private static Dictionary<string, CardModel> Cards => cards.Value;
    private static Dictionary<string, RelicModel> Relics => relics.Value;
    private static AbstractModel[]? catalog;
    private static AbstractModel[] Catalog => catalog ??=
        Cards.Values.Cast<AbstractModel>().Concat(Relics.Values).OrderBy(LabelFor).ToArray();

    private static VBoxContainer ScrollList(Node parent)
    {
        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled }.Into(parent);
        var list = Ui.Column(scroll, 5);
        list.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        return list;
    }

    internal static void Open(Control bar, PickRules data, Func<bool> editable, Action refresh, PickRule? initial)
    {
        if (NModalContainer.Instance is not { OpenModal: null } modal) return;
        var root = new RuleEditor { Name = "MateRuleEditor", MouseFilter = MouseFilterEnum.Stop };
        var panel = Ui.Panel(root, Ui.Ink, "8B7855", 22, 18);
        panel.CustomMinimumSize = new(1120, 730);
        var content = Ui.Column(panel, 14);
        var top = Ui.Row(content);
        Ui.Text(top, "AI の取得ルール", 24, Ui.Gold, true);
        Ui.Button("閉じる", modal.Clear, 17).Into(top);
        var body = Ui.Row(content, 18);
        body.SizeFlagsVertical = SizeFlags.ExpandFill;
        var rail = Ui.Column(Ui.Panel(body, "142431"), 12);
        rail.CustomMinimumSize = new(208, 0);
        Ui.Text(rail, "保存したルール", 16, Ui.Muted);
        var sidebar = ScrollList(rail);
        var main = Ui.Column(body, 12);
        main.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var head = Ui.Row(main);
        var title = Ui.Text(head, "", 22, Ui.White, true);
        var menu = new MenuButton { Text = "•••", TooltipText = "ルールの管理" }.Into(head);
        Ui.Style(menu);
        var popup = menu.GetPopup();
        popup.AddThemeFontOverride("font", Ui.Font);
        popup.AddThemeFontSizeOverride("font_size", 18);
        popup.AddItem("名前を変更");
        popup.AddItem("複製");
        popup.AddSeparator();
        popup.AddItem("削除", 3);
        var naming = Ui.Row(main);
        var name = new LineEdit { Name = "RuleName", MaxLength = 16, PlaceholderText = "ルール名",
            SizeFlagsHorizontal = SizeFlags.ExpandFill }.Into(naming);
        Ui.Type(name, 18);
        var tools = Ui.Row(main);
        var search = new LineEdit { Name = "RuleSearch", PlaceholderText = "カード・レリックを名前で検索",
            ClearButtonEnabled = true, SizeFlagsHorizontal = SizeFlags.ExpandFill }.Into(tools);
        Ui.Type(search, 18);
        search.AddThemeStyleboxOverride("normal", Ui.Surface("0C1721"));
        search.AddThemeStyleboxOverride("focus", Ui.Surface("12212D", Ui.Teal));
        var browse = new Button { CustomMinimumSize = new(190, 42) }.Into(tools);
        Ui.Style(browse, true, 17);
        var filters = Ui.Row(main);
        var type = Picker(filters, 140);
        foreach (var text in new[] { "すべて", "カード", "レリック" }) type.AddItem(text);
        var character = Picker(filters, 190);
        character.AddItem("全キャラ");
        var characters = ModelDb.AllCharacters.ToArray();
        foreach (var c in characters) character.AddItem(Caption.Title(c));
        var count = Ui.Text(filters, "", 16, Ui.Muted, true);
        var results = new ScrollContainer
        {
            Name = "RuleResults", SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        }.Into(main);
        var canvas = new Control { MouseFilter = MouseFilterEnum.Pass,
            SizeFlagsHorizontal = SizeFlags.ExpandFill }.Into(results);
        var empty = Ui.Text(canvas, "該当する品がありません", 17, Ui.Muted);
        var groups = Ui.Row(main, 12);
        groups.SizeFlagsVertical = SizeFlags.ExpandFill;
        var previewPanel = Ui.Panel(main, "132431");
        previewPanel.Name = "RulePreview";
        var preview = Ui.Row(previewPanel, 16);
        var picture = new TextureRect { CustomMinimumSize = new(120, 90),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered }.Into(preview);
        var description = Ui.Column(preview, 4);
        description.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var itemName = Ui.Text(description, "", 18, Ui.Gold, true);
        var detail = new RichTextLabel { Name = "RuleEffect", CustomMinimumSize = new(0, 68),
            SizeFlagsVertical = SizeFlags.ExpandFill, AutowrapMode = TextServer.AutowrapMode.WordSmart }.Into(description);
        detail.AddThemeFontOverride("normal_font", Ui.Font);
        detail.AddThemeFontSizeOverride("normal_font_size", 17);
        detail.AddThemeColorOverride("default_color", new Color(Ui.White));
        var status = Ui.Text(content, "", 16, Ui.Teal, true);
        var rules = data.Rules;
        var current = rules.FirstOrDefault(r => r.Id == initial?.Id) ?? rules.FirstOrDefault();
        var previews = new Dictionary<AbstractModel, (Texture2D? Image, string Text)>();
        const int rowHeight = 46;
        var rows = new List<(HBoxContainer Row, Action<AbstractModel> Bind)>();
        bool searching = false;
        var matches = Array.Empty<AbstractModel>();

        void Show(AbstractModel model)
        {
            if (!previews.TryGetValue(model, out var info))
            {
                try
                {
                    var effect = model is CardModel card
                        ? card.GetDescriptionForPile(PileType.None)
                        : ((RelicModel)model).DynamicDescription.GetFormattedText();
                    effect = System.Text.RegularExpressions.Regex.Replace(effect, @"\[img[^\]]*\](.*?)\[/img\]",
                        m => m.Groups[1].Value.Contains("star") ? "★" : "⚡");
                    info.Text = Caption.Plain(effect);
                }
                catch (Exception e)
                {
                    Entry.Error(e);
                    info.Text = "効果を読み込めませんでした";
                }
                try { info.Image = model is CardModel c ? c.Portrait : ((RelicModel)model).Icon; }
                catch (Exception e) { Entry.Error(e); }
                previews[model] = info;
            }
            previewPanel.Visible = true;
            picture.Texture = info.Image;
            itemName.Text = LabelFor(model);
            detail.Text = info.Text;
            detail.ScrollToLine(0);
        }

        void Save()
        {
            data.Save(PickRules.FileName);
            Status();
        }

        void Status()
        {
            status.Text = data.Error ?? (current == null ? "「＋ 新規作成」からルールを追加できます" :
                $"設定済み  {current.Cards.Count + current.Relics.Count} 件　・　変更は自動保存されます");
            status.TooltipText = status.Text;
            status.AddThemeColorOverride("font_color", new Color(data.Error == null ? Ui.Teal : Ui.Ember));
        }

        (HBoxContainer Row, Action<AbstractModel> Bind) CreateRow(Node parent, bool compact)
        {
            var row = Ui.Row(parent);
            AbstractModel? model = null;
            var label = Ui.Button("", () => Show(model!), 17).Into(row);
            label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            label.Alignment = HorizontalAlignment.Left;
            label.ClipText = true;
            label.AddThemeStyleboxOverride("normal", new StyleBoxEmpty());
            label.AddThemeColorOverride("font_color", new Color(Ui.White));
            var kind = Ui.Text(row, "", 13, Ui.Muted);
            var buttons = compact ? Array.Empty<Button>() : new Button[3];
            OptionButton? picker = null;
            void Highlight(int selected)
            {
                if (picker != null) picker.Select(selected);
                for (int j = 0; j < buttons.Length; j++)
                {
                    Ui.Style(buttons[j], selected == j, 16);
                    if (j != selected) buttons[j].AddThemeColorOverride("font_color", new Color(Ui.Muted));
                }
            }
            void Set(int value)
            {
                if (!editable() || current == null || model == null) return;
                var map = model is CardModel ? current.Cards : current.Relics;
                string id = model.Id.Entry;
                if (value == 0) map.Remove(id);
                else map[id] = value == 1 ? "lower" : "ban";
                Save();
                if (compact) Overview();
                else Highlight(value);
            }
            if (compact)
            {
                picker = Picker(row, 116);
                picker.AddItem("解除");
                picker.AddItem("控えめ");
                picker.AddItem("禁止");
                picker.ItemSelected += i => Set((int)i);
            }
            else
            {
                foreach (int i in Enumerable.Range(0, 3))
                    buttons[i] = Ui.Button(i == 0 ? "通常" : i == 1 ? "控えめ" : "禁止", () => Set(i), 16).Into(row);
            }
            void Bind(AbstractModel item)
            {
                model = item;
                label.Text = LabelFor(item);
                label.TooltipText = label.Text + "　クリックで効果を表示";
                kind.Text = item is CardModel ? "カード" : "レリック";
                var map = item is CardModel ? current!.Cards : current!.Relics;
                Highlight(map.GetValueOrDefault(item.Id.Entry) switch { "ban" => 2, "lower" => 1, _ => 0 });
            }
            return (row, Bind);
        }

        void Overview()
        {
            Ui.Empty(groups);
            foreach (string value in new[] { "ban", "lower" })
            {
                bool ban = value == "ban";
                var box = Ui.Panel(groups, "132431", Ui.Edge, 14, 14);
                box.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                var column = Ui.Column(box, 10);
                var caption = Ui.Text(column, "", 19, ban ? Ui.Ember : Ui.Gold);
                Ui.Text(column, ban ? "他の候補かスキップを選ぶ" : "僅差なら他の候補を優先", 15, Ui.Muted);
                var list = ScrollList(column);
                if (current != null)
                {
                    foreach (var (id, setting) in current.Cards)
                        if (setting == value && Cards.TryGetValue(id, out var card)) CreateRow(list, true).Bind(card);
                    foreach (var (id, setting) in current.Relics)
                        if (setting == value && Relics.TryGetValue(id, out var relic)) CreateRow(list, true).Bind(relic);
                }
                int count = list.GetChildCount();
                caption.Text = (ban ? "禁止" : "控えめ") + $"　{count}";
                if (count == 0) Ui.Text(list, "設定なし", 16, Ui.Muted);
            }
        }

        // The canvas spans the full catalog. Recycle rows just outside the viewport.
        void DrawRows(bool reset = false)
        {
            if (!searching || current == null) return;
            int visible = (int)Math.Ceiling(results.Size.Y / rowHeight);
            int capacity = Math.Min(matches.Length, visible + 3);
            int first = Math.Clamp(results.ScrollVertical / rowHeight - 1, 0, matches.Length - capacity);
            while (rows.Count < capacity)
            {
                var slot = CreateRow(canvas, false);
                slot.Row.SetAnchorsAndOffsetsPreset(LayoutPreset.TopWide);
                slot.Row.Visible = false;
                rows.Add(slot);
            }
            for (int i = capacity; i < rows.Count; i++) rows[i].Row.Visible = false;
            for (int i = first; i < first + capacity; i++)
            {
                var slot = rows[i % capacity];
                int y = i * rowHeight;
                if (!reset && slot.Row.Visible && slot.Row.OffsetTop == y) continue;
                slot.Bind(matches[i]);
                slot.Row.OffsetTop = y;
                slot.Row.OffsetBottom = y + rowHeight - 4;
                slot.Row.Visible = true;
            }
        }
        results.GetVScrollBar().ValueChanged += _ => DrawRows();
        results.Resized += () => DrawRows();

        void Search(bool open)
        {
            searching = open;
            browse.Text = open ? "一覧に戻る" : "＋ アイテムを追加";
            filters.Visible = results.Visible = open;
            groups.Visible = !open;
            if (!open)
            {
                search.Text = "";
                type.Select(0);
                character.Select(0);
                matches = Array.Empty<AbstractModel>();
                foreach (var slot in rows) slot.Row.Visible = false;
                Overview();
                return;
            }
            var hero = character.Selected > 0 ? characters[character.Selected - 1] : null;
            var query = search.Text.Trim();
            matches = Catalog.Where(m => (type.Selected == 0 || (m is CardModel) == (type.Selected == 1)) &&
                LabelFor(m).Contains(query, StringComparison.OrdinalIgnoreCase) &&
                (hero == null || (m is CardModel c ? c.Pool == hero.CardPool : ((RelicModel)m).Pool == hero.RelicPool))).ToArray();
            count.Text = $"{matches.Length} 件";
            empty.Visible = matches.Length == 0;
            canvas.CustomMinimumSize = new(0, matches.Length * rowHeight);
            results.ScrollVertical = 0;
            DrawRows(true);
        }

        void Reload()
        {
            Ui.Empty(sidebar);
            foreach (var rule in rules)
            {
                var button = Ui.Button(rule.Name, () => { current = rule; Reload(); }, 17, rule == current).Into(sidebar);
                button.Alignment = HorizontalAlignment.Left;
                button.ClipText = true;
                button.TooltipText = rule.Name;
                if (rule != current) button.AddThemeStyleboxOverride("normal", new StyleBoxEmpty());
            }
            title.Text = current?.Name ?? "取得ルールを作成";
            menu.Visible = tools.Visible = current != null;
            naming.Visible = false;
            head.Visible = true;
            previewPanel.Visible = false;
            Status();
            Search(false);
        }

        int operation = 0;
        void Begin(int action)
        {
            operation = action;
            head.Visible = previewPanel.Visible = false;
            tools.Visible = groups.Visible = filters.Visible = results.Visible = false;
            naming.Visible = true;
            name.Text = action == 0 ? "" : current!.Name + (action == 2 ? " のコピー" : "");
            name.GrabFocus();
            name.SelectAll();
        }
        void Confirm()
        {
            if (!editable()) return;
            var text = name.Text.Trim();
            if (text.Length == 0 || rules.Any(r => r.Name == text && (operation != 1 || r != current)))
            {
                status.Text = "重複しないルール名を入力してください";
                return;
            }
            if (operation != 1)
            {
                current = operation == 2 ? current!.Copy() : new PickRule();
                rules.Add(current);
            }
            current!.Name = text;
            Save();
            Reload();
            if (operation == 0) Search(true);
        }
        Ui.Button("＋ 新規作成", () => Begin(0), 17, true).Into(rail);
        Ui.Button("キャンセル", Reload, 16).Into(naming);
        Ui.Button("保存", Confirm, 16, true).Into(naming);
        name.TextSubmitted += _ => Confirm();
        popup.IdPressed += id =>
        {
            if (current == null || !editable()) return;
            if (id != 3) { Begin(id == 0 ? 1 : 2); return; }
            var confirm = new ConfirmationDialog { Title = "ルールを削除", DialogText = $"「{current.Name}」を削除しますか？",
                OkButtonText = "削除", CancelButtonText = "キャンセル" }.Into(root);
            confirm.Confirmed += () =>
            {
                if (!editable()) return;
                foreach (var seat in Journal.Picks.Where(p => p.Value.Id == current.Id).Select(p => p.Key).ToArray())
                    Journal.Picks.Remove(seat);
                rules.Remove(current);
                current = rules.FirstOrDefault();
                Save();
                Reload();
                confirm.QueueFree();
            };
            confirm.Canceled += confirm.QueueFree;
            confirm.PopupCentered();
        };
        browse.Pressed += () => Search(!searching);
        type.ItemSelected += _ => Search(true);
        character.ItemSelected += _ => Search(true);
        search.TextChanged += text => Search(text.Length > 0);
        Reload();
        modal.Add(root);
        root.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        void Close() { if (modal.OpenModal == root) modal.Clear(); }
        bar.TreeExiting += Close;
        root.TreeExiting += () =>
        {
            bar.TreeExiting -= Close;
            if (bar.IsInsideTree() && editable()) refresh();
        };
        var timer = new Timer { WaitTime = 0.2, Autostart = true }.Into(root);
        timer.Timeout += () => { if (!editable()) Close(); };
    }
}
