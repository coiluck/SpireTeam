using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SpireMate;

internal enum VoteMode { FollowHost, Independent }

// Each host lobby uses one preference for all AI seats. A running seat takes a
// snapshot of both effective modes. Peers cannot send preference changes.
internal sealed class VoteSettings
{
    internal static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SpireMate", "settings.json");
    private static VoteSettings? local;
    internal static VoteSettings Local => local ??= new VoteSettings(SettingsPath);

    private readonly string path;
    private readonly JsonObject data = new();
    internal VoteMode RouteMode { get; private set; }
    internal VoteMode? SharedEventOverride { get; private set; }
    internal VoteMode SharedEventMode => SharedEventOverride ?? RouteMode;
    internal string? Problem { get; private set; }

    internal VoteSettings(string path)
    {
        this.path = path;
        try
        {
            if (!File.Exists(path)) return;
            data = JsonNode.Parse(File.ReadAllText(path)) as JsonObject
                ?? throw new JsonException("Expected a SpireMate settings object.");
            RouteMode = ReadMode("routeMode") ?? VoteMode.FollowHost;
            SharedEventOverride = ReadMode("sharedEventMode");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            // A duplicate JSON property can leave a partially materialized object.
            // Leave the file alone until the host explicitly changes an option.
            data = new JsonObject();
            Problem = e.Message;
        }
    }

    private VoteMode? ReadMode(string key)
    {
        if (!data.TryGetPropertyValue(key, out var node)) return null;
        if (node is JsonValue value && value.TryGetValue<string>(out string? text))
        {
            if (text == "followHost") return VoteMode.FollowHost;
            if (text == "independent") return VoteMode.Independent;
            if (key == "sharedEventMode" && text == "sameAsRoute") return null;
        }
        Problem = "Unknown " + key;
        return null;
    }

    internal void SelectRoute(VoteMode mode)
    {
        RouteMode = mode;
        Save();
    }

    internal void SelectSharedEvent(VoteMode? mode)
    {
        SharedEventOverride = mode;
        Save();
    }

    private void Save()
    {
        data["routeMode"] = RouteMode == VoteMode.Independent ? "independent" : "followHost";
        data["sharedEventMode"] = SharedEventOverride switch
        {
            VoteMode.Independent => "independent",
            VoteMode.FollowHost => "followHost",
            _ => "sameAsRoute"
        };
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(temp, data.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, path, overwrite: true);
            Problem = null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A read-only config must not prevent this lobby from using its choices.
            Problem = e.Message;
            try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
