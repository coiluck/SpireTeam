using System.Linq;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Potions;
using MegaCrit.Sts2.Core.Runs;

namespace SpireTeam;

// Test-only scripted human and starting decks. The AI still uses the packaged
// policy and ordinary queue. Guests supply the boost in new network games.
internal static class SmartProbe
{
    private static string? Scenario => CommandLineHelper.GetValue("scenario");
    internal static bool Enabled => Scenario is "boost" or "vuln" or "combo" or "miss" or "plain" or "priority" or "lateboost" or "retake" or "wait" or "replan";
    private static ulong Donor => Scenario is "lateboost" or "retake" ? 1UL : CommandLineHelper.GetValue("humans") switch
    {
        "2" => 1001, "3" => 1002, _ => 1
    };

    // A repeatable late boost requires an AI that voluntarily kept an
    // attack. Reuse the stable "rooms" fixture at floor 6 with a human
    // potion. No changes to the source save or to the bot's inventory.
    [HarmonyPatch(typeof(Player), nameof(Player.FromSerializable))]
    private static class SupplyPotion
    {
        static void Postfix(Player __result)
        {
            if (Scenario == "lateboost" && __result.NetId == Donor &&
                !__result.Potions.Any(p => p is VulnerablePotion))
                __result.AddPotionInternal(ModelDb.Potion<VulnerablePotion>().ToMutable());
        }
    }

    [HarmonyPatch(typeof(Player), "PopulateStartingDeck")]
    private static class Deck
    {
        static bool Prefix(Player __instance)
        {
            if (!Enabled || Scenario == "lateboost") return true;
            var id = __instance.NetId;
            for (int i = 0; i < 5; i++)
            {
                CardModel model = ModelDb.Card<StrikeIronclad>();
                if (id == Donor && i == 0 && Scenario != "plain")
                    model = Scenario == "vuln" ? ModelDb.Card<Bash>() : ModelDb.Card<Flanking>();
                if (id == Donor && i == 1 && Scenario == "combo") model = ModelDb.Card<BeamCell>();
                if (Lobby.IsBot(id) && Scenario == "priority" && i == 0)
                    model = id == Lobby.BotId ? ModelDb.Card<Bash>() : ModelDb.Card<Knockdown>();
                var card = model.ToMutable();
                card.FloorAddedToDeck = 1;
                __instance.Deck.AddInternal(card, -1);
            }
            return false;
        }
    }

    private static ulong until;
    private static int step;

    internal static bool Act(Player me, RunManager rm, CombatState state, ulong now)
    {
        if (!Enabled) return false;
        if (Scenario == "plain")
            // Same board for both modes, with no racing human inputs in any round.
            return state.Players.Any(p => Lobby.IsBot(p.NetId) && p.Creature.IsAlive &&
                !CombatManager.Instance.IsPlayerReadyToEndTurn(p));
        if (Scenario == "lateboost")
        {
            if (me.NetId != Donor || me.PlayerCombatState!.TurnNumber != 4) return false;
            if (step > 0) return now < until;
            if (me.PlayerCombatState.Energy > 0) return false;
            if (until == 0) until = now + 6500;
            var bot = state.Players.Single(p => p.NetId == Lobby.BotId);
            if (!CombatManager.Instance.IsPlayerReadyToEndTurn(bot)) return now < until;
            var potion = me.Potions.Single(p => p is VulnerablePotion);
            step = 1;
            until = now + 2500;
            Entry.Info($"LAB late potion energy={bot.PlayerCombatState?.Energy} hand={bot.PlayerCombatState?.Hand.Cards.Count}");
            rm.ActionQueueSynchronizer.RequestEnqueue(new UsePotionAction(potion, state.Enemies.First(e => e.IsHittable), true));
            return true;
        }
        if (me.PlayerCombatState!.TurnNumber != 1) return false;
        if (Scenario == "wait")
        {
            if (until == 0) until = now + 7900;
            return now < until;
        }
        if (until == 0) until = now + 3400;
        if (me.NetId != Donor) return now < until + 4400; // Unrelated human remains active.
        if (now < until) return true;
        if (step >= 2) return false;
        if (Scenario == "miss" || (Scenario == "retake" && step == 0))
        {
            step = Scenario == "retake" ? 1 : 2;
            Entry.Info("LAB skip boost and end");
            rm.ActionQueueSynchronizer.RequestEnqueue(new EndPlayerTurnAction(me, me.PlayerCombatState.TurnNumber));
            return true;
        }
        bool weaker = Scenario == "combo" && step == 0;
        var target = state.Enemies.First(e => e.IsHittable);
        var card = me.PlayerCombatState.Hand.Cards.First(c =>
            (weaker ? c is BeamCell : Scenario == "vuln" ? c is Bash : c is Flanking) &&
            c.CanPlay() && c.IsValidTarget(target));
        step = weaker ? 1 : 2;
        until = now + (weaker ? 1800UL : Scenario == "replan" ? 7400UL : 3500UL);
        Entry.Info($"LAB human boost {card.Id.Entry} source={me.NetId}");
        rm.ActionQueueSynchronizer.RequestEnqueue(new PlayCardAction(card, target));
        return true;
    }

    internal static void Observe(Player bot, string action)
    {
        if (bot.PlayerCombatState?.TurnNumber != (Scenario == "lateboost" ? 4 : 1)) return;
        var cm = CombatManager.Instance;
        var state = cm.DebugOnlyGetState()!;
        var donor = state.Players.Single(p => p.NetId == Donor);
        int pending = state.Players.Count(p => !Lobby.IsBot(p.NetId) && !cm.IsPlayerReadyToEndTurn(p));
        var powers = state.Enemies.Where(e => e.IsHittable).SelectMany(e => e.Powers).ToList();
        bool flank = powers.Any(p => p.Id.Entry == "FLANKING_POWER" && p.Applier == donor.Creature);
        bool vuln = powers.Any(p => p.Id.Entry == "VULNERABLE_POWER");
        Entry.Info($"LAB smart {bot.NetId} {action} donorEnded={cm.IsPlayerReadyToEndTurn(donor)} " +
            $"pending={pending} flank={flank} vuln={vuln}");
    }
}
