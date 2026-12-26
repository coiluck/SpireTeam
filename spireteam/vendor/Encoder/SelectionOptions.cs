using System;
using System.Collections.Generic;
using System.Linq;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Models;
using SpireHost.Driver;
using SpireHost.Obs.Encoding;

namespace SpireTeam;

internal sealed class SelectionOptions
{
    internal readonly CardSelectContext Context;
    private readonly List<CardModel>[]? members;

    internal SelectionOptions(CardSelectContext ctx, RunContext episode, ObsEncoder? encoder, int seat)
    {
        Context = ctx;
        // Bounds count individual cards, even when several share one model option.
        ctx.InstanceCount = ctx.Options.Count;
        ctx.MinSelect = Math.Min(ctx.RawMin, ctx.InstanceCount);
        ctx.MaxSelect = Math.Min(ctx.RawMax, ctx.InstanceCount);
        ctx.CanSkip = ctx.RawMin == 0;

        // Never reveal draw order, including when the encoder is unavailable.
        if (ctx.Pile == PileType.Draw)
            ctx.Options = ctx.Options.OrderBy(c => c.Id.Entry, StringComparer.Ordinal)
                .ThenBy(c => c.CurrentUpgradeLevel).ToArray();

        if (ctx.Kind is CardSelectKind.ChooseACard or CardSelectKind.HandUpgrade)
        {
            ctx.PromptTable = "gameplay_ui";
            ctx.PromptKey = ctx.Kind == CardSelectKind.ChooseACard
                ? "CHOOSE_CARD_HEADER" : "CHOOSE_CARD_UPGRADE_HEADER";
        }
        if (encoder != null && ctx.Kind is (CardSelectKind.CombatPile or CardSelectKind.DeckUpgrade
            or CardSelectKind.DeckTransform or CardSelectKind.DeckEnchant or CardSelectKind.DeckRemoval
            or CardSelectKind.DeckGeneric))
        {
            var options = new List<CardModel>();
            var counts = new List<int>();
            members = encoder.SelectionClasses(episode, ctx.Options, ctx.Pile ?? PileType.None, seat,
                ctx.Prefs?.UnpoweredPreviews == true, options, counts);
            ctx.Options = options;
            ctx.Merged = members != null;
            if (ctx.Merged) ctx.OptionCounts = counts;
        }
        ctx.OptionPicked = new int[ctx.Options.Count];
    }

    internal bool Available(int i) => Context.OptionPicked[i] < (Context.OptionCounts?[i] ?? 1);

    internal Decision Decision(int seat)
    {
        var ctx = Context;
        var d = new Decision(DecisionKind.CardSelect, null, seat, (int)ctx.Kind, ctx);
        for (int i = 0; i < ctx.Options.Count; i++)
            if (Available(i)) d.Add(Verb.SelectCard, seat, GameRef.OfCard(ctx.Options[i], i));
        if (ctx.Picked.Count >= ctx.MinSelect)
            d.Add(ctx.Picked.Count == 0 ? Verb.Skip : Verb.ConfirmSelection, seat);
        return d;
    }

    internal void Pick(int i)
    {
        var ctx = Context;
        ctx.Picked.Add(members == null ? ctx.Options[i] : members[i][ctx.OptionPicked[i]]);
        ctx.PickedOrdinals.Add(i);
        ctx.OptionPicked[i]++;
    }
}
