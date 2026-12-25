using System;
using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Runs;

namespace SpireTeam;

[ModInitializer(nameof(Initialize))]
public static class Entry
{
    private static SceneTree? tree;
    private static ulong next;
    private static string lastError = "";
    private static ulong lastReport;

    public static void Initialize()
    {
        var build = MegaCrit.Sts2.Core.Debug.ReleaseInfoManager.Instance.ReleaseInfo;
        if (build is not { Version: "v0.115.0", MainAssemblyHash: 241414375 })
        {
            Info($"Unsupported game build {build?.Version ?? "unknown"} ({build?.MainAssemblyHash}). AI disabled.");
            return;
        }
        var h = new Harmony("spireteam.coop");
        try
        {
            h.PatchAll(Assembly.GetExecutingAssembly());
            Info($"Loaded {typeof(Entry).Assembly.GetName().Version} for {build.Version} ({typeof(Entry).Assembly.GetName().Name})");
        }
        catch (Exception e)
        {
            h.UnpatchAll(h.Id);
            Error(e);
            throw;
        }
    }

    internal static void Info(string message) => MegaCrit.Sts2.Core.Logging.Log.Info("[SpireTeam] " + message);
    internal static void Error(Exception e)
    {
        var now = Time.GetTicksMsec();
        if (e.Message == lastError && now < lastReport + 5000) return;
        lastReport = now;
        lastError = e.Message;
        MegaCrit.Sts2.Core.Logging.Log.Error("[SpireTeam] " + e);
    }

    [HarmonyPatch(typeof(NMainMenu), nameof(NMainMenu._Ready))]
    private static class Startup
    {
        static void Postfix(NMainMenu __instance)
        {
            var current = __instance.GetTree();
            if (tree == current) return;
            tree = current;
            tree.ProcessFrame += Tick;
            tree.Root.TreeExiting += Team.Release;
#if STS2_BETA
            tree.Root.TreeExiting += DamageForecast.Close;
#endif
            Info("Ready");
        }
    }

    private static void Tick()
    {
        var now = Time.GetTicksMsec();
        try
        {
            // Sample each rendered frame so a short F8 press isn't lost between AI ticks.
            Inspector.ReadKey();
        }
        catch (Exception e) { Error(e); }
#if STS2_BETA
        DamageForecast.Tick(now);
#endif
        if (now < next) return;
        next = now + 80;
        try
        {
            Team.Update(now);
            Journal.Tick();
            Inspector.Tick(now);
        }
        catch (Exception e) { Error(e); }
    }
}
