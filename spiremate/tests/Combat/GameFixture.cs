// Only the public surfaces touched by the linked production code. No Godot,
// Steam, engine process, game binaries or player profiles are used here.
global using MegaCrit.Sts2.Core.Combat;
global using MegaCrit.Sts2.Core.Combat.History.Entries;
global using MegaCrit.Sts2.Core.Entities.Cards;
global using MegaCrit.Sts2.Core.Entities.Creatures;
global using MegaCrit.Sts2.Core.Entities.Multiplayer;
global using MegaCrit.Sts2.Core.Entities.Players;
global using MegaCrit.Sts2.Core.Entities.Potions;
global using MegaCrit.Sts2.Core.GameActions;
global using MegaCrit.Sts2.Core.GameActions.Multiplayer;
global using MegaCrit.Sts2.Core.Models;
global using MegaCrit.Sts2.Core.Runs;
global using SpireHost.Driver;
global using SpireMate;

namespace MegaCrit.Sts2.Core.Entities.Cards
{
    public enum TargetType { Self, AnyEnemy, AnyAlly, AnyPlayer, AllEnemies, TargetedNoCreature }
    public enum CardType { Attack, Power, Skill, Status }
    public enum UnplayableReason { None, Blocked }
    public enum CostModifiers { All }
    public class CardEnergyCost
    {
        public int Cost { get; set; }
        public bool FailsDuringSnapshot { get; set; }
        public bool CostsX { get; set; }
        public int GetWithModifiers(CostModifiers _) => FailsDuringSnapshot ? throw new InvalidOperationException("bad modifier") : Cost;
    }
    public sealed class CardPile { public List<CardModel> Cards { get; } = new(); }
}
namespace MegaCrit.Sts2.Core.Entities.Potions
{
    public enum PotionUsage { CombatOnly, AnyTime, Passive }
}
namespace MegaCrit.Sts2.Core.Entities.Creatures
{
    public sealed class Creature
    {
        public Player? Player { get; set; }
        public bool IsPlayer => Player != null;
        public bool IsAlive { get; set; } = true;
        public bool Hittable { get; set; } = true;
        public bool IsHittable => Hittable;
        public List<PowerModel> Powers { get; } = new();
        public int Block => 0;
        public int CombatId => 7;
        public int CurrentHp => 30;
        public int MaxHp => 50;
        public Creature? Monster => null;
        public Creature NextMove => this;
        public List<object> Intents { get; } = new();
    }
}
namespace MegaCrit.Sts2.Core.MonsterMoves.Intents
{
    public sealed class AttackIntent { public int GetTotalDamage(List<Creature> allies, Creature source) => 0; }
}
namespace MegaCrit.Sts2.Core.Models
{
    public abstract class AbstractModel(string key)
    {
        public string Entry => key;
        public AbstractModel Id => this;
    }
    public sealed class PowerModel(string key, int amount = 1, Creature? applier = null) : AbstractModel(key)
    {
        public int Amount { get; set; } = amount;
        public Creature? Applier { get; } = applier;
    }
    public sealed class CardModel(Player owner, string key = "Gift") : AbstractModel(key)
    {
        public CardModel? DeckVersion { get; set; }
        public Player Owner => owner;
        public CardEnergyCost EnergyCost { get; } = new();
        public int Stars { get; set; }
        public bool HasStarCostX { get; set; }
        public int GetStarCostWithModifiers() => Stars;
        public int CurrentUpgradeLevel { get; set; }
        public CardType Type { get; set; } = CardType.Attack;
        public TargetType TargetType { get; set; } = TargetType.AnyEnemy;
        public bool Enabled { get; set; } = true;
        public record Variable(int IntValue);
        public Dictionary<string, Variable> DynamicVars { get; } = new();
        public bool CanPlay() => Enabled && Owner.PlayerCombatState is { } pcs &&
            EnergyCost.Cost <= pcs.Energy && (HasStarCostX || Stars <= pcs.Stars);
        public bool IsValidTarget(Creature? t) => TargetType switch
        {
            TargetType.AnyEnemy => t is { IsAlive: true, IsPlayer: false },
            TargetType.AnyAlly => t is { IsAlive: true, IsPlayer: true },
            _ => t == null
        };
    }
    public sealed class PotionModel(Player owner, string key = "Tonic") : AbstractModel(key)
    {
        public Player Owner => owner;
        public bool IsQueued { get; set; }
        public PotionUsage Usage { get; set; } = PotionUsage.CombatOnly;
        public TargetType TargetType { get; set; } = TargetType.Self;
        public bool PassesCustomUsabilityCheck { get; set; } = true;
        public bool CanThrowAtAlly() => true;
        public bool IsValidTarget(Creature? target) => target?.IsAlive == true;
    }
}
namespace MegaCrit.Sts2.Core.Entities.Players
{
    public sealed class PlayerCombatState
    {
        public int TurnNumber { get; set; } = 1;
        public PlayerTurnPhase Phase { get; set; } = PlayerTurnPhase.Play;
        public CardPile Hand { get; } = new();
        public int Energy { get; set; }
        public int Stars { get; set; }
    }
    public sealed class Player
    {
        public Player(ulong id) { NetId = id; Creature.Player = this; }
        public ulong NetId { get; }
        public Creature Creature { get; } = new();
        public CardPile Deck { get; } = new();
        public PlayerCombatState? PlayerCombatState { get; set; } = new();
        public List<PotionModel?> PotionSlots { get; } = [null, null];
        public bool CanUseOrRemovePotions { get; set; } = true;
    }
}
namespace MegaCrit.Sts2.Core.Combat.History.Entries
{
    public record PlayedCard(Player Player, CardModel Card);
    public record CardPlayFinishedEntry(PlayedCard CardPlay, bool ThisTurn = true)
    {
        public bool HappenedThisTurn(CombatState _) => ThisTurn;
    }
}
namespace MegaCrit.Sts2.Core.Combat
{
    public enum CombatSide { Player, Enemy }
    public enum PlayerTurnPhase { Play, Start, End, None, AutoPostPlay }
    public sealed class CombatState(List<Player> players)
    {
        public List<Player> Players => players;
        public List<Creature> _allies { get; } = players.Select(p => p.Creature).ToList();
        public List<Creature> _enemies { get; } = [new()];
        public List<Creature> Allies => _allies;
        public List<Creature> Enemies => _enemies;
        public CombatSide CurrentSide { get; set; } = CombatSide.Player;
        public int RoundNumber { get; set; } = 1;
    }
    public sealed class CombatTurnState(CombatState state)
    {
        public CombatState State => state;
        public bool IsInProgress { get; set; } = true;
        public bool EndingPlayerTurnPhaseOne { get; set; }
        public bool EndingPlayerTurnPhaseTwo { get; set; }
        public List<Player> PlayersTakingExtraTurn { get; } = new();
        public HashSet<Player> PlayersReadyToEndTurn { get; } = new();
    }
    public sealed class CombatManager
    {
        public sealed class PublicHistory { public List<object> Entries { get; } = new(); }
        public PublicHistory History { get; } = new();
        public static CombatManager Instance { get; set; } = null!;
        public CombatTurnState _turnState { get; set; } = null!;
        public bool IsPaused { get; set; }
        public bool IsEnding { get; set; }
        public bool IsOverOrEnding => IsEnding || !_turnState.IsInProgress;
        public bool IsAboutToLose => false;
        public bool IsEnemyTurnStarted => _turnState.State.CurrentSide == CombatSide.Enemy;
        public bool EndingPlayerTurnPhaseOne => _turnState.EndingPlayerTurnPhaseOne;
        public bool EndingPlayerTurnPhaseTwo => _turnState.EndingPlayerTurnPhaseTwo;
        public bool PlayerActionsDisabled { get; set; }
        public bool IsPlayerReadyToEndTurn(Player p) => _turnState.PlayersReadyToEndTurn.Contains(p);
        public bool CannotUndo { get; set; }
        public bool CanUnEndTurn(Player p) => !CannotUndo && p.Creature.IsAlive && IsPartOfPlayerTurn(p);
        public bool AllPlayersReadyToEndTurn() => _turnState.PlayersReadyToEndTurn.Count == _turnState.State.Players.Count;
        public bool IsPartOfPlayerTurn(Player p) => !IsEnemyTurnStarted &&
            (_turnState.PlayersTakingExtraTurn.Count == 0 || _turnState.PlayersTakingExtraTurn.Contains(p));
        public bool ExecutingEffect { get; set; }
        public bool IsExecutingCardOrPotionEffect(Player p) => ExecutingEffect;
        public CombatState DebugOnlyGetState() => _turnState.State;
    }
}
namespace MegaCrit.Sts2.Core.Context
{
    public static class LocalContext { public static ulong NetId { get; set; } = 100; }
}
namespace MegaCrit.Sts2.Core.Entities.Multiplayer
{
    public enum ActionSynchronizerCombatState { PlayPhase, NotPlayPhase, EndTurnPhaseOne }
}
namespace MegaCrit.Sts2.Core.GameActions
{
    public abstract class GameAction(Player player)
    {
        public Player Owner => player;
        public TaskCompletionSource Done { get; } = new();
        public Task CompletionTask => Done.Task;
        public string State => CompletionTask.Status.ToString();
    }
    public sealed class EndPlayerTurnAction(Player player, int turn) : GameAction(player) { public int Turn => turn; }
    public sealed class UndoEndPlayerTurnAction(Player player, int turn) : GameAction(player) { public int Turn => turn; }
    public sealed class PlayCardAction(CardModel card, Creature? target) : GameAction(card.Owner)
    {
        public CardModel Card => card;
        public Creature? Target => target;
    }
    public sealed class UsePotionAction(PotionModel potion, Creature? target, bool _) : GameAction(potion.Owner)
    {
        public PotionModel Potion => potion;
        public bool InCombat => _;
        public Creature? Target => target;
    }
    public sealed class DiscardPotionGameAction(Player p, uint index, bool _) : GameAction(p)
    {
        public uint Index => index;
        public bool InCombat => _;
    }
    public sealed class ActionExecutor
    {
        public bool IsPaused { get; set; }
        public bool IsRunning { get; set; }
        public GameAction? CurrentlyRunningAction { get; set; }
    }
}
namespace MegaCrit.Sts2.Core.GameActions.Multiplayer
{
    public sealed class ActionQueueSet
    {
        public sealed class ActionQueue(ulong id)
        {
            public ulong ownerId => id;
            public List<GameAction> actions { get; } = new();
            public bool isPaused, IsCancellingPlayCardActions, isCancellingPlayerDrivenCombatActions, isCancellingCombatActions;
        }
        public bool IsEmpty { get; set; } = true;
        public uint NextActionId { get; set; }
        public List<ActionQueue> _actionQueues { get; } = new();
    }
    public sealed class ActionQueueSynchronizer
    {
        public ActionSynchronizerCombatState CombatState { get; set; } = ActionSynchronizerCombatState.PlayPhase;
    }
}
namespace MegaCrit.Sts2.Core.Runs
{
    public sealed class RunManager
    {
        public sealed class ConnectedSeats { public HashSet<ulong> PlayerIds { get; } = [100, 200, 300]; }
        public ConnectedSeats RunLobby { get; } = new();
        public ActionQueueSynchronizer ActionQueueSynchronizer { get; } = new();
        public ActionQueueSet ActionQueueSet { get; } = new();
        public ActionExecutor ActionExecutor { get; } = new();
    }
    public sealed class RunState
    {
        public List<Player> Players { get; } = [new(100), new(200), new(300)];
        public int GetPlayerSlotIndex(Player p) => Players.IndexOf(p);
    }
}
