using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Models;

namespace SpireTeam;

internal sealed partial class Team
{
    // Both game builds serialize event option and shared page indices in four bits.
    private const int EventIndexLimit = 16;
    private const ulong HostGraceMs = 3000;
    private const ulong DecisionTimeoutMs = 5000;

    // The game reuses CurrentOptions and clears it in place. Keep immutable keys,
    // not the list, a translated title, or a position that may differ by seat.
    private readonly record struct OptionKey(string EventId, string? Page, string? Text, string? Title,
        string? Description, string? Relic)
    {
        internal static OptionKey Read(EventModel ev, EventOption option) =>
            new(ev.Id.Entry, ev.Description?.LocEntryKey, option.TextKey, option.Title?.LocEntryKey,
                option.Description?.LocEntryKey, option.Relic?.Id.Entry);
    }

    private sealed record HostPick(EventModel Event, OptionKey Key);
    private static readonly ConditionalWeakTable<EventModel, List<OptionKey>> hostPicks = new();

    private static HostPick? CaptureHostPick(EventModel ev, int index) =>
        !ev.IsShared && !ev.IsFinished && (uint)index < ev.CurrentOptions.Count &&
        Clickable(ev.CurrentOptions[index]) ? new(ev, OptionKey.Read(ev, ev.CurrentOptions[index])) : null;

    private static void RememberHostPick(HostPick pick) => hostPicks.GetOrCreateValue(pick.Event).Add(pick.Key);

    private sealed class EventProgress(EventModel model, uint page)
    {
        internal readonly EventModel Model = model;
        internal readonly uint Page = page;
        internal int Step;
        internal Task? Pending;
        internal EventOption? Sent;
        internal uint? SentVote;
        internal ulong? ReadySince;
        internal ulong? BlockedSince;
        internal bool Reported;
        internal string? Reason;
    }

    private EventProgress? eventProgress;

    private static bool IsModdedEvent(EventModel ev)
    {
        var game = typeof(EventModel).Assembly;
        return ev.GetType().Assembly != game || ev.CurrentOptions.Any(o =>
            o.GetType().Assembly != game || o.OnChosen is { } callback && callback.Method.Module.Assembly != game);
    }

    private bool EventBlocked(EventProgress progress, ulong now, string reason)
    {
        progress.BlockedSince ??= now;
        if (!progress.Reported && now >= progress.BlockedSince + 8000)
        {
            progress.Reported = true;
            var ev = progress.Model;
            Entry.Info($"Event waiting id={ev.Id.Entry} source={ev.GetType().Assembly.GetName().Name} player={Bot.NetId} page={progress.Page} " +
                $"step={progress.Step} options={ev.CurrentOptions.Count} reason={reason}");
        }
        return true;
    }

    private static bool CanUseFallback(EventModel ev, int index)
    {
        if ((uint)index >= EventIndexLimit || index >= ev.CurrentOptions.Count) return false;
        var option = ev.CurrentOptions[index];
        if (!Clickable(option) || option.WasChosen) return false;
        try { return option.WillKillPlayer?.Invoke(ev.Owner!) != true; }
        catch (Exception) { return false; } // Unknown safety, never guess.
    }

    // An option in a shared vote is applied at that exact index on every seat.
    // An independent choice must instead be matched on this bot's own page.
    private int CompatibleOption(EventProgress progress, ulong now, uint? hostVote, out string label)
    {
        label = "";
        var ev = progress.Model;
        var sync = Manager.EventSynchronizer;
        var legal = Enumerable.Range(0, Math.Min(EventIndexLimit, ev.CurrentOptions.Count))
            .Where(i => sync.IsShared ? sync.Events.All(e => CanUseFallback(e, i)) : CanUseFallback(ev, i))
            .ToArray();
        if (legal.Length == 0) return -1;

        int match = -1;
        bool wait;
        if (sync.IsShared)
        {
            wait = !hostVote.HasValue;
            if (hostVote is { } vote && vote < EventIndexLimit) match = (int)vote;
        }
        else
        {
            var host = sync.GetEventForPlayer(Human);
            bool recorded = hostPicks.TryGetValue(host, out var history) && history.Count > progress.Step;
            wait = !recorded && !host.IsFinished;
            if (recorded) match = MatchPersonalOption(ev, history![progress.Step]);
        }
        if (match >= 0 && legal.Contains(match))
        {
            label = T("兼容处理 · 跟随房主", "Compatibility · Follow host");
            return match;
        }
        if (wait && now < progress.ReadySince + HostGraceMs) return -1;
        label = T("兼容处理 · 随机选择", "Compatibility · Random choice");
        // Only the host rolls. Peers receive the chosen index through the game's
        // normal messages. Never advance a run, event or map random stream.
        return legal[Random.Shared.Next(legal.Length)];
    }

    private static int MatchPersonalOption(EventModel ev, OptionKey key)
    {
        if (string.IsNullOrEmpty(key.Text) && string.IsNullOrEmpty(key.Title) && key.Relic == null) return -1;
        int match = -1;
        for (int i = 0; i < ev.CurrentOptions.Count; i++)
        {
            if (OptionKey.Read(ev, ev.CurrentOptions[i]) != key) continue;
            if (match >= 0) return -1; // Ambiguous, even if one copy is locked.
            match = i;
        }
        return match;
    }
}
