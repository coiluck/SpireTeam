using System;
using System.Threading;
using Godot;
using MegaCrit.Sts2.Core.Nodes;

namespace SpireTeam;

// Exercise the real button and let four late answers arrive after their deadlines.
internal static class RecoveryProbe
{
    private static ulong began;
    private static int remaining;
    private static bool resumed;

    internal static bool Delay() => Volatile.Read(ref remaining) > 0 && Interlocked.Decrement(ref remaining) >= 0;

    internal static bool Hold(ulong now)
    {
        if (began != 0 && now >= began + 13000) return false;
        var button = NRun.Instance!.FindChild("PauseAI", true, false) as Button;
        if (!Team.Running)
        {
            if (button?.IsVisibleInTree() == true) throw new Exception("Guest has pause control");
            if (began == 0) began = now;
            if (!resumed && Journal.WaitingFor(Lobby.BotId) == SmartWait.Paused)
            {
                resumed = true;
                Entry.Info("LAB guest observed pause");
            }
            return true;
        }
        if (began == 0)
        {
            if (button?.IsVisibleInTree() != true) return true;
            button.EmitSignal(BaseButton.SignalName.Pressed);
            if (!Team.Paused || button.Text != "AIを再開") throw new Exception("Pause failed");
            began = now;
            Entry.Info("LAB paused");
        }
        else if (!resumed && now >= began + 1500)
        {
            if (Journal.WaitingFor(Lobby.BotId) != SmartWait.Paused) throw new Exception("Missing pause status");
            Volatile.Write(ref remaining, 4);
            button!.EmitSignal(BaseButton.SignalName.Pressed);
            if (Team.Paused || button.Text != "AI一時停止") throw new Exception("Resume failed");
            resumed = true;
            Entry.Info("LAB resumed");
        }
        return true;
    }
}
