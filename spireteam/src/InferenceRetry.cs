using System.Collections.Generic;
using System.Threading.Tasks;

namespace SpireTeam;

internal sealed class InferenceRetry
{
    internal const int MaxRetries = 3;
    // Native work cannot be interrupted safely. Bound outstanding jobs even
    // across repeated timeouts, changing boards or repeated pause clicks.
    private readonly List<Task> detached = new();
    internal void Detach(Task task)
    {
        if (!task.IsCompleted) detached.Add(task);
    }

    internal bool HasCapacity
    {
        get
        {
            detached.RemoveAll(task => task.IsCompleted);
            return detached.Count <= MaxRetries;
        }
    }

    private ulong? started;
    internal int Retries { get; private set; }

    internal void Start(ulong now) => started = now;
    internal bool Expired(ulong now, ulong limit) => now - (started ??= now) >= limit;

    internal bool TryAgain()
    {
        started = null;
        if (Retries >= MaxRetries) return false;
        Retries++;
        return true;
    }

    internal void Reset()
    {
        started = null;
        Retries = 0;
    }
}
