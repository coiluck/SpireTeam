using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SpireTeam;

internal sealed class PickRule
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public Dictionary<string, string> Cards { get; init; } = new();
    public Dictionary<string, string> Relics { get; init; } = new();

    internal PickRule Copy() => new() { Name = Name, Cards = new(Cards), Relics = new(Relics) };

    // Cards and Relics on a seat are its manual adjustments, independent of presets.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<PickRule>? Active { get; set; }

    internal bool IsEnabled(string id) => Active?.Any(r => r.Id == id) == true;

    internal void Enable(PickRule preset)
    {
        if (!IsEnabled(preset.Id)) (Active ??= new()).Add(preset);
    }

    internal void Disable(string id) => Active?.RemoveAll(r => r.Id == id);

    internal void SetItem(string id, bool relic, string value)
    {
        var map = relic ? Relics : Cards;
        if (value == "") map.Remove(id);
        else map[id] = value;
    }

    // Previous saves stored only the last owner of each item.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? EnabledIds { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? Owners { get; set; }

    internal PickRule Restore(List<PickRule> presets)
    {
        if (Active != null) return this;
        var seat = new PickRule { Active = new() };
        if (EnabledIds == null)
        {
            if (presets.Any(r => r.Id == Id)) seat.Enable(this);
            else return this;
            return seat;
        }
        foreach (var id in EnabledIds)
        {
            var cards = Cards.Where(p => Owners?.GetValueOrDefault("C" + p.Key) == id).ToDictionary();
            var relics = Relics.Where(p => Owners?.GetValueOrDefault("R" + p.Key) == id).ToDictionary();
            var match = presets.Find(r => r.Id == id);
            if (match == null && cards.Count + relics.Count > 0)
            {
                var matches = presets.Where(r => r.Cards.Count == cards.Count && r.Relics.Count == relics.Count &&
                    !cards.Except(r.Cards).Any() && !relics.Except(r.Relics).Any()).ToArray();
                if (matches.Length == 1) match = matches[0];
            }
            seat.Enable(match ?? new PickRule { Id = id, Name = "旧ルール", Cards = cards, Relics = relics });
        }
        foreach (var (key, value) in Cards)
            if (Owners?.ContainsKey("C" + key) != true) seat.Cards[key] = value;
        foreach (var (key, value) in Relics)
            if (Owners?.ContainsKey("R" + key) != true) seat.Relics[key] = value;
        return seat;
    }

    internal const int Ban = 1000;
    internal int Cost(string id, bool relic)
    {
        int total = (relic ? Relics : Cards).GetValueOrDefault(id) switch
        {
            "ban" => Ban, "lower" => 1, "prefer" => -1, "strong" => -3, _ => 0
        };
        if (Active == null || total == Ban) return total;
        foreach (var rule in Active)
        {
            int cost = rule.Cost(id, relic);
            if (cost == Ban) return Ban;
            total += cost;
        }
        return total;
    }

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
        Environment.GetEnvironmentVariable("SPIRETEAM_TEST_FIXTURE") == "1"
            ? Environment.GetEnvironmentVariable("APPDATA") ?? Path.GetTempPath()
            : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SpireTeam", "rules.json");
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
