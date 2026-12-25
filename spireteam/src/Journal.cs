using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Multiplayer.Transport;
using MegaCrit.Sts2.Core.Nodes.Multiplayer;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;

namespace SpireTeam;

// Discovered by the game's mod message registry. This is strictly display data.
// It is never used as input to a decision, action, vote, or inventory update.
public struct SpireTeamNotice : INetMessage
{
    internal byte Slot;
    internal byte Kind;
    internal uint Sequence;
    internal int Floor;
    internal int Turn;
    internal string Text;
    public readonly bool ShouldBroadcast => false;
    public readonly bool ShouldBuffer => true;
    public readonly NetTransferMode Mode => NetTransferMode.Reliable;
    public readonly LogLevel LogLevel => LogLevel.VeryDebug;
    public readonly void Serialize(PacketWriter writer)
    {
        writer.WriteByte(Slot);
        writer.WriteByte(Kind);
        writer.WriteUInt(Sequence);
        writer.WriteInt(Floor);
        writer.WriteInt(Turn);
        var payload = Encoding.UTF8.GetBytes(Text);
        if (payload.Length > 1023) throw new InvalidDataException("Oversize SpireTeam notice");
        writer.WriteUInt((uint)payload.Length, 10);
        writer.WriteBytes(payload, payload.Length);
    }
    public void Deserialize(PacketReader reader)
    {
        Slot = reader.ReadByte();
        Kind = reader.ReadByte();
        Sequence = reader.ReadUInt();
        Floor = reader.ReadInt();
        Turn = reader.ReadInt();
        var data = new byte[reader.ReadUInt(10)];
        reader.ReadBytes(data, data.Length);
        Text = Encoding.UTF8.GetString(data);
    }
}

// One host setting per lobby/run. Numeric order matches the lobby selector.
internal enum RunModel { Classic, Universal }

internal static class Journal
{
    internal const byte Nick = 1, Adventure = 2, Battle = 3, Mode = 4, Timing = 5, Waiting = 6, ModelChoice = 7;
    internal record Note(uint Number, ulong Id, byte Kind, int Floor, int Turn, string Text);
    private sealed record Snapshot(Dictionary<ulong, string> Names, List<Note> Records,
        ulong[]? AfterHumans = null, ulong[]? Smart = null, string? Model = null, Dictionary<ulong, PickRule>? Picks = null);

    internal static readonly Dictionary<ulong, PickRule> Picks = new();
    private static readonly Dictionary<ulong, string> names = new();
    // Host-edited lobby settings. Only clients register the notice receiver,
    // where these values are a read-only mirror for the inspector.
    private static readonly Dictionary<ulong, CombatTiming> timings = new();
    private static readonly Dictionary<ulong, SmartWait> waits = new();
    private static readonly Dictionary<ulong, string> engines = new();
    private static readonly SortedDictionary<uint, Note> history = new();
    private static readonly Queue<(ulong peer, SpireTeamNotice notice)> backlog = new();
    private static readonly List<WeakReference<NRemoteLobbyPlayer>> plates = new();
    private static INetGameService? service;
    private static string? file;
    private static uint sequence;
    private static uint? savedSequence;
    internal static int Revision { get; private set; }
    internal static RunModel Model { get; private set; }
    internal static IEnumerable<Note> Lines => history.Values;
    internal static string Name(ulong id) => names.GetValueOrDefault(id, "SpireTeam " + (id - Lobby.BotId + 1));
    internal static string Engine(ulong id) => engines.GetValueOrDefault(id, "Loading");
    internal static CombatTiming TimingFor(ulong id) => timings.GetValueOrDefault(id);
    internal static SmartWait WaitingFor(ulong id) => waits.GetValueOrDefault(id);

    internal static string Clean(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return "";
        var text = new StringBuilder();
        foreach (var r in input.Trim().EnumerateRunes().Take(16))
        {
            if (Rune.IsControl(r) || Rune.GetUnicodeCategory(r) == System.Globalization.UnicodeCategory.Format
                || r.Value is '[' or ']' or '\u2028' or '\u2029') continue;
            text.Append(r.ToString());
        }
        return text.ToString().Trim();
    }

    private static void Bind(INetGameService net)
    {
        if (ReferenceEquals(net, service)) return;
        service = net;
        Model = RunModel.Classic;
        history.Clear();
        names.Clear();
        timings.Clear();
        Picks.Clear();
        waits.Clear();
        engines.Clear();
        backlog.Clear();
        sequence = 0;
        savedSequence = null;
        file = null;
        Revision++;
    }

    private static SpireTeamNotice Wire(Note n) => new()
    {
        Kind = n.Kind, Slot = (byte)(n.Id - Lobby.BotId), Floor = n.Floor, Turn = n.Turn,
        Text = n.Text, Sequence = n.Number
    };

    private static void Accept(Note n)
    {
        if (!Lobby.IsBot(n.Id) || string.IsNullOrEmpty(n.Text)) return;
        if (n.Kind == Nick)
        {
            var clean = Clean(n.Text);
            if (clean.Length == 0) return;
            names[n.Id] = clean;
            RefreshPlates(n.Id);
        }
        else if (n.Kind == ModelChoice && n.Id == Lobby.BotId && n.Text is "Classic" or "Universal")
        {
            Model = n.Text == "Universal" ? RunModel.Universal : RunModel.Classic;
            savedSequence = null;
        }
        else if (n.Kind == Mode) engines[n.Id] = n.Text;
        else if (n.Kind == Timing && n.Text is "after" or "smart" or "now")
        {
            if (n.Text == "now") timings.Remove(n.Id);
            else timings[n.Id] = n.Text == "after" ? CombatTiming.AfterHumans : CombatTiming.Smart;
            waits.Remove(n.Id);
            savedSequence = null;
        }
        else if (n.Kind == Waiting && n.Text is "human" or "ally" or "clear")
        {
            if (n.Text == "clear") waits.Remove(n.Id);
            else waits[n.Id] = n.Text == "human" ? SmartWait.Human : SmartWait.Ally;
            return; // Transient F8 status, never part of the log or save.
        }
        else if (n.Kind is Adventure or Battle && n.Number > 0)
        {
            history[n.Number] = n;
            sequence = Math.Max(sequence, n.Number);
        }
        else return;
        Revision++;
    }

    private static void Publish(NetHostGameService host, Note n)
    {
        try
        {
            Accept(n);
            if (host.IsConnected && host.NetHost is not CouchHost) host.SendMessage(Wire(n));
        }
        catch (Exception e) { Entry.Error(e); }
    }

    // The existing notice envelope needs a slot. Slot zero is only an address
    // for this run-wide message, even when the first bot was removed.
    private static Note ModelNote(RunModel model) => new(0, Lobby.BotId, ModelChoice, 0, 0, model.ToString());

    internal static void SetModel(StartRunLobby lobby, RunModel model)
    {
        if (!Lobby.CanEdit(lobby) || lobby.NetService is not NetHostGameService host || service != host ||
            file != null || !Lobby.HasBot(lobby) || model is not (RunModel.Classic or RunModel.Universal) ||
            Model == model) return;
        Publish(host, ModelNote(model));
    }

    internal static void NewSeat(NetHostGameService host, ulong id)
    {
        Bind(host);
        names.Remove(id);
        Picks.Remove(id);
        if (TimingFor(id) != CombatTiming.Immediate) Publish(host, TimingNote(id, CombatTiming.Immediate));
        Publish(host, new Note(0, id, Nick, 0, 0, Name(id)));
    }

    private static Note TimingNote(ulong id, CombatTiming timing) => new(0, id, Timing, 0, 0, timing switch
    {
        CombatTiming.AfterHumans => "after", CombatTiming.Smart => "smart", _ => "now"
    });

    internal static void SetTiming(StartRunLobby lobby, ulong id, CombatTiming timing)
    {
        if (!Lobby.CanEdit(lobby) || lobby.NetService is not NetHostGameService host || service != host ||
            !Lobby.IsBot(id) || !lobby.Players.Any(p => p.id == id) || TimingFor(id) == timing) return;
        Publish(host, TimingNote(id, timing));
    }

    private static Note WaitNote(ulong id, SmartWait reason) => new(0, id, Waiting, 0, 0, reason switch
    {
        SmartWait.Human => "human", SmartWait.Ally => "ally", _ => "clear"
    });

    internal static void ReportWait(Team t, SmartWait reason)
    {
        if (service == t.Host && WaitingFor(t.Bot.NetId) != reason)
            Publish(t.Host, WaitNote(t.Bot.NetId, reason));
    }

    internal static void Rename(StartRunLobby lobby, ulong id, string value)
    {
        if (!Lobby.CanEdit(lobby) || lobby.NetService is not NetHostGameService host ||
            !Lobby.IsBot(id) || !lobby.Players.Any(p => p.id == id)) return;
        var name = Clean(value);
        if (name == "") name = "SpireTeam " + (id - Lobby.BotId + 1);
        if (Name(id) == name) return;
        Publish(host, new Note(0, id, Nick, 0, 0, name));
    }

    internal static void ReportMode(Team t, string mode)
    {
        if (Engine(t.Bot.NetId) != mode) Publish(t.Host, new Note(0, t.Bot.NetId, Mode, 0, 0, mode));
    }

    internal static void Add(Team team, bool combat, string message, int turn = 0)
    {
        if (service != team.Host || message.Length == 0) return;
        if (message.Length > 200) message = message[..199] + "…";
        Publish(team.Host, new Note(++sequence, team.Bot.NetId, combat ? Battle : Adventure,
            team.Run.TotalFloor, turn, message));
    }

    [HarmonyPatch(typeof(NetClientGameService), MethodType.Constructor, new[] { typeof(PeerVersionInfo) })]
    private static class Receiver
    {
        static void Postfix(NetClientGameService __instance)
        {
            Bind(__instance);
            __instance.RegisterMessageHandler<SpireTeamNotice>((message, sender) =>
            {
                if (__instance != service || !__instance.IsConnected || sender != __instance.HostNetId ||
                    message.Slot >= Lobby.Capacity) return;
#if STS2_BETA
                if (message.Kind == DamageForecast.Notice) { DamageForecast.Receive(message); return; }
#endif
                Accept(new Note(message.Sequence, Lobby.BotId + message.Slot, message.Kind,
                    message.Floor, message.Turn, message.Text));
            });
        }
    }

    [HarmonyPatch(typeof(NetHostGameService), nameof(NetHostGameService.SetPeerReadyForBroadcasting))]
    private static class CatchUp
    {
        static void Postfix(NetHostGameService __instance, ulong peerId)
        {
            if (__instance != service || Lobby.IsBot(peerId)) return;
            __instance.SendMessage(Wire(ModelNote(Model)), peerId);
            foreach (var (id, name) in names) __instance.SendMessage(Wire(new Note(0, id, Nick, 0, 0, name)), peerId);
            foreach (var (id, timing) in timings) __instance.SendMessage(Wire(TimingNote(id, timing)), peerId);
            foreach (var (id, wait) in waits) __instance.SendMessage(Wire(WaitNote(id, wait)), peerId);
            foreach (var (id, mode) in engines) __instance.SendMessage(Wire(new Note(0, id, Mode, 0, 0, mode)), peerId);
            foreach (var line in Lines) backlog.Enqueue((peerId, Wire(line)));
        }
    }

    internal static void Tick()
    {
        if (service is not NetHostGameService { IsConnected: true } host) return;
        for (int i = 0; i < 10 && backlog.TryDequeue(out var queued); i++)
            if (host.NetHost?.ConnectedPeerIds.Contains(queued.peer) == true)
                host.SendMessage(queued.notice, queued.peer);
    }

    [HarmonyPatch(typeof(NRemoteLobbyPlayer), nameof(NRemoteLobbyPlayer._Ready))]
    private static class Plate
    {
        static void Postfix(NRemoteLobbyPlayer __instance)
        {
            if (!Lobby.IsBot(__instance.PlayerId)) return;
            plates.Add(new(__instance));
            RefreshPlates(__instance.PlayerId);
        }
    }

    private static void RefreshPlates(ulong id)
    {
        plates.RemoveAll(w => !w.TryGetTarget(out var p) || !Godot.GodotObject.IsInstanceValid(p));
        foreach (var weak in plates)
            if (weak.TryGetTarget(out var p) && p.PlayerId == id && p.IsInsideTree())
                p._nameplateLabel?.SetTextAutoSize(Name(id) + " [AI]");
    }

    private static string FileFor(long startTime, string? seed)
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{startTime}-{seed}")))[..20];
        return Path.Combine(root, "SpireTeam", "history", hash + ".json");
    }

    internal static void Open(RunManager rm, RunState state)
    {
        Bind(rm.NetService);
        if (rm.NetService is not NetHostGameService host) return;
        file = FileFor(rm._startTime, state.Rng.StringSeed);
        savedSequence = null;
        Publish(host, ModelNote(Model));
        Checkpoint();
    }

    internal static void Load(NetHostGameService host, SerializableRun run)
    {
        Bind(host);
        file = FileFor(run.StartTime, run.SerializableRng.Seed);
        try
        {
            if (File.Exists(file) && new FileInfo(file).Length < 16000000 &&
                JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(file)) is { } save)
            {
                // v0.5.1 and earlier saves used the character-specific models.
                Model = save.Model == "Universal" ? RunModel.Universal : RunModel.Classic;
                foreach (var (id, name) in save.Names) Accept(new Note(0, id, Nick, 0, 0, name));
                var presets = PickRules.Load(PickRules.FileName).Rules;
                foreach (var seat in run.Players.Where(p => Lobby.IsBot(p.NetId)))
                {
                    var id = seat.NetId;
                    if (save.Picks?.GetValueOrDefault(id) is { Cards: not null, Relics: not null } rule) Picks[id] = rule.Restore(presets);
                    if (save.AfterHumans?.Contains(id) == true) Accept(TimingNote(id, CombatTiming.AfterHumans));
                    else if (save.Smart?.Contains(id) == true) Accept(TimingNote(id, CombatTiming.Smart));
                }
                foreach (var record in save.Records)
                    if (record.Kind is Battle or Adventure && record.Text?.Length <= 200) Accept(record);
            }
        }
        catch (Exception e) { Entry.Error(e); }
        foreach (var seat in run.Players.Where(p => Lobby.IsBot(p.NetId)))
            names.TryAdd(seat.NetId, Name(seat.NetId));
    }

    // Vanilla saves the next room before populating it. Keep the previous room's last
    // actions even if the host quits before our first AI tick in the next room.
    [HarmonyPatch(typeof(SaveManager), nameof(SaveManager.SaveRun))]
    private static class SaveHistory
    {
        static void Prefix()
        {
            if (service is NetHostGameService host && RunManager.Instance.NetService == host && host.IsConnected)
                Checkpoint();
        }
    }

    internal static void Checkpoint() => Checkpoint(false);

    internal static void Checkpoint(bool force)
    {
        if (file == null || (!force && savedSequence == sequence)) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            ulong[] WithTiming(CombatTiming timing) => timings.Where(p => p.Value == timing).Select(p => p.Key).Order().ToArray();
            var json = JsonSerializer.Serialize(new Snapshot(names, history.Values.ToList(),
                WithTiming(CombatTiming.AfterHumans), WithTiming(CombatTiming.Smart), Model.ToString(), Picks));
            File.WriteAllText(file + ".tmp", json);
            File.Move(file + ".tmp", file, true);
            savedSequence = sequence;
        }
        catch (Exception e) { Entry.Error(e); }
    }
}
