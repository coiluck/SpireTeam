using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Replay;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Runs;
using SpireHost.Driver;
using SpireHost.Driver.Combat;
using SpireHost.Replay;

namespace SpireTeam;

internal static class DamageForecast
{
    internal const byte Notice = 8;
    private static ForecastWorker? worker;
    private static string? backend;
    private static CombatReplay? replay;
    private static byte[]? initial;
    private static CombatState? combat;
    private static uint? current, requested;
    private static Task<string>? pending;
    private static ulong started, retry;
    private static WeakReference<RunState>? startupFailed;
    private static SpireTeamNotice? received;
    private sealed class Stripe(Control layer, Creature enemy, int predictedHp)
    {
        internal readonly Control Layer = layer;
        internal readonly Creature Enemy = enemy;
        internal int LastHp = enemy.CurrentHp;
        internal int PredictedHp = predictedHp;
    }
    private static readonly List<Stripe> stripes = new();
    private static int shownRound;
    private static ulong holdUntil;

    internal static void Receive(SpireTeamNotice notice) => received = notice;

    internal static void Close()
    {
        worker?.Dispose();
        worker = null;
        pending = null;
        replay = null;
        initial = null;
        received = null;
        combat = null;
        Clear();
    }

    private static void HideStripes()
    {
        foreach (var stripe in stripes)
            if (GodotObject.IsInstanceValid(stripe.Layer)) { stripe.Layer.Hide(); stripe.Layer.QueueFree(); }
        stripes.Clear();
        holdUntil = 0;
    }

    private static void Clear()
    {
        HideStripes();
        requested = current = null;
    }

    // Invalidate the request immediately, but bridge the animation and next inference.
    // Never extend this deadline when several actions run back to back.
    private static void Hold(CombatState state, ulong now)
    {
        if (stripes.Count == 0) return;
        if (holdUntil == 0) holdUntil = now + 1500;
        if (combat != state || shownRound != state.RoundNumber || now >= holdUntil)
        {
            HideStripes();
            return;
        }
        foreach (var stripe in stripes)
        {
            if (!GodotObject.IsInstanceValid(stripe.Layer)) continue;
            var enemy = stripe.Enemy;
            if (enemy.IsDead || enemy.CurrentHp > stripe.LastHp || !state.Enemies.Contains(enemy))
                stripe.Layer.Hide();
            else if (enemy.CurrentHp != stripe.LastHp)
            {
                stripe.PredictedHp = Math.Max(0, stripe.PredictedHp - (stripe.LastHp - enemy.CurrentHp));
                stripe.LastHp = enemy.CurrentHp;
                stripe.Layer.QueueRedraw();
            }
        }
    }

    // A deterministic revision shared by host and guests. Never use process-local object hashes.
    private static uint Revision(RunManager rm, RunState run, CombatState state)
    {
        uint hash = 2166136261;
        void Add(int n) => hash = unchecked((hash ^ (uint)n) * 16777619);
        void Name(string name) { foreach (char ch in name) Add(ch); }
        Add(run.TotalFloor);
        Add(state.RoundNumber);
        Add((int)rm.ChecksumTracker.NextId);
        Add((int)rm.ActionQueueSet.NextActionId);
        foreach (var c in state.Creatures)
        {
            Add((int)c.CombatId!.Value);
            Add(c.CurrentHp);
            Add(c.MaxHp);
            Add(c.Block);
            Name(c.Monster?.Id.Entry ?? "");
            Name(c.Monster?.NextMove?.StateId ?? "");
            foreach (var p in c.Powers) { Name(p.Id.Entry); Add(p.Amount); }
        }
        foreach (var p in run.Players)
        {
            var pcs = p.PlayerCombatState!;
            Add(CombatManager.Instance.IsPlayerReadyToEndTurn(p) ? 1 : 0);
            Add(pcs.Energy);
            Add(pcs.Stars);
            foreach (var card in pcs.Hand.Cards) { Name(card.Id.Entry); Add(card.CurrentUpgradeLevel); }
            foreach (var potion in p.PotionSlots) Name(potion?.Id.Entry ?? "-");
        }
        return hash;
    }

    internal static void Tick(ulong now)
    {
        try { Update(now); }
        catch (Exception e)
        {
            if (worker?.Ready.IsCompletedSuccessfully == false && RunManager.Instance.DebugOnlyGetState() is { } run)
                startupFailed = new(run);
            Close();
            retry = now + 10000;
            Entry.Error(e);
        }
    }

    private static void Update(ulong now)
    {
        var rm = RunManager.Instance;
        if (rm?.DebugOnlyGetState() is not { } run || rm.IsGameOver ||
            !run.Players.Any(p => Lobby.IsBot(p.NetId)) || rm.NetService?.IsConnected != true ||
            run.Players.Any(p => Lobby.IsBot(p.NetId) && Journal.Engine(p.NetId) == "Fallback"))
        {
            if (worker != null || combat != null || received != null) Close();
            return;
        }
        var host = rm.NetService as NetHostGameService;
        if (host != null && Team.Running && worker == null && now >= retry)
        {
            if (startupFailed != null && startupFailed.TryGetTarget(out var failed) && failed == run) return;
            try { worker = new ForecastWorker(); }
            catch { startupFailed = new(run); throw; }
            started = now;
        }
        if (worker != null)
        {
            if (worker.Ready.IsCompleted)
            {
                worker.Ready.GetAwaiter().GetResult();
                if (backend != worker.Backend)
                {
                    backend = worker.Backend;
                    Entry.Info($"Forecast backend {backend}");
                }
            }
            else if (now - started > 60000) throw new TimeoutException("Forecast startup");
            if (pending is { IsCompleted: false } && now - started > 5000)
                throw new TimeoutException("Forecast worker");
        }

        var cm = CombatManager.Instance;
        var readiness = CombatReadiness.Engine(cm, rm, out var state);
        if (state != null && readiness is NotReady.ExecutorRunning or NotReady.QueueNotEmpty)
        {
            requested = current = null;
            Hold(state, now);
            return;
        }
        if (readiness != NotReady.Ready || state == null)
        {
            Clear();
            if (!cm.IsInProgress) { combat = null; replay = null; initial = null; received = null; }
            return;
        }
        var revision = Revision(rm, run, state);
        if (combat != state || current != revision)
        {
            requested = null;
            Hold(state, now);
            combat = state;
            current = revision;
        }
        else if (holdUntil != 0) Hold(state, now);
        if (host == null)
        {
            if (received is { } msg && msg.Floor == run.TotalFloor && msg.Turn == state.RoundNumber && msg.Sequence == revision)
            {
                received = null;
                Show(state, msg.Text);
                Entry.Info($"Forecast guest revision={revision} damage={msg.Text} bars={stripes.Count}");
            }
            return;
        }
        if (worker?.Ready.IsCompletedSuccessfully != true) return;
        if (pending != null)
        {
            if (!pending.IsCompleted) return;
            var done = pending;
            pending = null;
            if (requested == revision && now - started <= 5000)
            {
                if (done.Exception?.GetBaseException() is System.IO.InvalidDataException failure)
                {
                    HideStripes();
                    Entry.Info("Forecast skipped " + failure.Message);
                    return;
                }
                var damage = done.GetAwaiter().GetResult();
                Show(state, damage);
                Entry.Info($"Forecast {now - started}ms revision={revision} damage={damage} bars={stripes.Count}");
                if (host.NetHost is not CouchHost)
                    host.SendMessage(new SpireTeamNotice { Kind = Notice, Sequence = revision,
                        Floor = run.TotalFloor, Turn = state.RoundNumber, Text = damage });
            }
            else Entry.Info($"Forecast expired {now - started}ms " + done.Exception?.GetBaseException().Message);
        }
        if (requested == revision || rm.CombatReplayWriter?._replay is not { } source) return;
        requested = revision;
        var bots = Enumerable.Range(0, run.Players.Count).Where(i => Lobby.IsBot(run.Players[i].NetId)
            && run.Players[i].Creature.IsAlive && !cm.IsPlayerReadyToEndTurn(run.Players[i])).ToArray();
        if (bots.Length == 0) { HideStripes(); return; }
        // The same rule CombatDecision applies to the live offer.
        var away = Enumerable.Range(0, run.Players.Count).Where(i =>
            rm.RunLobby != null && !rm.RunLobby.PlayerIds.Contains(run.Players[i].NetId)).ToArray();
        if (source != replay)
        {
            initial = Request.Initial(source);
            replay = source;
        }
        started = now;
        pending = worker.Predict(new Request(initial!, Snap.Take(run), bots, away));
    }

    private static void Show(CombatState state, string damage)
    {
        HideStripes();
        shownRound = state.RoundNumber;
        if (NCombatRoom.Instance is not { } room) return;
        foreach (var item in damage.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = item.Split('=');
            if (pair.Length != 2 || !uint.TryParse(pair[0], out uint id) ||
                !int.TryParse(pair[1], out int amount) || amount <= 0) continue;
            var enemy = state.Enemies.FirstOrDefault(c => c.CombatId == id);
            if (enemy == null || enemy.IsDead || amount > enemy.CurrentHp) continue;
            var node = room.CreatureNodes.FirstOrDefault(n => n.Entity == enemy);
            if (node?._stateDisplay?._healthBar is not { } bar) continue;
            var layer = new Control { MouseFilter = Control.MouseFilterEnum.Ignore };
            int predictedHp = enemy.CurrentHp - amount;
            var stripe = new Stripe(layer, enemy, predictedHp);
            bar._hpForegroundContainer.AddChild(layer);
            layer.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            layer.Draw += () =>
            {
                if (enemy.CurrentHp <= stripe.PredictedHp) return;
                float right = bar.GetFgWidth(enemy.CurrentHp, layer.Size.X);
                float left = right * stripe.PredictedHp / enemy.CurrentHp;
                float height = layer.Size.Y - 4;
                if (height <= 0) return;
                for (float x = left - height; x < right; x += 7)
                {
                    float a = Math.Max(left, x), b = Math.Min(right, x + height);
                    if (a < b) layer.DrawLine(new Vector2(a, 2 + height - (a - x)), new Vector2(b, 2 + height - (b - x)),
                        new Color(1f, .96f, .78f, .65f), 2.2f, true);
                }
            };
            layer.Resized += layer.QueueRedraw;
            stripes.Add(stripe);
        }
    }
}
