using System;
using System.Linq;
using Godot;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Runs;

namespace SpireTeam;

internal static class ViewerProbe
{
    private static int stage;
    private static ulong next;
    private static bool reviewed;
    private static readonly System.Collections.Generic.HashSet<int> seen = new();

    internal static void Snap(string name)
    {
        if (!CommandLineHelper.HasArg("mate-capture")) return;
        var dir = System.Environment.GetEnvironmentVariable("SPIRETEAM_CAPTURE");
        if (string.IsNullOrEmpty(dir)) return;
        using var frame = NGame.Instance!.GetViewport().GetTexture().GetImage();
        _ = frame.SavePng(System.IO.Path.Combine(dir, name + ".png"));
    }

    // Optional QA footage from the isolated viewport only. Never capture the desktop.
    private static ulong start, nextFrame;
    private static int frames;
    internal static bool Recording => CommandLineHelper.HasArg("mate-film");
    internal static void Record(ulong now)
    {
        if (!Recording || now < nextFrame || frames >= 4200 || NGame.Instance is not { } game) return;
        string? folder = System.Environment.GetEnvironmentVariable("SPIRETEAM_CAPTURE");
        if (string.IsNullOrWhiteSpace(folder) || !game.IsInsideTree() || Engine.GetFramesDrawn() < 3) return;
        if (start == 0) start = now;
        nextFrame = now + 29;
        using var image = game.GetViewport().GetTexture().GetImage();
        if (image == null || image.IsEmpty()) return;
        image.SaveJpg(System.IO.Path.Combine(folder, "film", $"{frames++:D5}_{now-start:D7}.jpg"),0.93f);
    }

    private static bool hasShot;
    internal static void Check(ulong now)
    {
        if (now < next || NRun.Instance is not { } root) return;
        if (root.FindChild("InspectAI", true, false) is not Button open) return;
        if (MegaCrit.Sts2.Core.Nodes.CommonUi.NModalContainer.Instance?.OpenModal != null) return;
        next = now + (Recording ? 1700UL : 550UL);
        var box = (Control)root.FindChild("MateWindow", true, false);
        void Click(string name)
        {
            var button = (Button)root.FindChild(name, true, false);
            if (!button.IsVisibleInTree() || button.Disabled) throw new Exception("LAB button unavailable " + name);
            button.EmitSignal(BaseButton.SignalName.Pressed);
        }
        if (stage == 0)
        {
            Snap("closed");
            Click("InspectAI");
            stage++;
            return;
        }
        if (!box.IsVisibleInTree()) return;
        if (CommandLineHelper.GetValue("scenario") is "timing" or "tutor" || SmartProbe.Enabled)
        {
            TimingProbe.ReadStatus(root);
            return;
        }
        var content = (Control)root.FindChild("InspectorContent", true, false);
        if (CommandLineHelper.GetValue("scenario") == "fool")
        {
            var resources = content.FindChildren("*", "Label", true, false).OfType<Label>()
                .FirstOrDefault(l => l.Text.Contains("可用箭矢") && l.Text.Contains("旋律"));
            if (resources != null) Entry.Info("LAB Fool status " + resources.Text);
            return;
        }
        var count = RunManager.Instance.DebugOnlyGetState()!.Players.Count(p => Lobby.IsBot(p.NetId));
        int current = (stage - 1) % 4;
        if (seen.Add(current))
        {
            Snap("tab" + current);
            var labels = content.FindChildren("*", "Label", true, false).OfType<Label>().ToList();
            if (labels.Count == 0) throw new Exception("LAB empty page " + current);
            var area = box.GetGlobalRect();
            if (!new Rect2(Vector2.Zero, box.GetViewportRect().Size).Encloses(area))
                throw new Exception("LAB panel outside viewport " + area);
            Entry.Info($"LAB page {current} bounds={area} items={labels.Count}: {labels[0].Text}");
        }
        // Keep the first AI's history visible across chests in the screenshot fixture.
        if (current == 2 && CommandLineHelper.HasArg("mate-capture") && CommandLineHelper.GetValue("scenario") == "rolls") return;
        if (stage < count * 4)
        {
            if (current == 3) Click("ViewSeat" + (stage / 4));
            Click("ViewerTab" + (stage % 4));
            stage++;
            return;
        }
        if (reviewed && hasShot && root.FindChild("LaterPlay", true, false) == null)
        {
            Snap("log");
            Click("ViewerTab3");
            Click("CloseViewer");
            Entry.Info("LAB review completed");
            return;
        }
        if (!reviewed && root.FindChild("EarlierPlay", true, false) is Button { Disabled:false } prev)
        {
            Snap("live");
            Click("EarlierPlay");
            Entry.Info("LAB review earlier action");
            reviewed = true;
            return;
        }
        if (reviewed && root.FindChild("LaterPlay", true, false) is Button { Disabled:false })
        {
            Snap("review");
            if (!hasShot && CommandLineHelper.HasArg("mate-capture"))
            {
                hasShot = true;
                Click("ViewerTab2");
                return;
            }
            Click("LaterPlay");
            Click("CloseViewer");
            Entry.Info("LAB review completed");
        }
    }
}
