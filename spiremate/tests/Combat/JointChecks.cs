// Exercise the production joint dispatcher with deterministic model scores.
// Tests control the scores and time, never the mask, readiness or final submit.
internal static class JointChecks
{
    private static CardModel HumanCard(Team t, int slot = 0)
    {
        var p = t.Run.Players[slot];
        var card = new CardModel(p, "TEST_SUPPORT");
        p.PlayerCombatState!.Hand.Cards.Add(card);
        return card;
    }

    private static float[] PreferHuman(List<LegalAction> rows) =>
        rows.Select(a => a.Verb == Verb.PlayCard ? 10f - a.Seat : 0f).ToArray();

    internal static void Run(Action<bool, string> expect)
    {
        var a = new Team(smart: true);
        var b = new Team(a, smart: true);
        var c = new Team(a, smart: true);
        var model = Team.Universal(a, b, c);
        var card = HumanCard(a);
        a.Give(); b.Give(); c.Give();
        model.Rank = rows =>
        {
            expect(rows.Count == 8 && rows.Select(row => row.Seat).Distinct().Count() == 4,
                "all human and AI legal rows survive joint enumeration");
            return PreferHuman(rows);
        };
        Team.StepTogether(100, c, b, a);
        expect(a.Wait == SmartWait.Human && b.Wait == SmartWait.Human && c.Wait == SmartWait.Human,
            "joint human preference pauses three smart seats");
        Team.StepTogether(4900, a, b, c);
        expect(model.Calls == 1 && a.Sent.Count + b.Sent.Count + c.Sent.Count == 0,
            "idle board holds scores without polling the actor");
        Team.StepTogether(100, c, b, a);
        expect(a.Sent.Single() is PlayCardAction && a.Wait == SmartWait.None && b.Wait == SmartWait.None &&
            c.Wait == SmartWait.None && model.Calls == 1, "deadline chooses highest AI independent of polling order");
        model.Rank = PreferHuman;
        a.Resolve();
        a.Cm.History.Entries.Add(new CardPlayFinishedEntry(new(a.Bot, new(a.Bot, "AI_PLAY"))));
        Team.StepTogether(500, a, b, c);
        expect(b.Sent.Single() is PlayCardAction && c.Sent.Count == 0 && model.Calls == 2,
            "AI actions cannot give the next seat another five-second delay");
        b.Resolve();
        a.Cm.History.Entries.Add(new CardPlayFinishedEntry(new(a.Run.Players[0], card)));
        Team.StepTogether(500, a, b, c);
        expect(c.Wait == SmartWait.Human && c.Sent.Count == 0 && model.Calls == 3,
            "a completed human card re-arms the wait even with the same legal rows");
        a.Phase.PlayersReadyToEndTurn.Add(a.Run.Players[0]);
        Team.StepTogether(100, a, b, c);
        expect(c.Sent.Single() is PlayCardAction && model.Calls == 4 && c.Wait == SmartWait.None,
            "ending human releases all seats at once");
        expect(a.policy!.Calls == 0 && b.policy!.Calls == 0 && c.policy!.Calls == 0,
            "joint combat never falls through to another seat's personal policy");

        a = new Team(smart: true);
        b = new Team(a, after: true);
        c = new Team(a);
        a.Give(); b.Give(); c.Give(); HumanCard(a);
        model = Team.Universal(a, b, c);
        model.Rank = rows => rows.Select(r => r.Verb == Verb.PlayCard ? r.Seat == 2 ? 100f : 10f - r.Seat : 0f).ToArray();
        Team.StepTogether(100, a, b, c);
        expect(c.Sent.Single() is PlayCardAction && a.Wait == SmartWait.Human && b.Sent.Count == 0,
            "unavailable late seat cannot outrank humans or stall an immediate seat");
        c.Resolve();
        a.Phase.PlayersReadyToEndTurn.Add(a.Run.Players[0]);
        Team.StepTogether(500, c, b, a);
        expect(b.Sent.Single() is PlayCardAction && a.Sent.Count == 0, "eligible late seat rejoins ranking");

        foreach (bool after in new[] { true, false })
        {
            a = new Team(after: after, smart: !after);
            a.Give();
            HumanCard(a); HumanCard(a, 2);
            model = Team.Universal(a);
            model.Rank = rows => rows.Select(r => r.Verb == Verb.PlayCard ? r.Seat == 2 ? 20f : 1f : 0f).ToArray();
            a.Phase.PlayersReadyToEndTurn.Add(a.Run.Players[0]);
            Team.StepTogether(100, a);
            expect(a.Sent.Count == 0 && model.Calls == (after ? 0 : 1), "second human participates in timing");
            a.Manager.RunLobby.PlayerIds.Remove(300);
            Team.StepTogether(100, a);
            expect(a.Sent.Single() is PlayCardAction, "disconnected human ignored in both modes");
        }

        a = new Team(smart: true);
        a.Give();
        var old = HumanCard(a);
        model = Team.Universal(a);
        model.Rank = PreferHuman;
        Team.StepTogether(100, a);
        a.Run.Players[0].PlayerCombatState!.Hand.Cards.Remove(old);
        HumanCard(a);
        model.Rank = rows => rows.Select(r => r.Seat == 1 && r.Verb == Verb.PlayCard ? 1f : 0f).ToArray();
        Team.StepTogether(100, a);
        expect(model.Calls == 2 && a.Sent.Single() is PlayCardAction, "same-index replacement invalidates held scores");

        foreach (var verb in new[] { Verb.DiscardPotion, Verb.UsePotion, Verb.EndTurn })
        {
            a = new Team(smart: true);
            a.Give(); HumanCard(a);
            var p = a.Run.Players[0];
            p.PotionSlots[0] = new PotionModel(p);
            model = Team.Universal(a);
            model.Rank = rows => rows.Select(r => r.Seat == 0 ? r.Verb == verb ? 5f : 4f :
                r.Verb == Verb.PlayCard ? 1f : 0f).ToArray();
            Team.StepTogether(100, a);
            expect(a.Wait == SmartWait.None && a.Sent.Single() is PlayCardAction,
                "a preferred human " + verb + " cannot trigger a hand-based wait");
        }

        a = new Team(smart: true);
        b = new Team(a, smart: true);
        model = Team.Universal(a, b);
        a.Give(); b.Give(); HumanCard(a);
        model.Busy = true;
        Team.StepTogether(100, a, b);
        a.Manager.ActionQueueSet.IsEmpty = false;
        Team.StepTogether(100, a, b);
        expect(model.Invalidations == 1 && a.Sent.Count + b.Sent.Count == 0, "discard in-flight decision on queue activity");
        model.Busy = false;
        a.Manager.ActionQueueSet.IsEmpty = true;
        a.Cm.PlayerActionsDisabled = true;
        model.Rank = PreferHuman;
        Team.StepTogether(100, a, b);
        expect(a.Sent.Single() is PlayCardAction, "disabled local controls do not stall joint policy");
        a.Resolve();
        model.Rank = _ => null;
        Team.StepTogether(500, b, a);
        expect(b.Sent.Count == 1 && b.policy!.Calls == 0, "fallback is a legal AI action without loading a specialist");

        a = new Team();
        b = new Team(a);
        model = Team.Universal(a, b);
        a.Give(); b.Give(); HumanCard(a);
        model.Rank = rows => rows.Select(r => r.Seat == 1 && r.Verb == Verb.EndTurn ? 1f : 0f).ToArray();
        Team.StepTogether(100, a, b);
        expect(a.Sent.Single() is EndPlayerTurnAction, "personal end via joint decision");
        a.Resolve();
        var gift = a.Give(key: "NEW_GIFT");
        Team.StepTogether(100, a, b);
        expect(a.UndoCount == 1 && b.Sent.Count == 0 && model.Calls == 1, "gift requests native undo without a speculative play");
        a.Resolve();
        model.Rank = rows => rows.Select(r => r.Source.Object == gift ? 1f : 0f).ToArray();
        Team.StepTogether(100, a, b);
        expect(a.Sent.Last() is PlayCardAction action && action.Card == gift, "new joint ranking after successful undo");

        a = new Team(smart: true);
        a.Give(); HumanCard(a);
        model = Team.Universal(a);
        a.Run.Players.Add(new Player(444));
        a.Run.Players.Add(new Player(555));
        Team.StepTogether(100, a);
        expect(model.Calls == 0 && a.Sent.Count == 0, "oversized parties are outside the joint protocol");
    }
}
