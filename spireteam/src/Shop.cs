using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SpireHost.Driver;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game.Sync;
using MegaCrit.Sts2.Core.Multiplayer.Transport;
using MegaCrit.Sts2.Core.Rooms;

namespace SpireTeam;

internal sealed partial class Team
{
    private MerchantRoom? visitedShop;

    private Task<bool>? purchase;
    private string? receipt;
    private MerchantRoom? leftShop;
    private Task? selling;
    // Blitz offers several free picks. Never repeat one that was cancelled.
    private readonly HashSet<MerchantEntry> tried = new();

    // The game waits for every seat to finish its own purchases and announce departure.
    // A purchase may suspend for a synchronized removal choice. Keep pumping the
    // normal prompt queue, then acknowledge the exit before casting a map vote.
    private bool FinishPurchase(MerchantRoom shop)
    {
        if (leftShop == shop) return false;
        if (Purchasing()) return true;
        Send(new ExitingMerchantRoomMessage { Location = Location });
        leftShop = shop;
        selling = null;
        return false;
    }

    // Wait for actual gold and free slots before building the shop decision.
    private bool SellingFoulPotions()
    {
        if (selling == null)
        {
            var throws = Bot.Potions.Where(CombatDecision.IsFoul).Select(p => new UsePotionAction(p, null, false)).ToList();
            foreach (var action in throws)
            {
                Entry.Info($"Shop throw {action}");
                Note(T("向商人投掷  ", "Throw at the merchant  ") + Title(Bot.PotionSlots[(int)action.PotionIndex]));
                Submit(action);
            }
            selling = Task.WhenAll(throws.Select(a => a.CompletionTask));
        }
        return !selling.IsCompleted;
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

    private bool Shop()
    {
        if (room is not MerchantRoom shop) return false;
        if (visitedShop == shop) return FinishPurchase(shop);
        if (Purchasing()) return true;
        var sync = Manager.MerchantSynchronizer;
        if (sync._inventories.Count <= Seat) return true;
        if (SellingFoulPotions()) return true;
        var inv = sync.GetInventoryFor(Bot);
        MerchantEntry? item;
        if (inv.IsBlitzShop)
            item = BlitzShop.Choose(Bot, inv, tried);
        else
        {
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
            item = pick?.Verb == Verb.Proceed ? null : (pick?.Source.Object as MerchantEntry)
                ?? d.Actions.Select(a => a.Source.Object).OfType<MerchantEntry>().Where(e => PickCost(e) < PickRule.Ban)
                    .OrderByDescending(e => Rank(e) - PickCost(e)).FirstOrDefault();
        }
        if (item is BlitzMerchantEntry picked) tried.Add(picked);
        else visitedShop = shop;
        if (item == null)
        {
            if (!inv.IsBlitzShop) Note(T("离开商店，保留金币", "Leave shop and save gold"));
            return FinishPurchase(shop);
        }
        Entry.Info($"Shop {item.GetType().Name} cost {item.Cost}");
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
        return true;
    }
}
