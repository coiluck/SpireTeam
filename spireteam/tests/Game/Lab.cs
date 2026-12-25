using System;
using HarmonyLib;
using System.Linq;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Events.Custom.CrystalSphereEvent;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using SpireHost.Driver;
using SpireHost.Driver.Combat;

namespace SpireTeam;

// Compiled only for the disposable integration fixture. Does not ship in the mod.
internal static class Lab
{
    [HarmonyPatch(typeof(ENetConnection), nameof(ENetConnection.CreateHostBound))]
    static class Loopback
    {
        static void Prefix(ref string __0) { __0 = "127.0.0.1"; Entry.Info("LAB bound loopback"); }
    }
    [HarmonyPatch(typeof(RunManager), "RollRoomTypeFor")]
    static class Rooms
    {
        static void Postfix(RunManager __instance, ref RoomType __result)
        {
            var scenario = CommandLineHelper.GetValue("scenario");
            if (EventProbe.Enabled && __instance.DebugOnlyGetState()!.ActFloor is >= 1 and <= 4)
            {
                __result = RoomType.Event;
                return;
            }
            if (SmartProbe.Enabled || scenario is "delayed" or "timing" or "gift" or "energy" or "closing" or "relay" or "tutor")
            {
                __result = RoomType.Monster;
                return;
            }
            if (scenario is "rolls" or "empty" or "shortage" or "early" or "rounds") { __result = RoomType.Treasure; return; }
            if (scenario == "split") { __result = RoomType.Event; return; }
            if (scenario is "removal" or "foul" && __instance.DebugOnlyGetState()!.ActFloor == 1) { __result = RoomType.Shop; return; }
            if (scenario == "special" && __instance.DebugOnlyGetState()!.ActFloor <= 2)
            {
                __result = RoomType.Event;
                return;
            }
            if (scenario != "rooms") return;
            __result = __instance.DebugOnlyGetState()!.ActFloor switch
            {
                1 => RoomType.Shop, 2 => RoomType.RestSite, 3 => RoomType.Treasure,
                4 => RoomType.Event, 5 => RoomType.Monster, _ => __result
            };
        }
    }
    // Exercise the same path as an empty chest or a reduced offer, without modifying
    // the game's vote, award, or inventory logic.
    [HarmonyPatch(typeof(MegaCrit.Sts2.Core.Hooks.Hook), "ShouldGenerateTreasure")]
    static class LimitedTreasure
    {
        static void Postfix(Player player, ref bool __result)
        {
            switch (CommandLineHelper.GetValue("scenario"))
            {
                case "empty": __result = false; break;
                case "shortage": __result = player.NetId == 1; break;
            }
        }
    }

    // Offer the Blitz chest (two picks each) through the game's own code.
    [HarmonyPatch(typeof(TreasureRoomRelicSynchronizer), "BeginRelicPicking")]
    static class TwoRounds
    {
        static void Prefix(out GameMode __state)
        {
            var run = RunManager.Instance.DebugOnlyGetState()!;
            __state = run.GameMode;
            if (CommandLineHelper.GetValue("scenario") == "rounds") AccessTools.Property(typeof(RunState), "GameMode").SetValue(run, GameMode.Blitz);
        }
        static void Postfix(GameMode __state) =>
            AccessTools.Property(typeof(RunState), "GameMode").SetValue(RunManager.Instance.DebugOnlyGetState()!, __state);
    }

    // Restrict the test shop to the regular card removal service for the AI.
    [HarmonyPatch(typeof(MegaCrit.Sts2.Core.Entities.Merchant.MerchantInventory), "CreateForNormalMerchant")]
    static class RemovalOnly
    {
        static void Postfix(MegaCrit.Sts2.Core.Entities.Merchant.MerchantInventory __result)
        {
            if (CommandLineHelper.GetValue("scenario") != "removal" || !Lobby.IsBot(__result.Player.NetId)) return;
            __result._characterCardEntries.Clear();
            __result._colorlessCardEntries.Clear();
            __result._potionEntries.Clear();
            __result._relicEntries.Clear();
        }
    }

    [HarmonyPatch(typeof(RunManager), "CreateRoom")]
    static class Special
    {
        static void Prefix(RunManager __instance, RoomType roomType, ref AbstractModel? model)
        {
            if (EventProbe.Enabled && roomType == RoomType.Event)
            {
                model = __instance.DebugOnlyGetState()!.ActFloor switch
                {
                    1 or 3 => ModelDb.Event<TabletOfTruth>(),
                    2 or 4 => ModelDb.Event<JungleMazeAdventure>(),
                    _ => model
                };
                return;
            }
            if (Split && roomType == RoomType.Event) { model = ModelDb.Event<JungleMazeAdventure>(); return; }
            if (CommandLineHelper.GetValue("scenario") != "special" || roomType != RoomType.Event) return;
            model = __instance.DebugOnlyGetState()!.ActFloor == 1
                ? ModelDb.Event<JungleMazeAdventure>() : ModelDb.Event<CrystalSphere>();
        }
    }

    [HarmonyPatch(typeof(MegaCrit.Sts2.Core.Nodes.Events.Custom.CrystalSphere.NCrystalSphereScreen), "ShowScreen")]
    static class PuzzleInput
    {
        static void Postfix(CrystalSphereMinigame grid)
        {
            if (role == null) return;
            _ = Click(grid);
        }

        static async System.Threading.Tasks.Task Click(CrystalSphereMinigame grid)
        {
            await System.Threading.Tasks.Task.Delay(300);
            while (!grid.IsFinished) await grid.CellClicked(grid.cells[5, 1 + grid.DivinationCount]);
        }
    }

#if STS2_BETA
    // Supply melody and arrow cards on floor one. The regular bot chooses its
    // own actions and targets. No changes to cards, costs or combat outcomes.
    [HarmonyPatch(typeof(Player), "PopulateStartingDeck")]
    static class FoolDeck
    {
        static bool Prefix(Player __instance)
        {
            if (CommandLineHelper.GetValue("scenario") != "fool" || __instance.NetId != Lobby.BotId) return true;
            if (__instance.Character.Id.Entry != "FOOL") throw new Exception("Expected Fool AI");
            CardModel[] cards = [ModelDb.Card<FoolishShot>(), ModelDb.Card<WahChoKi>(),
                ModelDb.Card<KiWhip>(), ModelDb.Card<ChoLimbs>(), ModelDb.Card<WahBlast>()];
            for (int i = 0; i < 10; i++)
            {
                var card = cards[i % cards.Length].ToMutable();
                card.FloorAddedToDeck = 1;
                __instance.Deck.AddInternal(card, -1);
            }
            return false;
        }
    }
#endif

    [HarmonyPatch(typeof(Player), "PopulateStartingDeck")]
    static class AllyDeck
    {
        static void Postfix(Player __instance)
        {
            if (CommandLineHelper.GetValue("scenario") != "ally" || __instance.NetId != Lobby.BotId) return;
            for (int i = 0; i < 10; i++)
            {
                var card = (i % 2 == 0 ? (CardModel)ModelDb.Card<BelieveInYou>() : ModelDb.Card<Intercept>()).ToMutable();
                card.FloorAddedToDeck = 1;
                __instance.Deck.AddInternal(card, -1);
            }
        }
    }

    [HarmonyPatch(typeof(BelieveInYou), "OnPlay")]
    static class AllyCheck
    {
        static void Prefix(MegaCrit.Sts2.Core.Entities.Cards.CardPlay cardPlay)
        {
            if (cardPlay.Card.Owner.NetId == Lobby.BotId)
                Entry.Info($"LAB ally energy target={cardPlay.Target?.Player?.NetId}");
        }
    }

    // SpireMate 0.6.0 guests have unlocked neither Blitz nor Dread, which the host checks
    // on join, nor Neow, the first room of those modes and of custom runs. The host
    // gets no help here because the tested build must open all of them itself.
    [HarmonyPatch(typeof(MegaCrit.Sts2.Core.Unlocks.UnlockState), MethodType.Constructor, new[] { typeof(ProgressState) })]
    static class ModesUnlocked
    {
        static void Postfix(MegaCrit.Sts2.Core.Unlocks.UnlockState __instance)
        {
            if (CommandLineHelper.GetValue("game-mode") is null or "standard" ||
                CommandLineHelper.GetValue("mate-lab")?.StartsWith("client", StringComparison.Ordinal) != true) return;
            __instance._unlockedEpochIds.Add(MegaCrit.Sts2.Core.Timeline.EpochModel.GetId<MegaCrit.Sts2.Core.Timeline.Epochs.BlitzEpoch>());
            __instance._unlockedEpochIds.Add(MegaCrit.Sts2.Core.Timeline.EpochModel.GetId<MegaCrit.Sts2.Core.Timeline.Epochs.DreadEpoch>());
            __instance._unlockedEpochIds.Add(MegaCrit.Sts2.Core.Timeline.EpochModel.GetId<MegaCrit.Sts2.Core.Timeline.Epochs.NeowEpoch>());
        }
    }

    [HarmonyPatch(typeof(MegaCrit.Sts2.Core.Multiplayer.Game.MerchantSynchronizer), "OnMerchantExited")]
    static class BlitzPicks
    {
        static void Prefix(MegaCrit.Sts2.Core.Multiplayer.Game.MerchantSynchronizer __instance)
        {
            foreach (var inv in __instance._inventories.Where(i => i.IsBlitzShop && Lobby.IsBot(i.Player.NetId)))
            {
                var used = inv.BlitzEntries.Where(e => e.Status == MegaCrit.Sts2.Core.Entities.Merchant.BlitzMerchantEntry.BlitzEntryStatus.Used).ToArray();
                Entry.Info($"Blitz shop left player={inv.Player.NetId} picked={used.Length} " +
                    $"extra={used.Count(e => e is MegaCrit.Sts2.Core.Entities.Merchant.BlitzMerchantTwoMoreChoicesEntry)} remaining={inv.BlitzChoicesRemaining} {string.Join(",", used.Select(e => e.MerchantEntryType))}");
            }
        }
    }

    static ulong next;
#if STS2_BETA
    static bool checkedRunRules;
#endif
    static AbstractRoom? entered;
    static AbstractRoom? checkedAwards;
    static AbstractRoom? done;
    static ulong humanPickAt;
    static ulong disclaimerAt;
    static bool ruled;

    // Set the custom rules through the screen's own widgets, like a host would.
    // --modifiers=Draft,Hoarder,SILENT  --base=Standard|Blitz|Dread
    static void ChooseRules(MegaCrit.Sts2.Core.Nodes.Screens.CustomRun.NCustomRunScreen screen)
    {
        var wanted = (CommandLineHelper.GetValue("modifiers") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
        var ticked = screen._modifiersList.GetAllModifiers().Where(m => wanted.Contains(m is
            MegaCrit.Sts2.Core.Models.Modifiers.CharacterCards cards ? cards.CharacterModel.Entry : m.GetType().Name)).ToList();
        if (ticked.Count != wanted.Length) throw new Exception("LAB unknown modifier in " + string.Join(",", wanted));
        screen._modifiersList.SetTickedModifiers(ticked);
        var mode = Enum.Parse<GameMode>(CommandLineHelper.GetValue("base") ?? "Standard");
        if (screen.Lobby.GameMode != mode) screen.Lobby.SetGameMode(mode);
        Entry.Info($"LAB custom base={screen.Lobby.GameMode} modifiers={string.Join(",", screen.Lobby.Modifiers.Select(m => m.Id.Entry))}");
        if (screen.Lobby.Modifiers.Count != wanted.Length) throw new Exception("LAB modifiers not applied");
    }

    // Two humans disagree on every route and shared event. The guest votes last,
    // well after the host, and must not see any AI ballot before that.
    static bool Split => CommandLineHelper.GetValue("scenario") == "split";
    static ulong? hostVotedAt;
    static bool GuestMustWait(RunState run, ulong now, Func<Player, bool> voted)
    {
        if (!Split || !role!.StartsWith("client", StringComparison.Ordinal)) return false;
        if (!voted(run.Players.First(p => !Lobby.IsBot(p.NetId)))) { hostVotedAt = null; return true; }
        if (now < (hostVotedAt ??= now) + 2500) return true;
        hostVotedAt = null;
        if (run.Players.Any(p => Lobby.IsBot(p.NetId) && voted(p))) throw new Exception("LAB AI voted before every human");
        return false;
    }
    static ulong logAt;
    static bool started;
    static bool configured;
    static bool humanSelected;
    static int rosterStage;
    static string TestName(int slot) => ViewerProbe.Recording ? (slot switch { 0 => "星火", 1 => "阿栗", _ => "初雪" }) : "星火" + (slot + 1);
    static string LogDigest()
    {
        string records = string.Join("|", Journal.Lines.Select(n => $"{n.Number}:{n.Id}:{n.Floor}:{n.Turn}:{n.Text}"));
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(records)))[..12];
    }
    static AbstractRoom? fighting;
    static AbstractRoom? advanced;
    // A simulated guest sends a request before the host's acknowledgement
    // appears in its local queue. Wait even if the queue still looks empty.
    static GameAction? pendingGuestAction;

    [HarmonyPatch(typeof(ActionQueueSynchronizer), "EnqueueAction")]
    static class GuestAcknowledgement
    {
        static void Postfix(GameAction action)
        {
            if (pendingGuestAction is { } request && action.OwnerId == request.OwnerId &&
                action.GetType() == request.GetType()) pendingGuestAction = null;
        }
    }

    static string? role;
    static int limit;
    static bool quit;
    internal static bool Finished => quit || (limit > 0 && RunManager.Instance.DebugOnlyGetState() is { } run &&
        (run.TotalFloor >= limit || (Journey.Enabled && run.CurrentRoom?.IsVictoryRoom == true)));

    static string Snapshot(Player p)
    {
        var contents = string.Join(",", p.Deck.Cards.Select(c => c.Id.Entry + "+" + c.CurrentUpgradeLevel)) +
            "|" + string.Join(",", p.Relics.Select(r => r.Id.Entry)) +
            "|" + string.Join(",", p.PotionSlots.Select(q => q?.Id.Entry ?? "_"));
        var digest = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(contents));
        return $"{p.Character.Id.Entry} hp={p.Creature.CurrentHp}/{p.Creature.MaxHp} gold={p.Gold} deck={p.Deck.Cards.Count} items={Convert.ToHexString(digest)[..12]}";
    }

    internal static void Tick(ulong now)
    {
        if (now < next || quit) return;
        role ??= CommandLineHelper.GetValue("mate-lab") ?? "";
        if (role == "" || !CommandLineHelper.HasArg("force-steam") || (DisplayServer.GetName() != "headless" && !CommandLineHelper.HasArg("mate-capture"))) return;
        next = now + 160;
        if (limit == 0)
        {
            int.TryParse(CommandLineHelper.GetValue("floors"), out limit);
            if (limit == 0) limit = 3;
            if (Journey.Enabled) limit = int.MaxValue;
            Engine.TimeScale = ViewerProbe.Recording ? 1.25 : Journey.Enabled ? 5 : CommandLineHelper.GetValue("scenario") == "delayed" ? 1 : 3;
            SaveManager.Instance.SetFtuesEnabled(false);
            Entry.Info($"LAB {role} active, goal {limit}");
        }
        ViewerProbe.Check(now);
        var game = NGame.Instance!;
        var menu = game.MainMenu;
        var popups = MegaCrit.Sts2.Core.Nodes.CommonUi.NModalContainer.Instance;
        if (popups?.OpenModal is MegaCrit.Sts2.Core.Nodes.Multiplayer.NMultiplayerWarningPopup)
        {
            popups.Clear();
            next = now + 650;
            return;
        }
        var top = menu?.SubmenuStack?.Peek();
        var rm = RunManager.Instance;
        var run = rm.DebugOnlyGetState();
        if (now > logAt)
        {
            Entry.Info($"LAB {role} {top?.GetType().Name} floor={run?.TotalFloor} {run?.CurrentRoom?.GetType().Name} act={run?.CurrentActIndex} changing={rm.NetService?.IsGameLoading == true} map={NMapScreen.Instance?.IsTravelEnabled} combat={CombatManager.Instance.IsInProgress}");
            logAt = now + 4000;
        }
        if (run == null)
        {
            if (started) return;
            if (role == "local" && top == null && menu != null)
            {
#if STS2_BETA
                UnlockProbe.Check(menu);
#endif
                _ = menu.OpenMultiplayerSubmenu();
                next = now + (ViewerProbe.Recording ? 3400UL : 1750UL);
                return;
            }
            if (role == "local" && top is NMultiplayerSubmenu sub)
            {
                var button = sub.GetNode<Button>("SpireTeamBar/LocalCoop");
                if (!button.IsVisibleInTree() || button.Disabled) throw new Exception("LAB button unavailable");
                Entry.Info($"LAB clicking {button.Text} {button.GetGlobalRect()}");
                ViewerProbe.Snap("menu");
                button.EmitSignal(BaseButton.SignalName.Pressed);
                next = now + (ViewerProbe.Recording ? 2300UL : 700UL);
                return;
            }
            if (top is NMultiplayerLoadGameScreen load)
            {
                if (load._runLobby == null || load._runLobby.Players.Count < load._runLobby.Run.Players.Count) return;
                if (load.FindChild("MateModel", true, false) != null) throw new Exception("Editable model on resume");
                if (role == "load" && (load.FindChild("MateLockedModel", true, false) is not Label label ||
                    !label.IsVisibleInTree() || !label.Text.Contains(TimingProbe.ModelName)))
                    throw new Exception("Incorrect locked model on resume");
                Entry.Info($"LAB ready to load {load._runLobby.Players.Count} history={Journal.Lines.Count()} digest={LogDigest()}");
                load._runLobby.SetReady(true);
                started = true;
                return;
            }
            if (top is MegaCrit.Sts2.Core.Nodes.Screens.CustomRun.NCustomRunLoadScreen resume)
            {
                if (resume._lobby == null || resume._lobby.Players.Count < resume._lobby.Run.Players.Count) return;
                if (role == "load" && (resume.FindChild("MateLockedModel", true, false) is not Label label ||
                    !label.IsVisibleInTree() || !label.Text.Contains(TimingProbe.ModelName)))
                    throw new Exception("Incorrect locked model on custom resume");
                ViewerProbe.Snap("custom-load");
                Entry.Info($"LAB ready to load {resume._lobby.Players.Count} history={Journal.Lines.Count()} digest={LogDigest()}");
                resume._lobby.SetReady(true);
                started = true;
                return;
            }
            var (lobby, avatars) = top switch
            {
                NCharacterSelectScreen s => (s.Lobby, s._charButtonContainer),
                MegaCrit.Sts2.Core.Nodes.Screens.Blitz.NBlitzScreen b => (b.Lobby, b._charButtonContainer),
                MegaCrit.Sts2.Core.Nodes.Screens.Dread.NDreadScreen d => (d.Lobby, d._charButtonContainer),
                MegaCrit.Sts2.Core.Nodes.Screens.CustomRun.NCustomRunScreen c => (c.Lobby, c._charButtonContainer),
                _ => (null, null)
            };
            if (top is not Control select || lobby == null || avatars == null) return;
            var intro = select.GetChildren().FirstOrDefault(c => c is MegaCrit.Sts2.Core.Nodes.Screens.Blitz.NBlitzInfoDisclaimer
                or MegaCrit.Sts2.Core.Nodes.Screens.Dread.NDreadInfoDisclaimer);
            if (intro != null)
            {
                if (disclaimerAt == 0) { disclaimerAt = now; next = now + 1500; return; }
                if (select.GetNodeOrNull<Control>("SpireTeamBar")?.IsVisibleInTree() == true) throw new Exception("LAB AI bar covers the mode intro");
                ViewerProbe.Snap("mode-intro");
                _ = intro is MegaCrit.Sts2.Core.Nodes.Screens.Blitz.NBlitzInfoDisclaimer blitz ? blitz.CloseScreen()
                    : ((MegaCrit.Sts2.Core.Nodes.Screens.Dread.NDreadInfoDisclaimer)intro).CloseScreen();
                next = now + 1500;
                return;
            }
            if (!ruled && role == "host" && select is MegaCrit.Sts2.Core.Nodes.Screens.CustomRun.NCustomRunScreen rules)
            {
                ChooseRules(rules);
                ruled = true;
                next = now + 500;
                return;
            }
            var selected = ModelDb.AllCharacters.First(c => c.Id.Entry == CommandLineHelper.GetValue("bot"));
            int target = int.Parse(CommandLineHelper.GetValue("mates") ?? "1");
            int humans = int.Parse(CommandLineHelper.GetValue("humans") ?? (role == "local" ? "1" : "2"));
            bool guest = role.StartsWith("client", StringComparison.Ordinal);
            if (guest && (select.FindChild("ToggleAI", true, false) != null || select.FindChild("MateModel", true, false) != null))
                throw new Exception("LAB guest can see AI management");
            NCharacterSelectButton Avatar(string id)
            {
                var button = avatars.GetChildren().OfType<NCharacterSelectButton>()
                    .FirstOrDefault(c => c.Character?.Id.Entry == id);
                if (button == null || button.IsLocked) throw new Exception("LAB locked or missing " + id);
                return button;
            }
            if (!humanSelected && CommandLineHelper.GetValue("human") is { Length: > 0 } human)
            {
                Avatar(human).Select();
                humanSelected = true;
                next = now + 750;
                return;
            }
            if (role == "local" && CommandLineHelper.GetValue("scenario") == "roster" && rosterStage < 3)
            {
                if (rosterStage > 0) ViewerProbe.Snap(rosterStage == 1 ? "silent" : "defect");
                if (rosterStage++ < 2)
                {
                    string id = rosterStage == 1 ? "SILENT" : "DEFECT";
                    Avatar(id).Select();
                    next = now + 1850;
                    return;
                }
            }
            if (!guest && !configured)
            {
                if (role == "host" && CommandLineHelper.GetValue("scenario") == "rooms" && lobby.Players.Count(p => !Lobby.IsBot(p.id)) < humans) return;
                T Find<T>(string name) where T : Node => (T)(select.FindChild(name, true, false) ?? throw new Exception("No " + name));
                if (select is NCharacterSelectScreen && lobby.MaxAscension != 10) throw new Exception("LAB standard ascension cap " + lobby.MaxAscension);
                if (select is MegaCrit.Sts2.Core.Nodes.Screens.Blitz.NBlitzScreen && lobby.MaxAscension != 5) throw new Exception("LAB Blitz ascension cap " + lobby.MaxAscension);
                foreach (var model in ModelDb.AllCharacters.Where(Lobby.Supports)) _ = Avatar(model.Id.Entry);
                var add = Find<Button>("ToggleAI");
                var current = lobby.Players.Count(p => Lobby.IsBot(p.id));
                if (current < target)
                {
                    if (add.Disabled) throw new Exception("LAB unexpectedly full");
                    Entry.Info($"LAB clicking {add.Text} {add.GetGlobalRect()}");
                    add.EmitSignal(BaseButton.SignalName.Pressed);
                    if (current == 0 && CommandLineHelper.GetValue("scenario") == "ally")
                    {
                        TimingProbe.Select(Find<OptionButton>("MateTiming1"), CombatTiming.Smart);
                        Find<Button>("RemoveAI1").EmitSignal(BaseButton.SignalName.Pressed);
                        add.EmitSignal(BaseButton.SignalName.Pressed);
                        if (Find<OptionButton>("MateTiming1").Selected != 0 || Journal.TimingFor(Lobby.BotId) != CombatTiming.Immediate)
                            throw new Exception("Reused seat inherited timing");
                    }
                    return;
                }
#if STS2_BETA
                if (System.Environment.GetEnvironmentVariable("SPIRETEAM_RULE_PROBE") == "1")
                {
                    if (System.Environment.GetEnvironmentVariable("SPIRETEAM_TEST_FIXTURE") != "1")
                        throw new Exception("Rule probe requires an isolated profile");
                    if (Find<MenuButton>("MateRule1").GetPopup().ItemCount == 0)
                    {
                        var modal = MegaCrit.Sts2.Core.Nodes.CommonUi.NModalContainer.Instance!;
                        if (modal.OpenModal == null)
                            Find<Button>("EditPickRules").EmitSignal(BaseButton.SignalName.Pressed);
                        var editor = (Control)modal.OpenModal!;
                        void Click(string text) => editor.FindChildren("*", "Button", true, false)
                            .OfType<Button>().First(b => b.Text == text).EmitSignal(BaseButton.SignalName.Pressed);
                        var preview = (Control)editor.FindChild("RulePreview", true, false);
                        void CheckEffect()
                        {
                            var item = editor.FindChildren("*", "Button", true, false).OfType<Button>()
                                .First(b => b.Visible && b.TooltipText.EndsWith("クリックで効果を表示"));
                            item.EmitSignal(BaseButton.SignalName.Pressed);
                            var effect = ((RichTextLabel)preview.FindChild("RuleEffect", true, false)).Text;
                            if (!preview.Visible || string.IsNullOrWhiteSpace(effect) || effect == "効果を読み込めませんでした"
                                || effect.Contains("res://")) throw new Exception("Missing item effect: " + effect);
                            Entry.Info($"LAB preview {item.Text}: {effect}");
                        }
                        var results = (ScrollContainer)editor.FindChild("RuleResults", true, false);
                        var type = editor.FindChildren("*", "OptionButton", true, false).OfType<OptionButton>()
                            .First(p => p.ItemCount == 3 && p.GetItemText(1) == "カード");
                        if (!results.Visible)
                        {
                            Click("＋ 新規作成");
                            if (preview.Visible) throw new Exception("Unexpected preview during naming");
                            ((LineEdit)editor.FindChild("RuleName", true, false)).Text = "いつもの";
                            Click("保存");
                            type.Select(1);
                            type.EmitSignal(OptionButton.SignalName.ItemSelected, 1);
                            next = now + 500;
                            return;
                        }
                        var scroll = results.GetVScrollBar();
                        var canvas = results.GetChild<Control>(0);
                        var catalog = ModelDb.AllCards.Where(c => c.ShouldShowInCardLibrary)
                            .DistinctBy(c => c.Id.Entry).OrderBy(c => Caption.Title(c)).ToArray();
                        if (scroll.MaxValue <= scroll.Page || canvas.GetChildCount() > 25)
                            throw new Exception("Expected virtualized card list");
                        results.ScrollVertical = (int)scroll.MaxValue;
                        var last = canvas.GetChildren().OfType<HBoxContainer>().Where(row => row.Visible)
                            .OrderBy(row => row.Position.Y).Last();
                        if (last.GetChild<Button>(0).Text != Caption.Title(catalog.Last()))
                            throw new Exception("Last card unreachable");
                        last.GetChild<Button>(4).EmitSignal(BaseButton.SignalName.Pressed);
                        var updated = PickRules.Load(PickRules.FileName).Rules.Single();
                        if (!updated.Cards.TryGetValue(catalog.Last().Id.Entry, out var value) || value != "ban")
                            throw new Exception("Wrong card after scrolling");
                        last.GetChild<Button>(2).EmitSignal(BaseButton.SignalName.Pressed);
                        results.ScrollVertical = 0;
                        if (canvas.GetChildren().OfType<HBoxContainer>().First(row => row.Visible && row.Position.Y == 0)
                            .GetChild<Button>(0).Text != Caption.Title(catalog.First()))
                            throw new Exception("First card not restored");
                        Entry.Info($"LAB virtual list {catalog.Length} cards, {canvas.GetChildCount() - 1} rows");
                        CheckEffect();
                        Click("控えめ");
                        type.Select(2);
                        type.EmitSignal(OptionButton.SignalName.ItemSelected, 2);
                        CheckEffect();
                        Click("禁止");
                        Click("一覧に戻る");
                        Click("＋ 新規作成");
                        if (preview.Visible) throw new Exception("Previous preview visible during naming");
                        Click("キャンセル");
                        Click("＋ アイテムを追加");
                        Click("一覧に戻る");
                        Click("＋ 新規作成");
                        ((LineEdit)editor.FindChild("RuleName", true, false)).Text = "追加";
                        Click("保存");
                        type.Select(1);
                        type.EmitSignal(OptionButton.SignalName.ItemSelected, 1);
                        Click("優先");
                        if (Journal.Picks.ContainsKey(Lobby.BotId)) throw new Exception("Editor assigned a rule before lobby selection");
                        Click("閉じる");
                        next = now + 500;
                        return;
                    }
                    var picker = Find<MenuButton>("MateRule1").GetPopup();
                    if (!picker.IsItemChecked(0)) picker.EmitSignal(PopupMenu.SignalName.IndexPressed, 0);
                    var saved = PickRules.Load(PickRules.FileName).Rules;
                    if (!picker.IsItemChecked(1)) picker.EmitSignal(PopupMenu.SignalName.IndexPressed, 1);
                    var active = Journal.Picks[Lobby.BotId];
                    if (active.Active?.Select(r => r.Id).SequenceEqual(saved.Select(r => r.Id)) != true ||
                        active.Cost(saved[0].Cards.Keys.Single(), false) != 0 || active.Cost(saved[0].Relics.Keys.Single(), true) != PickRule.Ban)
                        throw new Exception("Multiple rule assignment failed");
                    picker.EmitSignal(PopupMenu.SignalName.IndexPressed, 1);
                    if (active.Cost(saved[0].Cards.Keys.Single(), false) != 1) throw new Exception("Lost remaining rule");
                    Entry.Info("LAB verified pick rule editor and assignment");
                }
#endif
                var modelPicker = Find<OptionButton>("MateModel");
#if STS2_BETA
                if (!modelPicker.IsVisibleInTree()) Find<Button>("MateCommon").EmitSignal(BaseButton.SignalName.Pressed);
#endif
                if (modelPicker.Disabled || modelPicker.ItemCount != 2 || modelPicker.Selected != 0 || Journal.Model != RunModel.Classic)
                    throw new Exception("Expected editable default run model");
                foreach (int index in new[] { 1, 0, (int)TimingProbe.Model })
                {
                    modelPicker.Select(index);
                    modelPicker.EmitSignal(OptionButton.SignalName.ItemSelected, index);
                    if ((int)Journal.Model != index) throw new Exception("Failed to change run model in lobby");
                }
                for (int i = 0; i < target; i++)
                {
                    var id = Lobby.BotId + (ulong)i;
                    var name = Find<LineEdit>("MateName" + (i + 1));
                    name.Text = TestName(i);
                    name.EmitSignal(LineEdit.SignalName.TextSubmitted, name.Text);
                    var chooser = Find<OptionButton>("MateClass" + (i + 1));
                    var order = Find<OptionButton>("MateTiming" + (i + 1));
                    if (order.Selected != 0 || order.Disabled || order.ItemCount != 3)
                        throw new Exception("Expected editable default timing");
                    TimingProbe.Select(order, TimingProbe.Mode(id));
                    var model = i == 0 ? selected : ModelDb.AllCharacters.First(c => c.Id.Entry == (i == 1 ? "IRONCLAD" : "DEFECT"));
                    int idx = Enumerable.Range(0, chooser.ItemCount).FirstOrDefault(k => chooser.GetItemText(k) == Caption.Title(model), -1);
                    int expected = MegaCrit.Sts2.Core.Debug.ReleaseInfoManager.Instance.ReleaseInfo?.Version == "v0.115.0" ? 6 : 5;
                    if (idx < 0 || chooser.Disabled || chooser.ItemCount != expected)
                        throw new Exception("LAB missing playable AI character: " + model.Id.Entry);
                    chooser.Select(idx);
                    chooser.EmitSignal(OptionButton.SignalName.ItemSelected, idx);
                    Entry.Info($"LAB seat {id} name={Journal.Name(id)} role={model.Id.Entry} choices={chooser.ItemCount} rect={name.GetGlobalRect()}");
                }
                if (EventProbe.Enabled)
                {
                    var routes = Find<OptionButton>("MateRouteMode");
                    routes.Select(1);
                    routes.EmitSignal(OptionButton.SignalName.ItemSelected, 1);
                }
                if (ViewerProbe.Recording)
                {
                    var shared = Find<OptionButton>("MateSharedEventMode");
                    shared.Select(2);
                    shared.EmitSignal(OptionButton.SignalName.ItemSelected, 2);
                }
                configured = true;
                next = now + (ViewerProbe.Recording ? 4100UL : 500UL);
                return;
            }
            if (lobby.Players.Count < target + humans) return;
            if (lobby.Players.Count(p => Lobby.IsBot(p.id)) != target) throw new Exception("LAB bad number of AI");
            if (lobby.Players.Single(p => p.id == Lobby.BotId).character != selected) return;
            if (Enumerable.Range(0, target).Any(i => Journal.Name(Lobby.BotId + (ulong)i) != TestName(i))) return;
            if (Journal.Model != TimingProbe.Model) throw new Exception("Run model lost before ready");
            if (!guest)
            {
                var picker = (OptionButton)select.FindChild("MateModel", true, false);
                if (picker.Selected != (int)TimingProbe.Model || !picker.IsVisibleInTree() ||
                    !new Rect2(Vector2.Zero, select.GetViewportRect().Size).Encloses(picker.GetGlobalRect()))
                    throw new Exception("Run model picker unavailable after roster rebuild");
                Entry.Info($"LAB model picker {picker.Text} rect={picker.GetGlobalRect()}");
                for (int i = 0; i < target; i++)
                    TimingProbe.CheckPicker(select, i);
            }
            Entry.Info("LAB names " + string.Join(",", lobby.Players.Where(p => Lobby.IsBot(p.id)).Select(p => Journal.Name(p.id))));
            ViewerProbe.Snap("lobby");
            if (!guest) game.DebugSeedOverride = CommandLineHelper.GetValue("test-seed") ?? "SPIREMATE";
            started = true;
            Entry.Info($"LAB ready {lobby.Players.Count}");
            lobby.SetReady(true);
            Journal.SetModel(lobby, TimingProbe.Model == RunModel.Classic ? RunModel.Universal : RunModel.Classic);
            if (Journal.Model != TimingProbe.Model) throw new Exception("Run model changed after ready");
            return;
        }
        if (Journey.Enabled && rm.IsGameOver)
        {
            Entry.Info("LAB journey lost before the victory room");
            quit = true;
            game.GetTree().Quit();
            return;
        }
        if (rm.NetService?.IsGameLoading == true || run.CurrentRoom == null || rm.IsGameOver) return;
        // A saved event can open a second card picker for the local human.
        // Complete that prompt before waiting for the event's pending tasks.
        if ((Journey.Enabled || run.CurrentRoom is EventRoom) && Journey.HandleOverlay()) return;
        var me = LocalContext.GetMe(run);
        if (me == null) return;
        if (entered != run.CurrentRoom)
        {
            pendingGuestAction = null;
            entered = run.CurrentRoom;
            next = now + (entered is MapRoom ? 4400UL :
                entered is TreasureRoom && CommandLineHelper.GetValue("scenario") == "early" ? 0UL : 700UL);
            return;
        }
        if (run.TotalFloor >= limit || (Journey.Enabled && run.CurrentRoom.IsVictoryRoom))
        {
            TimingProbe.Snapshot(run);
            if (Journey.Enabled)
            {
                Entry.Info($"LAB VICTORY reached final room after {run.TotalFloor} floors, act={run.CurrentActIndex}");
                Journal.Checkpoint();
            }
            Entry.Info($"LAB log {Journal.Lines.Count()} digest={LogDigest()} names=" +
                string.Join(",", run.Players.Where(p => Lobby.IsBot(p.NetId)).Select(p => Journal.Name(p.NetId))));
            Entry.Info($"LAB PASS {role} {run.TotalFloor} seats={run.Players.Count} " +
                string.Join(" / ", run.Players.Select(Snapshot)));
            quit = true;
            game.GetTree().Quit();
            return;
        }
        var cm = CombatManager.Instance;
        if (cm.IsInProgress)
        {
            fighting = run.CurrentRoom;
            // The scripted human may have to discard for Survivor while the
            // queue is paused. Let vanilla complete and sync the selection.
            if (!Lobby.IsBot(me.NetId) && NPlayerHand.Instance is
                { IsInCardSelection: true, CurrentMode: NPlayerHand.Mode.SimpleSelect } hand &&
                (hand._prefs.MinSelect == 0 || hand._prefs.MinSelect == 1 && hand._prefs.MaxSelect == 1) &&
                hand._selectionCompletionSource is { Task.IsCompleted: false } selection)
            {
                // Gambling Chip and similar choices may be confirmed without a card.
                if (hand._prefs.MinSelect == 0)
                {
                    selection.SetResult(Array.Empty<CardModel>());
                    Entry.Info("LAB confirmed empty hand choice");
                    return;
                }
                var holder = hand.ActiveHolders.FirstOrDefault(h => h.CardNode?.Model is { } c &&
                    c.Owner == me && (hand._currentSelectionFilter?.Invoke(c) ?? true));
                if (holder == null) return;
                hand.SelectCardInSimpleMode(holder);
                if (!selection.Task.IsCompleted) hand.CheckIfSelectionComplete();
                Entry.Info("LAB completed human hand choice");
                return;
            }
            if (pendingGuestAction != null) return;
            if (CombatReadiness.Engine(cm, rm, out var state) != NotReady.Ready || state == null) return;
            if (TimingProbe.HoldOrUndo(me, cm, rm, now)) return;
            if (CombatReadiness.Seat(cm, rm, me, true) != NotReady.Ready) return;
            if (TimingProbe.Give(me, cm, rm, state, now)) return;
            if (SmartProbe.Act(me, rm, state, now)) return;
            var enemy = state.Enemies.FirstOrDefault(e => e.IsHittable);
            var card = me.PlayerCombatState!.Hand.Cards.FirstOrDefault(c => c.CanPlay() && (c.IsValidTarget(enemy) || c.IsValidTarget(null)) &&
                // Blitz and custom runs start with extra cards whose prompts this script cannot answer.
                (run.GameMode != GameMode.Blitz && !run.IsCustomGame || Journey.Enabled && !run.IsCustomGame ||
                    c is MegaCrit.Sts2.Core.Models.Cards.Thunderclap || c.Rarity == MegaCrit.Sts2.Core.Entities.Cards.CardRarity.Basic));
            // Only the host ends the journey's fights, so two killing blows never race.
            if (Journey.Enabled && role.StartsWith("client", StringComparison.Ordinal)) card = null;
            if (ViewerProbe.Recording) next = now + 840;
            GameAction request = card == null
                ? new EndPlayerTurnAction(me, me.PlayerCombatState.TurnNumber)
                : new PlayCardAction(card, card.IsValidTarget(null) ? null : enemy);
            if (role.StartsWith("client", StringComparison.Ordinal)) pendingGuestAction = request;
            rm.ActionQueueSynchronizer.RequestEnqueue(request);
            return;
        }
        var rewards = rm.RewardsSetSynchronizer.GetRewardStateForPlayer(me);
#if STS2_BETA
        if (!checkedRunRules && rewards.rewardsStack.Count > 0 && Team.Running &&
            System.Environment.GetEnvironmentVariable("SPIRETEAM_RULE_PROBE") == "1" &&
            System.Environment.GetEnvironmentVariable("SPIRETEAM_TEST_FIXTURE") == "1")
        {
            var ids = run.Players.Where(p => Lobby.IsBot(p.NetId)).Select(p => p.NetId).ToArray();
            var card = me.Deck.Cards.First(c => c.ShouldShowInCardLibrary);
            var modal = MegaCrit.Sts2.Core.Nodes.CommonUi.NModalContainer.Instance!;
            if (modal.OpenModal == null)
            {
                var root = NRun.Instance!;
                ((Button)root.FindChild("InspectAI", true, false)).EmitSignal(BaseButton.SignalName.Pressed);
                var rules = (Button)root.FindChild("ViewerPickRules", true, false);
                if (!rules.IsVisibleInTree()) throw new Exception("Missing acquisition controls in viewer");
                rules.EmitSignal(BaseButton.SignalName.Pressed);
                if (modal.OpenModal is not RuleEditor) throw new Exception("Viewer did not open acquisition settings");
                modal.Clear();
                ((Button)root.FindChild("CloseViewer", true, false)).EmitSignal(BaseButton.SignalName.Pressed);
                RuleEditor.OpenRun(modal, ids, card);
                next = now + 300;
                return;
            }
            var editor = (Control)modal.OpenModal!;
            var presets = ((MenuButton)editor.FindChild("RunPresets", true, false)).GetPopup();
            presets.EmitSignal(PopupMenu.SignalName.IndexPressed, 1);
            var key = PickRules.Load(PickRules.FileName).Rules[1].Cards.Keys.Single();
            if (ids.Any(id => Journal.Picks[id].Cost(key, false) != (id == Lobby.BotId ? 0 : -1)))
                throw new Exception("Run preset was not applied to all AI");
            presets.EmitSignal(PopupMenu.SignalName.IndexPressed, 1);
            if (ids.Any(id => Journal.Picks[id].Cost(key, false) != (id == Lobby.BotId ? 1 : 0)))
                throw new Exception("Run preset removal lost another rule");
            var results = (ScrollContainer)editor.FindChild("RuleResults", true, false);
            var row = results.GetChild<Control>(0).GetChildren().OfType<HBoxContainer>()
                .First(r => r.Visible && r.GetChild<Button>(0).Text == Caption.Title(card));
            row.GetChildren().OfType<Button>().Single(b => b.Text == "積極的").EmitSignal(BaseButton.SignalName.Pressed);
            if (ids.Any(id => Journal.Picks[id].Cards[card.Id.Entry] != "strong") ||
                PickRules.Load(PickRules.FileName).Rules.Any(r => r.Cards.ContainsValue("strong")))
                throw new Exception("Run preference did not stay isolated from lobby presets");
            modal.Clear();
            checkedRunRules = true;
            Entry.Info("LAB verified run preference during rewards");
            next = now + 1800;
            return;
        }
#endif
        bool leaveRewards = CommandLineHelper.GetValue("scenario") == "leave-rewards" && run.CurrentRoom is CombatRoom;
        if (leaveRewards && rewards.rewardsStack.Count == 0 && rm.MapSelectionSynchronizer.GetVote(me) == null) return;
        if (rewards.rewardsStack.Count > 0 && !leaveRewards) { rm.RewardsSetSynchronizer.SkipLocalRewardsSet(); return; }
        if (run.CurrentRoom is CombatRoom fight)
        {
            if (fighting != fight && !fight.IsPreFinished) return;
            if ((fight.RoomType == RoomType.Boss || fight.IsVictoryRoom) &&
                (run.Map.SecondBossMapPoint == null || run.CurrentMapCoord != run.Map.BossMapPoint.coord))
            {
                if (advanced != fight)
                {
                    advanced = fight;
                    Entry.Info($"LAB ready for next act after floor {run.TotalFloor}");
                    rm.ActChangeSynchronizer.SetLocalPlayerReady();
                }
                return;
            }
            if (run.CurrentRoomCount > 1 && fight.ShouldResumeParentEventAfterCombat != false)
            {
                if (advanced != fight) { advanced = fight; rm.ProceedFromTerminalRewardsScreen(); }
                return;
            }
            if (run.GameMode != GameMode.Blitz && NMapScreen.Instance?.IsTravelEnabled != true) return;
        }
        if (run.CurrentRoom is EventRoom)
        {
            var sync = rm.EventSynchronizer;
            var ev = sync.GetEventForPlayer(me);
            if (EventProbe.Enabled && run.ActFloor == 3 &&
                sync.Events.Any(e => Lobby.IsBot(e.Owner!.NetId) && !e.IsFinished)) return;
            if (!ev.IsFinished && (ev.CurrentOptions.Count == 0 || sync._pendingOptionTasks.Any(t => !t.IsCompleted))) return;
            if (!ev.IsFinished && ev.CurrentOptions.Count > 0 && !ev.CurrentOptions.All(o => o.IsProceed))
            {
                if (sync.GetPlayerVote(me) == null)
                {
                    var idx = Enumerable.Range(0, ev.CurrentOptions.Count).FirstOrDefault(i => !ev.CurrentOptions[i].IsLocked && !ev.CurrentOptions[i].WasChosen, -1);
                    // Don't reduce both test humans to one maximum HP in the late-act fixture.
                    if (Journey.Enabled && ev is TabletOfTruth && ev.CurrentOptions.Count > 1) idx = 1;
                    // Retain manual control of the boosted human test deck on turn one.
                    if (Journey.Enabled && ev.Id.Entry == "VAKUU" && ev.CurrentOptions.Count > 1)
                        idx = Enumerable.Range(0, ev.CurrentOptions.Count).FirstOrDefault(i => !ev.CurrentOptions[i].IsLocked &&
                            !ev.CurrentOptions[i].TextKey.EndsWith("WHISPERING_EARRING", StringComparison.Ordinal), idx);
                    if (GuestMustWait(run, now, p => sync.GetPlayerVote(p) != null)) return;
                    if (Split && role.StartsWith("client", StringComparison.Ordinal)) idx = ev.CurrentOptions.Count - 1;
                    if (Split) Entry.Info($"LAB split event floor={run.TotalFloor} index={idx}");
                    if (idx >= 0) sync.ChooseLocalOption(idx);
                    next = now + 450;
                }
                return;
            }
        }
        if (run.CurrentRoom is RestSiteRoom && done != entered)
        {
            done = entered;
            rm.RestSiteSynchronizer.BeforeLocalRestSiteExited();
        }
        if (run.CurrentRoom is TreasureRoom treasury)
        {
            var sync = rm.TreasureRoomRelicSynchronizer;
            if (done != entered)
            {
                done = entered;
                humanPickAt = now + 4000;
                _ = NRun.Instance!.TreasureRoom!.OpenChest();
                if (CommandLineHelper.GetValue("scenario") == "early" && sync.CurrentRelics is { Count: > 0 } pool)
                {
                    int index = run.TotalFloor == 2 ? pool.Count - 1 : 0;
                    Entry.Info($"LAB first human vote floor={run.TotalFloor} index={index} beforeAI={run.Players.Where(p => Lobby.IsBot(p.NetId)).All(p => !sync.GetPlayerVote(p).voteReceived)}");
                    sync.PickRelicLocally(index);
                }
                next = now + 1400;
                return;
            }
            if (sync.CurrentRelics is { Count: > 0 } loot)
            {
                // Like a real player, wait until the previous round's relics are handed out.
                if (NRun.Instance!.TreasureRoom!._relicCollection._holdersInUse.Count != loot.Count) return;
                if (!sync.GetPlayerVote(me).voteReceived)
                {
                    int index = run.GetPlayerSlotIndex(me) % loot.Count;
                    if (CommandLineHelper.GetValue("scenario") is "rolls" or "rounds")
                    {
                        // Think for a while, then every human picks the same relic. The host goes first.
                        if (now < humanPickAt || role.StartsWith("client", StringComparison.Ordinal) &&
                            !sync.GetPlayerVote(run.Players.First(p => !Lobby.IsBot(p.NetId))).voteReceived) return;
                        if (run.Players.Any(p => Lobby.IsBot(p.NetId) && sync.GetPlayerVote(p).voteReceived))
                            throw new Exception("LAB AI picked before a human");
                        index = 0;
                        humanPickAt = now + 4000;
                    }
                    Entry.Info($"LAB human pick floor={run.TotalFloor} relic={loot[index].Id.Entry}");
                    sync.PickRelicLocally(index);
                }
                return;
            }
            if (!NRun.Instance!.TreasureRoom!._relicCollection.RelicPickingFinished().IsCompleted) return;
            if (checkedAwards != entered && CommandLineHelper.GetValue("scenario") is "rolls" or "shortage" or "early" or "empty" or "rounds")
            {
                checkedAwards = entered;
                Entry.Info("LAB awarded " + string.Join(" / ", run.Players.Select(p => $"{p.NetId}={p.Relics.LastOrDefault()?.Id.Entry}")));
            }
        }
        // Blitz has no map. The proceed button votes for the only route.
        if (run.GameMode == GameMode.Blitz)
        {
            if (rm.MapSelectionSynchronizer.GetVote(me) == null)
            {
                if (run.CurrentRoom is MerchantRoom) ViewerProbe.Snap("blitz-shop");
                rm.Proceed();
            }
            next = now + 600;
            return;
        }
        if (NMapScreen.Instance?.IsTravelEnabled != true)
        {
            if (run.CurrentRoom is not CombatRoom) _ = MegaCrit.Sts2.Core.Nodes.Rooms.NEventRoom.Proceed();
            return;
        }
        var map = rm.MapSelectionSynchronizer;
        if (map.GetVote(me) != null) return;
        var point = run.CurrentMapPoint == null ? run.Map.StartingMapPoint :
            EventProbe.Enabled && run.ActFloor == 3 ? run.CurrentMapPoint.Children.FirstOrDefault() :
            // Like the map screen: with Flight the row lookup cannot see the boss.
            run.CurrentMapPoint.coord.row == run.Map.GetRowCount() - 1 ? run.Map.BossMapPoint :
            MapTravel.GetTravelablePointsFrom(run, run.CurrentMapPoint).OrderBy(p => p.PointType == MapPointType.Monster ? 0 : 1).FirstOrDefault();
        if (point == null || GuestMustWait(run, now, p => map.GetVote(p) != null)) return;
        if (Split && run.CurrentMapPoint != null && role.StartsWith("client", StringComparison.Ordinal))
            point = MapTravel.GetTravelablePointsFrom(run, run.CurrentMapPoint).Last(p => p != point || run.CurrentMapPoint.Children.Count == 1);
        if (Split) Entry.Info($"LAB split map to={point.coord}");
        if (leaveRewards) Entry.Info("LAB voting with rewards still open");
        var vote = new MapVote { coord = point.coord, mapGenerationCount = map.MapGenerationCount };
        rm.ActionQueueSynchronizer.RequestEnqueue(new VoteForMapCoordAction(me, run.MapLocation, vote));
        next = now + 600;
    }
}
