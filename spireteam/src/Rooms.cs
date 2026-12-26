using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using HarmonyLib;
using SpireHost.Driver;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.TreasureRelicPicking;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Screens.TreasureRoomRelic;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game.Sync;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Rewards;

namespace SpireTeam;

internal sealed partial class Team
{
    private AbstractRoom? room;
    private readonly HashSet<Reward> attempted = new();
    private readonly Dictionary<Reward, Task> selecting = new();

    [HarmonyPatch(typeof(Reward), nameof(Reward.SelectUnsynchronized))]
    private static class Selection
    {
        static void Postfix(Reward __instance, Task<bool> __result)
        {
            if (Current(__instance.Player.NetId) is { } team)
                team.selecting[__instance] = __result;
        }
    }

    private ulong eventAt;
    private CombatRoom? rewardRoom;
    private Task? rewardCompletion;

    // Map voting can open while the last monster is still animating. Even a zero-item
    // combat reward has its own Offer task. Observe the current seat's exact task,
    // including restored fights, instead of guessing when rewards should have appeared.
    [HarmonyPatch(typeof(RewardsSet), nameof(RewardsSet.Offer))]
    private static class CombatRewards
    {
        static void Postfix(RewardsSet __instance, Task __result)
        {
            if (__instance.Room is not CombatRoom fight || Current(__instance.Player.NetId) is not { } team) return;
            team.rewardRoom = fight;
            team.rewardCompletion = __result;
        }
    }
    private TreasureRoom? opened;
    private ulong waitRewardUntil;

    private void Decide(ulong now)
    {
        if (Run.CurrentRoom != room)
        {
            room = Run.CurrentRoom;
            if (room != null) Journal.Checkpoint();
            eventProgress = null;
            routeReadySince = null;
            attempted.Clear();
            selecting.Clear();
            extra.Clear();
            tried.Clear();
            eventAt = now + 550;
            Entry.Info($"Floor {Run.TotalFloor}: {room?.GetType().Name}");
        }
        if (CombatManager.Instance.IsInProgress) { Combat(now); return; }
        endedTurn = null;
        if (timing == CombatTiming.Smart) Journal.ReportWait(this, SmartWait.None);
        if (Rewards()) return;
        if (now < eventAt || room == null || answers.Count > 0) return;
        if (room is CombatRoom fight)
        {
            if (!fight.IsPreFinished) return;
            if (fight.Encounter.ShouldGiveRewards && (rewardRoom != fight || rewardCompletion?.IsCompleted != true))
                return;
        }

        var acts = Manager.ActChangeSynchronizer;
        if (acts._readyPlayers.Count == Run.Players.Count &&
            acts._readyPlayers[Run.GetPlayerSlotIndex(Human)] && !acts._readyPlayers[Seat])
        {
            Note(T("已准备进入下一幕", "Ready for next act"));
            Submit(new VoteToMoveToNextActAction(Bot, Run.CurrentActIndex));
            return;
        }
        if (room is EventRoom && Event(now)) return;
        if (room is TreasureRoom && Treasure()) return;
        if (room is RestSiteRoom && Rest()) return;
        if (room is MerchantRoom && Shop()) return;

        VoteForRoute(now);
    }

    // Personal events have no ballot. Snapshot the local button before it can
    // clear the page synchronously, and remember it only after a successful call.
    [HarmonyPatch(typeof(EventSynchronizer), nameof(EventSynchronizer.ChooseLocalOption))]
    private static class HostEventChoice
    {
        static void Prefix(EventSynchronizer __instance, int index, out HostPick? __state)
        {
            __state = null;
            if (active.Length == 0 || __instance != Manager.EventSynchronizer || __instance.IsShared) return;
            try { __state = CaptureHostPick(__instance.GetLocalEvent(), index); }
            catch (Exception e) { Entry.Error(e); }
        }

        static void Postfix(HostPick? __state)
        {
            if (__state != null) RememberHostPick(__state);
        }
    }

    [HarmonyPatch(typeof(EventSynchronizer), "ChooseOptionForSharedEvent")]
    private static class SharedEventResult
    {
        static void Prefix(EventSynchronizer __instance, uint optionIndex)
        {
            if (active.Length == 0 || __instance != Manager.EventSynchronizer) return;
            foreach (var team in active)
            {
                try { team.RecordSharedResult(optionIndex); }
                catch (Exception e) { Entry.Error(e); }
            }
        }
    }

    private bool IsChoosingRewards(Player player)
    {
        var rewards = Manager.RewardsSetSynchronizer;
        if (rewards.GetRewardStateForPlayer(player).rewardsStack.Count == 0) return false;

        // Players can leave rewards behind by advancing to the next act or voting on the map.
        var acts = Manager.ActChangeSynchronizer;
        if (acts._readyPlayers[Run.GetPlayerSlotIndex(player)]) return false;

        var map = Manager.MapSelectionSynchronizer;
        return map._acceptingVotesFromSource != Run.MapLocation ||
               map.GetVote(player)?.mapGenerationCount != map.MapGenerationCount;
    }

    private bool Rewards()
    {
        var stack = Manager.RewardsSetSynchronizer.GetRewardStateForPlayer(Bot).rewardsStack;
        if (stack.Count == 0) return false;
        var set = stack[^1].set;
        if (Godot.Time.GetTicksMsec() < waitRewardUntil ||
            set.Rewards.Any(reward => selecting.TryGetValue(reward, out var t) && !t.IsCompleted)) return true;
        var index = set.Rewards.FindIndex(r => !r.SuccessfullySelected && !attempted.Contains(r) &&
            !(r is RelicReward rr && PickCost(rr.Relic) == PickRule.Ban));
        if (index < 0)
        {
            Send(new RewardSetSkippedMessage { setId = set.Id, location = Location });
            return true;
        }
        var reward = set.Rewards[index];
        if (reward is CardReward && Humans.Any(IsChoosingRewards)) return true;
        attempted.Add(reward);
        waitRewardUntil = Godot.Time.GetTicksMsec() + 500;
        Entry.Info($"Reward {reward.GetType().Name}");
        if (reward is GoldReward gold) Note(T($"领取 {gold.Amount} 金币", $"Collect {gold.Amount} gold"));
        if (reward is RelicReward relic) Note(T("领取遗物  ", "Claim relic  ") + Title(relic.Relic));
        if (reward is PotionReward potion)
            Note((Bot.HasOpenPotionSlots ? T("领取药水  ", "Take potion  ") : T("药水栏已满，跳过  ", "Belt full, skip  ")) + Title(potion.Potion));
        Send(new RewardSelectedMessage { setId = set.Id, rewardIndex = index, location = Location });
        return true;
    }

    private bool Treasure()
    {
        if (room is TreasureRoom chest && opened != chest)
        {
            opened = chest;
            Send(new MegaCrit.Sts2.Core.Multiplayer.Messages.Game.TreasureChestOpenedMessage { Location = Location });
            return true;
        }
        var sync = Manager.TreasureRoomRelicSynchronizer;
        if (sync.CurrentRelics is not { Count: > 0 } relics)
        {
            if (NRun.Instance?.TreasureRoom?._relicCollection?.RelicPickingFinished().IsCompleted == false)
                return true;
            if (pendingAward != null)
            {
                Note(pendingAward);
                pendingAward = null;
            }
            return false;
        }
        int round = sync._currentRound;
        if (sync.GetPlayerVote(Bot).voteReceived || VotedIn(round)) return true;
        // Humans pick first. Leave their relics alone, and those of AI seats whose
        // vote may still be queued.
        if (Humans.Any(p => !sync.GetPlayerVote(p).voteReceived)) return true;
        var taken = Humans.Select(p => sync.GetPlayerVote(p).index).ToHashSet();
        foreach (var mate in active)
            if (mate != this && mate.VotedIn(round) && mate.wanted != null)
                taken.Add(relics.ToList().IndexOf(mate.wanted));
        var free = Enumerable.Range(0, relics.Count).Where(i => !taken.Contains(i)).ToArray();
        var ctx = new TreasureContext { Room = (TreasureRoom)room!, Relics = relics };
        var d = new Decision(DecisionKind.Treasure, null, Seat, (int)TreasurePhase.Relic, ctx);
        foreach (int i in free)
            d.Add(Verb.ChooseOption, Seat, GameRef.OfTreasureRelic(relics[i], i));
        LegalAction? pick = null;
        if (free.Length > 1 && !Query(d, out pick)) return true;
        int? index = free.All(i => PickCost(relics[i]) == PickRule.Ban) ? null :
            pick?.Source.Index ?? free.OrderByDescending(i => RelicScore(relics[i]) - PickCost(relics[i])).First();
        wanted = index is { } chosen ? relics[chosen] : null;
        votedChest = room;
        votedRound = round;
        Entry.Info($"Treasure vote player={Bot.NetId} index={index} wants={wanted?.Id.Entry} round={round}");
        Note(wanted == null ? T("没有剩余遗物，放弃选择", "No relic left, pass") : T("宝箱首选  ", "Chest vote  ") + Title(wanted));
        Submit(new PickRelicAction(Bot, index, round));
        return true;
    }

    private bool VotedIn(int round) => votedChest == room && votedRound == round;
    private AbstractRoom? votedChest;
    private int votedRound;
    private RelicModel? wanted;
    // The vanilla result is known before the fight animation. Don't spoil the roll.
    private string? pendingAward;

    private int RelicScore(RelicModel relic)
    {
        var cards = Bot.Deck.Cards;
        int attacks = cards.Count(c => c.Type == CardType.Attack);
        bool hurt = Bot.Creature.CurrentHp * 2 < Bot.Creature.MaxHp;
        int score = relic.Rarity.ToString() switch { "Rare" => 36, "Uncommon" => 30, _ => 24 };
        return score + (relic.Id.Entry switch
        {
            "MEAT_ON_THE_BONE" or "BLOOD_VIAL" or "PANTOGRAPH" => hurt ? 25 : 5,
            "SHURIKEN" or "KUNAI" or "ORNAMENTAL_FAN" or "NUNCHAKU" => Math.Min(20, 2 * attacks),
            "LETTER_OPENER" => Math.Min(20, 2 * cards.Count(c => c.Type == CardType.Skill)),
            "MUMMIFIED_HAND" or "BIRD_FACED_URN" => Math.Min(23, 6 * cards.Count(c => c.Type == CardType.Power)),
            "BAG_OF_PREPARATION" or "ANCHOR" or "VAJRA" => 12,
            "POTION_BELT" => Bot.HasOpenPotionSlots ? 0 : 14,
            _ => 0
        });
    }

    [HarmonyPatch(typeof(NTreasureRoomRelicCollection), "OnRelicsAwarded")]
    private static class Awards
    {
        static void Prefix(List<RelicPickingResult> results)
        {
            foreach (var t in Controlled())
            {
                if (t.Run.CurrentRoom is not TreasureRoom) continue;
                var award = results.FirstOrDefault(r => r.player == t.Bot);
                if (award != null)
                {
                    Entry.Info($"Treasure result player={t.Bot.NetId} type={award.type} wanted={t.wanted?.Id.Entry} actual={award.relic.Id.Entry}");
                    var label = award.type switch
                    {
                        RelicPickingResultType.ConsolationPrize => T($"未抢到{Title(t.wanted)}，改获  ", $"Lost {Title(t.wanted)}, received  "),
                        RelicPickingResultType.FoughtOver => T("争夺成功  ", "Won the roll  "),
                        _ => T("获得遗物  ", "Received  ")
                    };
                    // Blitz chests award twice before the animation is over.
                    t.pendingAward = (t.pendingAward == null ? "" : t.pendingAward + " / ") + label + Title(award.relic);
                }
                else if (t.votedChest == t.Run.CurrentRoom && t.wanted != null)
                {
                    Entry.Info($"Treasure result player={t.Bot.NetId} type=NoRemainder wanted={t.wanted.Id.Entry}");
                    t.pendingAward = T($"未抢到{Title(t.wanted)}，没有剩余遗物", $"Lost {Title(t.wanted)}, no relics left");
                }
                else if (results.Count == 0) t.pendingAward = T("宝箱中没有遗物", "Empty chest");
            }
        }
    }
}
