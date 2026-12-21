using SpireMate.Neural;
using System.Diagnostics;
using System.Runtime.InteropServices;

static T Read(BinaryReader r)
{
    int rank = r.ReadInt32();
    var shape = Enumerable.Range(0,rank).Select(_ => r.ReadInt32()).ToArray();
    var data = new float[shape.Aggregate(1,(x,y)=>x*y)];
    r.BaseStream.ReadExactly(MemoryMarshal.AsBytes(data.AsSpan()));
    return T.Of(data,shape);
}

int tested = 0, bad = 0;
int limit = int.Parse(Environment.GetEnvironmentVariable("CASE_LIMIT") ?? "99999");
string caseDir = Environment.GetEnvironmentVariable("SPIREMATE_CASE_DIR") ?? ".work/cases";
foreach (var d in Directory.EnumerateDirectories(caseDir).Order())
{
    string role = Path.GetFileName(d);
    if (args.Length > 0 && !args.Contains(role)) continue;
    var actor = new Actor(".work/neural",role);
    double maxDiff = 0;
    var memory = new Observation.CycleMemory();
    string? sequence = null;
    long maxAlloc = 0;
    List<double> times = [];
    foreach (var file in Directory.EnumerateFiles(d, "*.case", SearchOption.AllDirectories).Order().Take(limit))
    {
        using var r = new BinaryReader(File.OpenRead(file));
        int expected = r.ReadInt32(), prev = r.ReadInt32();
        byte[] frame = r.ReadBytes(r.ReadInt32());
        var input = Enumerable.Range(0,11).Select(_ => Read(r)).ToArray();
        var oracle = Read(r);
        if (sequence != Path.GetDirectoryName(file))
        {
            memory = new Observation.CycleMemory();
            sequence = Path.GetDirectoryName(file);
        }
        var actual = new Observation(frame, actor).Encode(memory, prev);
        for (int q = 0; q < input.Length; q++)
        {
            if (!actual[q].Shape.SequenceEqual(input[q].Shape))
                throw new InvalidOperationException($"{file} tensor {q} {actual[q]} expected {input[q]}");
            int diffs = 0;
            for (int i = 0; i < input[q].Count; i++)
            {
                if (input[q].At(i) == actual[q].At(i)) continue;
                if (diffs++ < 3) Console.WriteLine($"{Path.GetFileName(file)} tensor {q} #{i} val={actual[q].At(i)} expected={input[q].At(i)}");
            }
            if (diffs>0) bad++;
        }
        input = actual;
        if (Environment.GetEnvironmentVariable("ENCODE_ONLY")=="1") { tested++; times.Add(0); continue; }
        var sw = Stopwatch.StartNew();
        var output = actor.Scores(input, out long bytes);
        times.Add(sw.Elapsed.TotalMilliseconds);
        maxAlloc = Math.Max(maxAlloc,bytes);
        if (output.Length != oracle.Count) throw new InvalidOperationException("Invalid action count");
        int best = Actor.Best(output);
        float delta = 0;
        for (int j=0; j<output.Length; j++)
            if (output[j] != oracle.At(j)) delta = MathF.Max(delta,MathF.Abs(output[j]-oracle.At(j)));
        maxDiff = Math.Max(maxDiff,delta);
        if (delta > 0.02 || !float.IsFinite(delta) || best != expected || Environment.GetEnvironmentVariable("VERBOSE")=="1")
        {
            Console.WriteLine($"{Path.GetFileName(file)} best={best}/{expected} error={delta:g4} {times[^1]:f2} ms");
            if (Environment.GetEnvironmentVariable("VERBOSE")=="1")
                Console.WriteLine(string.Join(" ",output.Select((x,j)=>$"{x:f4}/{oracle.At(j):f4}")));
        }
        if (!(delta <= 0.02f) || best != expected) bad++;
        tested++;
    }
    times.Sort();
    Console.WriteLine($"{role}  n={times.Count}  max diff {maxDiff:g4}  median {times[times.Count/2]:f1}ms  peak scratch {maxAlloc/1048576f:f1}MiB");
}
Console.WriteLine($"Total {tested}, failed {bad}");
return tested>0 && bad==0 ? 0:1;
