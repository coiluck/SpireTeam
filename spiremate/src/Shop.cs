using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SpireHost.Driver;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game.Sync;
using MegaCrit.Sts2.Core.Multiplayer.Transport;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Rooms;

namespace SpireMate;

internal sealed partial class Team
{
    private MerchantRoom? visitedShop;

#if STS2_BETA
    private Task<bool>? purchase;
    private string? receipt;
    private MerchantRoom? leftShop;
    // Blitz offers several free picks. Never repeat one that was cancelled.
    private readonly HashSet<MerchantEntry> tried = new();

    // Beta waits for every seat to finish its own purchases and announce departure.
    // A purchase may suspend for a synchronized removal choice. Keep pumping the
    // normal prompt queue, then acknowledge the exit before casting a map vote.
    private bool FinishPurchase(MerchantRoom shop)
    {
        if (leftShop == shop) return false;
        if (Purchasing()) return true;
        Send(new ExitingMerchantRoomMessage { Location = Location });
        leftShop = shop;
        return false;
    }

    private bool Purchasing()
    {
        if (purchase is { IsCompleted: false }) return true;
        if (purchase != null)
        {
            bool bought = purchase.IsCompletedSuccessfully && purchase.Result;
            if (purchase.Exception is { } error) Entry.Error(error);
            Note(bought ? receipt! : T("商店交易未完成", "Shop purchase cancelled"));
            purchase = null;
            receipt = null;
        }
        return false;
    }
#endif

    private bool Shop()
    {
        if (room is not MerchantRoom shop) return false;
#if STS2_BETA
        if (visitedShop == shop) return FinishPurchase(shop);
        if (Purchasing()) return true;
        var sync = Manager.MerchantSynchronizer;
        if (sync._inventories.Count <= Seat) return true;
        var inv = sync.GetInventoryFor(Bot);
#else
        if (visitedShop == shop) return false;
        var inv = shop.Inventories.FirstOrDefault(i => i.Player == Bot);
        if (inv == null) return false;
#endif
        var ctx = new ShopContext { Inventory = inv };
        var d = new Decision(DecisionKind.Shop, null, Seat, context: ctx);
        int Rank(MerchantEntry e) => e switch
            {
                MerchantRelicEntry => 90,
                MerchantCardRemovalEntry when Bot.Deck.Cards.Any(c => c.IsRemovable && CardRank(c) < 0) => 100,
                MerchantCardRemovalEntry when Bot.Deck.Cards.Any(c => c.IsRemovable && CardRank(c) < 16) => 52,
                MerchantCardRemovalEntry when !Bot.Deck.Cards.Any(c => c.IsRemovable) => -1,
                MerchantCardEntry c when c.CreationResult != null => CardRank(c.CreationResult.Card) + (c.IsOnSale ? 12 : 0),
                MerchantPotionEntry when Bot.HasOpenPotionSlots => 20,
#if STS2_BETA
                BlitzMerchantEntry b when tried.Contains(b) => -1,
                BlitzMerchantFullHealAndMaxHpEntry when Bot.Creature.CurrentHp * 2 < Bot.Creature.MaxHp => 6,
                BlitzMerchantEntry { IsCursed: true } => 1,
                BlitzMerchantRelicEntry => 5,
                BlitzMerchantCardUpgradeEntry or BlitzMerchantRandomCardUpgradesEntry => 4,
                BlitzMerchantCardRemovalEntry => 3,
                BlitzMerchantEntry => 2,
#endif
                _ => -1
            };
        var entries = inv.AllEntries.ToList();
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            if (!e.IsStocked || !e.EnoughGold || e.Cost < 0 || Rank(e) <= 0) continue;
            d.Add(Verb.ChooseOption, Seat, GameRef.OfShopEntry(e, i));
        }
        d.Add(Verb.Proceed, Seat);
        if (!Query(d, out var pick)) return true;
        var item = pick?.Verb == Verb.Proceed ? null : (pick?.Source.Object as MerchantEntry)
            ?? d.Actions.Select(a => a.Source.Object).OfType<MerchantEntry>().OrderByDescending(Rank).FirstOrDefault();
#if STS2_BETA
        if (item is BlitzMerchantEntry picked) tried.Add(picked);
        else visitedShop = shop;
#else
        visitedShop = shop;
#endif
        if (item == null)
        {
#if STS2_BETA
            if (!inv.IsBlitzShop)
#endif
            Note(T("离开商店，保留金币", "Leave shop and save gold"));
#if STS2_BETA
            return FinishPurchase(shop);
#else
            return false;
#endif
        }
        Entry.Info($"Shop {item.GetType().Name} cost {item.Cost}");
#if STS2_BETA
        if (item.Id is not { } id || item.Player != Bot || !item.IsStocked || !item.EnoughGold)
        {
            visitedShop = shop;
            return FinishPurchase(shop);
        }
        // Match the game's remote handler. Broadcast only to peers and keep the
        // host's task directly, so the sender never pays twice or acts as the host.
        receipt = PurchaseLabel(item);
        var message = new MerchantEntryPurchasedMessage { Location = Location, id = id };
        Host.BroadcastMessage(message, Bot.NetId, message.Mode.ToChannelId(), Bot.NetId);
        purchase = sync.PurchaseEntry(Bot, id);
#else
        // Stable distributes a purchase as gold loss plus reward, or a removal.
        if (item is MerchantCardRemovalEntry && Bot.Deck.Cards.Any(c => c.IsRemovable))
        {
            Send(new MerchantCardRemovalMessage { Location = Location, goldCost = item.Cost });
        }
        else
        {
            RewardObtainedMessage reward;
            if (item is MerchantRelicEntry { Model: { } relic })
                reward = new() { rewardType = RewardType.Relic, relicModel = RelicModel.FromSerializable(relic.ToSerializable()), location = Location, wasSkipped = false };
            else if (item is MerchantCardEntry { CreationResult.Card: { } card })
                reward = new() { rewardType = RewardType.Card, cardModel = CardModel.FromSerializable(card.ToSerializable()), location = Location, wasSkipped = false };
            else if (item is MerchantPotionEntry { Model: { } potion } && Bot.HasOpenPotionSlots)
                reward = new() { rewardType = RewardType.Potion, potionModel = ModelDb.GetById<PotionModel>(potion.Id), location = Location, wasSkipped = false };
            else return false;
            Send(new GoldLostMessage { goldLost = item.Cost, location = Location });
            Send(reward);
        }
        Note(PurchaseLabel(item));
        nextThink = Godot.Time.GetTicksMsec() + 950;
#endif
        return true;
    }
}
