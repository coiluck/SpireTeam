using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SpireTeam;

internal static class WindowsForecast
{
    internal static async Task<ProcessStartInfo> Prepare(string models, string install, CancellationToken token)
    {
        string archive = Path.Combine(models, "forecast.zip");
        using var input = File.OpenRead(archive);
        string key = Convert.ToHexString(await SHA256.HashDataAsync(input, token));
        string cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SpireTeam", "forecast", key);
        if (!Directory.Exists(cache))
        {
            string temp = cache + "." + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(temp);
            try
            {
                input.Position = 0;
                ZipFile.ExtractToDirectory(input, temp);
                token.ThrowIfCancellationRequested();
                PrepareGame(install, Path.Combine(temp, "game"));
                var export = Host(temp);
                export.ArgumentList.Add("--export-vocab");
                export.ArgumentList.Add(Path.Combine(temp, "export"));
                export.ArgumentList.Add("--merge");
                export.ArgumentList.Add(Path.Combine(temp, "vocab", "vocab.json"));
                export.RedirectStandardOutput = true;
                using var child = Process.Start(export)!;
                var output = child.StandardOutput.ReadToEndAsync();
                try { await child.WaitForExitAsync(token); }
                catch (OperationCanceledException) { child.Kill(true); throw; }
                if (child.ExitCode != 0 || !File.Exists(Path.Combine(temp, "export", "catalog.json")))
                    throw new IOException("Forecast catalog export failed " + await output);
                File.Move(Path.Combine(temp, "export", "catalog.json"), Path.Combine(temp, "vocab", "catalog.json"));
                try { Directory.Move(temp, cache); }
                catch (IOException) when (Directory.Exists(cache)) { } // Another game finished first.
            }
            finally { if (Directory.Exists(temp)) Directory.Delete(temp, true); }
        }
        var info = Host(cache);
        info.ArgumentList.Add("--replay-mcr");
        info.ArgumentList.Add("--forecast");
        info.Environment["SPIRETEAM_MODELS"] = models;
        return info;
    }

    private static ProcessStartInfo Host(string folder)
    {
        var info = new ProcessStartInfo(Path.Combine(folder, "dotnet.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = folder
        };
        info.ArgumentList.Add(Path.Combine(folder, "SpireHost.dll"));
        // The game exports its native Godot bridge path. A headless process cannot initialize it.
        info.Environment.Remove("SENTRY_GODOT_LIB_PATH");
        info.Environment["SPIREHOST_GAME_DIR"] = Path.Combine(folder, "game");
        return info;
    }

    // Windows equivalent of SpireHost's prepare_game_dir.py. The host verifies the exact bundle hash.
    private static void PrepareGame(string install, string game)
    {
        Directory.CreateDirectory(game);
        foreach (string name in File.ReadAllLines(Path.Combine(game, "..", "assemblies.txt")))
            File.Copy(Path.Combine(install, "data_sts2_windows_x86_64", name), Path.Combine(game, name));
        File.Copy(Path.Combine(install, "release_info.json"), Path.Combine(game, "release_info.json"));
        using var release = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(game, "release_info.json")));
        using var file = File.OpenRead(Path.Combine(install, "SlayTheSpire2.pck"));
        using var reader = new BinaryReader(file);
        if (reader.ReadUInt32() != 0x43504447 || reader.ReadInt32() != 3) throw new InvalidDataException("PCK format");
        file.Position = 20;
        if (reader.ReadInt32() != 2) throw new InvalidDataException("PCK flags");
        long start = reader.ReadInt64();
        file.Position = reader.ReadInt64();
        int count = reader.ReadInt32();
        var entries = new SortedDictionary<string, (long offset, int length)>(StringComparer.Ordinal);
        for (int i = 0; i < count; i++)
        {
            string path = Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadInt32())).TrimEnd('\0');
            var match = Regex.Match(path, @"^localization/eng/([a-z0-9_]+)\.json$");
            long offset = start + reader.ReadInt64(), size = reader.ReadInt64();
            file.Position += 20;
            if (match.Success) entries.Add(match.Groups[1].Value, (offset, checked((int)size)));
        }
        using var writer = new StreamWriter(Path.Combine(game, "fair-localization-eng.json"), false, new UTF8Encoding(false));
        writer.Write("{\"commit\":" + release.RootElement.GetProperty("commit").GetRawText() + ",\"language\":\"eng\",\"tables\":{");
        bool first = true;
        foreach (var (name, entry) in entries)
        {
            file.Position = entry.offset;
            var table = JsonSerializer.Deserialize<Dictionary<string, string>>(reader.ReadBytes(entry.length))!;
            if (!first) writer.Write(',');
            first = false;
            writer.Write("\"" + name + "\":{");
            bool separator = false;
            foreach (var (key, value) in new SortedDictionary<string, string>(table, StringComparer.Ordinal))
            {
                if (separator) writer.Write(',');
                separator = true;
                writer.Write(Quote(key) + ":" + Quote(value));
            }
            writer.Write('}');
        }
        writer.Write("},\"version\":" + release.RootElement.GetProperty("version").GetRawText() + "}\n");
    }

    private static string Quote(string text) =>
        "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n")
            .Replace("\r", "\\r").Replace("\t", "\\t").Replace("\b", "\\b").Replace("\f", "\\f") + "\"";
}
