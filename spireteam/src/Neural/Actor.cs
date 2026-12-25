using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace SpireTeam.Neural;

// Each file is an uncompressed safetensors table with constant F32 tensors only.
// Expected hashes are compiled in, and the role selects a known, compiled actor.
internal sealed class Actor
{
    private readonly T[] weights;
    private readonly Func<T[], T[], T> run;
    internal readonly int Flags, VocabHash, CatalogHash;
    internal readonly string Role;

    internal Actor(string directory, string role)
    {
        string checksum;
        Role = role;
        switch (role)
        {
            case "UNIVERSAL": run = Net_UNIVERSAL.Run; checksum = Net_UNIVERSAL.Sha256; break;
            case "IRONCLAD": run = Net_IRONCLAD.Run; checksum = Net_IRONCLAD.Sha256; break;
            case "SILENT": run = Net_SILENT.Run; checksum = Net_SILENT.Sha256; break;
            case "DEFECT": run = Net_DEFECT.Run; checksum = Net_DEFECT.Sha256; break;
            case "REGENT": run = Net_REGENT.Run; checksum = Net_REGENT.Sha256; break;
            case "NECROBINDER": run = Net_NECROBINDER.Run; checksum = Net_NECROBINDER.Sha256; break;
            case "FOOL": run = Net_FOOL.Run; checksum = Net_FOOL.Sha256; break;
            default: throw new InvalidDataException("Unknown character " + role);
        }
        using var f = File.OpenRead(Path.Combine(directory, role+".safetensors"));
        if (f.Length > 128*1024*1024 || !BitConverter.IsLittleEndian ||
            !SHA256.HashData(f).AsSpan().SequenceEqual(Convert.FromHexString(checksum)))
            throw new InvalidDataException("Invalid policy checksum " + role);
        f.Position = 0;
        Span<byte> size = stackalloc byte[8];
        f.ReadExactly(size);
        long n = BinaryPrimitives.ReadInt64LittleEndian(size);
        if (n < 8 || n > 1024 * 1024) throw new InvalidDataException("Unexpected metadata length");
        byte[] header = new byte[n];
        f.ReadExactly(header);
        using var json = JsonDocument.Parse(header);
        var meta = json.RootElement.GetProperty("__metadata__");
        if (meta.GetProperty("format").GetString() != "SpireMate.1" || meta.GetProperty("role").GetString() != role)
            throw new InvalidDataException("Wrong model type");
        Flags = int.Parse(meta.GetProperty("flags").GetString()!);
        VocabHash = int.Parse(meta.GetProperty("vocab").GetString()!);
        CatalogHash = int.Parse(meta.GetProperty("catalog").GetString()!);
        long offset = f.Position;
        var rows = new List<T>();
        foreach (var field in json.RootElement.EnumerateObject())
        {
            if (field.NameEquals("__metadata__")) continue;
            var desc = field.Value;
            var span = desc.GetProperty("data_offsets");
            long bytes = span[1].GetInt64() - span[0].GetInt64();
            if (!field.Name.StartsWith(rows.Count.ToString("D4")+".",StringComparison.Ordinal)
                || desc.GetProperty("dtype").GetString() != "F32" || f.Position-offset != span[0].GetInt64()
                || bytes % 4 != 0 || bytes < 0 || bytes > f.Length-f.Position)
                throw new InvalidDataException("Unexpected tensor block");
            int[] shape = desc.GetProperty("shape").EnumerateArray().Select(e=>e.GetInt32()).ToArray();
            float[] data = new float[bytes/4];
            f.ReadExactly(MemoryMarshal.AsBytes(data.AsSpan()));
            rows.Add(T.Of(data, shape));
        }
        if (f.Position != f.Length) throw new InvalidDataException("Trailing tensor data");
        weights = rows.ToArray();
    }

    internal float[] Scores(T[] inputs, out long scratchBytes)
    {
        using var scope = new T.Scratch();
        var scores = run(inputs, weights);
        var result = new float[scores.Count];
        for (int i=0; i<result.Length; i++) result[i] = scores.At(i);
        scratchBytes = scope.Bytes;
        return result;
    }

    internal static int Best(float[] scores)
    {
        int best = -1;
        for (int i=0; i<scores.Length; i++)
            if (float.IsFinite(scores[i]) && (best < 0 || scores[i] > scores[best])) best = i;
        if (best < 0) throw new InvalidDataException("The actor returned no legal action");
        return best;
    }
}
