internal static class SmartChecks
{
    private static Creature Enemy(Team t) => t.Phase.State.Enemies[0];
    private static PowerModel Apply(Team t, string key, int amount = 1, Creature? source = null)
    {
        var power = new PowerModel(key, amount, source ?? t.Run.Players[0].Creature);
        Enemy(t).Powers.Add(power);
        return power;
    }

    private static Team Ended(Action<Team>? prepare = null)
    {
        var t = new Team(smart: true);
        t.Give(key: "STRIKE_IRONCLAD");
        prepare?.Invoke(t);
        t.Tick();
        if (t.Sent.Single() is not EndPlayerTurnAction) throw new Exception("Expected smart voluntary end");
        t.Resolve();
        return t;
    }

    internal static void Run(Action<bool, string> expect)
    {
        foreach (var (id, value) in new[] { ("VULNERABLE_POWER", 1), ("TAG_TEAM_POWER", 1),
            ("KNOCKDOWN_POWER", 2), ("FLANKING_POWER", 2) })
        {
            var t = Ended();
            Apply(t, id, value);
            t.Tick();
            expect(t.UndoCount == 1 && t.policy.Calls == 1 && t.Notes.Count == 1, "native undo only for " + id);
            t.Resolve(); t.Tick();
            expect(t.Sent.Last() is EndPlayerTurnAction && t.Notes[1].Contains("攻击获得增伤"),
                "let model end again after " + id);
            t.Resolve(); t.Tick();
            expect(t.UndoCount == 1 && t.policy.Calls == 2, "no oscillation on unchanged effect " + id);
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
        expect(s.Sent.Count == 2 && s.policy.Calls == 1 && s.Notes.Count == 1, "rejected undo is final");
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
        expect(s.UndoCount == 1 && s.policy.Calls == 2, "gift still reopens a smart seat");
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
        expect(Entry.Errors.Count == 0, "no unexpected errors in Smart");
    }
}
