using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace SpireMate;

internal sealed class PickRule
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public Dictionary<string, string> Cards { get; init; } = new();
    public Dictionary<string, string> Relics { get; init; } = new();

    internal PickRule Copy() => new() { Name = Name, Cards = new(Cards), Relics = new(Relics) };

    internal const int Ban = 1000;
    internal int Cost(string id, bool relic) => (relic ? Relics : Cards).GetValueOrDefault(id) switch
    {
        "ban" => Ban, "lower" => 1, _ => 0
    };

    internal static void Apply(float[] scores, Func<int, int> cost)
    {
        bool allowed = false;
        for (int i = 0; i < scores.Length; i++)
            if (cost(i) < Ban && float.IsFinite(scores[i])) { allowed = true; break; }
        if (!allowed) return;
        for (int i = 0; i < scores.Length; i++)
        {
            int penalty = cost(i);
            scores[i] = penalty >= Ban ? float.NegativeInfinity : scores[i] - penalty;
        }
    }
}

internal sealed class PickRules
{
    public int Version { get; init; } = 1;
    public List<PickRule> Rules { get; init; } = new();
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
    internal static readonly string FileName = Path.Combine(
        Environment.GetEnvironmentVariable("SPIREMATE_TEST_FIXTURE") == "1"
            ? Environment.GetEnvironmentVariable("APPDATA") ?? Path.GetTempPath()
            : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SpireMate", "rules.json");
    internal string? Error { get; private set; }

    internal static PickRules Load(string path)
    {
        if (!File.Exists(path)) return new();
        try
        {
            var data = JsonSerializer.Deserialize<PickRules>(File.ReadAllText(path), Json);
            if (data?.Version != 1 || data.Rules == null ||
                data.Rules.Any(r => r == null || string.IsNullOrWhiteSpace(r.Id) || string.IsNullOrWhiteSpace(r.Name)
                    || r.Cards == null || r.Relics == null) ||
                data.Rules.Select(r => r.Id).Distinct().Count() != data.Rules.Count)
                throw new InvalidDataException("形式を確認してください");
            return data;
        }
        catch (Exception e) { return new() { Error = "読み込み失敗：" + e.Message }; }
    }

    internal void Save(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(this, Json));
            File.Move(path + ".tmp", path, true);
            Error = null;
        }
        catch (Exception e) { Error = "保存失敗：" + e.Message; }
    }
}
