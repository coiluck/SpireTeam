using System;
using System.Linq;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;
using MegaCrit.Sts2.Core.Runs;
using SpireHost.Driver;

namespace SpireMate;

// External test driver only. Observe actual model calls and submissions.
// Never replace the policy or pick an action for a bot.
internal static class TimingProbe
{
    private static string? Scenario => CommandLineHelper.GetValue("scenario");
    internal static RunModel Model => CommandLineHelper.GetValue("mate-model") == "universal" ? RunModel.Universal : RunModel.Classic;
    internal static string ModelName => Model == RunModel.Universal ? "Universal" : "SpireNet";
    internal static CombatTiming Mode(ulong id) => CommandLineHelper.GetValue("mate-timing") switch
    {
        "after" => CombatTiming.AfterHumans,
        "mixed" or "lateSmart" when id == Lobby.BotId => CombatTiming.AfterHumans,
        "lateSmart" => CombatTiming.Smart,
        "smart" => CombatTiming.Smart,
        "varied" when id == Lobby.BotId => CombatTiming.Smart,
        "varied" when id == Lobby.BotId + 1 => CombatTiming.AfterHumans,
        _ => CombatTiming.Immediate
    };

    internal static void Select(OptionButton button, CombatTiming timing)
    {
        int index = (int)timing;
        button.Select(index);
        button.EmitSignal(OptionButton.SignalName.ItemSelected, index);
    }

    internal static void CheckPicker(NCharacterSelectScreen screen, int i)
    {
        var picker = (OptionButton)screen.FindChild("MateTiming" + (i + 1), true, false);
        ulong id = Lobby.BotId + (ulong)i;
        if (!picker.IsVisibleInTree() || picker.Selected != (int)Mode(id) || Journal.TimingFor(id) != Mode(id)
            || !new Rect2(Vector2.Zero, screen.GetViewportRect().Size).Encloses(picker.GetGlobalRect()))
            throw new Exception("Timing selector lost on roster rebuild: " + id);
        Entry.Info($"LAB picker {id} {picker.Text} rect={picker.GetGlobalRect()}");
    }

    internal static void Snapshot(RunState run)
    {
        Entry.Info($"LAB run model={Journal.Model}");
        if (Journal.Model != Model) throw new Exception("Model differs from the expected run model");
        foreach (var p in run.Players.Where(p => Lobby.IsBot(p.NetId)))
            Entry.Info($"LAB timing {p.NetId} mode={Journal.TimingFor(p.NetId)}");
    }

    private static string? previous;
    internal static void ReadStatus(NRun root)
    {
        var label = (Label)root.FindChild("MateTurnStatus", true, false);
        if (!label.IsVisibleInTree() || label.Text == previous) return;
        var status = (Label)root.FindChild("MateModelStatus", true, false);
        if (!status.Text.Contains(ModelName)) throw new Exception("Wrong model in inspector: " + status.Text);
        previous = label.Text;
        Entry.Info("LAB timing status " + previous);
    }

    private static bool played, undoSent, resumed, given;
    private static ulong holdUntil, resumeUntil, giftUntil;

    // Hold the last simulated human with an empty queue. After the first AI
    // play, have the host undo, pause again, then end via the normal queue.
    internal static bool HoldOrUndo(Player me, CombatManager cm, RunManager rm, ulong now)
    {
        if (Scenario == "relay" && me.PlayerCombatState?.TurnNumber == 1)
            return !cm.IsPlayerReadyToEndTurn(cm.DebugOnlyGetState()!.Players.Single(p => p.NetId == Lobby.BotId + 1));
        if (Scenario is not ("timing" or "retake")) return false;
        var humans = cm.DebugOnlyGetState()!.Players.Where(p => !Lobby.IsBot(p.NetId));
        if (Scenario == "timing" && me.NetId == humans.Max(p => p.NetId))
        {
            if (holdUntil == 0) holdUntil = now + 4200;
            if (now < holdUntil) return true;
        }
        if (me.NetId != 1 || !played) return false;
        if (!undoSent && cm.IsPlayerReadyToEndTurn(me))
        {
            undoSent = true;
            rm.ActionQueueSynchronizer.RequestEnqueue(new UndoEndPlayerTurnAction(me, me.PlayerCombatState!.TurnNumber));
            return true;
        }
        if (undoSent && !resumed && !cm.IsPlayerReadyToEndTurn(me))
        {
            resumed = true;
            resumeUntil = now + 1700;
            Entry.Info("LAB human resumed");
        }
        return now < resumeUntil;
    }

    private static void Observe(Player bot, string action)
    {
        if (SmartProbe.Enabled) SmartProbe.Observe(bot, action);
        if (Scenario == "retake" && action == nameof(PlayCardAction)) played = true;
        if (Scenario is not ("timing" or "tutor")) return;
        var cm = CombatManager.Instance;
        int pending = cm.DebugOnlyGetState()!.Players.Count(p => !Lobby.IsBot(p.NetId) && p.Creature.IsAlive
            && cm.IsPartOfPlayerTurn(p) && !cm.IsPlayerReadyToEndTurn(p));
        Entry.Info($"LAB gate {bot.NetId} pending={pending} {action}");
        if (action == nameof(PlayCardAction) && Mode(bot.NetId) == CombatTiming.AfterHumans) played = true;
    }

    [HarmonyPatch(typeof(Team), "Submit")]
    private static class Submissions
    {
        static void Prefix(Team __instance, GameAction action)
        {
            if (action is PlayCardAction or UsePotionAction or DiscardPotionGameAction or EndPlayerTurnAction)
                Observe(__instance.Bot, action.GetType().Name);
        }
    }

    [HarmonyPatch(typeof(Policy), "TryChoose")]
    private static class Inference
    {
        static void Prefix(Decision decision)
        {
            if ((SmartProbe.Enabled || Scenario is "timing" or "tutor") && decision.Kind == DecisionKind.Combat)
                Observe(RunManager.Instance.DebugOnlyGetState()!.Players[decision.ActingSeat], "policy");
        }
    }

    // Joint scoring happens before a human wait. A seat's decision becomes
    // executable only after masking and matching the chosen personal row.
    [HarmonyPatch(typeof(Team), "ExecuteSeat")]
    private static class JointPick
    {
        static void Prefix(Team __instance, int row)
        {
            if (Model == RunModel.Universal && row >= 0) Observe(__instance.Bot, "policy");
        }
    }

    [HarmonyPatch(typeof(Policy), "TryScores")]
    private static class Scores
    {
        static void Postfix(Decision decision, bool __result, float[]? scores)
        {
            if (!__result || scores == null || !SmartProbe.Enabled) return;
            int index = Array.IndexOf(scores, scores.Max());
            var cm = CombatManager.Instance;
            var state = cm.DebugOnlyGetState()!;
            var pick = decision.Actions[index];
            Entry.Info($"LAB joint at={Time.GetTicksMsec()} humanPlays={SmartClock.HumanPlays(cm, state)} " +
                $"actors={decision.SeatMask} first={pick.Verb} human={!Lobby.IsBot(state.Players[pick.Seat].NetId)}");
        }
    }

    [HarmonyPatch(typeof(Journal), nameof(Journal.ReportWait))]
    private static class Waits
    {
        static void Prefix(Team t, SmartWait reason)
        {
            if (SmartProbe.Enabled && Journal.WaitingFor(t.Bot.NetId) != reason)
                Entry.Info($"LAB wait {t.Bot.NetId} {reason} at={Time.GetTicksMsec()}");
        }
    }

    // In relay the first AI is the donor. All other scenarios use the
    // scripted host. Cards, costs and targets still follow vanilla rules.
    [HarmonyPatch(typeof(Player), "PopulateStartingDeck")]
    private static class Donor
    {
        static bool Prefix(Player __instance)
        {
            bool relay = Scenario == "relay";
            if (relay ? __instance.NetId != Lobby.BotId :
                __instance.NetId != 1 || Scenario is not ("gift" or "energy" or "closing" or "tutor")) return true;
            CardModel model = Scenario switch
            {
                "gift" or "closing" => ModelDb.Card<BladeSymphony>(),
                "tutor" => ModelDb.Card<Tutor>(),
                _ => ModelDb.Card<BelieveInYou>()
            };
            for (int i = 0; i < 5; i++)
            {
                // A scripted donor waiting for an ended recipient cannot also
                // advertise an unresolved damage boost in the public deck.
                CardModel filler = Mode(Lobby.BotId) == CombatTiming.Smart && Scenario != "tutor" ?
                    ModelDb.Card<StrikeIronclad>() : ModelDb.Card<Thunderclap>();
                var card = (i < (relay ? 4 : 1) ? model : filler).ToMutable();
                card.FloorAddedToDeck = 1;
                __instance.Deck.AddInternal(card, -1);
            }
            return false;
        }
    }

    internal static bool Give(Player me, CombatManager cm, RunManager rm, CombatState state, ulong now)
    {
        if (me.NetId != 1 || Scenario is not ("gift" or "energy" or "closing" or "tutor")) return false;
        if (given) return now < giftUntil;
        if (Scenario == "tutor" && Mode(Lobby.BotId) == CombatTiming.Smart)
        {
            if (holdUntil == 0) holdUntil = now + 2500;
            if (now < holdUntil) return true;
        }
        var bot = state.Players.Single(p => p.NetId == Lobby.BotId);
        bool ended = cm.IsPlayerReadyToEndTurn(bot);
        if (!ended && Scenario != "tutor") return true;
        var target = Scenario is "energy" or "tutor" ? bot.Creature : null;
        var card = me.PlayerCombatState!.Hand.Cards.First(c => (c is BladeSymphony or BelieveInYou or Tutor)
            && c.CanPlay() && c.IsValidTarget(target));
        given = true;
        giftUntil = now + 1200;
        Entry.Info($"LAB gift {card.Id.Entry} recipientEnded={ended}");
        rm.ActionQueueSynchronizer.RequestEnqueue(new PlayCardAction(card, target));
        if (Scenario == "closing")
            rm.ActionQueueSynchronizer.RequestEnqueue(new EndPlayerTurnAction(me, me.PlayerCombatState!.TurnNumber));
        return true;
    }
}
