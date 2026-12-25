#if STS2_BETA
using System;
using System.Collections.Generic;
using System.Linq;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Nodes.Screens.Blitz;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Timeline;
using MegaCrit.Sts2.Core.Unlocks;

namespace SpireTeam;

// A fresh profile has earned nothing. The mod must open all content, every mode and
// both ascension caps for new runs without changing the progress of that profile.
internal static class UnlockProbe
{
    private static bool done;

    internal static void Check(NMainMenu menu)
    {
        if (done) return;
        done = true;
        var progress = SaveManager.Instance.Progress;
        string Earned() => $"runs={progress.GetTotalNumberOfRuns()} multi={progress.MaxMultiplayerAscension} blitz={progress.MaxBlitzAscension} " +
            string.Join(",", progress.Epochs.Select(e => e.Id + ":" + e.State));
        var before = Earned();
        if (progress.GetTotalNumberOfRuns() != 0 || progress.Epochs.Any(e => e.State == EpochState.Revealed))
            throw new Exception("Unlock probe requires a fresh profile: " + before);

        var state = SaveManager.Instance.GenerateUnlockStateFromProgress();
        if (!state.ToSerializable().UnlockedEpochs.ToHashSet().SetEquals(EpochModel.AllEpochIds)) throw new Exception("Locked epochs remain");
        int open = Content(state).Count, all = Content(UnlockState.all).Count, locked = Content(UnlockState.none).Count;
        if (open != all || locked >= all) throw new Exception($"Locked content remains {open}/{all}, base {locked}");

        var stack = menu.SubmenuStack;
        menu.SingleplayerButtonPressed(null!);
        var solo = stack.Peek() as NSingleplayerSubmenu ?? throw new Exception("Singleplayer mode menu skipped");
        CheckButtons(solo._dailyButton, solo._blitzButton, solo._customButton, solo._dreadButton);
        progress.MarkFtueAsComplete("blitz_disclaimer");
        progress.PreferredBlitzAscension = 3;
        solo.OpenBlitzScreen(null!);
        var blitz = (NBlitzScreen)stack.Peek()!;
        if (blitz.Lobby.MaxAscension != 5 || blitz.Lobby.Ascension != 3 || blitz._ascensionPanel.Ascension != 3)
            throw new Exception($"Solo Blitz ascension {blitz.Lobby.Ascension}/{blitz.Lobby.MaxAscension}, panel {blitz._ascensionPanel.Ascension}");
        stack.Pop();
        stack.Pop();

        menu.OpenMultiplayerSubmenu().OnHostPressed(null!);
        var host = stack.Peek() as NMultiplayerHostSubmenu ?? throw new Exception("Host mode menu skipped");
        CheckButtons(host._dailyButton, host._blitzButton, host._customButton, host._dreadButton);
        stack.Pop();
        stack.Pop();

        // The daily sets its own level, which the final check must not lower to the earned cap.
        var screen = new Screen();
        var daily = new StartRunLobby(GameMode.Daily, false, new NetSingleplayerGameService(), screen, 1);
        daily.AddLocalHostPlayer(state, 0, 0);
        daily.SyncAscensionChange(7);
        daily.BeginRunLocally("UNLOCK", []);
        if (!screen.Began || daily.Ascension != 7) throw new Exception("Daily ascension lowered to " + daily.Ascension);
        daily.CleanUp(true);

        if (Earned() != before) throw new Exception("Progress changed: " + Earned());
        Entry.Info($"LAB verified unlocks content={open} base={locked} epochs={EpochModel.AllEpochIds.Count}");
    }

    private static HashSet<ModelId> Content(UnlockState state) => ModelDb.AllCardPools
        .SelectMany(p => p.GetUnlockedCards(state, CardMultiplayerConstraint.MultiplayerOnly)).Select(c => c.Id)
        .Concat(state.Relics.Select(r => r.Id)).Concat(state.Potions.Select(p => p.Id))
        .Concat(state.SharedAncients.Select(a => a.Id)).ToHashSet();

    private static void CheckButtons(params NSubmenuButton[] buttons)
    {
        foreach (var button in buttons)
            if (!button.IsEnabled || !button.Visible) throw new Exception("Locked mode " + button.Name);
    }

    private sealed class Screen : IStartRunLobbyListener
    {
        internal bool Began;
        public void PlayerConnected(StartRunLobbyPlayer player) { }
        public void PlayerChanged(StartRunLobbyPlayer player) { }
        public void AscensionChanged() { }
        public void SeedChanged() { }
        public void ModifiersChanged() { }
        public void GameModeChanged() { }
        public void MaxAscensionChanged() { }
        public void RemotePlayerDisconnected(StartRunLobbyPlayer player) { }
        public void BeginRun(string seed, List<ActModel> acts, IReadOnlyList<ModifierModel> modifiers) => Began = true;
        public void LocalPlayerDisconnected(NetErrorInfo info) { }
    }
}
#endif
