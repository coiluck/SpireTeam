internal static class SmartChecks
{
    private static CardModel InHand(Player p, string id, int upgrade = 0)
    {
        var card = new CardModel(p, id) { CurrentUpgradeLevel = upgrade };
        p.PlayerCombatState!.Hand.Cards.Add(card);
        return card;
    }

    private static Team Attacker(string? human = null, int upgrade = 0)
    {
        var t = new Team(smart: true);
        t.Give(key: "STRIKE_IRONCLAD");
        if (human != null) InHand(t.Run.Players[0], human, upgrade);
        return t;
    }

    private static Creature Enemy(Team t) => t.Phase.State.Enemies[0];
    private static PowerModel Apply(Team t, string key, int amount = 1, Creature? source = null)
    {
        var power = new PowerModel(key, amount, source ?? t.Run.Players[0].Creature);
        Enemy(t).Powers.Add(power);
        return power;
    }

    private static Team Ended(Action<Team>? prepare = null)
    {
        var t = Attacker();
        prepare?.Invoke(t);
        t.Tick();
        if (t.Sent.Single() is not EndPlayerTurnAction) throw new Exception("Expected smart voluntary end");
        t.Resolve();
        return t;
    }

    internal static void Run(Action<bool, string> expect)
    {
        void Held(Team bot, SmartWait reason, string name) =>
            expect(bot.Wait == reason && bot.Sent.Count == 0 && bot.policy!.Calls == 0, name);

        var t = Attacker();
        var human = t.Run.Players[0];
        human.Deck.Cards.Add(new(human, "KNOCKDOWN"));
        t.Tick();
        expect(t.Sent.Count == 1, "undrawn cards never cause a wait");
        t = Attacker("KNOCKDOWN");
        human = t.Run.Players[0];
        t.Tick();
        Held(t, SmartWait.Human, "generated playable support in hand");
        human.PlayerCombatState!.Hand.Cards[0].EnergyCost.Cost = 1;
        human.PlayerCombatState.Energy = 0;
        t.Tick();
        expect(t.Sent.Count == 1 && t.Wait == SmartWait.None, "unaffordable human support releases the gate");
        t = Attacker("KNOCKDOWN");
        human = t.Run.Players[0];
        t.Tick();
        t.Phase.PlayersReadyToEndTurn.Add(human);
        t.Tick();
        expect(t.Wait == SmartWait.None && t.policy!.Calls == 1, "irrelevant other human is not a dependency");

        foreach (string id in new[] { "FLANKING", "KNOCKDOWN", "TAG_TEAM", "UNDERWORLD", "BEAM_CELL",
            "BASH", "HIGH_FIVE", "UPPERCUT", "METEOR_SHOWER", "COORDINATE", "BLAZE", "CONCOCT", "HOBBLING_SHOT" })
        {
            t = Attacker(id);
            t.Tick();
            Held(t, SmartWait.Human, "playable support " + id);
        }
        foreach (string id in new[] { "BULLY", "DISMANTLE", "VICIOUS", "MOLTEN_FIST", "NAIL", "UPROOT",
            "LIFT", "ENERGY_SURGE", "TUTOR", "THE_BALL", "OTHER_MOD.BASH", "UNKNOWN" })
        {
            t = Attacker(id);
            t.Tick();
            expect(t.Sent.Count == 1, "non-amplifier, unmet condition or unknown card " + id);
        }
        t = Attacker("NAIL");
        Apply(t, "IMPALED_POWER");
        t.Tick();
        Held(t, SmartWait.Human, "beta conditional support checks live state");
        t = Attacker("ONE_FOR_ALL");
        t.Pcs.Hand.Cards.Single().EnergyCost.CostsX = true;
        t.Tick();
        expect(t.Sent.Count == 1, "zero energy X attack does not qualify");
        t = Attacker("ONE_FOR_ALL");
        t.Tick();
        Held(t, SmartWait.Human, "zero-cost attack benefits from One for All");
        t.Bot.Creature.Powers.Add(new("ONE_FOR_ALL_POWER", 3));
        t.Tick();
        expect(t.Sent.Count == 1, "zero-cost bonus landed");
        t = Attacker("BASH");
        t.Pcs.Hand.Cards.Single().Type = CardType.Skill;
        t.Tick();
        expect(t.Sent.Count == 1, "no usable attack does not wait");
        t = Attacker("BASH");
        Enemy(t).Hittable = false;
        t.Tick();
        expect(t.Sent.Count == 1, "no hittable enemy does not wait");

        t = Attacker("KNOCKDOWN", 1);
        Apply(t, "VULNERABLE_POWER");
        Apply(t, "FLANKING_POWER", 2);
        t.Tick();
        Held(t, SmartWait.Human, "lesser boosts cannot spend the opportunity for triple damage");
        Apply(t, "KNOCKDOWN_POWER", 3, t.Bot.Creature);
        t.Tick();
        Held(t, SmartWait.Human, "cannot use one's own knockdown");
        Apply(t, "KNOCKDOWN_POWER", 3);
        t.Tick();
        expect(t.Sent.Count == 1 && t.Wait == SmartWait.None, "teammate triple effect releases promptly");
        t = Attacker("FLANKING");
        Apply(t, "FLANKING_POWER", 2, t.Bot.Creature);
        t.Tick();
        Held(t, SmartWait.Human, "own flanking ignored");
        t.Phase.State._enemies.Add(new Creature { Hittable = false });
        t.Phase.State.Enemies.Last().Powers.Add(new("FLANKING_POWER", 2, t.Run.Players[0].Creature));
        t.Tick();
        Held(t, SmartWait.Human, "effect on an unreachable opponent ignored");
        t.Phase.State._enemies.Last().Hittable = true;
        var second = t.Phase.State._enemies.Last();
        var attack = t.Pcs.Hand.Cards.Single();
        t.policy!.Choose = rows =>
        {
            expect(rows.Count == 3 && rows[0].Target.Object == Enemy(t) && rows[1].Target.Object == second &&
                rows[2].Verb == Verb.EndTurn, "all legal rows preserved in original order");
            return 0;
        };
        t.Tick();
        expect(t.Sent.Single() is PlayCardAction play && play.Card == attack && play.Target == Enemy(t),
            "respect policy targeting the unboosted enemy");
        t = Attacker("THUNDERCLAP");
        t.Phase.State._enemies.Add(new());
        Apply(t, "VULNERABLE_POWER");
        t.Tick();
        Held(t, SmartWait.Human, "single debuff does not satisfy area potential");
        t.Phase.State._enemies.Last().Powers.Add(new("VULNERABLE_POWER"));
        t.Tick();
        expect(t.Sent.Count == 1, "area condition satisfied");
        t = Attacker("UNDERWORLD");
        t.Bot.Creature.Powers.Add(new("UNDERWORLD_POWER"));
        t.Tick();
        Held(t, SmartWait.Human, "own Underworld ignored");
        t.Run.Players[0].Creature.Powers.Add(new("UNDERWORLD_POWER"));
        t.Tick();
        expect(t.Sent.Count == 1, "Underworld on another player");

        t = Attacker("BASH");
        human = t.Run.Players[0];
        var used = InHand(human, "BASH");
        t.Tick();
        t.Tick(4800);
        Held(t, SmartWait.Human, "first wait within five seconds");
        human.PlayerCombatState!.Hand.Cards.Remove(used);
        t.Cm.History.Entries.Add(new CardPlayFinishedEntry(new(human, used)));
        t.Tick(200);
        Held(t, SmartWait.Human, "a completed human play starts one new window if another card remains");
        t.Cm.History.Entries.Add(new CardPlayFinishedEntry(new(t.Bot, t.Pcs.Hand.Cards[0])));
        t.Cm.History.Entries.Add(new CardPlayFinishedEntry(new(human, used), false));
        t.Manager.ActionQueueSet.NextActionId++;
        t.Tick(4840);
        Held(t, SmartWait.Human, "new window remains bounded");
        t.Tick(160);
        expect(t.Sent.Count == 1, "AI plays, old plays and queue revisions cannot extend the wait");
        t = Attacker("BASH");
        t.Tick();
        t.Run.Players[0].PlayerCombatState!.Hand.Cards.Clear();
        t.Tick();
        expect(t.Sent.Count == 1, "immediate release after last opportunity leaves hand");
        t = Attacker("BASH");
        InHand(t.Run.Players[2], "FLANKING");
        Apply(t, "VULNERABLE_POWER");
        t.Tick();
        Held(t, SmartWait.Human, "second human can provide a stronger effect");
        t.Manager.RunLobby.PlayerIds.Remove(300);
        t.policy!.Busy = true;
        t.Tick();
        expect(t.policy.Calls == 1 && t.Wait == SmartWait.None, "ignore disconnected human");
        t.Manager.RunLobby.PlayerIds.Add(300);
        t.Tick();
        expect(t.policy.Calls == 1 && t.policy.Invalidations == 1, "reconnect revokes pending result");
        t.Run.Players[2].Creature.IsAlive = false;
        t.Tick();
        expect(t.policy.Calls == 2, "dead human ignored");
        t = Attacker("BASH");
        t.Phase.PlayersTakingExtraTurn.Add(t.Bot);
        t.Tick();
        expect(t.Sent.Count == 1, "bot-only extra turn");
        t = Attacker("KNOCKDOWN");
        t.Phase.PlayersReadyToEndTurn.Add(t.Run.Players[0]);
        t.policy!.Busy = true;
        t.Tick();
        t.Phase.PlayersReadyToEndTurn.Clear();
        t.Tick();
        expect(t.policy.Invalidations == 1 && t.Sent.Count == 0 && t.Wait == SmartWait.Human,
            "human undo while policy is thinking");
        t.policy.Busy = false;
        t.Give(key: "BELIEVE_IN_YOU").TargetType = TargetType.AnyAlly;
        t.policy.Choose = rows => rows.FindIndex(a => a.Verb == Verb.PlayCard && a.Source.Card.Id.Entry.StartsWith("STRIKE"));
        t.Tick();
        expect(t.Sent.Single() is PlayCardAction action && action.Card.Id.Entry.StartsWith("STRIKE"),
            "own support releases the gate without forcing support");
        t = Attacker("FLANKING");
        var help = t.Give(2, "KNOCKDOWN");
        t.Tick();
        Held(t, SmartWait.Human, "unaffordable support is not a reason to go first");
        t.Pcs.Energy = 2;
        help.Enabled = false;
        t.Tick();
        Held(t, SmartWait.Human, "hook-blocked support ignored");
        help.Enabled = true;
        t.Tick();
        expect(t.Sent.Single() is EndPlayerTurnAction, "policy may decline to play any card");
        t = Attacker("FLANKING");
        t.Give(key: "LIFT").TargetType = TargetType.AnyAlly;
        t.Run.Players[0].Creature.Hittable = t.Run.Players[2].Creature.Hittable = false;
        t.Tick();
        Held(t, SmartWait.Human, "no valid ally for a targeted support");
        t.Run.Players[0].Creature.Hittable = true;
        t.Tick();
        expect(t.Sent.Count == 1, "legal defensive support has priority over human support");

        Orders(expect);
        Recheck(expect);
        expect(Entry.Errors.Count == 0, "no unexpected errors in Smart");
    }

    private static void Orders(Action<bool, string> expect)
    {
        // Run the same order in reverse polling order, including ties.
        foreach (var (low, high) in new[] { ("STRIKE", "LIFT"), ("LIFT", "TUTOR"),
            ("TUTOR", "BELIEVE_IN_YOU"), ("ENERGY_SURGE", "BLAZE"), ("BLAZE", "BASH"),
            ("BASH", "THUNDERCLAP"), ("THUNDERCLAP", "TAG_TEAM"), ("TAG_TEAM", "FLANKING"),
            ("FLANKING", "KNOCKDOWN") })
        foreach (bool reverse in new[] { false, true })
        {
            var a = Attacker("KNOCKDOWN", 1);
            var b = new Team(a, smart: true);
            var c = new Team(a, smart: true);
            a.Give(key: low);
            b.Give(key: high).CurrentUpgradeLevel = 1;
            c.Give(key: high).CurrentUpgradeLevel = 1;
            var pending = reverse ? new[] { c, b, a } : new[] { a, b, c };
            foreach (var bot in pending) bot.Tick();
            expect(b.Sent.Count == 1 && a.Sent.Count + c.Sent.Count == 0,
                $"strongest provider wins tie deterministically {low}/{high}/{reverse}");
            b.Resolve();
            foreach (var bot in pending) bot.Tick();
            expect(c.Sent.Count == 1 && a.Sent.Count == 0, $"second provider can act {low}/{high}/{reverse}");
            c.Resolve();
            a.Tick();
            expect(low == "STRIKE" ? a.Wait == SmartWait.Human : a.Sent.Count == 1, "remaining seat can progress");
            if (low == "STRIKE")
            {
                a.Phase.PlayersReadyToEndTurn.Add(a.Run.Players[0]);
                a.Tick();
                expect(a.Sent.Count == 1, "no circular wait after human ends");
            }
        }
        var t = Attacker();
        var peer = new Team(t, after: true);
        peer.Give(key: "KNOCKDOWN");
        t.Tick(); peer.Tick();
        expect(t.Sent.Count == 1 && peer.Sent.Count == 0, "do not wait behind a manually delayed seat");
        t = Attacker();
        peer = new Team(t, smart: true);
        peer.Give(key: "KNOCKDOWN");
        peer.Queue.isPaused = true;
        t.Tick();
        expect(t.Sent.Count == 1, "paused bot cannot reserve priority");
        t = Attacker();
        peer = new Team(t, smart: true);
        peer.Give(1, "FLANKING");
        t.Tick();
        expect(t.Sent.Count == 1, "unplayable bot support ignored");
        t = Attacker();
        peer = new Team(t);
        peer.Give(key: "BASH");
        t.Tick();
        expect(t.Wait == SmartWait.Ally && t.Sent.Count == 0, "an immediate bot may lead a smart bot");
        t.Manager.RunLobby.PlayerIds.Remove(peer.Bot.NetId);
        t.Tick();
        expect(t.Sent.Count == 1, "absent bot cannot hold the turn");
        t = Attacker("FLANKING");
        peer = new Team(t, smart: true);
        peer.Give();
        t.Tick(); peer.Tick();
        expect(t.Wait == SmartWait.Human && peer.Wait == SmartWait.Human, "no dependency on a human-waiting AI");
        Apply(t, "FLANKING_POWER", 2);
        peer.Tick(); peer.Resolve(); t.Tick();
        expect(peer.Sent.Count == 1 && t.Sent.Count == 1, "both released by the same real effect");
    }

    private static void Recheck(Action<bool, string> expect)
    {
        foreach (var (id, value) in new[] { ("VULNERABLE_POWER", 1), ("TAG_TEAM_POWER", 1),
            ("KNOCKDOWN_POWER", 2), ("FLANKING_POWER", 2) })
        {
            var t = Ended();
            Apply(t, id, value);
            t.Tick();
            expect(t.UndoCount == 1 && t.policy!.Calls == 1 && t.Notes.Count == 1, "native undo only for " + id);
            t.Resolve(); t.Tick();
            expect(t.Sent.Last() is EndPlayerTurnAction && t.Notes[1].Contains("攻击获得增伤"),
                "let model end again after " + id);
            t.Resolve(); t.Tick();
            expect(t.UndoCount == 1 && t.policy!.Calls == 2, "no oscillation on unchanged effect " + id);
        }
        var s = Ended(t => Apply(t, "VULNERABLE_POWER"));
        Enemy(s).Powers[0].Amount++;
        Apply(s, "FLANKING_POWER", 2, s.Bot.Creature);
        Apply(s, "WEAK_POWER", 3);
        s.Tick();
        expect(s.UndoCount == 0, "duration, own flanking or unrelated effect does not reopen");
        s.Bot.Creature.Powers.Add(new("STRENGTH_POWER", 2));
        s.Tick();
        expect(s.UndoCount == 1, "actual strength increase");
        s.Resolve(ignored: true);
        Apply(s, "KNOCKDOWN_POWER", 3);
        s.Tick(); s.Tick();
        expect(s.Sent.Count == 2 && s.policy!.Calls == 1 && s.Notes.Count == 1, "rejected undo is final");
        s = Ended();
        s.Pcs.Hand.Cards.Single().Enabled = false;
        Apply(s, "KNOCKDOWN_POWER", 3);
        s.Tick();
        expect(s.UndoCount == 0, "effect without a legal attack does not reopen");
        s = Ended();
        s.Phase.PlayersReadyToEndTurn.UnionWith(s.Run.Players);
        Apply(s, "FLANKING_POWER", 2);
        s.Tick();
        expect(s.UndoCount == 0 && s.Cm.AllPlayersReadyToEndTurn(), "never hold the last end");
        s = Ended(t => t.Pcs.Hand.Cards.Single().TargetType = TargetType.AllEnemies);
        Apply(s, "VULNERABLE_POWER");
        s.Tick();
        expect(s.UndoCount == 1, "area attacks see target improvements");
        s = Ended();
        s.Give(key: "BASH");
        s.Tick(); s.Resolve(); s.Tick();
        expect(s.UndoCount == 1 && s.policy!.Calls == 2, "gift still reopens a smart seat");
        foreach (bool after in new[] { false, true })
        {
            s = new Team(after: after);
            _ = new Team(s);
            s.Phase.PlayersReadyToEndTurn.Add(s.Run.Players[0]);
            s.Give();
            s.Tick(); s.Resolve();
            Apply(s, "KNOCKDOWN_POWER", 3);
            s.Tick();
            expect(s.UndoCount == 0, "v0.4 modes unchanged on damage changes");
        }
    }
}
