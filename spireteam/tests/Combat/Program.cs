int checks = 0;
void Expect(bool ok, string name)
{
    if (!ok) throw new InvalidOperationException(name);
    checks++;
}
Team Ended(Action<Team>? setup = null)
{
    var t = new Team();
    setup?.Invoke(t);
    t.Tick();
    if (t.Sent.Single() is not EndPlayerTurnAction) throw new Exception("Expected voluntary end");
    t.Resolve();
    return t;
}

var t = Ended();
t.Tick(80);
Expect(t.Sent.Count == 1 && t.policy.Calls == 1, "no changes");
var gift = t.Give();
t.policy.Choose = a => a.FindIndex(x => x.Verb == Verb.PlayCard);
t.Tick(80);
Expect(t.Sent.Last() is UndoEndPlayerTurnAction { Turn: 1 } undo && undo.Owner == t.Bot &&
    t.UndoCount == 1 && t.policy.Calls == 1, "send only a synchronized undo before play");
t.Tick();
t.Tick();
Expect(t.Sent.Count == 2 && t.Notes.Count == 1 && t.Cm.IsPlayerReadyToEndTurn(t.Bot),
    "no duplicate request or false log while undo pending");
t.Resolve();
t.Tick(80);
Expect(t.Sent.Last() is PlayCardAction play && play.Card == gift && play.Target == t.Phase.State.Enemies[0] &&
    t.Plays == 1 && t.policy.Calls == 2, "re-evaluate and play the new card");
Expect(t.Notes.Count == 3 && t.Notes[1].Contains("撤销结束回合") && t.Notes[1].Contains("Gift") &&
    t.Notes[2].Contains("打出"), "battle log records accepted undo before play");
t.Resolve();
t.policy.Choose = a => a.FindIndex(x => x.Verb == Verb.EndTurn);
t.Tick(); t.Resolve(); t.Tick();
Expect(t.UndoCount == 1 && t.Sent.Count == 4 && t.Cm.IsPlayerReadyToEndTurn(t.Bot), "end again without oscillation");
t.Give(key: "Second gift");
t.Tick(80);
Expect(t.UndoCount == 2 && t.Plays == 1, "another gift in the same turn and preserved action count");

t = Ended();
t.Give(2);
t.Tick();
Expect(t.UndoCount == 0, "unaffordable card");
t.Pcs.Energy = 1;
t.Tick();
Expect(t.UndoCount == 0, "not enough energy yet");
t.Pcs.Energy = 2;
t.Tick();
Expect(t.UndoCount == 1, "previous gift becomes playable after energy arrives");
t = Ended(x => x.Give().Stars = 2);
t.Pcs.Stars++;
t.Tick();
Expect(t.UndoCount == 0, "not enough stars");
t.Pcs.Stars++;
t.Tick();
Expect(t.UndoCount == 1, "star cost now affordable");
t = Ended(x => x.Give());
t.Pcs.Hand.Cards.Clear();
t.Give();
t.Tick();
Expect(t.UndoCount == 1, "same count and same card ID, new instance");
t.Resolve();
t.Tick(); t.Resolve();
for (int i = 0; i < 8; i++) t.Tick();
Expect(t.UndoCount == 1 && t.policy.Calls == 2 && t.Sent.Count == 3, "respect decision to hold gift");
t = Ended();
t.Give().Enabled = false;
t.Tick();
Expect(t.UndoCount == 0, "status or unplayable card");
t.Pcs.Hand.Cards[0].Enabled = true;
t.Tick();
Expect(t.UndoCount == 1, "delayed unlock without a separate action id");
t = Ended();
t.Give();
t.Phase.State.Enemies[0].Hittable = false;
t.Tick();
Expect(t.UndoCount == 0, "no valid target");
t.Phase.State.Enemies[0].Hittable = true;
t.Tick();
Expect(t.UndoCount == 1, "target becomes hittable");
t = Ended();
t.policy.Rank = _ => null;
var free = t.Give();
t.Tick(); t.Resolve(); t.Tick();
Expect(t.Sent.Last() is PlayCardAction fallback && fallback.Card == free, "fallback uses new card after undo");

t = Ended();
var transient = t.Give();
t.Tick(); t.Resolve();
t.policy.Busy = true;
t.Tick();
Expect(t.Sent.Count == 2 && t.Notes.Last().Contains("撤销"), "no play before inference finishes");
t.Pcs.Hand.Cards.Remove(transient);
t.policy.Busy = false;
t.Tick();
Expect(t.Sent.Last() is EndPlayerTurnAction, "re-evaluate when the gifted card disappears");

// Without a new legal opportunity the AI must stay ready.
t = Ended();
t.Pcs.Energy += 2;
t.Pcs.Stars++;
t.Tick();
Expect(t.UndoCount == 0, "no usable card after gaining resources");
t = Ended(x => { x.Pcs.Energy = 2; x.Give(2); });
t.Pcs.Hand.Cards.Single().EnergyCost.Cost = 1;
t.Tick();
Expect(t.UndoCount == 1, "cheaper playable card");
t = Ended(x => { x.Pcs.Stars = 2; x.Give().Stars = 2; });
t.Pcs.Hand.Cards.Single().Stars = 1;
t.Tick();
Expect(t.UndoCount == 1, "star discount");
t = Ended(x => x.Give());
t.Pcs.Hand.Cards.Single().CurrentUpgradeLevel++;
t.Tick();
Expect(t.UndoCount == 1, "in-place upgrade");
t = Ended(x => x.Give());
t.Pcs.Energy++;
t.Tick();
Expect(t.UndoCount == 1, "energy support when an existing card can be used");
t = Ended(x => x.Give().HasStarCostX = true);
t.Pcs.Stars++;
t.Tick();
Expect(t.UndoCount == 1, "more stars on a variable-cost card");
t = Ended(x => { x.Give(); x.Give(key: "Other"); });
t.Pcs.Hand.Cards.Reverse();
t.Manager.ActionQueueSet.NextActionId++;
t.Tick();
Expect(t.UndoCount == 0, "reordering old cards does not reopen the turn");
t = Ended();
t.Bot.PotionSlots[0] = new PotionModel(t.Bot) { Usage = PotionUsage.Passive };
t.Tick();
Expect(t.UndoCount == 0, "discard-only potion ignored");
t.Bot.PotionSlots[0] = new PotionModel(t.Bot) { IsQueued = true };
t.Tick();
Expect(t.UndoCount == 0, "queued potion ignored");
t.Bot.PotionSlots[0]!.IsQueued = false;
t.Bot.CanUseOrRemovePotions = false;
t.Tick();
Expect(t.UndoCount == 0, "temporarily locked potion belt");
t.Bot.CanUseOrRemovePotions = true;
t.Tick();
Expect(t.UndoCount == 1, "new usable potion");
t.Resolve();
t.policy.Choose = a => a.FindIndex(x => x.Verb == Verb.UsePotion);
t.Tick();
Expect(t.Sent.Last() is UsePotionAction use && use.Potion == t.Bot.PotionSlots[0] && use.Target == t.Bot.Creature,
    "potion can be used after synchronized undo");
t = Ended(x => x.Bot.PotionSlots[0] = new PotionModel(x.Bot));
t.Bot.PotionSlots.Reverse();
t.Tick();
Expect(t.UndoCount == 0, "moving the same potion between slots");
// Foul Potion hits every player too. It may be discarded in combat but never used.
t = Ended();
t.Bot.PotionSlots[0] = new PotionModel(t.Bot, "FOUL_POTION");
t.Tick();
Expect(t.UndoCount == 0, "Foul Potion does not reopen the turn");
t = new Team();
t.Bot.PotionSlots[0] = new PotionModel(t.Bot, "FOUL_POTION");
t.policy.Choose = a => a.FindIndex(x => x.Verb == Verb.UsePotion);
t.Tick();
Expect(t.Sent.Single() is EndPlayerTurnAction, "a single seat cannot use Foul Potion");
t = new Team();
t.Bot.PotionSlots[0] = new PotionModel(t.Bot, "FOUL_POTION");
t.policy.Choose = a => a.FindIndex(x => x.Verb == Verb.DiscardPotion);
t.Tick();
Expect(t.Sent.Single() is DiscardPotionGameAction, "Foul Potion can be discarded");
t = new Team();
t.Bot.PotionSlots[0] = new PotionModel(t.Bot, "FOUL_POTION");
Team.Universal(t).Rank = a => a.Select(x => x.Verb switch { Verb.UsePotion => 2f, Verb.EndTurn => 1f, _ => 0f }).ToArray();
Team.StepTogether(500, t);
Expect(t.Sent.Single() is EndPlayerTurnAction, "Universal cannot use Foul Potion");
t = Ended();
t.Give().TargetType = TargetType.AnyAlly;
foreach (var player in t.Run.Players.Where(p => p != t.Bot)) player.Creature.IsAlive = false;
t.Tick();
Expect(t.UndoCount == 0, "cannot target a dead ally or oneself");
t.Run.Players[0].Creature.IsAlive = true;
t.Tick();
Expect(t.UndoCount == 1, "valid ally target");

// The end request may not have taken effect by the time the gift arrives.
t = new Team();
t.Tick();
t.Give();
t.Tick();
Expect(t.Sent.Count == 1 && t.UndoCount == 0, "no undo while the end request is queued");
t.Resolve();
t.Tick();
Expect(t.UndoCount == 1, "notice a gift delivered while ending");
t.Resolve(canceled: true);
t.Tick(); t.Tick();
Expect(t.UndoCount == 1 && t.Notes.Count == 1 && t.Sent.Count == 2, "canceled undo is not a successful resume");
t = new Team();
t.Phase.PlayersReadyToEndTurn.Add(t.Bot);
t.Give();
t.Tick();
Expect(t.Sent.Count == 0 && t.policy.Calls == 0, "never undo a forced end");
t = Ended();
var peer = new Team(t);
peer.Tick(); peer.Resolve();
peer.Give();
t.Tick();
Expect(t.UndoCount == 0 && t.Cm.IsPlayerReadyToEndTurn(t.Bot), "other AI received the gift");
peer.Tick();
Expect(peer.UndoCount == 1 && peer.Sent.Last().Owner == peer.Bot, "only the recipient requests undo");
peer.Resolve();
t.Tick();
Expect(t.UndoCount == 0 && !peer.Cm.IsPlayerReadyToEndTurn(peer.Bot), "two independent AI end states");
t = Ended(x => x.Run.Players.RemoveAt(2));
t.Give();
t.Tick();
Expect(t.UndoCount == 1, "local two-seat host");
t = Ended();
t.Phase.PlayersReadyToEndTurn.Add(t.Run.Players[0]);
t.Cm.PlayerActionsDisabled = true;
t.Give();
t.Tick();
Expect(t.UndoCount == 1 && t.Cm.IsPlayerReadyToEndTurn(t.Run.Players[0]),
    "host ended but guest still active, do not change the host ready flag");

void Refuse(string reason, Action<Team> block)
{
    var ended = Ended();
    ended.Give();
    block(ended);
    for (int i = 0; i < 3; i++) ended.Tick();
    Expect(ended.Sent.Count == 1 && ended.Notes.Count == 1, reason);
}
Refuse("all players ready", x => x.Phase.PlayersReadyToEndTurn.UnionWith(x.Run.Players));
#if STS2_BETA
Refuse("game disallows taking back this turn", x => x.Cm.CannotUndo = true);
#endif
Refuse("turn closing phase 1", x => x.Phase.EndingPlayerTurnPhaseOne = true);
Refuse("turn closing phase 2", x => x.Phase.EndingPlayerTurnPhaseTwo = true);
Refuse("post-play effects", x => x.Pcs.Phase = PlayerTurnPhase.AutoPostPlay);
Refuse("enemy side", x => x.Phase.State.CurrentSide = CombatSide.Enemy);
Refuse("another seat's extra turn", x => x.Phase.PlayersTakingExtraTurn.Add(x.Run.Players[0]));
Refuse("player dead", x => x.Bot.Creature.IsAlive = false);
Refuse("combat over", x => x.Cm.IsEnding = true);
Refuse("combat inactive", x => x.Phase.IsInProgress = false);
Refuse("combat paused", x => x.Cm.IsPaused = true);
Refuse("non-play phase", x => x.Manager.ActionQueueSynchronizer.CombatState = ActionSynchronizerCombatState.NotPlayPhase);
Refuse("executor paused", x => x.Manager.ActionExecutor.IsPaused = true);
Refuse("executor running", x => x.Manager.ActionExecutor.IsRunning = true);
Refuse("gift effect still resolving", x => x.Cm.ExecutingEffect = true);
Refuse("other actions still queued", x => x.Manager.ActionQueueSet.IsEmpty = false);
Refuse("no bot queue", x => x.Manager.ActionQueueSet._actionQueues.Remove(x.Queue));
Refuse("queue paused", x => x.Queue.isPaused = true);
Refuse("card queue canceling", x => x.Queue.IsCancellingPlayCardActions = true);
Refuse("player queue canceling", x => x.Queue.isCancellingPlayerDrivenCombatActions = true);
Refuse("combat queue canceling", x => x.Queue.isCancellingCombatActions = true);
Refuse("old end from previous turn", x => x.Pcs.TurnNumber++);
Refuse("same turn number but new fight", x =>
{
    x.Cm._turnState = new CombatTurnState(new CombatState(x.Run.Players));
    x.Phase.PlayersReadyToEndTurn.Add(x.Bot);
});
t = Ended();
t.Give();
t.Cm.ExecutingEffect = true;
t.Tick();
t.Cm.ExecutingEffect = false;
t.Tick(80);
Expect(t.UndoCount == 1, "resume once the effect resolves");
t = Ended();
t.Phase.PlayersTakingExtraTurn.Add(t.Bot);
t.Give();
t.Tick();
Expect(t.UndoCount == 1, "the AI takes part in this extra turn");
t = Ended();
t.Phase.PlayersReadyToEndTurn.Clear();
t.Pcs.TurnNumber++;
t.Give();
t.policy.Choose = a => a.FindIndex(x => x.Verb == Verb.PlayCard);
t.Tick();
Expect(t.UndoCount == 0 && t.Sent.Last() is PlayCardAction, "normal turn begins without a phantom undo");
t = new Team();
t.policy.Choose = actions => actions.FindIndex(a => a.Verb == Verb.PlayCard);
for (int i = 0; i < 55; i++)
{
    t.Give();
    t.Tick();
    t.Resolve();
}
t.Give();
t.Tick(); t.Resolve();
t.Give();
t.Tick();
Expect(t.Plays == 55 && t.Sent.Last() is EndPlayerTurnAction && t.UndoCount == 0, "respect per-turn action cap");

// Local errors must not leave a seat waiting forever on an action that was never queued.
Expect(Entry.Errors.Count == 0, "ordinary checks did not throw");
t = Ended(x => x.Give().EnergyCost.FailsDuringSnapshot = true);
Expect(Entry.Errors.Count == 0 && t.Cm.IsPlayerReadyToEndTurn(t.Bot), "broken modifier does not block voluntary end");
t = new Team { FailSubmit = true };
try { t.Tick(); } catch (IOException) { }
t.FailSubmit = false;
t.Tick();
Expect(t.Sent.Single() is EndPlayerTurnAction && t.Notes.Count == 1, "end can retry after failed submission");
t.Resolve();
t = Ended();
t.Give();
t.FailSubmit = true;
t.Tick();
t.FailSubmit = false;
t.Tick(); t.Give(); t.Tick();
Expect(t.UndoCount == 0 && t.Notes.Count == 1 && t.policy.Calls == 1, "failed undo is final, no retry or speculative play");

foreach (string failure in new[] { "canceled", "ignored", "faulted" })
{
    t = Ended();
    t.Give();
    t.Tick();
    t.Resolve(canceled: failure == "canceled", ignored: failure == "ignored", faulted: failure == "faulted");
    t.Tick(); t.Give(); t.Tick();
    Expect(t.Cm.IsPlayerReadyToEndTurn(t.Bot) && t.UndoCount == 1 && t.Sent.Count == 2 &&
        t.Notes.Count == 1 && t.policy.Calls == 1, failure + " undo stops without a false resume");
    t.Phase.PlayersReadyToEndTurn.Clear();
    t.Pcs.TurnNumber++;
    t.Tick();
    Expect(t.Sent.Last() is EndPlayerTurnAction { Turn: 2 }, failure + " undo does not block next turn");
}
t = Ended(x => x.Give());
t.Pcs.Hand.Cards[0].EnergyCost.FailsDuringSnapshot = true;
t.Tick(); t.Give(); t.Tick();
Expect(t.UndoCount == 0 && t.Notes.Count == 1, "optional recheck failure leaves the turn ended");

// A late seat must not even start a combat inference until the human
// phase permits playing. Only the selected bot's timing changes.
t = new Team(after: true);
var host = t.Run.Players[0];
var guest = t.Run.Players[2];
var first = t.Give();
t.policy.Choose = a => a.FindIndex(x => x.Verb == Verb.PlayCard);
t.Tick();
Expect(t.policy.Calls == 0 && t.Sent.Count == 0 && t.Notes.Count == 0, "wait before choosing anything");
Expect(HumanTurns.Read(t.Run, t.Manager, t.Cm) == new HumanTurns(0, 2), "two humans initially active");
t.Phase.PlayersReadyToEndTurn.Add(host);
t.Cm.PlayerActionsDisabled = true;
t.Tick();
Expect(t.policy.Calls == 0 && HumanTurns.Read(t.Run, t.Manager, t.Cm) == new HumanTurns(1, 2), "guest still active");
t.Phase.PlayersReadyToEndTurn.Add(guest);
t.Manager.ActionQueueSet.IsEmpty = false;
t.Tick();
Expect(t.policy.Calls == 0, "last human's effect still queued");
t.Manager.ActionQueueSet.IsEmpty = true;
t.Manager.ActionExecutor.IsRunning = true;
t.Tick();
Expect(t.policy.Calls == 0, "last human's effect still executing");
t.Manager.ActionExecutor.IsRunning = false;
t.Cm.IsPaused = true;
t.Tick();
Expect(t.policy.Calls == 0, "late AI stays idle during a game pause even after all humans end");
t.Cm.IsPaused = false;
t.policy.Busy = true;
t.Tick();
Expect(t.policy.Calls == 1 && t.Sent.Count == 0, "all humans ended, initial inference pending");
t.Phase.PlayersReadyToEndTurn.Remove(guest);
t.Tick();
Expect(t.policy.Invalidations == 1 && t.policy.Calls == 1 && t.Sent.Count == 0, "pause and invalidate on human undo");
t.Pcs.Hand.Cards.Remove(first);
var replacement = t.Give(key: "New choice");
t.policy.Busy = false;
t.Tick();
Expect(t.policy.Calls == 1 && t.Sent.Count == 0, "decision stays suspended");
t.Phase.PlayersReadyToEndTurn.Add(guest);
t.Tick();
Expect(t.Sent.Single() is PlayCardAction changed && changed.Card == replacement, "re-evaluate the live hand");
t.Resolve();
t.Phase.PlayersReadyToEndTurn.Remove(host);
t.policy.Choose = a => a.FindIndex(x => x.Verb == Verb.EndTurn);
t.Tick();
Expect(t.Sent.Count == 1, "undo between two actions pauses voluntary ending too");
t.Phase.PlayersReadyToEndTurn.Add(host);
t.Tick(); t.Resolve();
Expect(t.Sent.Count == 2 && t.Cm.AllPlayersReadyToEndTurn(), "submit ordinary end without holding the last seat");
t.Phase.PlayersReadyToEndTurn.Clear();
t.Pcs.TurnNumber++;
t.Tick();
Expect(t.Sent.Count == 2, "next turn waits again");
t.Bot.PotionSlots[0] = new PotionModel(t.Bot);
t.policy.Choose = a => a.FindIndex(x => x.Verb == Verb.UsePotion);
t.Tick();
Expect(t.Sent.Count == 2, "potions are also gated");
t.Phase.PlayersReadyToEndTurn.UnionWith([host, guest]);
t.Tick();
Expect(t.Sent.Last() is UsePotionAction, "potion still chosen by the model");

t = new Team(after: true);
t.Run.Players.RemoveAt(2);
t.policy.Rank = _ => null;
t.Give();
t.Tick();
Expect(t.Sent.Count == 0, "late rule applies to local fallback too");
t.Phase.PlayersReadyToEndTurn.Add(t.Run.Players[0]);
t.Tick();
Expect(t.Sent.Single() is PlayCardAction, "local host ended");

t = new Team(after: true);
t.Run.Players[0].Creature.IsAlive = false;
t.Manager.RunLobby.PlayerIds.Remove(300);
t.Tick();
Expect(t.Sent.Single() is EndPlayerTurnAction, "no wait on dead or disconnected humans");
t = new Team(after: true);
t.Run.Players[0].Creature.IsAlive = false;
t.Manager.RunLobby.PlayerIds.Remove(300);
t.Manager.RunLobby.PlayerIds.Add(300);
t.Tick();
Expect(t.Sent.Count == 0 && HumanTurns.Read(t.Run, t.Manager, t.Cm) == new HumanTurns(0, 1), "reconnected human takes part");
t.Phase.PlayersTakingExtraTurn.Add(t.Bot);
t.Tick();
Expect(t.Sent.Single() is EndPlayerTurnAction, "bot-only extra turn has no human dependency");
t = new Team(after: true);
t.Phase.PlayersTakingExtraTurn.Add(t.Run.Players[0]);
t.Phase.PlayersReadyToEndTurn.Add(t.Run.Players[0]);
t.Tick();
Expect(t.Sent.Count == 0, "do not act on a human-only extra turn");

t = new Team(after: true);
peer = new Team(t, after: true);
t.Tick(); peer.Tick();
Expect(t.Sent.Count == 0 && peer.Sent.Count == 0, "both late seats wait on the host");
t.Phase.PlayersReadyToEndTurn.Add(t.Run.Players[0]);
t.Tick(); peer.Tick();
Expect(t.Sent.Count == 1 && peer.Sent.Count == 0, "first late seat acts without waiting on second, queue respected");
t.Resolve(); peer.Tick(); peer.Resolve();
Expect(t.Cm.AllPlayersReadyToEndTurn(), "two late bots cannot deadlock");
t = new Team();
peer = new Team(t, after: true);
t.Tick(); t.Resolve(); peer.Tick();
Expect(t.Sent.Count == 1 && peer.Sent.Count == 0, "mixed orders independent");
t.Phase.PlayersReadyToEndTurn.Add(t.Run.Players[0]);
peer.Tick(); peer.Resolve();
Expect(t.Cm.AllPlayersReadyToEndTurn(), "mixed orders finish normally");

t = new Team(after: true);
peer = new Team(t);
t.Phase.PlayersReadyToEndTurn.Add(t.Run.Players[0]);
t.Tick(); t.Resolve();
t.Phase.PlayersReadyToEndTurn.Remove(t.Run.Players[0]);
t.Give(); t.Tick();
Expect(t.UndoCount == 1, "late bot can still request a native undo on a gift");
t.Resolve();
t.policy.Choose = a => a.FindIndex(x => x.Verb == Verb.PlayCard);
t.Tick();
Expect(t.Sent.Count == 2 && t.policy.Calls == 1, "a successful undo does not bypass a human who resumed");
t.Phase.PlayersReadyToEndTurn.Add(t.Run.Players[0]);
t.Tick();
Expect(t.Sent.Last() is PlayCardAction && t.policy.Calls == 2, "resumed bot uses the current state after humans");
Expect(Entry.Errors.Count == 0, "no error logging on expected undo or timing paths");

SmartChecks.Run(Expect);
JointChecks.Run(Expect);
RecoveryChecks.Run(Expect);
Console.WriteLine($"Passed {checks} offline combat checks.");
