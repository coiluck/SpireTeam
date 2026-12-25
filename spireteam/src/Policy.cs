using System;
using System.IO;
using System.Linq;
using System.Collections.Concurrent;
using SpireTeam.Neural;
using System.Threading;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Events;
using SpireHost.Driver;
using SpireHost.Obs.Encoding;
using SpireHost.Obs.Vocab;

namespace SpireTeam;

// Only immutable observations and private inference state leave the main thread.
// The host loads ordinary numeric weights from this mod's directory. No subprocess.
internal sealed class Policy : IDisposable
{
    private sealed class Cache
    {
        private WeakReference<Actor>? model;
        internal Actor Get(string directory, string name)
        {
            lock (this)
            {
                if (model != null && model.TryGetTarget(out var cached)) return cached;
                var loaded = new Actor(directory, name);
                model = new WeakReference<Actor>(loaded);
                return loaded;
            }
        }
    }
    private static readonly ConcurrentDictionary<string, Cache> networks = new();
    private readonly string role;
    private readonly Observation.CycleMemory memory = new();
    private readonly Task<(Actor Model, ObsEncoder Encoder)> loading;
    private readonly RunContext episode;
    private Task<float[]>? inference;
    private EventOption[]? requestedButtons;
    private bool invalidated;
    private (uint actionId, int floor, int turn, ulong shape) requested;
    private ulong since;
    private int sequence;
    private int previous = -1;
    private int failures;
    private int disposed;
    internal bool Disabled => Volatile.Read(ref disposed) != 0;
    internal string Status => Disabled ? "Fallback" : loading.IsCompletedSuccessfully ? "SpireNet" : "Loading";

    internal static string DirectoryPath => Path.Combine(
        Path.GetDirectoryName(typeof(Policy).Assembly.Location)
            ?? throw new DirectoryNotFoundException("Missing SpireTeam installation directory"), "models");

    internal Policy(Team team, RunModel model)
    {
        role = model == RunModel.Universal ? "UNIVERSAL" : team.Bot.Character.Id.Entry;
        episode = new RunContext(team.Run, new EpisodeCounters());
        loading = Task.Run(Load);
    }

    private (Actor Model, ObsEncoder Encoder) Load()
    {
        string directory = DirectoryPath;
        var model = networks.GetOrAdd(Path.Combine(directory,role), _ => new Cache()).Get(directory, role);
        using var resource = typeof(Policy).Assembly.GetManifestResourceStream("SpireTeam.vocab.json")
            ?? throw new InvalidDataException("Missing vocabulary");
        using var reader = new StreamReader(resource);
        var vocab = VocabSet.FromJson(CanonicalJson.Parse(reader.ReadToEnd()));
        if (vocab.Hash != model.VocabHash) throw new InvalidDataException("Incompatible vocabulary");
        var settings = EncoderOptions.FromResetFlags(model.Flags, 0, -1);
        if (role != "UNIVERSAL") settings.KnownDrawPositions = false;
        return (model, new ObsEncoder(vocab, new Templates()) { CatalogHash = model.CatalogHash, Options = settings });
    }

    private float[] Predict(byte[] frame, int seq, int prev)
    {
        if (Disabled) return [];
        var model = loading.GetAwaiter().GetResult().Model;
        var input = new Observation(frame, model).Encode(memory, prev);
        return model.Scores(input, out _);
    }

    // Leave the worker alone: the encoder and cycle memory belong to this
    // seat. Drop its answer even if a reconnect didn't enqueue a new action.
    internal void InvalidateCombatDecision()
    {
        if (inference != null && requested.turn >= 0) invalidated = true;
    }

    // false = still thinking, true with row -1 = use the fallback rules.
    internal bool TryChoose(Decision decision, int turn, ulong now, out int row, Func<int, int>? cost = null)
        => Evaluate(decision, turn, now, false, out row, out _, cost);

    // The joint combat policy scores the unfiltered legal list first. The
    // caller may execute a different row or none, so never commit its argmax.
    internal bool TryScores(Decision decision, int turn, ulong now, out float[]? scores)
        => Evaluate(decision, turn, now, true, out _, out scores);

    private bool Evaluate(Decision decision, int turn, ulong now, bool joint, out int row, out float[]? scores, Func<int, int>? cost = null)
    {
        row = -1;
        scores = null;
        if (Disabled) return true;
        try
        {
            if (!loading.IsCompleted)
            {
                if (since == 0) since = now;
                if (now > since + 15000) throw new TimeoutException("Loading SpireNet timed out");
                return false;
            }
            var encoder = loading.GetAwaiter().GetResult().Encoder;
            // Other seats' votes must not restart a decision. Map regeneration
            // and each shared event page invalidate old answers, even with the same option indices.
            uint revision = decision.Kind switch
            {
                DecisionKind.Treasure => 0U,
                DecisionKind.Event when decision.Context is EventContext { IsShared: true } =>
                    Team.Manager.EventSynchronizer._pageIndex,
                DecisionKind.Map => (uint)Team.Manager.MapSelectionSynchronizer.MapGenerationCount,
                _ => Team.Manager.ActionQueueSet.NextActionId
            };
            var key = (revision, episode.Run.TotalFloor, turn, decision.ShapeHash());
            if (inference != null)
            {
                if (!inference.IsCompleted)
                {
                    if (now > since + 2500) throw new TimeoutException("Policy response timeout");
                    return false;
                }
                var done = inference;
                inference = null;
                var result = done.GetAwaiter().GetResult();
                // Personal events have no network page number. Mods may replace
                // the buttons in place without changing the number of actions.
                bool sameButtons = requestedButtons == null || decision.Context is EventContext current &&
                    current.Event.CurrentOptions.SequenceEqual(requestedButtons);
                requestedButtons = null;
                if (!invalidated && sameButtons && key == requested)
                {
                    int count = decision.Actions.Count;
                    if (result.Length < count) throw new InvalidDataException("Incomplete policy output");
                    // The actor pads the final action dimension to multiples of eight.
                    if (result.Length > count) Array.Resize(ref result, count);
                    if (cost != null) PickRule.Apply(result, cost);
                    row = Actor.Best(result);
                    if (!joint) previous = row;
                    scores = result;
                    failures = 0;
                    return true;
                }
                // The human played while we were thinking. Re-observe, never use a stale row.
                previous = -1;
            }
            if (sequence == 0) Entry.Info($"SpireNet ready: {role}");
            decision.Episode = episode;
            SpireAdvisor.Game.WinHistory.Fill(episode.Run, episode.Counters);
            var local = LocalContext.NetId;
            try
            {
                episode.HideRouteVotes = decision.Kind == DecisionKind.Map ||
                    decision.Context is EventContext { IsShared: true };
                using var guard = PreviewCloneGuard.Enter(decision);
                encoder.EncodeDecision(decision, 1, ++sequence, 0);
            }
            finally
            {
                episode.HideRouteVotes = false;
                LocalContext.NetId = local;
            }
            var bytes = encoder.Payload.ToArray();
            requested = key;
            requestedButtons = (decision.Context as EventContext)?.Event.CurrentOptions.ToArray();
            invalidated = false;
            since = now;
            int seq = sequence, prev = previous;
            previous = -1;
            inference = Task.Run(() => Predict(bytes, seq, prev));
            return false;
        }
        catch (Exception ex)
        {
            Entry.Info("Using fallback: " + ex.Message);
            if (loading.IsFaulted || ex is TimeoutException || ++failures >= 3) Dispose();
            return true;
        }
    }

    public void Dispose() => Interlocked.Exchange(ref disposed, 1);
}
