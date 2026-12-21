using System;
using System.IO;
using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;

[assembly: System.Runtime.CompilerServices.IgnoresAccessChecksTo("SpireMate")]
[assembly: System.Runtime.CompilerServices.IgnoresAccessChecksTo("SpireMateBeta")]

namespace SpireMate;

// Only loaded by tests/Run-Lab.ps1. The application DLL here is the shipped DLL.
[ModInitializer(nameof(Initialize))]
public static class Harness
{
    public static void Initialize()
    {
        if (Environment.GetEnvironmentVariable("SPIREMATE_TEST_FIXTURE") != "1") return;
        new Harmony("spiremate.fixture").PatchAll(Assembly.GetExecutingAssembly());
        Entry.Info("LAB external driver active");
    }

    [HarmonyPatch(typeof(Entry), "Tick")]
    static class Driver
    {
        static void Prefix()
        {
            try
            {
                var now = Godot.Time.GetTicksMsec();
                ViewerProbe.Record(now);
                Lab.Tick(now);
            }
            catch (Exception e) { Entry.Error(e); }
        }
    }

    // Both sides take snapshots before the first action of the target room.
    [HarmonyPatch(typeof(Team), "Step")]
    static class Freeze
    {
        static bool Prefix(Team __instance) => !Lab.Finished || __instance.deferred.Count > 0;
    }

    [HarmonyPatch(typeof(Journal), "FileFor")]
    static class History
    {
        static void Postfix(ref string __result)
        {
            __result = Path.Combine(Environment.GetEnvironmentVariable("APPDATA")!, "SpireMateLabHost",
                "default", "1", "SpireMate", "history", Path.GetFileName(__result));
        }
    }

    [HarmonyPatch(typeof(VoteSettings), nameof(VoteSettings.SettingsPath), MethodType.Getter)]
    static class VotingConfig
    {
        static void Postfix(ref string __result) => __result = Path.Combine(
            Environment.GetEnvironmentVariable("APPDATA")!, "SpireMateLabHost", "settings.json");
    }

    [HarmonyPatch(typeof(Policy), "Predict")]
    static class Observe
    {
        static void Prefix(Policy __instance, byte[] frame, int seq, int prev, string ___role)
        {
            if (Environment.GetEnvironmentVariable("SPIREMATE_FRAME_DIR") is not { Length: > 0 } path) return;
            // The combat coordinator and every seat have independent cycle
            // memories, even when they all use the same checkpoint.
            if (___role == "UNIVERSAL")
                path = Path.Combine(path, System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(__instance).ToString("x8"));
            Directory.CreateDirectory(path);
            File.WriteAllBytes(Path.Combine(path, $"{___role}_{seq:D4}_{prev}.frame"), frame);
        }
    }
    [HarmonyPatch(typeof(Policy), "DirectoryPath", MethodType.Getter)]
    static class Engine
    {
        static void Postfix(ref string __result)
        {
            if (Environment.GetEnvironmentVariable("SPIREMATE_LAB_ENGINE") is { Length: > 0 } path)
                __result = path;
        }
    }
}
