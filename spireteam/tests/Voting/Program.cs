using System.Text.Json;

int checks = 0;
void Expect(bool ok, string name)
{
    if (!ok) throw new InvalidOperationException(name);
    checks++;
}

var folder = Directory.CreateTempSubdirectory("SpireTeamVotes-");
string config = Path.Combine(folder.FullName, "settings.json");
try
{
    var picks = new PickRules();
    var rule = new PickRule { Name = "いつもの" };
    rule.Cards["OUTRAGE"] = "lower";
    rule.Relics["PHILOSOPHERS_STONE"] = "ban";
    rule.Cards["UNKNOWN"] = "ban";
    rule.Cards["DOOM"] = "prefer";
    rule.Cards["HANG"] = "strong";
    picks.Rules.Add(rule);
    picks.Save(config);
    var saved = PickRules.Load(config).Rules.Single();
    Expect(saved.Id == rule.Id && saved.Name == rule.Name && saved.Cost("UNKNOWN", false) == PickRule.Ban,
        "preserve preset and unknown IDs");
    var duplicate = saved.Copy();
    duplicate.Cards.Clear();
    Expect(saved.Cost("OUTRAGE", false) == 1 && duplicate.Id != saved.Id, "independent copy");
    var other = saved.Copy();
    other.Cards.Remove("DOOM");
    var resumed = JsonSerializer.Deserialize<PickRule>(JsonSerializer.Serialize(other))!;
    Expect(resumed.Cost("DOOM", false) == 0 && saved.Cost("DOOM", false) == -1 &&
        resumed.Cost("HANG", false) == -3, "independent run settings survive serialization");
    var combined = new PickRule();
    var hang = new PickRule { Name = "絞首積極的" };
    hang.Cards["HANG"] = "strong";
    var doom = new PickRule { Name = "破滅優先" };
    doom.Cards["DOOM"] = "prefer";
    var common = new PickRule { Name = "マルチ用コモンルール" };
    common.Cards["X"] = doom.Cards["X"] = "lower";
    common.Relics["R"] = "ban";
    doom.Relics["R"] = "strong";
    combined.Enable(common);
    combined.Enable(doom);
    combined.Enable(hang);
    combined.Enable(hang);
    Expect(combined.Active?.Count == 3 && combined.Cost("HANG", false) == -3 &&
        combined.Cost("DOOM", false) == -1, "three independent rules without duplicate application");
    Expect(combined.Cost("X", false) == 2 && combined.Cost("R", true) == PickRule.Ban, "sum lower, preserve ban");
    combined = JsonSerializer.Deserialize<PickRule>(JsonSerializer.Serialize(combined))!;
    combined.SetItem("X", false, "prefer");
    Expect(combined.Cost("X", false) == 1, "manual adjustment adds to saved presets");
    combined.Disable(common.Id);
    Expect(combined.Cost("X", false) == 0 && combined.Cost("R", true) == -3 &&
        combined.Cost("HANG", false) == -3, "only remove disabled contribution");
    combined.SetItem("X", false, "");
    Expect(combined.Cost("X", false) == 1, "clearing manual adjustment retains preset");
    combined.Enable(common);
    Expect(combined.Cost("R", true) == PickRule.Ban && combined.Cost("X", false) == 2,
        "order independent");
    var legacy = new PickRule { EnabledIds = ["old", common.Id], Owners = new() { ["CHANG"] = "old" } };
    legacy.Cards["HANG"] = "strong";
    var restoredPicks = legacy.Restore([common, doom, hang]);
    restoredPicks.Enable(hang);
    Expect(restoredPicks.Active?.Count == 2 && restoredPicks.Cost("HANG", false) == -3,
        "match a renamed legacy rule once by content");
    float[] preferred = [0, 0, 4];
    PickRule.Apply(preferred, i => saved.Cost(i == 0 ? "DOOM" : i == 1 ? "HANG" : "OTHER", false));
    Expect(preferred.SequenceEqual(new float[] { 1, 3, 4 }), "positive biases do not force acquisition");
    float[] scores = [1.5f, 1, 5000];
    PickRule.Apply(scores, i => i == 0 ? saved.Cost("OUTRAGE", false) : i == 1 ? 0 : saved.Cost("PHILOSOPHERS_STONE", true));
    Expect(scores[1] == scores.Max() && float.IsNegativeInfinity(scores[2]), "prefer alternative over lower and banned");
    float[] forced = [3, 5];
    PickRule.Apply(forced, _ => PickRule.Ban);
    Expect(forced.SequenceEqual(new float[] { 3, 5 }), "mandatory choice preserves order");
    File.WriteAllText(config, "{");
    var invalidRules = PickRules.Load(config);
    Expect(invalidRules.Error != null && invalidRules.Rules.Count == 0 && File.ReadAllText(config) == "{", "broken file intact");
    File.Delete(config);

    var settings = new VoteSettings(config);
    Expect(settings.RouteMode == VoteMode.FollowHost && !File.Exists(config), "initial default");
    settings.SelectRoute(VoteMode.Independent);
    Expect(new VoteSettings(config).RouteMode == VoteMode.Independent, "remember independent");
    Expect(settings.SharedEventOverride == null && settings.SharedEventMode == VoteMode.Independent, "events inherit route mode");
    settings.SelectSharedEvent(VoteMode.FollowHost);
    var combo = new VoteSettings(config);
    Expect(combo.SharedEventMode == VoteMode.FollowHost && combo.RouteMode == VoteMode.Independent, "independent routes and following events");
    settings.SelectSharedEvent(VoteMode.Independent);
    settings.SelectRoute(VoteMode.FollowHost);
    combo = new VoteSettings(config);
    Expect(combo.SharedEventMode == VoteMode.Independent && combo.RouteMode == VoteMode.FollowHost, "override survives route change");
    settings.SelectSharedEvent(null);
    combo = new VoteSettings(config);
    Expect(combo.SharedEventOverride == null && combo.SharedEventMode == VoteMode.FollowHost, "restore inherited behavior");
    File.WriteAllText(config, """{"routeMode":"independent","sharedEventMode":"bad"}""");
    combo = new VoteSettings(config);
    Expect(combo.Problem != null && combo.SharedEventMode == VoteMode.Independent, "invalid event setting inherits valid route");
    File.WriteAllText(config, """{"routeMode":false,"sharedEventMode":"independent"}""");
    combo = new VoteSettings(config);
    Expect(combo.Problem != null && combo.RouteMode == VoteMode.FollowHost && combo.SharedEventMode == VoteMode.Independent,
        "invalid route leaves valid event setting");
    File.WriteAllText(config, """{"other":321,"routeMode":"independent"}""");
    var restored = new VoteSettings(config);
    Expect(restored.SharedEventMode == VoteMode.Independent, "legacy route-only configuration");
    restored.SelectRoute(VoteMode.FollowHost);
    using var doc = JsonDocument.Parse(File.ReadAllText(config));
    Expect(doc.RootElement.GetProperty("other").GetInt32() == 321 &&
        new VoteSettings(config).RouteMode == VoteMode.FollowHost, "preserve other settings");
    foreach (string invalid in new[] { "{", "[]", """{"routeMode":"invalid"}""", """{"routeMode":3}""",
        """{"routeMode":null}""", """{"routeMode":"independent","routeMode":"followHost"}""" })
    {
        File.WriteAllText(config, invalid);
        var broken = new VoteSettings(config);
        Expect(broken.RouteMode == VoteMode.FollowHost && broken.Problem != null &&
            File.ReadAllText(config) == invalid, "invalid configuration kept intact");
    }
    new VoteSettings(config).SelectRoute(VoteMode.Independent);
    Expect(new VoteSettings(config).RouteMode == VoteMode.Independent, "explicit choice repairs malformed settings");
    var readOnly = new VoteSettings(Path.Combine(config, "not-a-directory"));
    readOnly.SelectSharedEvent(VoteMode.Independent);
    Expect(readOnly.Problem != null && readOnly.SharedEventMode == VoteMode.Independent, "event vote mode stays active after write failure");
    readOnly.SelectRoute(VoteMode.Independent);
    Expect(readOnly.Problem != null && readOnly.RouteMode == VoteMode.Independent, "write failure keeps session preference");
}
finally
{
    File.Delete(config);
    folder.Delete();
}

var from = new MapPoint(1, 1, MapPointType.Monster);
var rest = new MapPoint(2, 0, MapPointType.RestSite);
var elite = new MapPoint(2, 1, MapPointType.Elite);
var shop = new MapPoint(2, 2, MapPointType.Shop);
from.Children.AddRange([elite, rest]);
Team Make(VoteMode mode = VoteMode.Independent)
{
    var run = new TestRun { CurrentMapCoord = from.coord };
    run.Map.Grid.AddRange([from, rest, elite, shop, run.Map.BossMapPoint, run.Map.StartingMapPoint]);
    NMapScreen.Instance = new(run.Map);
    return new(run, new Services(), mode);
}

var follower = Make(VoteMode.FollowHost);
var votes = follower.Manager.MapSelectionSynchronizer;
follower.Tick();
votes.Ballots[follower.Run.Players[2]] = new(elite.coord, 1);
follower.Tick();
Expect(follower.Sent.Count == 0 && follower.Queries == 0, "wait for the human, ignore another AI");
votes.Ballots[follower.Human] = new(rest.coord, 0);
follower.Tick();
Expect(follower.Sent.Count == 0, "discard stale host vote");
votes.Ballots[follower.Human] = new(rest.coord, 1);
follower.Tick();
follower.Tick();
Expect(follower.Sent.Single().Vote.coord == rest.coord && follower.Notes.Single().Contains("跟随真人"), "copy host once while queued");
follower.Resolve();
follower.Tick();
Expect(follower.Sent.Count == 1, "no duplicate follow vote");
votes.Ballots[follower.Human] = new(elite.coord, 1);
follower.Tick();
Expect(follower.Sent.Count == 2 && follower.Sent.Last().Vote.coord == elite.coord, "follow changed vote");

// Two humans disagree. Every AI waits for both, copies exactly one of them and
// sticks to that human. Over many ballots neither human is favored.
int hostCopies = 0;
for (int i = 0; i < 400; i++)
{
    var mixed = Make(VoteMode.FollowHost);
    mixed.Run.Guests.Add(2);
    var guest = mixed.Run.Players[2];
    votes = mixed.Manager.MapSelectionSynchronizer;
    votes.Ballots[i % 2 == 0 ? mixed.Human : guest] = new(i % 2 == 0 ? rest.coord : elite.coord, 1);
    mixed.Tick();
    votes.Ballots[i % 2 == 0 ? guest : mixed.Human] = new(i % 2 == 0 ? elite.coord : rest.coord, 0);
    mixed.Tick();
    if (mixed.Sent.Count != 0) throw new InvalidOperationException("voted before every human");
    votes.Ballots[mixed.Human] = new(rest.coord, 1);
    votes.Ballots[guest] = new(elite.coord, 1);
    mixed.Tick();
    mixed.Resolve();
    for (int again = 0; again < 5; again++) mixed.Tick();
    if (mixed.Sent.Count != 1) throw new InvalidOperationException("switched to another human");
    bool host = mixed.Sent[0].Vote.coord == rest.coord;
    if (host) hostCopies++;
    votes.Ballots[host ? mixed.Human : guest] = new(shop.coord, 1);
    mixed.Tick();
    if (mixed.Sent.Count != 2 || mixed.Sent[1].Vote.coord != shop.coord)
        throw new InvalidOperationException("did not track the same human");
}
Expect(hostCopies is > 120 and < 280, $"unbiased choice between two humans ({hostCopies}/400)");

var ai = Make();
votes = ai.Manager.MapSelectionSynchronizer;
ai.Policy = d =>
{
    Expect(d.Actions.Count == 2 && d.Actions[0].Source.Object == rest && d.Actions[1].Source.Object == elite,
        "canonical reachable candidates only");
    return d.Actions[1];
};
ai.Thinking = true;
ai.Tick();
Expect(ai.Sent.Count == 0, "wait for the model");
ai.Thinking = false;
ai.Tick();
ai.Tick();
Expect(ai.Sent.Single().Vote.coord == elite.coord && ai.Notes.Single().Contains("自主投票") &&
    ai.Notes.Single().Contains("精英") && votes.HostReads == 0, "vote before host, use model once");
ai.Resolve();
votes.Ballots[ai.Human] = new(rest.coord, 1);
ai.Tick();
Expect(ai.Sent.Count == 1 && ai.Queries == 2 && votes.HostReads == 0, "ignore changed host vote");
var second = new Team(ai.Run, ai.Manager, VoteMode.Independent, 2);
second.Policy = d => d.Actions.First();
second.Tick();
Expect(second.Sent.Single().Bot.Seat == 2 && second.Sent.Single().Vote.coord == rest.coord, "separate seats");
votes.MapGenerationCount++;
ai.generatingMap = new TaskCompletionSource().Task;
ai.Tick();
Expect(ai.Sent.Count == 1, "wait for map redraw");
ai.generatingMap = Task.CompletedTask;
ai.Tick();
Expect(ai.Sent.Count == 2 && ai.Sent.Last().Vote.mapGenerationCount == 2, "vote again on regenerated map");
var alternate = Make();
alternate.Manager.MapSelectionSynchronizer.Ballots[alternate.Human] = new(rest.coord, 1);
alternate.Tick();
Expect(alternate.Sent.Single().Vote.coord == elite.coord && alternate.Manager.MapSelectionSynchronizer.HostReads == 0,
    "free to disagree with host");
var hurt = Make();
hurt.Bot.CurrentHp = 15;
hurt.Tick();
Expect(hurt.Sent.Single().Vote.coord == rest.coord, "fallback prefers rest at low HP");
var rich = Make();
rich.Bot.Gold = 240;
rich.Run.FreeTravel = true;
rich.Tick();
Expect(rich.Sent.Single().Vote.coord == shop.coord, "free travel and shop fallback");
var first = Make();
first.Run.CurrentMapCoord = null;
first.Tick();
Expect(first.Sent.Single().Vote.coord == first.Run.Map.StartingMapPoint.coord && first.Queries == 0, "start node");
var boss = Make();
boss.Run.CurrentMapCoord = new(3, 0);
boss.Tick();
Expect(boss.Sent.Single().Vote.coord == boss.Run.Map.BossMapPoint.coord, "boss approach");
var after = Make();
after.Run.CurrentMapCoord = after.Run.Map.BossMapPoint.coord;
after.Run.CurrentRoom.RoomType = RoomType.Boss;
after.Tick();
Expect(after.Sent.Count == 0, "no map vote while waiting for next act");
after.Run.Map.SecondBossMapPoint = new(5, 0, MapPointType.Boss);
after.Tick();
Expect(after.Sent.Single().Vote.coord == after.Run.Map.SecondBossMapPoint.coord, "second boss");
var locked = Make();
locked.Run.CanTravel = false;
locked.Tick();
locked.Run.CanTravel = true;
locked.Manager.MapSelectionSynchronizer._acceptingVotesFromSource = 2;
locked.Tick();
locked.Manager.MapSelectionSynchronizer._acceptingVotesFromSource = 1;
NMapScreen.Instance!.IsTraveling = true;
locked.Tick();
NMapScreen.Instance.IsTraveling = false;
locked.Run.CurrentRoomCount = 2;
locked.Run.CurrentRoom = new CombatRoom();
locked.Tick();
locked.Run.CurrentRoom = new MerchantRoom();
locked.Tick();
locked.Run.CurrentRoom = new EventRoom();
locked.Tick();
Expect(locked.Sent.Count == 0, "blocked travel, old source, transitions and unfinished rooms");
locked.Manager.EventSynchronizer.Events.Add(new EventModel());
var evt = locked.Manager.EventSynchronizer.GetEventForPlayer(locked.Bot);
evt.CurrentOptions.Add(new EventOption("choice"));
locked.Tick();
Expect(locked.Sent.Count == 0, "wait for meaningful event choices");
evt.IsFinished = true;
var pending = new TaskCompletionSource();
locked.Manager.EventSynchronizer._pendingOptionTasks.Add(pending.Task);
locked.Tick();
Expect(locked.Sent.Count == 0, "wait for event resolution");
pending.SetResult();
locked.Tick();
Expect(locked.Sent.Count == 1, "event complete");
var single = Make();
single.Run.Map.Grid[0] = new MapPoint(1, 1, MapPointType.Monster);
single.Run.Map.Grid[0].Children.Add(shop);
single.Tick();
Expect(single.Sent.Single().Vote.coord == shop.coord && single.Queries == 0, "single path skips inference");
var invalidPick = Make();
invalidPick.Policy = d => new LegalAction(Verb.Travel, invalidPick.Seat, GameRef.OfMapPoint(shop));
invalidPick.Tick();
Expect(invalidPick.Sent.Single().Vote.coord == elite.coord, "off-path model suggestion rejected");
var stale = Make();
stale.Policy = d => { stale.Manager.MapSelectionSynchronizer.MapGenerationCount++; return d.Actions[0]; };
stale.Tick();
Expect(stale.Sent.Count == 0, "stale choice never submitted");
var routeChecks = checks;
Team EventSeat(VoteMode mode = VoteMode.Independent, bool shared = true)
{
    var team = Make(mode);
    team.Run.CurrentRoom = new EventRoom();
    var sync = team.Manager.EventSynchronizer;
    sync.Events.Add(new EventModel());
    foreach (var ev in sync.Events)
    {
        ev.Owner = team.Run.Players[sync.Events.IndexOf(ev)];
        ev.IsShared = shared;
        ev.CurrentOptions.AddRange([new EventOption("Explore"), new EventOption("Retreat")]);
    }
    return team;
}

var copy = EventSeat(VoteMode.FollowHost);
var es = copy.Manager.EventSynchronizer;
es.Ballots[copy.Run.Players[2]] = 0;
Expect(copy.EventTick() && copy.EventVotes.Count == 0 && copy.Queries == 0, "wait for the human, ignore another AI event vote");
es.Ballots[copy.Human] = 1;
copy.EventTick();
copy.EventTick();
Expect(copy.EventVotes.Single().optionIndex == 1 && copy.Notes.Single().Contains("跟随真人") && copy.Queries == 0,
    "mirror event vote exactly once");
es.Ballots[copy.Human] = 0;
copy.EventTick();
Expect(copy.EventVotes.Count == 2 && copy.EventVotes.Last().optionIndex == 0, "copy host event change before resolution");
copy.Result(0);
copy.Flush();
Expect(copy.Notes.Last().Contains("投票被采纳") && copy.Notes.Last().Contains("Explore"), "accepted shared event vote");
es.Ballots.Clear();
es._pageIndex++;
copy.EventTick();
Expect(copy.EventVotes.Count == 2, "do not reuse host vote on next page");

hostCopies = 0;
for (int i = 0; i < 400; i++)
{
    var mixed = EventSeat(VoteMode.FollowHost);
    mixed.Run.Guests.Add(2);
    es = mixed.Manager.EventSynchronizer;
    es.Ballots[mixed.Human] = 0;
    mixed.EventTick();
    if (mixed.EventVotes.Count != 0) throw new InvalidOperationException("event vote before every human");
    es.Ballots[mixed.Run.Players[2]] = 1;
    for (int again = 0; again < 5; again++) mixed.EventTick();
    if (mixed.EventVotes.Count != 1 || mixed.Queries != 0) throw new InvalidOperationException("event vote not copied once");
    if (mixed.EventVotes[0].optionIndex == 0) hostCopies++;
}
Expect(hostCopies is > 120 and < 280, $"unbiased event vote between two humans ({hostCopies}/400)");

var firstVote = EventSeat();
es = firstVote.Manager.EventSynchronizer;
firstVote.Policy = d => d.Actions[1];
firstVote.Thinking = true;
firstVote.EventTick();
Expect(firstVote.EventVotes.Count == 0, "inference in flight");
firstVote.Thinking = false;
firstVote.EventTick();
firstVote.EventTick();
Expect(firstVote.EventVotes.Single().optionIndex == 1 && es.HostReads == 0 &&
    firstVote.Notes.Single().Contains("自主投票") && firstVote.Notes.Single().Contains("Retreat"), "event vote before any human");
es.Ballots[firstVote.Human] = 0;
firstVote.EventTick();
Expect(firstVote.EventVotes.Count == 1 && firstVote.Queries == 2 && es.HostReads == 0, "independent vote does not track host");
var otherVote = new Team(firstVote.Run, firstVote.Manager, VoteMode.FollowHost, 2, VoteMode.Independent);
otherVote.Policy = d => d.Actions[0];
otherVote.EventTick();
Expect(otherVote.EventVotes.Single().optionIndex == 0 && es.HostReads == 0, "two AI seats vote differently on the same page");
firstVote.Result(0);
otherVote.Result(0);
Expect(firstVote.Notes.Count == 1, "defer journal work until network callback finishes");
es._pageIndex++;
es.Ballots.Clear();
var transition = new TaskCompletionSource();
es._pendingOptionTasks.Add(transition.Task);
firstVote.EventTick();
Expect(firstVote.EventVotes.Count == 1, "old page cannot be voted while resolving");
foreach (var ev in es.Events)
{
    ev.CurrentOptions.Clear();
    ev.CurrentOptions.AddRange([new EventOption("Take"), new EventOption("Give")]);
}
firstVote.Flush();
otherVote.Flush();
Expect(firstVote.Notes.Last().Contains("Explore") && firstVote.Notes.Last().Contains("投票未被采纳") &&
    !firstVote.Notes.Last().Contains("Take") && otherVote.Notes.Last().Contains("投票被采纳"), "capture outcome before replacing buttons");
transition.SetResult();
firstVote.Policy = d => d.Actions[0];
firstVote.EventTick();
Expect(firstVote.EventVotes.Count == 2 && firstVote.EventVotes.Last().pageIndex == 1 &&
    firstVote.EventVotes.Last().optionIndex == 0 && firstVote.Notes.Last().Contains("Take"), "new vote on equal-sized second page");
var humanFirst = EventSeat();
humanFirst.Manager.EventSynchronizer.Ballots[humanFirst.Human] = 1;
humanFirst.EventTick();
Expect(humanFirst.EventVotes.Single().optionIndex == 0 && humanFirst.Manager.EventSynchronizer.HostReads == 0,
    "independent fallback may disagree even after host voted");
var rules = EventSeat();
rules.Manager.EventSynchronizer.GetEventForPlayer(rules.Bot).CurrentOptions[1].Relic = new EventModel();
rules.EventTick();
Expect(rules.EventVotes.Single().optionIndex == 1, "event fallback prefers a relic");
var filtered = EventSeat();
foreach (var ev in filtered.Manager.EventSynchronizer.Events)
{
    ev.CurrentOptions[0].IsLocked = true;
    ev.CurrentOptions[1].WillKillPlayer = bot => bot.Seat == 1;
    ev.CurrentOptions.Add(new EventOption("Already chosen") { WasChosen = true });
    ev.CurrentOptions.Add(new EventOption("Proceed") { IsProceed = true });
    ev.CurrentOptions.Add(new EventOption("Valid"));
}
filtered.EventTick();
Expect(filtered.EventVotes.Single().optionIndex == 4 && filtered.Queries == 0, "skip locked, lethal, disabled and proceed options");
var guarded = EventSeat(VoteMode.FollowHost);
guarded.Manager.EventSynchronizer.Ballots[guarded.Human] = 0;
guarded.Manager.EventSynchronizer.GetEventForPlayer(guarded.Bot).CurrentOptions[0].WillKillPlayer = _ => true;
guarded.EventTick();
Expect(guarded.EventVotes.Single().optionIndex == 1 && guarded.Notes.Single().Contains("改投"), "follow mode respects multiplayer death prevention");
var impossible = EventSeat();
foreach (var opt in impossible.Manager.EventSynchronizer.GetEventForPlayer(impossible.Bot).CurrentOptions) opt.IsLocked = true;
Expect(impossible.EventTick() && impossible.EventVotes.Count == 0, "never send an illegal button index");
var arriving = EventSeat();
arriving.Manager.EventSynchronizer.Events[0].CurrentOptions.Clear();
Expect(arriving.EventTick() && arriving.EventVotes.Count == 0, "wait for options to finish populating across seats");
var alreadyDone = EventSeat();
alreadyDone.Manager.EventSynchronizer.GetEventForPlayer(alreadyDone.Bot).IsFinished = true;
Expect(!alreadyDone.EventTick() && alreadyDone.EventVotes.Count == 0, "finished event allows map routing");
var noBallot = EventSeat();
foreach (var o in noBallot.Manager.EventSynchronizer.GetEventForPlayer(noBallot.Bot).CurrentOptions) o.IsProceed = true;
Expect(!noBallot.EventTick() && noBallot.EventVotes.Count == 0, "proceed-only page is not a ballot");
var stalePage = EventSeat();
stalePage.Policy = d => { stalePage.Manager.EventSynchronizer._pageIndex++; return d.Actions.First(); };
stalePage.EventTick();
Expect(stalePage.EventVotes.Count == 0 && stalePage.Notes.Count == 0, "discard stale event answer");
var personal = EventSeat(VoteMode.FollowHost, shared: false);
personal.Policy = d => d.Actions.Last();
personal.EventTick();
Expect(personal.PersonalChoices.Single().optionIndex == 1 && personal.EventVotes.Count == 0 &&
    personal.Manager.EventSynchronizer.HostReads == 0 && !personal.Notes.Single().Contains("公共事件"), "personal choices stay individual");
int original = checks;
CompatibilityChecks.Run(Make, EventSeat, Expect);
Console.WriteLine($"Passed {checks} offline checks ({routeChecks} configuration/map, {original - routeChecks} event, {checks - original} compatibility).");
