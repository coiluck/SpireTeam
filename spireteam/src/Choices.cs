using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game;
using MegaCrit.Sts2.Core.Rewards;

namespace SpireTeam;

internal sealed partial class Team
{
    // Capture the public options at the actual async selection boundary. A human can have a
    // simultaneous prompt, so never install a global selector or assume the latest screen is ours.
    private sealed record Prompt(string Kind, object? Owner, object[] Args)
    {
        internal SpireHost.Driver.CardSelectContext? Selection;
    }
    private static readonly AsyncLocal<Prompt?> pending = new();
    private readonly Queue<(uint id, Prompt prompt)> answers = new();
    private readonly Dictionary<uint, Prompt> prompts = new();

    [HarmonyPatch]
    private static class PromptScope
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            foreach (var method in typeof(CardSelectCmd).GetMethods(BindingFlags.Public | BindingFlags.Static))
                if (method.Name.StartsWith("From") && typeof(Task).IsAssignableFrom(method.ReturnType)) yield return method;
            yield return AccessTools.Method(typeof(RelicSelectCmd), nameof(RelicSelectCmd.FromChooseARelicScreen));
            yield return AccessTools.Method(typeof(CardReward), "OnSelect");
            yield return AccessTools.Method(typeof(MendRestSiteOption), nameof(MendRestSiteOption.OnSelect));
        }

        static void Prefix(MethodBase __originalMethod, object? __instance, object[] __args, out Prompt? __state)
        {
            __state = pending.Value;
            if (!Running) return;
            var name = (__state?.Kind, __originalMethod.Name) switch
            {
                ("FromHandForDiscard", "FromHand") => "FromHandForDiscard",
                ("FromDeckForRemoval", "FromDeckGeneric") => "FromDeckForRemoval",
                _ => __originalMethod.Name
            };
            pending.Value = new(name, __instance, __args);
        }
        static void Finalizer(Prompt? __state) => pending.Value = __state;
    }

    [HarmonyPatch(typeof(PlayerChoiceSynchronizer), nameof(PlayerChoiceSynchronizer.ReserveChoiceId))]
    private static class Remember
    {
        static void Postfix(Player player, uint __result)
        {
            if (Current(player.NetId) is { } team && pending.Value is { } prompt)
                team.prompts[__result] = prompt;
        }
    }

    [HarmonyPatch(typeof(PlayerChoiceSynchronizer), nameof(PlayerChoiceSynchronizer.WaitForRemoteChoice))]
    private static class Answer
    {
        static void Postfix(Player player, uint choiceId)
        {
            if (Current(player.NetId) is not { } team) return;
            team.prompts.Remove(choiceId, out var prompt);
            prompt ??= pending.Value;
            if (prompt == null)
            {
                Entry.Info($"Unidentified prompt {choiceId} player={player.NetId} " +
                    $"room={team.Run.CurrentRoom?.GetType().FullName} model={team.Run.CurrentRoom?.ModelId}");
                return;
            }
            team.answers.Enqueue((choiceId, prompt));
        }
    }

    private bool DrainChoices()
    {
        if (!answers.TryPeek(out var next)) return false;
        PlayerChoiceResult? choice;
        if (next.prompt.Owner is CardReward reward)
        {
            if (!Offer(reward, out var index)) return true;
            RecordOffer(reward, index);
            choice = PlayerChoiceResult.FromIndex(index);
        }
        else choice = Select(next.prompt);
        if (choice == null) return true;
        answers.Dequeue();
        Entry.Info($"Choice {next.id} {next.prompt.Owner?.GetType().Name ?? next.prompt.Kind}: {choice}");
        Send(new PlayerChoiceMessage { choiceId = next.id, result = choice.ToNetData() });
        nextThink = Godot.Time.GetTicksMsec() + 350;
        return true;
    }

    internal static int CardRank(CardModel card)
    {
        var rank = card.Rarity switch { CardRarity.Rare => 60, CardRarity.Uncommon => 42, CardRarity.Common => 30,
            CardRarity.Ancient => 68, CardRarity.Basic => 14, CardRarity.Curse => -90, CardRarity.Status => -75, _ => 21 };
        if (card.Id.Entry.StartsWith("STRIKE_")) rank -= 5;
        if (card.Id.Entry is "BASH" or "NEUTRALIZE" or "ZAP" or "UNLEASH" or "DEBRIS") rank += 23;
        if (card.Type == CardType.Power) rank += 6;
        if (card.TargetType == TargetType.AnyAlly) rank += 7;
        return rank + card.CurrentUpgradeLevel * 8;
    }

    private PlayerChoiceResult? Select(Prompt prompt)
    {
        var args = prompt.Args;
        if (prompt.Owner is MendRestSiteOption)
        {
            var ally = Run.Players.Where(p => p != Bot).OrderBy(p => (double)p.Creature.CurrentHp / p.Creature.MaxHp).First();
            Note(T("治疗队友  ", "Mend  ") + Caption.PlayerName(ally));
            return PlayerChoiceResult.FromPlayerId(ally.NetId);
        }
        if (prompt.Kind == "FromChooseARelicScreen")
        {
            var items = args.OfType<IReadOnlyList<RelicModel>>().First();
            int best = Enumerable.Range(0, items.Count).OrderByDescending(i => RelicScore(items[i]) - PickCost(items[i])).FirstOrDefault(-1);
            if (best >= 0) Note(T("选取遗物  ", "Pick relic  ") + Title(items[best]));
            return PlayerChoiceResult.FromIndex(best);
        }
        if (prompt.Kind == "FromChooseABundleScreen")
        {
            var packs = args.OfType<IReadOnlyList<IReadOnlyList<CardModel>>>().First();
            int best = Enumerable.Range(0, packs.Count).OrderByDescending(i => packs[i].Sum(c => CardRank(c) - PickCost(c))).FirstOrDefault(-1);
            if (best >= 0) Note(T("选取卡包  ", "Choose bundle  ") + string.Join(" / ", packs[best].Select(c => Title(c))));
            return PlayerChoiceResult.FromIndex(best);
        }
        return ChooseCards(prompt);
    }
}
