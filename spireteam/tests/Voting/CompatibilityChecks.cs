static class CompatibilityChecks
{
    // A delegate from a different assembly stands in for a modded button on a vanilla event.
    private static EventOption Mod(string key) => new(key) { OnChosen = Stream.Null.FlushAsync };

    internal static void Run(Func<VoteMode, Team> map, Func<VoteMode, bool, Team> make, Action<bool, string> check)
    {
        Team Modded(bool shared = false, VoteMode mode = VoteMode.Independent)
        {
            var team = make(mode, shared);
            foreach (var ev in team.Manager.EventSynchronizer.Events)
                ev.CurrentOptions[0] = Mod("Explore");
            return team;
        }

        var copy = Modded();
        var sync = copy.Manager.EventSynchronizer;
        var host = sync.GetEventForPlayer(copy.Human);
        var ai = sync.GetEventForPlayer(copy.Bot);
        ai.CurrentOptions.Reverse();
        copy.EventTick();
        check(copy.PersonalChoices.Count == 0 && copy.Queries == 0, "modded personal briefly waits without inference");
        copy.HostClick(0);
        host.CurrentOptions.Clear();
        host.Description = new("Page 2");
        host.CurrentOptions.AddRange([Mod("Give"), Mod("Keep")]);
        copy.HostClick(1);
        host.IsFinished = true;
        host.CurrentOptions.Clear();
        copy.EventTick(1200);
        check(copy.PersonalChoices.Single().optionIndex == 1 && copy.Notes.Single().Contains("跟随房主"),
            "reordered buttons and two host pages ahead");
        var other = new Team(copy.Run, copy.Manager, VoteMode.FollowHost, 2);
        other.EventTick();
        check(other.PersonalChoices.Single().optionIndex == 0 && other.Notes.Single().Contains("跟随房主"),
            "each seat has an independent history cursor");
        ai.Description = new("Page 2");
        ai.CurrentOptions.Clear();
        ai.CurrentOptions.AddRange([Mod("Keep"), Mod("Give")]);
        copy.EventTick(2000);
        check(copy.PersonalChoices.Count == 2 && copy.PersonalChoices.Last().optionIndex == 0 &&
            copy.Notes.Last().Contains("跟随房主"), "follow host step two even after host leaves");

        var blocked = Modded();
        ai = blocked.Manager.EventSynchronizer.GetEventForPlayer(blocked.Bot);
        ai.CurrentOptions[0].IsLocked = true;
        ai.CurrentOptions.AddRange([new("Chosen") { WasChosen = true, DisableOnChosen = false },
            new("Proceed") { IsProceed = true }, new("Lethal") { WillKillPlayer = p => p == blocked.Bot },
            new("Broken") { WillKillPlayer = _ => throw new InvalidOperationException() }]);
        blocked.HostClick(0);
        blocked.EventTick();
        check(blocked.PersonalChoices.Single().optionIndex == 1 && blocked.Notes.Single().Contains("随机选择"),
            "fallback excludes locked, repeated, lethal, proceed and throwing predicates");
        var absent = Modded();
        absent.EventTick();
        absent.EventTick(3999);
        check(absent.PersonalChoices.Count == 0, "wait for absent host within grace");
        absent.EventTick(4000);
        check(absent.PersonalChoices.Single().optionIndex < 2 && absent.Notes.Single().Contains("随机选择"),
            "bounded wait for a personal choice");
        var ambiguous = Modded();
        ambiguous.Manager.EventSynchronizer.GetEventForPlayer(ambiguous.Bot).CurrentOptions.Add(Mod("Explore"));
        ambiguous.HostClick(0);
        ambiguous.EventTick();
        check(ambiguous.Notes.Single().Contains("随机选择"), "duplicate keys are not falsely called a match");
        var different = Modded();
        different.HostClick(0);
        different.Manager.EventSynchronizer.GetEventForPlayer(different.Bot).Description = new("Different page");
        different.EventTick();
        check(different.Notes.Single().Contains("随机选择"), "do not reuse a key across branches");
        var sameKey = Modded();
        sameKey.HostClick(0);
        sameKey.Manager.EventSynchronizer.GetEventForPlayer(sameKey.Bot).Entry = "A different event";
        sameKey.EventTick();
        check(sameKey.Notes.Single().Contains("随机选择"), "generic title on another event is not a match");
        var distinct = Modded();
        distinct.HostClick(0);
        ai = distinct.Manager.EventSynchronizer.GetEventForPlayer(distinct.Bot);
        ai.CurrentOptions.Add(Mod("Explore"));
        ai.CurrentOptions[0].Description = new("Another effect");
        distinct.EventTick();
        check(distinct.PersonalChoices.Single().optionIndex == 2 && distinct.Notes.Single().Contains("跟随房主"),
            "description keys disambiguate buttons with a shared title");
        var repeated = Modded();
        repeated.HostClick(0);
        repeated.Manager.EventSynchronizer.Events[0] = new EventModel { IsShared = false };
        repeated.EventTick();
        check(repeated.PersonalChoices.Count == 0, "new mutable host instance never reuses old history");

        var pending = Modded();
        var slow = new TaskCompletionSource();
        sync = pending.Manager.EventSynchronizer;
        ai = sync.GetEventForPlayer(pending.Bot);
        pending.Apply = _ =>
        {
            sync._pendingOptionTasks.Add(slow.Task);
            ai.CurrentOptions.Clear();
            ai.CurrentOptions.Add(Mod("New"));
        };
        pending.HostClick(0);
        pending.EventTick();
        pending.EventTick(2000);
        pending.EventTick(12000);
        check(pending.PersonalChoices.Count == 1, "no duplicate action during an async page transition");
        int reports = Entry.Messages.Count;
        pending.EventTick(21000);
        check(Entry.Messages.Count == reports && Entry.Messages.Last().Contains("reason=resolving"), "blocked once, no log spam");
        slow.SetResult();
        sync.GetEventForPlayer(pending.Human).IsFinished = true;
        pending.EventTick(22000);
        check(pending.PersonalChoices.Count == 2, "next page once resolution is complete");
        var swallowed = Modded();
        swallowed.HostClick(0);
        swallowed.EventTick();
        swallowed.EventTick(1900);
        swallowed.EventTick(12000);
        check(swallowed.PersonalChoices.Count == 1 && Entry.Messages.Last().Contains("reason=unconfirmed"),
            "never replay a broadcast if a handler did not confirm it");
        var finished = Modded();
        finished.HostClick(1);
        finished.Apply = _ => finished.Manager.EventSynchronizer.GetEventForPlayer(finished.Bot).IsFinished = true;
        finished.EventTick();
        check(!finished.EventTick(2000), "completed event leaves immediately without waiting for another button");
        var unusable = Modded();
        ai = unusable.Manager.EventSynchronizer.GetEventForPlayer(unusable.Bot);
        ai.CurrentOptions.Clear();
        for (int i = 0; i < 16; i++) ai.CurrentOptions.Add(new("Disabled") { IsLocked = true });
        ai.CurrentOptions.Add(Mod("Unencodable"));
        unusable.EventTick();
        check(unusable.EventTick(15000) && unusable.PersonalChoices.Count == 0, "never submit an unencodable option");

        var timeout = make(VoteMode.Independent, false);
        timeout.Thinking = true;
        timeout.HostClick(1);
        timeout.EventTick();
        timeout.EventTick(5999);
        check(timeout.PersonalChoices.Count == 0, "ordinary model can finish before watchdog");
        timeout.EventTick(6000);
        check(timeout.PersonalChoices.Single().optionIndex == 1 && timeout.Notes.Single().Contains("兼容处理"),
            "model never returned, follow the recorded choice");
        var error = make(VoteMode.Independent, false);
        error.HostClick(1);
        error.Policy = _ => throw new InvalidOperationException("modded tooltip");
        error.EventTick();
        check(error.PersonalChoices.Single().optionIndex == 1, "broken vanilla event recovers before dispatch");
        var changed = make(VoteMode.Independent, false);
        changed.Policy = d =>
        {
            changed.Manager.EventSynchronizer.GetEventForPlayer(changed.Bot).CurrentOptions.Reverse();
            return d.Actions[0];
        };
        changed.EventTick();
        check(changed.PersonalChoices.Count == 0, "in-place button replacement invalidates an answer");

        var shared = Modded(true, VoteMode.FollowHost);
        sync = shared.Manager.EventSynchronizer;
        shared.EventTick();
        shared.EventTick(55000);
        check(shared.EventVotes.Count == 0, "explicit follow setting waits for a shared ballot");
        sync.Ballots[shared.Human] = 0;
        shared.EventTick(55001);
        shared.EventTick(56000);
        check(shared.EventVotes.Single().optionIndex == 0 && shared.Queries == 0, "copy modded shared ballot once");
        sync.Ballots[shared.Human] = 1;
        shared.EventTick(57000);
        check(shared.EventVotes.Count == 2 && shared.EventVotes.Last().optionIndex == 1, "shared change of mind");
        sync.Ballots.Clear();
        sync._pageIndex = 16;
        sync.Ballots[shared.Human] = 0;
        shared.EventTick(58000);
        check(shared.EventVotes.Count == 2, "never truncate a shared page number");
        var mixed = Modded(true);
        sync = mixed.Manager.EventSynchronizer;
        sync.Events[0].CurrentOptions.Add(Mod("Host only"));
        sync.Ballots[mixed.Human] = 2;
        mixed.EventTick();
        check(mixed.EventVotes.Count == 0, "do not complete an out-of-range shared ballot");
        sync.Ballots[mixed.Human] = 0;
        sync.Events[2].CurrentOptions[0].WillKillPlayer = p => p.Seat == 2;
        mixed.EventTick(2000);
        check(mixed.EventVotes.Single().optionIndex == 1 && mixed.Notes.Single().Contains("随机选择"),
            "choose from options safe across seats even on uneven pages");
        var first = Modded(true);
        first.EventTick();
        first.EventTick(4100);
        check(first.EventVotes.Single().optionIndex < 2 && first.Notes.Single().Contains("随机选择"),
            "independent modded ballot has a finite wait");
        first.Manager.EventSynchronizer.Ballots.Clear();
        first.EventTick(15000);
        check(first.EventVotes.Count == 1, "do not spam unconfirmed shared votes");
        var lateChange = make(VoteMode.FollowHost, true);
        sync = lateChange.Manager.EventSynchronizer;
        sync.Ballots[lateChange.Human] = 1;
        lateChange.EventTick();
        sync.Ballots[lateChange.Human] = 0;
        lateChange.EventTick(22000);
        check(lateChange.EventVotes.Count == 2 && !lateChange.Notes.Last().Contains("兼容"),
            "a late human change is not a stalled vanilla decision");
        var empty = Modded(true);
        empty.Manager.EventSynchronizer.Events[2].CurrentOptions.Clear();
        empty.EventTick();
        empty.EventTick(55000);
        check(empty.EventVotes.Count == 0, "no ballot while a peer lacks a page");

        var custom = map(VoteMode.Independent);
        var votes = custom.Manager.MapSelectionSynchronizer;
        custom.Run.Map.Grid[0] = new(1, 1, MapPointType.Unknown);
        custom.Tick();
        votes.Ballots[custom.Human] = new(new Coord(2, 0), 0);
        custom.Tick();
        votes.Ballots[custom.Human] = new(new Coord(99, 0), 1);
        custom.Tick();
        check(custom.Sent.Count == 0, "no invented, stale or absent destination");
        votes.Ballots[custom.Human] = new(new Coord(2, 0), 1);
        custom.Tick();
        custom.Tick();
        check(custom.Sent.Single().Vote.coord == new Coord(2, 0) && custom.Notes.Single().Contains("地图兼容"),
            "host can resolve a disconnected map without duplicate votes");
        var missing = map(VoteMode.Independent);
        missing.Run.CurrentMapCoord = new Coord(1, 17);
        missing.Tick();
        check(missing.Sent.Count == 0, "missing source never returns to the starting room");
        var hung = map(VoteMode.Independent);
        hung.Thinking = true;
        votes = hung.Manager.MapSelectionSynchronizer;
        votes.Ballots[hung.Human] = new(new Coord(2, 0), 1);
        hung.Tick();
        hung.Tick(5999);
        check(hung.Sent.Count == 0, "no premature host copy");
        hung.Tick(6000);
        check(hung.Sent.Single().Vote == votes.Ballots[hung.Human], "stalled map query follows valid host");
        var loading = map(VoteMode.Independent);
        loading.Run.CurrentMapCoord = null;
        loading.Run.CurrentRoom = new MapRoom();
        loading.Host.ConnectedPeers.Add(new(2));
        loading.Tick();
        check(loading.Sent.Count == 0, "no room-zero ballot while a guest is loading");
        loading.Manager.Screen = NetScreenType.Map;
        loading.Tick();
        check(loading.Sent.Count == 1, "start immediately once the guest opens the map");
        var ready = map(VoteMode.FollowHost);
        ready.Run.CurrentMapCoord = null;
        ready.Run.CurrentRoom = new MapRoom();
        ready.Host.ConnectedPeers.Add(new(2));
        votes = ready.Manager.MapSelectionSynchronizer;
        votes.Ballots[ready.Human] = new(ready.Run.Map.StartingMapPoint.coord, 1);
        ready.Tick();
        check(ready.Sent.Count == 0, "host vote alone does not prove guest readiness");
        votes.Ballots[ready.Run.Players[2]] = votes.Ballots[ready.Human];
        ready.Tick();
        check(ready.Sent.Count == 1, "guest ballot also proves the map is loaded");
    }
}
