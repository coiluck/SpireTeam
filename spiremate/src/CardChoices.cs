using System;
using System.Collections.Generic;
using System.Linq;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using SpireHost.Driver;

namespace SpireMate;

internal sealed partial class Team
{
    private CardSelectContext Candidates(Prompt prompt)
    {
        var args = prompt.Args;
        var prefs = args.OfType<CardSelectorPrefs>().FirstOrDefault();
        var pile = args.OfType<CardPile>().FirstOrDefault();
        var filter = args.OfType<Func<CardModel, bool>>().FirstOrDefault();
        var kind = prompt.Kind switch
        {
            "FromCombatPile" => CardSelectKind.CombatPile,
            "FromHandForDiscard" => CardSelectKind.HandDiscard,
            "FromHand" => CardSelectKind.Hand,
            "FromHandForUpgrade" => CardSelectKind.HandUpgrade,
            "FromDeckForUpgrade" => CardSelectKind.DeckUpgrade,
            "FromDeckForEnchantment" => CardSelectKind.DeckEnchant,
            "FromDeckForRemoval" => CardSelectKind.DeckRemoval,
            "FromDeckForTransformation" => CardSelectKind.DeckTransform,
            "FromDeckGeneric" => CardSelectKind.DeckGeneric,
            "FromChooseACardScreen" => CardSelectKind.ChooseACard,
            "FromSimpleGridForRewards" => CardSelectKind.SimpleGridRewards,
            _ => CardSelectKind.SimpleGrid
        };
        IEnumerable<CardModel> cards = kind switch
        {
            CardSelectKind.CombatPile => pile!.Cards,
            CardSelectKind.Hand or CardSelectKind.HandDiscard or CardSelectKind.HandUpgrade => Bot.PlayerCombatState!.Hand.Cards,
            CardSelectKind.DeckGeneric or CardSelectKind.DeckRemoval or CardSelectKind.DeckUpgrade or CardSelectKind.DeckTransform => Bot.Deck.Cards,
            CardSelectKind.SimpleGridRewards => args.OfType<List<CardCreationResult>>().First().Select(r => r.Card),
            _ => args.OfType<IReadOnlyList<CardModel>>().First()
        };
        if (filter != null) cards = cards.Where(filter);
        if (kind is CardSelectKind.HandUpgrade or CardSelectKind.DeckUpgrade) cards = cards.Where(c => c.IsUpgradable);
        if (kind == CardSelectKind.DeckTransform) cards = cards.Where(c => c.IsTransformable && c.Type != CardType.Quest);
        if (kind == CardSelectKind.DeckRemoval) cards = cards.Where(c => c.IsRemovable);
        // Present a draw-pile prompt as an unordered set, never reveal the future draw order.
        if (pile?.Type == PileType.Draw) cards = cards.OrderBy(c => c.Id.Entry, StringComparer.Ordinal).ThenBy(c => c.CurrentUpgradeLevel);
        var options = cards.ToArray();
        bool single = kind is CardSelectKind.ChooseACard or CardSelectKind.HandUpgrade;
        bool skip = kind == CardSelectKind.ChooseACard && args.OfType<bool>().FirstOrDefault();
        int min = single ? (skip ? 0 : 1) : Math.Max(0, prefs.MinSelect);
        int max = single ? 1 : Math.Max(min, prefs.MaxSelect);
        Enum.TryParse<CardSelectEntry>(prompt.Kind[4..], out var entry);
        return new CardSelectContext
        {
            Kind = kind, Player = Bot, Options = options, Entry = entry, InstanceCount = options.Length,
            RawMin = min, RawMax = max, MinSelect = Math.Min(options.Length, min), MaxSelect = Math.Min(options.Length, max),
            Cancelable = prefs.Cancelable, CanSkip = min == 0, RequireManualConfirmation = prefs.RequireManualConfirmation,
            Prefs = single ? null : prefs, Pile = pile?.Type, OptionPicked = new int[options.Length],
            Enchantment = args.OfType<EnchantmentModel>().FirstOrDefault(), EnchantmentAmount = args.OfType<int>().FirstOrDefault(),
            SourceModel = args.OfType<AbstractModel>().FirstOrDefault(), InCombat = CombatManager.Instance.IsInProgress,
            ContextKind = args.OfType<PlayerChoiceContext>().FirstOrDefault() switch
            {
                GameActionPlayerChoiceContext => ChoiceContextKind.GameAction,
                HookPlayerChoiceContext => ChoiceContextKind.Hook,
                null => ChoiceContextKind.None,
                _ => ChoiceContextKind.Blocking
            }
        };
    }

    private PlayerChoiceResult? ChooseCards(Prompt prompt)
    {
        var ctx = prompt.Selection ??= Candidates(prompt);
        var options = ctx.Options;
        int Cost(int i) => AddsToDeck(ctx) ? PickCost(options[i]) : 0;
        while (ctx.Picked.Count < ctx.MaxSelect)
        {
            var d = new Decision(DecisionKind.CardSelect, null, Seat, (int)ctx.Kind, ctx);
            for (int i = 0; i < options.Count; i++)
                if (ctx.OptionPicked[i] == 0) d.Add(Verb.SelectCard, Seat, GameRef.OfCard(options[i], i));
            if (ctx.Picked.Count >= ctx.MinSelect)
                d.Add(ctx.Picked.Count == 0 ? Verb.Skip : Verb.ConfirmSelection, Seat);
            if (!Query(d, out var action)) return null;
            int index;
            if (action is { } picked)
            {
                if (picked.Verb != Verb.SelectCard) break;
                index = picked.Source.Index;
            }
            else
            {
                bool remove = ctx.Kind is CardSelectKind.DeckTransform or CardSelectKind.DeckRemoval or CardSelectKind.HandDiscard
                    || ctx.Prefs?.Prompt?.LocEntryKey is "TO_REMOVE" or "TO_DISCARD" or "TO_EXHAUST";
                if (ctx.Picked.Count >= ctx.MinSelect && (ctx.Picked.Count > 0 || remove)) break;
                index = Enumerable.Range(0, options.Count).Where(i => ctx.OptionPicked[i] == 0)
                    .OrderByDescending(i => (remove ? -1 : 1) * CardRank(options[i]) - Cost(i)).FirstOrDefault(-1);
                if (index < 0 || (ctx.Picked.Count >= ctx.MinSelect && Cost(index) == PickRule.Ban)) break;
            }
            ctx.Picked.Add(options[index]);
            ctx.PickedOrdinals.Add(index);
            ctx.OptionPicked[index] = 1;
        }
        RecordPick(ctx);
        return ctx.Kind switch
        {
            CardSelectKind.ChooseACard => PlayerChoiceResult.FromIndex(ctx.PickedOrdinals.FirstOrDefault(-1)),
            CardSelectKind.SimpleGrid or CardSelectKind.SimpleGridRewards => PlayerChoiceResult.FromIndexes(ctx.PickedOrdinals),
            CardSelectKind.CombatPile or CardSelectKind.Hand or CardSelectKind.HandDiscard =>
                PlayerChoiceResult.FromMutableCombatCards(ctx.Picked),
            CardSelectKind.HandUpgrade => PlayerChoiceResult.FromMutableCombatCard(ctx.Picked.FirstOrDefault()),
            _ => PlayerChoiceResult.FromMutableDeckCards(ctx.Picked)
        };
    }
}
