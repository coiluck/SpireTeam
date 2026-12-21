namespace SpireHost.Engine;

// The standalone simulator profiler is not used by this in-game encoder.
internal static class HostProfile
{
    internal static readonly bool On = false;
    internal static string[] EncNames = [];
    internal static void EncLap(int section) { }
    internal static void EncLapStart() { }
}
