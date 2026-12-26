using System;
using System.IO;
using System.Linq;
using SpireTeam.Neural;
using System.Threading;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Runs;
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
        internal Actor Get(string directory)
        {
            lock (this)
            {
                if (model != null && model.TryGetTarget(out var cached)) return cached;
                var loaded = new Actor(directory);
                model = new WeakReference<Actor>(loaded);
                return loaded;
            }
        }
    }
    private static readonly Cache network = new();
    private Observation.CycleMemory memory = new();
    private readonly Task<(Actor Model, ObsEncoder Encoder)> loading;
    private readonly RunContext episode;
    private Task<float[]>? inference;
    private EventOption[]? requestedButtons;
    private readonly InferenceRetry retry = new();
    private (uint actionId, int floor, int turn, ulong shape) requested;
    private int sequence;
    private int previous = -1;
    private int failures;
    private bool fallback;
    private int disposed;
    private bool Disabled => Volatile.Read(ref disposed) != 0;
    internal string Status => Disabled || fallback ? "Fallback" :
        retry.Retries > 0 ? "Retrying" : loading.IsCompletedSuccessfully ? "SpireNet" : "Loading";

    internal static string DirectoryPath => Path.Combine(
        Path.GetDirectoryName(typeof(Policy).Assembly.Location)
            ?? throw new DirectoryNotFoundException("Missing SpireTeam installation directory"), "models");

    internal Policy(RunState run)
    {
        episode = new RunContext(run, new EpisodeCounters());
        loading = Task.Run(Load);
    }

    private (Actor Model, ObsEncoder Encoder) Load()
    {
        var model = network.Get(DirectoryPath);
        using var resource = typeof(Policy).Assembly.GetManifestResourceStream("SpireTeam.vocab.json")
            ?? throw new InvalidDataException("Missing vocabulary");
        using var reader = new StreamReader(resource);
        var vocab = VocabSet.FromJson(CanonicalJson.Parse(reader.ReadToEnd()));
        if (vocab.Hash != model.VocabHash) throw new InvalidDataException("Incompatible vocabulary");
        var settings = EncoderOptions.FromResetFlags(model.Flags, 0, -1);
        return (model, new ObsEncoder(vocab, new Templates()) { CatalogHash = model.CatalogHash, Options = settings });
    }

    internal bool WaitingForSelectionModel(ulong now) =>
        !Disabled && !loading.IsCompleted && !retry.Expired(now, 15000);

    internal SelectionOptions Selection(CardSelectContext ctx, int seat)
    {
        using var guard = PreviewCloneGuard.Enter(new Decision(DecisionKind.CardSelect, null, seat, (int)ctx.Kind, ctx)
            { Episode = episode });
        return new SelectionOptions(ctx, episode, loading.IsCompletedSuccessfully ? loading.Result.Encoder : null, seat);
    }

    private float[] Predict(byte[] frame, int seq, int prev, Actor model, Observation.CycleMemory cycle)
    {
        if (Disabled) return [];
        var input = new Observation(frame, model).Encode(cycle, prev);
        return model.Scores(input, out _);
    }

    // A late worker owns its old memory until it finishes. Never let it
    // write to the next observation or wait for it on the game thread.
    private void Discard()
    {
        if (inference != null) retry.Detach(inference);
        inference = null;
        requestedButtons = null;
        previous = -1;
        memory = new();
    }

    internal void InvalidateCombatDecision()
    {
        if (inference != null) Discard();
        retry.Reset();
    }

    private (uint, int, int, ulong) Key(Decision decision, int turn)
    {
        // Other seats' votes do not change treasure or shared event options.
        uint revision = decision.Kind switch
        {
            DecisionKind.Event when decision.Context is EventContext { IsShared: true } =>
                Team.Manager.EventSynchronizer._pageIndex,
            DecisionKind.Treasure => 0U,
            DecisionKind.Map => (uint)Team.Manager.MapSelectionSynchronizer.MapGenerationCount,
            _ => Team.Manager.ActionQueueSet.NextActionId
        };
        return (revision, episode.Run.TotalFloor, turn, decision.ShapeHash());
    }

    private byte[] Encode(Decision decision, ObsEncoder encoder)
    {
        if (sequence == 0) Entry.Info("SpireNet ready");
        decision.Episode = episode;
        SpireAdvisor.Game.WinHistory.Fill(episode.Run, episode.Counters);
        var local = LocalContext.NetId;
        try
        {
            episode.HideRouteVotes = decision.Kind == DecisionKind.Map ||
                decision.Context is EventContext { IsShared: true };
            using var guard = PreviewCloneGuard.Enter(decision);
            encoder.EncodeDecision(decision, 1, ++sequence, 0);
            return encoder.Payload.ToArray();
        }
        finally
        {
            episode.HideRouteVotes = false;
            LocalContext.NetId = local;
        }
    }

    // Only a personal choice commits its row to cycle memory. Joint combat
    // ranks a filtered set later and may decide to wait instead.
    internal bool TryChoose(Decision decision, int turn, ulong now, out int row, Func<int, int>? cost = null)
    {
        row = -1;
        if (!TryScores(decision, turn, now, out var scores)) return false;
        if (scores == null) return true;
        if (cost != null) PickRule.Apply(scores, cost);
        previous = row = Actor.Best(scores);
        return true;
    }

    // false = pending, true with no scores = use rules for this decision.
    internal bool TryScores(Decision decision, int turn, ulong now, out float[]? scores)
    {
        scores = null;
        if (Disabled) return true;
        try
        {
            if (!loading.IsCompleted)
            {
                // A single shared load may still finish after this decision.
                if (!retry.Expired(now, 15000)) return false;
                return Fallback("Loading SpireNet timed out");
            }
            var (model, encoder) = loading.GetAwaiter().GetResult();
            var key = Key(decision, turn);
            if (inference != null)
            {
                bool sameButtons = requestedButtons == null || decision.Context is EventContext current &&
                    current.Event.CurrentOptions.SequenceEqual(requestedButtons);
                if (key != requested || !sameButtons)
                {
                    Discard();
                    retry.Reset();
                }
                else if (inference.IsCompleted)
                {
                    var result = inference.GetAwaiter().GetResult();
                    int count = decision.Actions.Count;
                    if (result.Length < count) throw new InvalidDataException("Incomplete policy output");
                    // The actor pads the action dimension to multiples of eight.
                    if (result.Length > count) Array.Resize(ref result, count);
                    scores = result;
                    inference = null;
                    requestedButtons = null;
                    retry.Reset();
                    failures = 0;
                    fallback = false;
                    return true;
                }
                else
                {
                    if (!retry.Expired(now, 2500)) return false;
                    if (!retry.TryAgain()) return Fallback("Policy response timeout");
                    Entry.Info($"SpireNet retry {retry.Retries} for {decision.Kind}");
                    Discard();
                }
            }

            if (!retry.HasCapacity) return Fallback("Previous inference still running");
            var bytes = Encode(decision, encoder);
            requested = key;
            requestedButtons = (decision.Context as EventContext)?.Event.CurrentOptions.ToArray();
            retry.Start(now);
            int prev = previous;
            previous = -1;
            var cycle = memory;
            int seq = sequence;
            inference = Task.Run(() => Predict(bytes, seq, prev, model, cycle));
            return false;
        }
        catch (Exception ex)
        {
            // Preserve the failure limit for broken models and encoding errors.
            // A slow response alone must never disable the policy for the run.
            if (loading.IsFaulted || (ex is not TimeoutException && ++failures >= 3)) Dispose();
            return Fallback(ex.Message);
        }
    }

    private bool Fallback(string reason)
    {
        Entry.Info("Using fallback: " + reason);
        Discard();
        retry.Reset();
        fallback = true;
        return true;
    }

    public void Dispose() => Interlocked.Exchange(ref disposed, 1);
}
