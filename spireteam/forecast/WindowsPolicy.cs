#if WINDOWS_FORECAST
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SpireHost.Obs.Encoding;
using SpireHost.Obs.Vocab;
using SpireTeam.Neural;

namespace SpireHost.Replay;

internal static class WindowsPolicy
{
    private static Actor actor = null!;
    private static InferenceSession session = null!;
    internal static ObsEncoder Encoder = null!;
    private static readonly string[] Names = "types raw rel dest edges tok_mask act_mask kid_mask var_mask cond history".Split(' ');

    internal static void Load()
    {
        actor = new Actor(Environment.GetEnvironmentVariable("SPIRETEAM_MODELS")!);
        var vocab = VocabSet.FromJson(CanonicalJson.ParseFile(Path.Combine(AppContext.BaseDirectory, "actor.json")));
        Encoder = new ObsEncoder(vocab, new Templates()) { CatalogHash = actor.CatalogHash };
        using var options = new SessionOptions
        {
            IntraOpNumThreads = Math.Min(4, Environment.ProcessorCount),
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_DISABLE_ALL
        };
        session = new InferenceSession(Path.Combine(AppContext.BaseDirectory, "actor.onnx"), options);
    }

    private static NamedOnnxValue Pack<TValue>(string name, T x, Func<float, TValue> convert)
    {
        var data = new TValue[x.Count];
        for (int i = 0; i < data.Length; i++) data[i] = convert(x.At(i));
        return NamedOnnxValue.CreateFromTensor(name, new DenseTensor<TValue>(data, x.Shape));
    }

    internal static int Choose(byte[] payload, int[] rows)
    {
        var tensors = new Observation(payload, actor).Encode(new(), -1);
        var feeds = new List<NamedOnnxValue>();
        for (int i = 0; i < tensors.Length; i++)
        {
            string name = Names[i];
            if (!session.InputMetadata.ContainsKey(name)) continue;
            feeds.Add(name switch
            {
                "raw" or "history" => Pack(name, tensors[i], v => (short)v),
                "tok_mask" or "act_mask" or "kid_mask" or "var_mask" => Pack(name, tensors[i], v => v != 0),
                _ => Pack(name, tensors[i], v => (long)v)
            });
        }
        using var result = session.Run(feeds);
        var scores = result.First().AsEnumerable<float>().ToArray();
        return rows.MaxBy(k => scores[k]);
    }
}
#endif
