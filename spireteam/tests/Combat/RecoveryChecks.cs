internal static class RecoveryChecks
{
    internal static void Run(Action<bool, string> expect)
    {
        var a = new Team();
        var b = new Team(a, smart: true);
        a.Give(); b.Give();
        var model = Team.Universal(a, b);
        model.Busy = true;
        Team.StepTogether(100, a, b);
        expect(a.TogglePause() && model.Invalidations == 1, "pause drops an unfinished joint decision");
        model.Busy = false;
        Team.StepTogether(6000, a, b);
        expect(a.Wait == SmartWait.Paused && b.Wait == SmartWait.Paused && model.Calls == 1 &&
            a.Sent.Count + b.Sent.Count == 0, "manual pause outlasts Smart and covers every seat");
        expect(!a.TogglePause(), "second click resumes");
        Team.StepTogether(100, a, b);
        expect(model.Calls == 2 && a.Sent.Count + b.Sent.Count == 1 &&
            a.Wait == SmartWait.None && b.Wait == SmartWait.None, "resume re-observes and clears status");

        foreach (string reason in new[] { "end", "death", "round", "enemy", "extra", "disconnect" })
        {
            a = new Team();
            var host = a.Run.Players[0];
            expect(a.TogglePause(), "host pauses before " + reason);
            switch (reason)
            {
                case "end": a.Phase.PlayersReadyToEndTurn.Add(host); break;
                case "death": host.Creature.IsAlive = false; break;
                case "round": a.Phase.State.RoundNumber++; break;
                case "enemy": a.Phase.State.CurrentSide = CombatSide.Enemy; break;
                case "extra": a.Phase.PlayersTakingExtraTurn.Add(a.Bot); break;
                case "disconnect": a.Manager.RunLobby.PlayerIds.Remove(host.NetId); break;
            }
            a.Tick();
            expect(a.Wait == SmartWait.None, "auto release on " + reason);
            if (reason != "round") expect(!a.TogglePause(), "ineligible host cannot pause on " + reason);
            if (reason == "end" || reason == "round") expect(a.Sent.Count == 1, "AI continues after " + reason);
        }

        a = new Team(after: true);
        expect(a.TogglePause(), "After humans can also pause");
        a.Tick();
        expect(a.Wait == SmartWait.Paused && a.Sent.Count == 0, "pause takes precedence over turn order");
        a.TogglePause();
        a.Tick();
        expect(a.Wait == SmartWait.None && a.Sent.Count == 0, "resume respects After humans");
        a.Phase.PlayersReadyToEndTurn.Add(a.Run.Players[0]);
        a.Tick();
        expect(a.Sent.Count == 0, "After humans still waits for the guest");
        a.Phase.PlayersReadyToEndTurn.Add(a.Run.Players[2]);
        a.Tick();
        expect(a.Sent.Count == 1, "After humans proceeds once all humans end");

        var retry = new InferenceRetry();
        for (int i = 0; i < 4; i++)
        {
            ulong start = (ulong)i * 2500;
            retry.Start(start);
            expect(!retry.Expired(start + 2499, 2500), "no early timeout");
            expect(retry.Expired(start + 2500, 2500) && retry.TryAgain() == (i < 3),
                "three retries before fallback");
        }
        var stalled = new TaskCompletionSource();
        for (int i = 0; i < 4; i++) retry.Detach(stalled.Task);
        retry.Reset();
        expect(!retry.HasCapacity, "new decisions cannot accumulate stuck workers");
        stalled.SetResult();
        expect(retry.HasCapacity, "worker capacity returns after late completion");
        retry.Start(0);
        expect(!retry.Expired(14999, 15000) && retry.Expired(15000, 15000) && retry.TryAgain(),
            "fresh budget for next decision including load at tick zero");
    }
}
