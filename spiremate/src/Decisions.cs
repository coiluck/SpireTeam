using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.CardRewardAlternatives;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Rewards;
using SpireHost.Driver;

namespace SpireMate;

internal sealed partial class Team
{
    private int Seat => Run.GetPlayerSlotIndex(Bot);

    // Return false while the worker is evaluating an observation. The caller reconstructs
    // the choices each tick, so inference never owns a game object or blocks the main thread.
    private bool Query(Decision d, out LegalAction? selected)
    {
        selected = null;
        if (policy == null || d.Actions.Count == 0) return true;
        d.SealForTest(allowAbandon: false);
        var now = Godot.Time.GetTicksMsec();
        if (!policy.TryChoose(d, -1, now, out int row))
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
                - Bot.Deck.Cards.Count(c => c.Id == cards[i].Card.Id) * 8).First();
            if (reward.CanSkip && CardRank(cards[best].Card) < 0)
            {
                var skip = shown.ToList().FindIndex(a => a.OptionId == "Skip");
                if (skip >= 0) index = cards.Count + skip;
            }
            else index = best;
        }
        return true;
    }
}
