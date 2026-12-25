#if STS2_BETA
using System;
using System.Collections.Generic;
using System.Linq;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using Item = MegaCrit.Sts2.Core.Entities.Merchant.BlitzMerchantEntryType;

namespace SpireTeam;

internal static class BlitzShop
{
    // Each shop has five ordinary offers and one cursed offer. Replan after every
    // purchase using only visible information, without rolling any rewards.
    internal static BlitzMerchantEntry? Choose(Player player, MerchantInventory inventory, HashSet<MerchantEntry> tried)
    {
        int picks = inventory.BlitzChoicesRemaining;
        if (picks <= 0) return null;
        var deck = player.Deck.Cards;
        int act = player.RunState.CurrentActIndex;
        int hp = 100 * player.Creature.CurrentHp / Math.Max(1, player.Creature.MaxHp);
        int upgrades = deck.Count(c => c.IsUpgradable);
        bool basic = deck.Any(c => c.IsRemovable && c.Rarity == CardRarity.Basic);
        bool curse = deck.Any(c => c.IsRemovable && c.Rarity == CardRarity.Curse);
        int Score(BlitzMerchantEntry entry) => entry.MerchantEntryType switch
        {
            Item.Relic => 95 - 5 * act,
            Item.Potions => (!player.HasOpenPotionSlots ? 55 : player.Potions.Any() ? 74 : 90)
                + (hp < 45 ? 18 : 0) - 4 * act,
            Item.CardRemoval => curse ? 120 : basic ? 70 + 4 * act : 0,
            Item.CardTransform => basic && deck.Any(c => c.IsTransformable && c.Rarity == CardRarity.Basic)
                ? 72 - 12 * act : 0,
            Item.CardUpgrade => upgrades == 0 ? 0 : deck.Any(c => c.IsUpgradable && c.Rarity == CardRarity.Rare)
                ? 82 + 3 * act : 65 + 4 * act,
            Item.RandomUpgrades => upgrades >= 2 ? 80 : upgrades == 1 ? 60 : 0,
            Item.CardEnchant => deck.Any(((BlitzMerchantCardEnchantEntry)entry)._enchantment.Model.CanEnchant) ? 78 : 0,
            Item.RareCardReward => 85 - 4 * act,
            Item.UpgradedRareCard => 67 - 10 * act,
            Item.CardRewards => 76 - 9 * act,
            Item.UpgradedCardReward => 72 - 4 * act,
            Item.EnchantedCardReward => 74 - 4 * act,
            Item.ColorlessCardReward => 55,
            Item.PrismaticCardReward => 50,
            // Gross value before the curse or the pick spent removing it.
            Item.Glam => deck.Any(((BlitzMerchantGlamEntry)entry)._enchantment.CanEnchant) ? 137 : 0,
            Item.TwoRelics => 165 - 10 * act,
            Item.FullHealAndMaxHp => hp < 25 ? 250 : hp < 40 ? 190 : hp < 60 ? 135 : 55,
            Item.CardRewardOfEachRarity => 130 - 12 * act,
            Item.UpgradedRareCardReward => 115 - 5 * act,
            Item.TwoMoreChoices => 0,
            _ => 0
        };

        var offers = inventory.BlitzEntries.Where(e => e.IsStocked && !tried.Contains(e)).ToArray();
        var normal = offers.Where(e => !e.IsCursed).Select(e => (Entry: e, Value: Score(e)))
            .Where(x => x.Value > 0).OrderByDescending(x => x.Value).ToArray();
        var special = offers.FirstOrDefault(e => e.IsCursed);
        if (special != null)
        {
            int ordinary = normal.Take(picks).Sum(x => x.Value);
            int left = picks - 1 + (special.MerchantEntryType == Item.TwoMoreChoices ? 2 : 0);
            int keep = normal.Take(left).Sum(x => x.Value) - 60;
            // Removal consumes a pick and cannot also remove a starter card.
            if (left > 0 && offers.Any(e => e.MerchantEntryType == Item.CardRemoval))
                keep = Math.Max(keep, normal.Where(x => x.Entry.MerchantEntryType != Item.CardRemoval)
                    .Take(left - 1).Sum(x => x.Value));
            if (Score(special) + keep > ordinary) return special;
        }
        return normal.FirstOrDefault().Entry;
    }
}
#endif
