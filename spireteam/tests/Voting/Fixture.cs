// Stand-ins only for the members the production route code calls. This project
// does not reference Godot, the game assembly, Steam or the inference engine.
global using MegaCrit.Sts2.Core.Map;
global using MegaCrit.Sts2.Core.Rooms;
global using MegaCrit.Sts2.Core.Multiplayer.Game;
global using MegaCrit.Sts2.Core.GameActions;
global using MegaCrit.Sts2.Core.Nodes.Screens.Map;
global using MegaCrit.Sts2.Core.Events;
global using MegaCrit.Sts2.Core.Models;
global using MegaCrit.Sts2.Core.Multiplayer.Messages.Game.Sync;
global using MegaCrit.Sts2.Core.Entities.Multiplayer;
global using SpireHost.Driver;
global using SpireTeam;
global using Player = SpireTeam.Actor;

namespace MegaCrit.Sts2.Core.Entities.Multiplayer
{
    enum NetScreenType { None, Map }
}
namespace MegaCrit.Sts2.Core.Entities.Players { }
namespace MegaCrit.Sts2.Core.Map
{
    enum MapPointType { Shop, Treasure, RestSite, Monster, Elite, Boss, Ancient, Unknown }
    readonly record struct Coord(int row, int col);
    sealed class MapPoint(int row, int col, MapPointType type)
    {
        public Coord coord { get; } = new(row, col);
        public MapPointType PointType { get; } = type;
        public List<MapPoint> Children { get; } = new();
    }
    sealed class Board
    {
        public MapPoint StartingMapPoint { get; } = new(0, 0, MapPointType.Ancient);
        public MapPoint BossMapPoint { get; } = new(4, 0, MapPointType.Boss);
        public MapPoint? SecondBossMapPoint { get; set; }
        public List<MapPoint> Grid { get; } = new();
        public int GetRowCount() => 4;
        public MapPoint? GetPoint(Coord coord) => coord == SecondBossMapPoint?.coord ? SecondBossMapPoint :
            Grid.FirstOrDefault(p => p.coord == coord);
    }
    static class MapTravel
    {
        public static IEnumerable<MapPoint> GetTravelablePointsFrom(TestRun run, MapPoint p) =>
            run.FreeTravel ? run.Map.Grid.Where(next => next.coord.row == p.coord.row + 1) : p.Children;
    }
}
namespace MegaCrit.Sts2.Core.Hooks
{
    static class Hook { public static bool ShouldProceedToNextMapPoint(TestRun run) => run.CanTravel; }
}
namespace MegaCrit.Sts2.Core.Nodes.Screens.Map
{
    sealed class NMapScreen(Board board)
    {
        public static NMapScreen? Instance { get; set; }
        public bool IsTraveling { get; set; }
        public Board _map { get; } = board;
    }
}
namespace MegaCrit.Sts2.Core.Rooms
{
    enum RoomType { Normal, Boss }
    class Room
    {
        public bool IsVictoryRoom { get; set; }
        public RoomType RoomType { get; set; }
    }
    sealed class CombatRoom : Room { public bool ShouldResumeParentEventAfterCombat { get; set; } = true; }
    sealed class MerchantRoom : Room;
    sealed class EventRoom : Room;
    sealed class MapRoom : Room;
}
namespace MegaCrit.Sts2.Core.Multiplayer.Game
{
    record struct MapVote(Coord coord, int mapGenerationCount);
    sealed class Votes
    {
        public Dictionary<Actor, MapVote> Ballots { get; } = new();
        public int _acceptingVotesFromSource { get; set; } = 1;
        public int MapGenerationCount { get; set; } = 1;
        public int HostReads { get; private set; }
        public MapVote? GetVote(Actor player)
        {
            if (player.Seat == 0) HostReads++;
            return Ballots.TryGetValue(player, out var vote) ? vote : null;
        }
    }
    sealed class EventsState
    {
        public List<EventModel> Events { get; } = [new(), new()];
        public List<Task> _pendingOptionTasks { get; } = new();
        public uint _pageIndex { get; set; }
        public bool IsShared => Events[0].IsShared;
        public Dictionary<Actor, uint> Ballots { get; } = new();
        public int HostReads { get; private set; }
        public uint? GetPlayerVote(Actor player)
        {
            if (player.Seat == 0) HostReads++;
            return Ballots.TryGetValue(player, out var index) ? index : null;
        }
        public EventModel GetEventForPlayer(Actor player) => Events[player.Seat];
    }
    sealed class Services
    {
        public sealed record Peer(int peerId);
        public List<Peer> ConnectedPeers { get; } = new();
        public Services InputSynchronizer => this;
        public NetScreenType Screen { get; set; }
        public NetScreenType GetScreenType(int _) => Screen;
        public Votes MapSelectionSynchronizer { get; } = new();
        public EventsState EventSynchronizer { get; } = new();
    }
}
namespace MegaCrit.Sts2.Core.GameActions
{
    sealed record VoteForMapCoordAction(Actor Bot, int Source, MapVote Vote)
    {
        public TaskCompletionSource Done { get; } = new();
        public Task CompletionTask => Done.Task;
    }
}
namespace MegaCrit.Sts2.Core.Models
{
    sealed class EventModel
    {
        public EventModel Id => this;
        public string Entry { get; set; } = "Shared test";
        public bool IsFinished { get; set; }
        public bool IsShared { get; set; } = true;
        public Actor Owner { get; set; } = null!;
        public EventOption? Description { get; set; }
        public List<EventOption> CurrentOptions { get; } = new();
    }
}
namespace MegaCrit.Sts2.Core.Events
{
    sealed class EventOption(string key)
    {
        public string TextKey { get; } = key;
        public string LocEntryKey { get; set; } = key;
        public Func<Task>? OnChosen { get; set; }
        public EventOption Title => this;
        public EventOption? Description { get; set; }
        public string GetFormattedText() => TextKey;
        public bool IsProceed { get; set; }
        public bool IsLocked { get; set; }
        public bool WasChosen { get; set; }
        public bool DisableOnChosen { get; set; } = true;
        public EventModel? Relic { get; set; }
        public Func<Actor, bool>? WillKillPlayer { get; set; }
    }
}
namespace MegaCrit.Sts2.Core.Multiplayer.Messages.Game.Sync
{
    enum OptionIndexType { Event }
    record VotedForSharedEventOptionMessage(uint pageIndex = 0, uint optionIndex = 0, int location = 0);
    record OptionIndexChosenMessage(OptionIndexType type = OptionIndexType.Event, uint optionIndex = 0, int location = 0);
}
namespace SpireHost.Driver
{
    sealed class MapContext
    {
        public Board Map { get; set; } = null!;
        public List<MapPoint> Travelable { get; } = new();
        public List<MapPoint?> SeatVotes { get; } = new();
    }
    sealed class EventContext
    {
        public List<int> SeatVotes { get; } = new();
        public EventModel Event { get; private set; } = null!;
        public List<Button> Options { get; } = new();
        public void BeginPage(EventModel ev) => Event = ev;
        public sealed class Button(bool lethal)
        {
            public bool Legal { get; set; }
            public bool Lethal { get; } = lethal;
        }
        public Button AddOption(EventOption option, int index, bool lethal)
        {
            if (index != Options.Count || Event.CurrentOptions[index] != option) throw new Exception("Stale option");
            Options.Add(new Button(lethal));
            return Options[^1];
        }
    }
    enum DecisionKind { Map, Event }
    enum Verb { Travel, ChooseOption }
    readonly record struct GameRef(object Object, int Index = 0)
    {
        public static GameRef OfMapPoint(MapPoint point) => new(point);
        public static GameRef OfEventOption(EventOption option, int index) => new(option, index);
    }
    readonly record struct LegalAction(Verb Verb, int Seat, GameRef Source);
    sealed class Decision(DecisionKind kind, object? _, int seat, object context)
    {
        public List<LegalAction> Actions { get; } = new();
        public void Add(Verb verb, int actor, GameRef point)
        {
            if (_ != null || actor != seat) throw new Exception("Incorrect acting seat");
            bool valid = context switch
            {
                MapContext map => kind == DecisionKind.Map && verb == Verb.Travel && map.SeatVotes.Count == 0 &&
                    point.Object == map.Travelable[Actions.Count],
                EventContext ev => kind == DecisionKind.Event && verb == Verb.ChooseOption && ev.SeatVotes.Count == 0 &&
                    ev.Options[point.Index].Legal && !ev.Options[point.Index].Lethal &&
                    point.Object == ev.Event.CurrentOptions[point.Index],
                _ => false
            };
            if (!valid) throw new Exception("Unexpected decision context");
            Actions.Add(new(verb, actor, point));
        }
    }
}
namespace SpireTeam
{
    static class Caption { public static string Plain(string text) => text; }
    static class Entry
    {
        public static readonly List<string> Messages = new();
        public static void Info(string message) => Messages.Add(message);
    }
    sealed class Actor(int seat)
    {
        public int Seat { get; } = seat;
        public int NetId => Seat;
        public int Gold { get; set; } = 90;
        public int CurrentHp { get; set; } = 75;
        public int MaxHp => 80;
        public Actor Creature => this;
    }
    sealed class TestRun
    {
        public Board Map { get; } = new();
        public int MapLocation { get; set; } = 1;
        public Coord? CurrentMapCoord { get; set; }
        public Room CurrentRoom { get; set; } = new();
        public int CurrentRoomCount { get; set; } = 1;
        public List<Actor> Players { get; } = [new(0), new(1), new(2)];
        public HashSet<int> Guests { get; } = new();
        public bool CanTravel { get; set; } = true;
        public bool FreeTravel { get; set; }
    }
    internal sealed partial class Team(TestRun run, Services services, VoteMode mode, int seat = 1, VoteMode? events = null)
    {
        private static int PickCost(object item) => 0;
        public TestRun Run { get; } = run;
        public Services Manager { get; } = services;
        public Services Host => Manager;
        public Actor Bot => Run.Players[Seat];
        public Actor Human => Run.Players[0];
        public IEnumerable<Actor> Humans => Run.Players.Where(p => p.Seat == 0 || Run.Guests.Contains(p.Seat));
        public int Seat { get; } = seat;
        public Room room => Run.CurrentRoom;
        public MerchantRoom? visitedShop { get; set; }
        public Task? generatingMap { get; set; }
        private readonly VoteMode routeMode = mode;
        public List<VoteForMapCoordAction> Sent { get; } = new();
        public List<string> Notes { get; } = new();
        public Func<Decision, LegalAction?>? Policy { get; set; }
        public bool Thinking { get; set; }
        public int Queries { get; private set; }
        private readonly VoteMode sharedEventMode = events ?? mode;
        private ulong eventAt;
        private readonly Queue<Action> deferred = new();
        private int Location => Run.MapLocation;
        private static string Title(EventModel ev) => ev.Entry;
        public List<VotedForSharedEventOptionMessage> EventVotes { get; } = new();
        public List<OptionIndexChosenMessage> PersonalChoices { get; } = new();
        private void Send(VotedForSharedEventOptionMessage vote)
        {
            if (vote.pageIndex != Manager.EventSynchronizer._pageIndex || vote.location != Location)
                throw new Exception("Wrong event page or room");
            EventVotes.Add(vote);
            Manager.EventSynchronizer.Ballots[Bot] = vote.optionIndex;
        }
        public Action<int>? Apply { get; set; }
        private void Send(OptionIndexChosenMessage choice)
        {
            PersonalChoices.Add(choice);
            Apply?.Invoke((int)choice.optionIndex);
        }
        public void HostClick(int index)
        {
            if (CaptureHostPick(Manager.EventSynchronizer.GetEventForPlayer(Human), index) is { } pick)
                RememberHostPick(pick);
        }
        public bool EventTick(ulong now = 1000) => now < eventAt || Event(now);
        public void Result(uint index) => RecordSharedResult(index);
        public void Flush() { while (deferred.TryDequeue(out var work)) work(); }
        public void Tick(ulong now = 1000) => VoteForRoute(now);
        private bool Query(Decision d, out LegalAction? selected)
        {
            Queries++;
            selected = Policy?.Invoke(d);
            return !Thinking;
        }
        private void Note(string text) => Notes.Add(text);
        private static string T(string zh, string en) => zh;
        private void Submit(VoteForMapCoordAction action) => Sent.Add(action);
        public void Resolve()
        {
            var action = Sent.Last();
            Manager.MapSelectionSynchronizer.Ballots[Bot] = action.Vote;
            action.Done.SetResult();
        }
    }
}
