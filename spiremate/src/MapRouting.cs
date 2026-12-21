using System;
using System.Linq;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Rooms;
using SpireHost.Driver;

namespace SpireMate;

internal sealed partial class Team
{
    private Task? pendingRouteVote;
    private ulong? routeReadySince;
    private int routeGeneration;
    private Player? lead;
    private object? leadBallot;

    // The game draws one ballot at random. Wait for every human, then copy one of
    // them at random, so AI seats never change the odds between disagreeing humans.
    // Keep the same human for the whole ballot and follow them if they change it.
    private Player? HumanToFollow(object ballot, Func<Player, bool> voted)
    {
        var humans = Humans.ToArray();
        if (humans.Length == 0 || !humans.All(voted)) return null;
        if (!ballot.Equals(leadBallot) || !humans.Contains(lead))
        {
            leadBallot = ballot;
            lead = humans[Random.Shared.Next(humans.Length)];
        }
        return lead;
    }

    // Called after this seat has dealt with its combat rewards, prompts and room actions.
    private void VoteForRoute(ulong now)
    {
        var sync = Manager.MapSelectionSynchronizer;
        var source = Run.MapLocation;
        if (generatingMap is { IsCompleted: false } || pendingRouteVote is { IsCompleted: false } ||
            sync._acceptingVotesFromSource != source) return;
        int generation = sync.MapGenerationCount;
        // The first room has one destination. A slower client can still be
        // constructing the act and cannot yet receive votes for room zero.
        if (room is MapRoom && Run.CurrentMapCoord == null && Host.ConnectedPeers.Any(peer =>
                Run.Players.Any(p => p.NetId == peer.peerId && sync.GetVote(p)?.mapGenerationCount != generation &&
                    Manager.InputSynchronizer.GetScreenType(p.NetId) != NetScreenType.Map))) return;
        var previous = sync.GetVote(Bot);
        MapVote vote;
        string label;
        MapPoint? point = null;
        string? reason = null;
        if (routeMode == VoteMode.Independent)
        {
            if (previous?.mapGenerationCount == generation || !CanVoteIndependently()) return;
            if (routeReadySince == null || routeGeneration != generation)
            {
                routeReadySince = now;
                routeGeneration = generation;
            }
            try { point = DecideRoute(now >= routeReadySince + DecisionTimeoutMs, out reason); }
            catch (System.Exception ex) { reason = "map-error-" + ex.GetType().Name; }
            if (point == null && reason == null) return;
        }
        if (point != null)
        {
            vote = new MapVote { coord = point.coord, mapGenerationCount = generation };
            label = T("自主投票", "Independent vote");
        }
        else
        {
            // A map mod may replace the outgoing connections with its own UI.
            // Copy only a live human ballot, never guess a coordinate or go back to start.
            if (HumanToFollow((source, generation), p => sync.GetVote(p)?.mapGenerationCount == generation) is not { } human ||
                sync.GetVote(human) is not { } humanVote || humanVote.Equals(previous)) return;
            vote = humanVote;
            label = reason == null ? T("跟随真人", "Follow players") :
                T("地图兼容 · 跟随真人", "Map compatibility · Follow players");
        }
        if ((uint)vote.coord.row > byte.MaxValue || (uint)vote.coord.col > byte.MaxValue ||
            Run.CurrentMapCoord == vote.coord ||
            source != Run.MapLocation || sync._acceptingVotesFromSource != source ||
            generation != sync.MapGenerationCount || generatingMap is { IsCompleted: false } ||
            room != Run.CurrentRoom || !sync.GetVote(Bot).Equals(previous)) return;
        var destination = Run.Map.GetPoint(vote.coord);
        if (destination == null || destination.coord != vote.coord) return;

        // GameAction can be queued for several ticks before GetVote reflects it.
        var action = new VoteForMapCoordAction(Bot, source, vote);
        Submit(action);
        pendingRouteVote = action.CompletionTask;
        routeReadySince = null;
        string name = RouteName(destination.PointType) + "  ";
        Note(label + "  ·  " + name + T($"第 {vote.coord.row + 1} 行 · 第 {vote.coord.col + 1} 列",
            $"Row {vote.coord.row + 1}, column {vote.coord.col + 1}"));
        Entry.Info($"Map vote player={Bot.NetId} mode={routeMode} from={source} to={vote.coord} generation={generation}" +
            (reason == null ? "" : $" compatibility={reason}"));
    }

    private bool CanVoteIndependently()
    {
        // IsTravelEnabled belongs to the human's screen. An AI can finish a shop,
        // event or reward before the host opens the map.
        if (NMapScreen.Instance is not { IsTraveling: false } screen || screen._map != Run.Map ||
            room == null || Run.CurrentRoom != room || !Hook.ShouldProceedToNextMapPoint(Run)) return false;
        if (room is CombatRoom { ShouldResumeParentEventAfterCombat: true } && Run.CurrentRoomCount > 1)
            return false;
        if (room is MerchantRoom && visitedShop != room) return false;
        if (room is EventRoom)
        {
            var events = Manager.EventSynchronizer;
            if (events.Events.Count() < Run.Players.Count || events._pendingOptionTasks.Any(t => !t.IsCompleted))
                return false;
            var ev = events.GetEventForPlayer(Bot);
            if (!ev.IsFinished && (ev.CurrentOptions.Count == 0 || ev.CurrentOptions.Any(o => !o.IsProceed)))
                return false;
        }
        return true;
    }

    private MapPoint? DecideRoute(bool timedOut, out string? reason)
    {
        reason = null;
        var map = Run.Map;
        var ctx = new MapContext { Map = map };
        var points = ctx.Travelable;
        // Mirror NMapScreen.RecalculateTravelability, including free travel and
        // the second boss. A completed final boss uses the separate act-ready vote.
        if (Run.CurrentMapCoord is not { } current)
            points.Add(map.StartingMapPoint);
        else if (current == map.BossMapPoint.coord)
            return map.SecondBossMapPoint;
        else if (current == map.SecondBossMapPoint?.coord || room!.IsVictoryRoom || room.RoomType == RoomType.Boss)
            return null;
        else if (current.row == map.GetRowCount() - 1)
            points.Add(map.BossMapPoint);
        else if (map.GetPoint(current) is { } from)
            points.AddRange(MapTravel.GetTravelablePointsFrom(Run, from));
        if (points.Count == 0 || points.Any(p => map.GetPoint(p.coord) == null))
        {
            reason = "no-standard-route";
            return null;
        }
        if (points.Count == 1) return points[0];
        points.Sort((a, b) => a.coord.row != b.coord.row
            ? a.coord.row.CompareTo(b.coord.row) : a.coord.col.CompareTo(b.coord.col));

        // Intentionally leave SeatVotes empty. Each seat evaluates the same public
        // map using its own character, deck, health and policy, regardless of vote order.
        var decision = new Decision(DecisionKind.Map, null, Seat, context: ctx);
        foreach (var point in points)
            decision.Add(Verb.Travel, Seat, GameRef.OfMapPoint(point));
        if (timedOut)
        {
            reason = "timeout";
            return null;
        }
        if (!Query(decision, out var pick)) return null;
        if (pick is { Verb: Verb.Travel } && pick.Value.Source.Object is MapPoint selected && points.Contains(selected))
            return selected;

        // A missing or still-loading model must not force an independent seat to
        // follow the humans. Tie breaking is deterministic and consumes no game RNG.
        return points.OrderByDescending(RouteScore).First();
    }

    private int RouteScore(MapPoint point)
    {
        bool hurt = Bot.Creature.CurrentHp * 2 < Bot.Creature.MaxHp;
        return point.PointType switch
        {
            MapPointType.Treasure => 95,
            MapPointType.RestSite => hurt ? 110 : 55,
            MapPointType.Shop => Bot.Gold >= 180 ? 85 : Bot.Gold >= 75 ? 45 : 15,
            MapPointType.Elite => hurt ? 5 : 70,
            MapPointType.Unknown => 48,
            MapPointType.Monster => hurt ? 25 : 50,
            _ => 40
        };
    }

    private static string RouteName(MapPointType type) => type switch
    {
        MapPointType.Shop => T("商店", "Shop"),
        MapPointType.Treasure => T("宝箱", "Treasure"),
        MapPointType.RestSite => T("营火", "Rest site"),
        MapPointType.Monster => T("战斗", "Combat"),
        MapPointType.Elite => T("精英", "Elite"),
        MapPointType.Boss => T("首领", "Boss"),
        MapPointType.Ancient => T("远古之民", "Ancient"),
        _ => T("未知", "Unknown")
    };
}
