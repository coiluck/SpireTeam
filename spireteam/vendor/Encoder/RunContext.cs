using System;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Rooms;

namespace SpireHost.Driver;

// SpireTeam adapter for the public state of one seat in a live multiplayer run.

/// <summary>Public win history (obs O3, GLOBAL 44-48): the host counts CombatManager.CombatWon; see SpireAdvisor.Game.WinHistory.</summary>
public sealed class EpisodeCounters
{
    public long CombatsWon;
    public int ElitesWon;
    public int BossesWon;
    public int LastWonRoomType = -1;
    public int LastWonTotalFloor = -1;
}

public sealed class RunContext
{
    public RunContext(RunState run, EpisodeCounters counters)
    {
        Run = run;
        Counters = counters;
    }

    public RunState Run { get; }

    public RunManager RunManager => RunManager.Instance;

    public EpisodeCounters Counters { get; }

    /// <summary>Public draw-pile position knowledge maintained by read-only Harmony hooks (DrawKnowledgeTracker).</summary>
    public DrawPileKnowledge DrawKnowledge { get; } = new DrawPileKnowledge();

    public bool IntentPerformed(Creature enemy) => false;

    /// <summary>Single seat: the local potion popup's view (RunContext.IsPotionQueued without a multi-seat run).</summary>
    public bool IsPotionQueued(PotionModel potion) => potion.IsQueued;

    // Suppress teammates' vote status as well as their destination during independent votes.
    internal bool HideRouteVotes { get; set; }

    public DecisionKind SeatScreen(int seat)
    {
        if (!HideRouteVotes && RunManager.MapSelectionSynchronizer.GetVote(Run.Players[seat]) != null) return DecisionKind.Map;
        return Run.CurrentRoom switch
        {
            CombatRoom => MegaCrit.Sts2.Core.Combat.CombatManager.Instance.IsInProgress ? DecisionKind.Combat : DecisionKind.Reward,
            EventRoom => DecisionKind.Event,
            RestSiteRoom => DecisionKind.Rest,
            TreasureRoom => DecisionKind.Treasure,
            MerchantRoom => DecisionKind.Shop,
            _ => DecisionKind.Map
        };
    }

    public int SeatStatusBits(int seat)
    {
        var flags = SeatStatus.None;
        if (!HideRouteVotes && RunManager.MapSelectionSynchronizer.GetVote(Run.Players[seat]) != null)
            flags |= SeatStatus.Proceeded | SeatStatus.VotedMap;
        var ready = RunManager.ActChangeSynchronizer._readyPlayers;
        if (seat < ready.Count && ready[seat]) flags |= SeatStatus.ActReady;
        return (int)flags;
    }
}
