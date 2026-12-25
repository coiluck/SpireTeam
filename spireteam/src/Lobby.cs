using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Lobby;
using MegaCrit.Sts2.Core.Multiplayer.Transport;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;
#if STS2_BETA
using MegaCrit.Sts2.Core.Nodes.Screens.CustomRun;
#endif
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Platform;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Runs;
using MegaCrit.Sts2.Core.Multiplayer.Transport.ENet;
using MegaCrit.Sts2.Core.Runs;

namespace SpireTeam;

// The loader inspects both assemblies on beta. AbstractTestNetHost has incompatible
// abstract DisconnectClient signatures across branches. The game's concrete
// ENetHost supplies that slot on both. Its constructor only records the handler.
// Never call StartHost: no ENetConnection, port, peer, invite or second account.
internal sealed class CouchHost(NetHostGameService service) : ENetHost(service)
{
    private bool connected = true;
    internal static ulong? LocalId { get; private set; }
    public override ulong NetId { get; } = PlatformUtil.GetLocalPlayerId(PlatformUtil.PrimaryPlatform);
    public override bool IsConnected => connected;
    public override IEnumerable<ulong> ConnectedPeerIds => Array.Empty<ulong>();
    public override void StopHost(NetError reason, bool now = false)
    {
        connected = false;
        if (LocalId == NetId) LocalId = null;
    }
    public override void Update() { }
    public override void SetHostIsClosed(bool isClosed) { }
    public override void SendMessageToClient(ulong peerId, byte[] bytes, int length, NetTransferMode mode, int channel = 0) { }
    public override void SendMessageToAll(byte[] bytes, int length, NetTransferMode mode, int channel = 0) { }
    public override string? GetRawLobbyIdentifier() => null;

    public static NetHostGameService Open()
    {
        var host = new NetHostGameService(PeerVersionInfo.LocalDefault());
        host._netHost = new CouchHost(host);
        host.Platform = PlatformType.None;
        LocalId = host.NetId;
        return host;
    }
}

internal static class Lobby
{
    [HarmonyPatch(typeof(ENetHost), nameof(ENetHost.DisconnectClient))]
    private static class OfflineDisconnect
    {
        static bool Prefix(ENetHost __instance) => __instance is not CouchHost;
    }

    // The vanilla lobby iterates over game seats for some unicast notifications (e.g.
    // a later human join). The virtual seat has no Steam/ENet connection to receive them.
    [HarmonyPatch(typeof(MegaCrit.Sts2.Core.Multiplayer.Transport.ENet.ENetHost), "SendMessageToClient")]
    private static class EnetDelivery
    {
        static bool Prefix(ulong __0) => !IsBot(__0);
    }

    [HarmonyPatch(typeof(MegaCrit.Sts2.Core.Multiplayer.Transport.Steam.SteamHost), "SendMessageToClient")]
    private static class SteamDelivery
    {
        static bool Prefix(ulong __0) => !IsBot(__0);
    }

    // The chest UI adds one hand per seat, then asks for every cursor. Virtual seats
    // never send cursor packets and a real peer's first packet may still be in transit.
    // Create missing neutral states first, so StateAdded cannot add the same hand twice.
    [HarmonyPatch(typeof(MegaCrit.Sts2.Core.Runs.RunManager), "InitializeShared")]
    private static class Cursor
    {
        static void Postfix(MegaCrit.Sts2.Core.Runs.RunManager __instance)
        {
            if (__instance.DebugOnlyGetState() is not { } state) return;
            if (!state.Players.Any(p => IsBot(p.NetId))) return;
            foreach (var p in state.Players)
                _ = __instance.InputSynchronizer.GetScreenType(p.NetId);
            Journal.Open(__instance, state);
        }
    }

    // Reserved virtual seat, outside Steam's user ID range. Never a transport peer.
    public const ulong BotId = 0x53504952454DUL;
    internal const int Capacity = 3;
    internal static bool IsBot(ulong id) => id >= BotId && id < BotId + Capacity;
    internal static bool HasBot(StartRunLobby lobby) => lobby.Players.Any(p => IsBot(p.id));
    internal static bool Supports(GameMode mode) => mode is GameMode.Standard
#if STS2_BETA
        or GameMode.Blitz or GameMode.Dread
#endif
        ;
    internal static bool CanEdit(StartRunLobby lobby) => Supports(lobby.GameMode) &&
        lobby.NetService is NetHostGameService { IsConnected: true } &&
        !lobby._isBeginningRun && !lobby.LocalPlayer.isReady;

    internal static bool Supports(CharacterModel character) => character.Id.Entry switch
    {
        "IRONCLAD" or "SILENT" or "REGENT" or "NECROBINDER" or "DEFECT" => true,
#if STS2_BETA
        "FOOL" => true,
#endif
        _ => false
    };

    internal static void Add(StartRunLobby lobby, CharacterModel character)
    {
        if (!Supports(character) || !CanEdit(lobby) || lobby.NetService is not NetHostGameService host ||
            lobby.Players.Count >= Math.Min(lobby._maxPlayers, 4)) return;
        var id = Enumerable.Range(0, Capacity).Select(i => BotId + (ulong)i)
            .FirstOrDefault(x => !lobby.Players.Any(p => p.id == x));
        if (id == 0) return;
        Journal.NewSeat(host, id);
        var bot = lobby.LocalPlayer;
        bot.id = id;
        bot.slotId = Enumerable.Range(0, lobby._maxPlayers).First(i => !lobby.Players.Any(p => p.slotId == i));
        bot.character = character;
        bot.isReady = true;
        var joined = new PlayerJoinedMessage { lobbyPlayer = bot };
        host.SendMessage(joined);
        lobby.HandlePlayerJoinedMessage(joined, host.NetId);
        Entry.Info($"Joined as {character.Id.Entry}, slot {bot.slotId}, team of {lobby.Players.Count}");
    }

    internal static void Change(StartRunLobby lobby, CharacterModel character, ulong id = BotId)
    {
        if (!Supports(character) || !CanEdit(lobby) || lobby.NetService is not NetHostGameService host ||
            !IsBot(id) || !lobby.Players.Any(p => p.id == id)) return;
        var changed = new LobbyPlayerChangedCharacterMessage { character = character };
        host.BroadcastMessage(changed, id, changed.Mode.ToChannelId(), id);
        lobby.HandleLobbyPlayerChangedCharacterMessage(changed, id);
        Entry.Info("Changed teammate to " + character.Id.Entry);
    }

    internal static void Remove(StartRunLobby lobby, ulong id = BotId)
    {
        if (!CanEdit(lobby) || lobby.NetService is not NetHostGameService host ||
            !IsBot(id) || !lobby.Players.Any(p => p.id == id)) return;
        if (host.NetHost is CouchHost && lobby.Players.Count <= 2) return;
        Journal.SetTiming(lobby, id, CombatTiming.Immediate);
        var left = new PlayerLeftMessage { playerId = id };
        host.SendMessage(left);
        lobby.HandlePlayerLeftMessage(left, host.NetId);
        Entry.Info("Removed teammate");
    }

    [HarmonyPatch(typeof(PlatformUtil), nameof(PlatformUtil.GetPlayerNameRaw))]
    private static class Name
    {
        static bool Prefix(PlatformType platformType, ulong playerId, ref string __result)
        {
            // The offline platform normally uses a debug name or the raw account ID.
            if (platformType == PlatformType.None && CouchHost.LocalId == playerId)
            {
                __result = Caption.T("我", "You");
                return false;
            }
            if (!IsBot(playerId)) return true;
            __result = Journal.Name(playerId) + " [AI]";
            return false;
        }
    }

    [HarmonyPatch(typeof(LoadRunLobby), nameof(LoadRunLobby.AddLocalHostPlayer))]
    private static class Rejoin
    {
        static void Postfix(LoadRunLobby __instance)
        {
            if (__instance.NetService is not NetHostGameService host || !__instance.Run.Players.Any(p => IsBot(p.NetId))) return;
            Journal.Load(host, __instance.Run);
            foreach (var saved in __instance.Run.Players.Where(p => IsBot(p.NetId)))
            {
                if (__instance.Players.Any(p => p.id == saved.NetId)) continue;
                var bot = new LoadRunLobbyPlayer { id = saved.NetId, isReady = true, isModded = true };
                __instance.Players.Add(bot);
                __instance.LobbyListener.PlayerConnected(bot);
                Entry.Info("Restored AI from multiplayer save " + saved.NetId);
            }
        }
    }

    [HarmonyPatch(typeof(NMultiplayerSubmenu), nameof(NMultiplayerSubmenu.StartHost))]
    private static class LocalLoad
    {
        static bool Prefix(NMultiplayerSubmenu __instance, SerializableRun run)
        {
            if (run.Players.Count(p => !IsBot(p.NetId)) != 1 || !run.Players.Any(p => IsBot(p.NetId))) return true;
#if STS2_BETA
            if (run.IsCustomGame)
            {
                var custom = __instance._stack.GetSubmenuType<NCustomRunLoadScreen>();
                custom.InitializeAsHost(CouchHost.Open(), run);
                __instance._stack.Push(custom);
                return false;
            }
#endif
            var screen = __instance._stack.GetSubmenuType<NMultiplayerLoadGameScreen>();
            screen.InitializeAsHost(CouchHost.Open(), run);
            __instance._stack.Push(screen);
            return false;
        }
    }

    internal static void OpenLocal(NMultiplayerSubmenu menu)
    {
        if (SaveManager.Instance.HasMultiplayerRunSave) return;
        var screen = menu._stack.GetSubmenuType<NCharacterSelectScreen>();
        screen.InitializeMultiplayerAsHost(CouchHost.Open(), 4);
        menu._stack.Push(screen);
    }
}
