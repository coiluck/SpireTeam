using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using MegaCrit.Sts2.Core.Multiplayer.Replay;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Runs;

namespace SpireHost.Replay;

// Only the host's private stdin pipe carries this payload. Never accept snapshots from peers.
internal sealed record Request(byte[] Start, Snap Board, int[] Bots, int[] Away)
{
    public static byte[] Initial(CombatReplay replay)
    {
        var writer = new PacketWriter { WarnOnGrow = false };
        writer.Write(new CombatReplay
        {
            version = replay.version, gitCommit = replay.gitCommit, modelIdHash = replay.modelIdHash,
            choiceIds = replay.choiceIds, rewardIds = replay.rewardIds, nextActionId = replay.nextActionId,
            nextChecksumId = replay.nextChecksumId, nextHookId = replay.nextHookId, serializableRun = replay.serializableRun
        });
        return writer.Buffer.AsSpan(0, writer.BytePosition).ToArray();
    }

    private static readonly JsonSerializerOptions Options = new()
    {
        IncludeFields = true, MaxDepth = 128, Converters = { new TypeName(), new Value() }
    };
    public string Encode() => JsonSerializer.Serialize(this, Options);
    public static Request Decode(string json) => JsonSerializer.Deserialize<Request>(json, Options)!;

    // Graph records live in different assemblies on the two sides.
    static Type Resolve(string name) => typeof(Graph).Assembly.GetType(name) ?? Type.GetType(name, true)!;
    sealed class TypeName : JsonConverter<Type>
    {
        public override Type Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o) => Resolve(r.GetString()!);
        public override void Write(Utf8JsonWriter w, Type t, JsonSerializerOptions o) => w.WriteStringValue(t.AssemblyQualifiedName);
    }
    sealed class Value : JsonConverter<object>
    {
        public override object Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o)
        {
            r.Read();
            var type = Resolve(r.GetString()!);
            r.Read();
            var value = JsonSerializer.Deserialize(ref r, type, o)!;
            r.Read();
            return value;
        }
        public override void Write(Utf8JsonWriter w, object v, JsonSerializerOptions o)
        {
            var t = v.GetType();
            w.WriteStartArray();
            w.WriteStringValue(t.Assembly == typeof(Graph).Assembly || t.Assembly == typeof(int).Assembly ? t.FullName : t.AssemblyQualifiedName);
            JsonSerializer.Serialize(w, v, t, o);
            w.WriteEndArray();
        }
    }
}
