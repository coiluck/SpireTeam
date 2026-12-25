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

    private static readonly string[] Values = ["", "lower", "ban", "prefer", "strong"];
    private static readonly string[] Labels = ["通常", "控えめ", "禁止", "優先", "積極的"];

    internal static MenuButton Presets(Node parent, IReadOnlyList<PickRule> presets,
        Func<PickRule[]> targets, Func<bool> editable, Action changed)
    {
        var button = new MenuButton { CustomMinimumSize = new(190, 42), ClipText = true }.Into(parent);
        Ui.Style(button, true, 17);
        var popup = button.GetPopup();
        popup.AddThemeFontOverride("font", Ui.Font);
        popup.AddThemeFontSizeOverride("font_size", 18);
        popup.HideOnCheckableItemSelection = false;
        foreach (var preset in presets) popup.AddCheckItem(preset.Name);
        void Update()
        {
            var selected = targets();
            var common = new List<string>();
            for (int i = 0; i < presets.Count; i++)
            {
                var preset = presets[i];
                int count = selected.Count(t => t.IsEnabled(preset.Id));
                bool all = count == selected.Length;
                popup.SetItemChecked(i, all);
                popup.SetItemText(i, preset.Name + (count > 0 && !all ? "（一部）" : ""));
                if (all) common.Add(preset.Name);
            }
            button.Text = common.Count switch { 0 => "取得ルールなし", 1 => common[0], _ => $"取得ルール {common.Count}件" };
            button.TooltipText = string.Join("、", common);
        }
        popup.IndexPressed += index =>
        {
            if (!editable()) return;
            var preset = presets[(int)index];
            bool remove = popup.IsItemChecked((int)index);
            foreach (var rule in targets())
                if (remove) rule.Disable(preset.Id);
                else rule.Enable(preset);
            Update();
            changed();
        };
        button.Disabled = presets.Count == 0 || !editable();
        Update();
        return button;
    }

    internal static void OpenRun(Control bar, ulong[] ids, CardModel? hovered)
    {
        var data = new PickRules();
        data.Rules.Add(new PickRule { Name = "全AI" });
        foreach (var id in ids)
        {
            var rule = Journal.Picks.GetValueOrDefault(id) ?? new PickRule { Active = new() };
            rule.Name = Journal.Name(id);
            data.Rules.Add(rule);
        }
        Open(bar, data, () => Team.Running, () => { }, null, ids, hovered);
    }

    internal static void Open(Control bar, PickRules data, Func<bool> editable, Action refresh, PickRule? initial,
        ulong[]? seats = null, CardModel? hovered = null)
    {
        if (NModalContainer.Instance is not { OpenModal: null } modal) return;
        var root = new RuleEditor { Name = "MateRuleEditor", MouseFilter = MouseFilterEnum.Stop };
        var panel = Ui.Panel(root, Ui.Ink, "8B7855", 22, 18);
        panel.CustomMinimumSize = new(1120, 730);
        var content = Ui.Column(panel, 14);
        var top = Ui.Row(content);
        Ui.Text(top, seats == null ? "AI の取得ルール" : "取得方針　·　今回のラン", 24, Ui.Gold, true);
        Ui.Button("閉じる", modal.Clear, 17).Into(top);
        var body = Ui.Row(content, 18);
        body.SizeFlagsVertical = SizeFlags.ExpandFill;
        var rail = Ui.Column(Ui.Panel(body, "142431"), 12);
        rail.CustomMinimumSize = new(208, 0);
        Ui.Text(rail, seats == null ? "保存したルール" : "対象", 16, Ui.Muted);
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
        var search = new LineEdit { Name = "RuleSearch", PlaceholderText = "名前・効果で検索",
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
        var bulk = Picker(filters, 155);
        bulk.AddItem("一括設定…");
        foreach (var label in Labels) bulk.AddItem(label);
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
        var presets = seats == null ? new List<PickRule>() : PickRules.Load(PickRules.FileName).Rules
            .Concat(rules.Skip(1).SelectMany(r => r.Active ?? [])).DistinctBy(r => r.Id).ToList();
        MenuButton? presetButton = null;
        var current = rules.FirstOrDefault(r => r.Id == initial?.Id) ?? rules.FirstOrDefault();
        var previews = new Dictionary<AbstractModel, (Texture2D? Image, string Text)>();
        const int rowHeight = 46;
        var rows = new List<(HBoxContainer Row, Action<AbstractModel> Bind)>();
        bool searching = false;
        CardModel? direct = null;
        var matches = Array.Empty<AbstractModel>();

        var effects = new Dictionary<AbstractModel, string>();
        string Effect(AbstractModel model)
        {
            if (effects.TryGetValue(model, out var text)) return text;
            try
            {
                var effect = model is CardModel card
                    ? card.GetDescriptionForPile(PileType.None)
                    : ((RelicModel)model).DynamicDescription.GetFormattedText();
                effect = System.Text.RegularExpressions.Regex.Replace(effect, @"\[img[^\]]*\](.*?)\[/img\]",
                    m => m.Groups[1].Value.Contains("star") ? "★" : "⚡");
                return effects[model] = Caption.Plain(effect);
            }
            catch (Exception e)
            {
                Entry.Error(e);
                return effects[model] = "効果を読み込めませんでした";
            }
        }

        void Show(AbstractModel model)
        {
            if (!previews.TryGetValue(model, out var info))
            {
                info.Text = Effect(model);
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
            if (seats == null) data.Save(PickRules.FileName);
            else
            {
                for (int i = 0; i < seats.Length; i++) Journal.Picks[seats[i]] = rules[i + 1];
                Journal.Checkpoint(force: true);
            }
            Status();
        }

        void Status()
        {
            status.Text = data.Error ?? (current == null ? "「＋ 新規作成」からルールを追加できます" :
                $"設定済み  {current.Cards.Count + current.Relics.Count} 件　・　変更は自動保存されます");
            if (seats != null) status.Text = "数値はルールと個別設定の合計　·　個別なしでルールのみ適用";
            status.TooltipText = status.Text;
            status.AddThemeColorOverride("font_color", new Color(data.Error == null ? Ui.Teal : Ui.Ember));
        }

        void SetValue(AbstractModel model, int value)
        {
            string id = model.Id.Entry;
            bool relic = model is RelicModel;
            if (seats != null && current == rules[0])
                foreach (var rule in rules.Skip(1)) rule.SetItem(id, relic, Values[value]);
            else current!.SetItem(id, relic, Values[value]);
        }

        void CommonSettings()
        {
            if (seats == null) return;
            var all = rules[0];
            all.Cards.Clear();
            all.Relics.Clear();
            foreach (var (id, value) in rules[1].Cards)
                if (rules.Skip(2).All(r => r.Cards.GetValueOrDefault(id) == value)) all.Cards[id] = value;
            foreach (var (id, value) in rules[1].Relics)
                if (rules.Skip(2).All(r => r.Relics.GetValueOrDefault(id) == value)) all.Relics[id] = value;
        }

        int? Total(AbstractModel item)
        {
            string id = item.Id.Entry;
            bool relic = item is RelicModel;
            if (seats == null || current != rules[0]) return current!.Cost(id, relic);
            int cost = rules[1].Cost(id, relic);
            return rules.Skip(2).All(r => r.Cost(id, relic) == cost) ? cost : null;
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
            var buttons = compact ? Array.Empty<Button>() : new Button[Labels.Length];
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
                SetValue(model, value);
                CommonSettings();
                Save();
                if (compact) Overview();
                else DrawRows(true);
            }
            if (compact)
            {
                picker = Picker(row, 116);
                picker.AddItem(seats == null ? "解除" : "個別なし");
                picker.AddItem("控えめ");
                picker.AddItem("禁止");
                picker.AddItem("優先");
                picker.AddItem("積極的");
                picker.ItemSelected += i => Set((int)i);
            }
            else
            {
                foreach (int i in Enumerable.Range(0, Labels.Length))
                    buttons[i] = Ui.Button(seats != null && i == 0 ? "個別なし" : Labels[i], () => Set(i), 16).Into(row);
            }
            void Bind(AbstractModel item)
            {
                model = item;
                label.Text = LabelFor(item);
                label.TooltipText = label.Text + "　クリックで効果を表示";
                kind.Text = item is CardModel ? "カード" : "レリック";
                var map = item is CardModel ? current!.Cards : current!.Relics;
                int selected = Array.IndexOf(Values, map.GetValueOrDefault(item.Id.Entry, ""));
                if (seats != null && current == rules[0] && selected == 0 &&
                    rules.Skip(1).Any(r => (item is CardModel ? r.Cards : r.Relics).ContainsKey(item.Id.Entry)))
                {
                    selected = -1;
                    kind.Text = "個別設定";
                }
                if (seats != null)
                {
                    var cost = Total(item);
                    kind.Text = cost switch { null => "AI別", PickRule.Ban => "−∞", _ => $"{-cost:+0;-0;0}" };
                    label.TooltipText = $"{label.Text}　合計 {kind.Text}";
                }
                Highlight(selected);
            }
            return (row, Bind);
        }

        void Overview()
        {
            Ui.Empty(groups);
            var entries = new List<(AbstractModel Item, int Cost)>();
            if (current != null)
            {
                var source = seats != null && current == rules[0] ? rules[1] : current;
                foreach (var part in (source.Active ?? []).Prepend(source))
                {
                    foreach (var id in part.Cards.Keys)
                        if (Cards.TryGetValue(id, out var card) && Total(card) is int cost) entries.Add((card, cost));
                    foreach (var id in part.Relics.Keys)
                        if (Relics.TryGetValue(id, out var relic) && Total(relic) is int cost) entries.Add((relic, cost));
                }
            }
            foreach (bool positive in new[] { true, false })
            {
                var box = Ui.Panel(groups, "132431", Ui.Edge, 14, 14);
                box.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                var column = Ui.Column(box, 10);
                var header = Ui.Row(column);
                Ui.Text(header, positive ? "優先 +1  /  積極的 +3" : "控えめ −1  /  禁止 −∞",
                    18, positive ? Ui.Teal : Ui.Gold, true);
                var total = Ui.Text(header, "", 17, Ui.White);
                var list = ScrollList(column);
                foreach (var (item, cost) in entries.Distinct())
                    if ((cost < 0) == positive) CreateRow(list, true).Bind(item);
                int count = list.GetChildCount();
                total.Text = $"{count}枚";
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
            matches = direct != null ? [direct] : Catalog.Where(m => (type.Selected == 0 || (m is CardModel) == (type.Selected == 1)) &&
                (LabelFor(m).Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    Effect(m).Contains(query, StringComparison.OrdinalIgnoreCase)) &&
                (hero == null || (m is CardModel c ? c.Pool == hero.CardPool : ((RelicModel)m).Pool == hero.RelicPool))).ToArray();
            count.Text = $"{matches.Length} 件";
            empty.Visible = matches.Length == 0;
            canvas.CustomMinimumSize = new(0, matches.Length * rowHeight);
            results.ScrollVertical = 0;
            DrawRows(true);
        }

        void Reload()
        {
            CommonSettings();
            Ui.Empty(sidebar);
            foreach (var rule in rules)
            {
                var button = Ui.Button(rule.Name, () => { current = rule; Reload(); }, 17, rule == current).Into(sidebar);
                button.Alignment = HorizontalAlignment.Left;
                button.ClipText = true;
                button.TooltipText = seats != null && rule == rules[0] ? "各AIに共通の設定を表示。変更は全AIに適用" : rule.Name;
                if (rule != current) button.AddThemeStyleboxOverride("normal", new StyleBoxEmpty());
            }
            title.Text = seats != null && current == rules[0] ? "全AI共通" : current?.Name ?? "取得ルールを作成";
            if (seats != null && presets.Count > 0)
            {
                presetButton?.QueueFree();
                presetButton = Presets(head, presets,
                    () => current == rules[0] ? rules.Skip(1).ToArray() : [current!], editable, () =>
                    {
                        CommonSettings();
                        Save();
                        if (searching) DrawRows(true);
                        else Overview();
                    });
                presetButton.Name = "RunPresets";
            }
            tools.Visible = current != null;
            menu.Visible = seats == null && current != null;
            naming.Visible = false;
            head.Visible = true;
            previewPanel.Visible = false;
            Status();
            if (seats != null && searching) Search(true);
            else Search(false);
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
        if (seats == null) Ui.Button("＋ 新規作成", () => Begin(0), 17, true).Into(rail);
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
                foreach (var (seat, selection) in Journal.Picks.ToArray())
                {
                    selection.Disable(current.Id);
                    if (selection.Active is not { Count: > 0 }) Journal.Picks.Remove(seat);
                }
                rules.Remove(current);
                current = rules.FirstOrDefault();
                Save();
                Reload();
                confirm.QueueFree();
            };
            confirm.Canceled += confirm.QueueFree;
            confirm.PopupCentered();
        };
        browse.Pressed += () => { direct = null; Search(!searching); };
        type.ItemSelected += _ => { direct = null; Search(true); };
        character.ItemSelected += _ => { direct = null; Search(true); };
        search.TextChanged += text => { direct = null; Search(text.Length > 0); };
        Reload();
        bulk.ItemSelected += index =>
        {
            bulk.Select(0);
            if (index == 0 || !editable() || current == null || matches.Length == 0) return;
            var items = matches;
            var confirm = new ConfirmationDialog { Title = "一括設定",
                DialogText = $"「{current.Name}」の検索結果 {items.Length} 件を「{Labels[index - 1]}」に変更しますか？",
                OkButtonText = "変更", CancelButtonText = "キャンセル" }.Into(root);
            confirm.Confirmed += () =>
            {
                if (!editable()) return;
                foreach (var item in items) SetValue(item, (int)index - 1);
                CommonSettings();
                Save();
                DrawRows(true);
                confirm.QueueFree();
            };
            confirm.Canceled += confirm.QueueFree;
            confirm.PopupCentered();
        };
        if (hovered != null && Cards.TryGetValue(hovered.Id.Entry, out var focus))
        {
            type.Select(1);
            search.Text = LabelFor(focus);
            direct = focus;
            Search(true);
            Show(focus);
        }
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
