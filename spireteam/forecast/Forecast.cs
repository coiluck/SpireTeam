using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.Multiplayer.Replay;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Runs;
using SpireHost.Boot;
using SpireHost.Engine;
using SpireHost.Driver;
using SpireHost.Driver.Combat;
using SpireHost.Obs;
using SpireHost.Obs.Encoding;

namespace SpireHost.Replay;

internal static class Forecast
{
    internal static Request? Input;
    internal static string? Result;

    internal static int Serve(HostSession session)
    {
        var player = new McrReplayer(session.Pump);
#if WINDOWS_FORECAST
        // SpireHost redirects Console.Out to stderr. The mod reads the protocol from stdout.
        Console.SetOut(new System.IO.StreamWriter(Console.OpenStandardOutput(), new System.Text.UTF8Encoding(false)) { AutoFlush = true });
        WindowsPolicy.Load();
#endif
        Console.WriteLine("READY");
        while (Console.ReadLine() is string line)
        {
            try
            {
                Input = Request.Decode(line);
                var reader = new PacketReader();
                reader.Reset(Input.Start);
                var file = new McrFile { Path = "live.mcr", MapNode = true, Replay = reader.Read<CombatReplay>() };
                using var selector = CardSelectorStack.SetTestSelector(new FirstSelector());
                Result = null;
                var result = player.Run(file, new ReplayOptions());
                Console.WriteLine(Result == null ? "FAIL " + result.StatusDetail : "RESULT " + Result);
            }
            catch (Exception e) { Console.WriteLine("FAIL " + e.GetBaseException().Message); }
        }
        return 0;
    }
}

public sealed partial class McrReplayer
{
    private void Predict(RunManager rm, RunState run)
    {
        var input = Forecast.Input!;
        var cm = CombatManager.Instance;
        void Settle() => Wait(() => CombatReadiness.Engine(cm, rm, out _) == NotReady.Ready, "settle", 0);
        Settle();
        input.Board.Load(run);
        Settle();
        if (Snap.Notes.Count != 0) throw new Exception(string.Join(",", Snap.Notes));
        var state = cm.DebugOnlyGetState()!;
        var enemies = state.Enemies.ToDictionary(c => c, c => c.CurrentHp);
        var host = HostSession.Current!;
        var ctx = new RunContext(host, new RunDriver(host), new EpisodeSpec(), new EpisodeOptions(), run, "forecast");
#if WINDOWS_FORECAST
        var enc = WindowsPolicy.Encoder;
#else
        var enc = ObsRuntime.NewEncoder(ObsModule.Current!);
#endif
        enc.Options = EncoderOptions.FromResetFlags(15131, 0, -1);
        foreach (int i in input.Away ?? []) // disconnected: the live game offers this seat nothing
            rm.ActionQueueSet._actionQueues.First(q => q.ownerId == run.Players[i].NetId).isCancellingCombatActions = true;
        for (int j = 0; j < 60; j++)
        {
            var info = new CombatContext();
            var dec = new Decision();
            // Same source file as the live mod: every offered action changes the scores of the others.
            SpireTeam.CombatDecision.EnumerateTeam(cm, rm, run.Players[0].NetId, info, dec);
            dec.Episode = ctx;
            SpireAdvisor.Game.WinHistory.Fill(run, ctx.Counters);
            if (dec.Actions.Count > 0) dec.SealForTest(false);
            var rows = Enumerable.Range(0, dec.Actions.Count).Where(k => input.Bots.Contains(dec.Actions[k].Seat)).ToArray();
            if (rows.Length == 0)
            {
                Forecast.Result = string.Join(",", enemies.Where(x => x.Key.CombatId != null &&
                    (x.Key.IsDead || state.Enemies.Contains(x.Key))).Select(x =>
                    $"{x.Key.CombatId}={Math.Clamp(x.Value - (x.Key.IsDead ? 0 : x.Key.CurrentHp), 0, x.Value)}"));
                return;
            }
            enc.EncodeDecision(dec, 1, j, 0);
#if WINDOWS_FORECAST
            int row = WindowsPolicy.Choose(enc.Payload.ToArray(), rows);
#else
            Console.WriteLine("OBS " + string.Join(",", rows) + " " + Convert.ToBase64String(enc.Payload));
            int row = int.Parse(Console.ReadLine()!);
#endif
            if (!rows.Contains(row)) throw new Exception("invalid choice");
            var a = dec.Actions[row];
            if (a.Verb == Verb.EndTurn) { cm._turnState!.PlayersReadyToEndTurn.Add(run.Players[a.Seat]); continue; }
            var target = a.Target.Object as Creature;
            GameAction sent = a.Verb switch
            {
                Verb.PlayCard => new PlayCardAction(a.Source.Card, target),
                Verb.UsePotion => new UsePotionAction(run.Players[a.Seat].PotionSlots[a.Source.Index]!, target, true),
                Verb.DiscardPotion => new DiscardPotionGameAction(run.Players[a.Seat], (uint)a.Source.Index, true),
                _ => throw new Exception("unsupported " + a.Verb)
            };
            rm.ActionQueueSet.EnqueueWithoutSynchronizing(sent);
            Task finished = rm.ActionExecutor.FinishedExecutingActions();
            Wait(() => finished.IsCompleted, "AI", j);
            finished.GetAwaiter().GetResult();
            if (sent.State.ToString() != "Finished") throw new Exception("unfinished " + sent.State);
        }
        throw new Exception("prediction limit");
    }
}
