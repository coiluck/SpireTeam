using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Saves;
using SpireHost.Driver;

namespace SpireMate;

internal static class Caption
{
    internal static bool Zh => SaveManager.Instance.SettingsSave.Language?.StartsWith("zh") == true;
    internal static string T(string zh, string en) => Zh ? zh : en;
    internal static string Plain(string? text) => Regex.Replace(text ?? "", @"\[[^\]\r\n]{1,80}\]", "").Trim();
    internal static string Title(AbstractModel? model)
    {
        if (model == null) return "—";
        try
        {
            return Plain(model switch
            {
                CardModel card => card.Title,
                RelicModel relic => relic.Title.GetFormattedText(),
                PotionModel potion => potion.Title.GetFormattedText(),
                CharacterModel character => character.Title.GetFormattedText(),
                EventModel ev => ev.Title.GetFormattedText(),
                _ => model.Id.Entry
            });
        }
        catch { return model.Id.Entry; }
    }

    internal static string PlayerName(Player p)
    {
        if (Lobby.IsBot(p.NetId)) return Journal.Name(p.NetId);
        return T($"玩家 {p.RunState.GetPlayerSlotIndex(p) + 1}", $"Player {p.RunState.GetPlayerSlotIndex(p) + 1}") + " · " + Title(p.Character);
    }

    internal static string Target(Creature? c)
    {
        if (c == null) return "";
        try { return " → " + (c.Player != null ? PlayerName(c.Player) : Plain(c.Name)); }
        catch { return " → #" + c.CombatId; }
    }
}

internal sealed partial class Team
{
    private record Item(string Key, int Level, string Text);
    private List<Item>? deckBefore;
    private string? inventoryKey;
    private ulong observeAgain;

    private static string T(string zh, string en) => Caption.T(zh, en);
    private static string Title(AbstractModel? m) => Caption.Title(m);

    private void Note(string message) => Journal.Add(this, false, message);
    private void BattleNote(string message) => Journal.Add(this, true, message, Bot.PlayerCombatState?.TurnNumber ?? Math.Max(1, turn));

    // Observe confirmed inventory changes, including changes triggered by relics, potions and events.
    // Compare model IDs + upgrade levels because vanilla can recreate cards during a room sync.
    private void WatchDeck(ulong now)
    {
        if (now < observeAgain || Host.IsGameLoading) return;
        observeAgain = now + 350;
        var key = string.Join(",", Bot.Deck.Cards.Select(c => c.Id.Entry + c.CurrentUpgradeLevel));
        if (inventoryKey == key) return;
        inventoryKey = key;
        var previous = deckBefore;
        deckBefore = Bot.Deck.Cards.Select(c => new Item(c.Id.Entry, c.CurrentUpgradeLevel, Title(c))).ToList();
        if (previous == null) return;
        var added = new List<Item>();
        foreach (var card in deckBefore)
        {
            int same = previous.FindIndex(c => c.Key == card.Key && c.Level == card.Level);
            if (same >= 0) previous.RemoveAt(same); else added.Add(card);
        }
        foreach (var card in added)
        {
            int upgraded = previous.FindIndex(c => c.Key == card.Key && c.Level < card.Level);
            if (upgraded >= 0)
            {
                Note(T("升级卡牌  ", "Upgraded  ") + previous[upgraded].Text + " → " + card.Text);
                previous.RemoveAt(upgraded);
            }
            else Note(T("加入牌组  ", "Added  ") + card.Text);
        }
        foreach (var removed in previous) Note(T("移除卡牌  ", "Removed  ") + removed.Text);
    }

    private void RecordOffer(CardReward offer, int? index)
    {
        var cards = offer.Cards.Select(c => Title(c)).ToArray();
        var selected = index is { } i && i >= 0 && i < cards.Length ? cards[i] :
            index is { } k && extra.TryGetValue(offer, out var alts) && k >= cards.Length && k - cards.Length < alts.Count
                ? alts[k - cards.Length].OptionId : "Skip";
        if (selected == "Skip") selected = T("跳过", "Skip");
        if (selected == "REROLL") selected = T("重新抽取", "Reroll");
        Note(T("选牌  ", "Card reward  ") + selected + T("   ·   候选  ", "   ·   Offered  ") + string.Join(" / ", cards));
    }

    private void RecordPick(CardSelectContext ctx)
    {
        string action = ctx.Kind switch
        {
            CardSelectKind.DeckUpgrade or CardSelectKind.HandUpgrade => T("选择升级", "Upgrade target"),
            CardSelectKind.DeckTransform => T("选择转化", "Transform target"),
            CardSelectKind.DeckRemoval => T("选择移除", "Removal target"),
            CardSelectKind.DeckEnchant => T("选择附魔", "Enchant target"),
            CardSelectKind.HandDiscard => T("弃牌", "Discard"),
            _ => T("选择卡牌", "Card choice")
        };
        string cards = ctx.Picked.Count > 0 ? string.Join(" / ", ctx.Picked.Select(c => Title(c))) : T("跳过", "Skipped");
        string line = action + "  " + cards;
        if (ctx.InCombat) BattleNote(line); else Note(line);
    }

    private static string PurchaseLabel(MerchantEntry item)
    {
#if STS2_BETA
        if (item is BlitzMerchantEntry pick) return T("商店  ", "Shop  ") + pick.Title.GetFormattedText();
#endif
        string chosen = item switch
        {
            MerchantCardEntry card => Title(card.CreationResult?.Card),
            MerchantRelicEntry relic => Title(relic.Model),
            MerchantPotionEntry potion => Title(potion.Model),
            _ => T("移除卡牌", "Card removal")
        };
        return T("商店  ", "Shop  ") + chosen + T($"   ·   花费 {item.Cost} 金币", $"   ·   {item.Cost} gold");
    }
}
