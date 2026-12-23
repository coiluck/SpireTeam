using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.CardRewardAlternatives;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Entities.Merchant;
using SpireHost.Driver;

namespace SpireMate;

internal sealed partial class Team
{
    private int Seat => Run.GetPlayerSlotIndex(Bot);

    private int PickCost(object? item)
    {
        if (!Journal.Picks.TryGetValue(Bot.NetId, out var rule)) return 0;
        return item switch
        {
            CardModel c => rule.Cost(c.Id.Entry, false),
            RelicModel r => rule.Cost(r.Id.Entry, true),
            MerchantCardEntry card => PickCost(card.CreationResult?.Card),
            MerchantRelicEntry relic => PickCost(relic.Model),
            EventOption option => PickCost(option.Relic),
            _ => 0
        };
    }

    private static bool AddsToDeck(CardSelectContext ctx) =>
        ctx.Kind == CardSelectKind.SimpleGridRewards ||
        ctx.Kind == CardSelectKind.ChooseACard && !MegaCrit.Sts2.Core.Combat.CombatManager.Instance.IsInProgress;

    // Return false while the worker is evaluating an observation. The caller reconstructs
    // the choices each tick, so inference never owns a game object or blocks the main thread.
    private bool Query(Decision d, out LegalAction? selected)
    {
        selected = null;
        if (policy == null || d.Actions.Count == 0) return true;
        d.SealForTest(allowAbandon: false);
        var now = Godot.Time.GetTicksMsec();
        bool acquisition = d.Kind is DecisionKind.CardReward or DecisionKind.Shop or DecisionKind.Treasure ||
            d.Context is EventContext { IsShared: false } || d.Context is CardSelectContext ctx && AddsToDeck(ctx);
        if (!policy.TryChoose(d, -1, now, out int row,
            acquisition && Journal.Picks.ContainsKey(Bot.NetId) ? i => PickCost(d.Actions[i].Source.Object) : null))
        {
            nextThink = now + 75;
            return false;
        }
        if (row >= 0 && d.Actions[row].Seat == Seat)
        {
            selected = d.Actions[row];
            Entry.Info($"SpireNet {d.Kind} {selected}");
        }
        return true;
    }

    // Capture once, rather than calling a relic's option generation hook a second time.
    private readonly Dictionary<CardReward, IReadOnlyList<CardRewardAlternative>> extra = new();

    [HarmonyPatch(typeof(CardRewardAlternative), nameof(CardRewardAlternative.Generate))]
    private static class RewardOptions
    {
        static void Postfix(CardReward cardReward, IReadOnlyList<CardRewardAlternative> __result)
        {
            if (Current(cardReward.Player.NetId) is { } t) t.extra[cardReward] = __result;
        }
    }

    private bool Offer(CardReward reward, out int? index)
    {
        index = null;
        var cards = reward._cards;
        if (cards.Count == 0) return true;
        var shown = extra.GetValueOrDefault(reward) ?? Array.Empty<CardRewardAlternative>();
        var ctx = new CardRewardContext { Reward = reward, Options = cards, Alternatives = shown };
        var d = new Decision(DecisionKind.CardReward, null, Seat, context: ctx);
        for (int i = 0; i < cards.Count; i++) d.Add(Verb.PickOfferCard, Seat, GameRef.OfCard(cards[i].Card, i));
        for (int i = 0; i < shown.Count; i++)
        {
            if (shown[i].OptionId == "REROLL" && !reward.CanReroll) continue;
            d.Add(Verb.ChooseOption, Seat, GameRef.OfCardRewardAlt(shown[i], i));
        }
        if (!Query(d, out var choice)) return false;
        if (choice is { } action)
            index = action.Source.Index + (action.Verb == Verb.ChooseOption ? cards.Count : 0);
        else
        {
            var best = Enumerable.Range(0, cards.Count).OrderByDescending(i => CardRank(cards[i].Card)
                - PickCost(cards[i].Card) - Bot.Deck.Cards.Count(c => c.Id == cards[i].Card.Id) * 8).First();
            if (PickCost(cards[best].Card) == PickRule.Ban && shown.Count > 0 &&
                d.Actions.Any(a => a.Verb == Verb.ChooseOption))
                index = cards.Count + d.Actions.First(a => a.Verb == Verb.ChooseOption).Source.Index;
            else if (reward.CanSkip && CardRank(cards[best].Card) - PickCost(cards[best].Card) < 0)
            {
                var skip = shown.ToList().FindIndex(a => a.OptionId == "Skip");
                if (skip >= 0) index = cards.Count + skip;
            }
            else index = best;
        }
        return true;
    }
}
