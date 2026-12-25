using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Entities.Players;
using SpireHost.Driver;

namespace SpireTeam;

internal sealed partial class Team
{
    // One coordinator per run, invoked on the main thread after
    // pending selections, undo probes and each seat's timing gate. A human
    // may be the preferred *next* actor but can never supply a sent action.
    private sealed class JointCombat(Policy policy)
    {
        private readonly SmartClock smartClock = new();
        private readonly CombatPause pause = new();
        private bool reportedPause;
        internal bool Paused => pause.Active;

        internal bool TogglePause(Player host, RunManager rm)
        {
            Forget();
            return pause.Toggle(host, rm);
        }

        internal bool Holding(RunManager rm) => pause.Holding(rm);

        private readonly CombatContext board = new();
        private readonly Decision offer = new();
        private int offered;
        private ulong nextAction;
        private Frame? pending;
        private float[]? held;
        internal Policy Model => policy;

        internal void Offer(Team seat)
        {
            int slot = seat.Seat;
            if ((uint)slot < 4 && Lobby.IsBot(seat.Bot.NetId)) offered |= 1 << slot;
        }

        private void Forget()
        {
            if (pending != null) policy.InvalidateCombatDecision();
            pending = null;
            held = null;
        }

        // A player's card can resolve while inference is running or while
        // waiting. Include identity, not just indices: a new card can replace
        // the one at hand index zero without changing the action list's shape.
        private readonly record struct Frame(CombatState State, int Round, uint Revision, int HumanPlays, int BoardHash);
        private Frame Observe(RunManager rm, int humanPlays)
        {
            var hash = new HashCode();
            foreach (var seat in board.Seats)
            {
                hash.Add(seat.State);
                hash.Add(seat.Player.NetId);
                if (seat.Player.PlayerCombatState is not { } pcs) continue;
                hash.Add(pcs.TurnNumber);
                hash.Add(pcs.Energy);
                hash.Add(pcs.Stars);
                foreach (var card in pcs.Hand.Cards)
                {
                    hash.Add(RuntimeHelpers.GetHashCode(card));
                    hash.Add(card.CurrentUpgradeLevel);
                }
                foreach (var potion in seat.Player.PotionSlots) hash.Add(RuntimeHelpers.GetHashCode(potion));
            }
            foreach (var creature in board.Creatures)
            {
                hash.Add(RuntimeHelpers.GetHashCode(creature));
                hash.Add(creature.CurrentHp);
                hash.Add(creature.Block);
                foreach (var power in creature.Powers)
                {
                    hash.Add(RuntimeHelpers.GetHashCode(power));
                    hash.Add(power.Amount);
                }
            }
            foreach (var action in offer.Actions)
            {
                hash.Add(action.Seat);
                hash.Add(action.Verb);
                hash.Add(action.Source.Index);
                hash.Add(action.Target.Index);
            }
            return new(board.State, board.State.RoundNumber, rm.ActionQueueSet.NextActionId, humanPlays, hash.ToHashCode());
        }

        private static int Best(IReadOnlyList<LegalAction> actions, float[] scores, int mask)
        {
            int best = -1;
            for (int i = 0; i < actions.Count && i < scores.Length; i++)
            {
                int seat = actions[i].Seat;
                if ((uint)seat >= 4 || (mask & (1 << seat)) == 0 || !float.IsFinite(scores[i])) continue;
                if (best < 0 || scores[i] > scores[best]) best = i;
            }
            return best;
        }

        internal void Step(Team[] teams, RunManager rm, ulong localId, ulong now)
        {
            int eligible = offered;
            offered = 0;
            bool paused = Holding(rm);
            if (reportedPause != paused)
            {
                foreach (var team in teams)
                    Journal.ReportWait(team, paused ? SmartWait.Paused : SmartWait.None);
                reportedPause = paused;
            }
            if (paused || now < nextAction) return;
            var cm = CombatManager.Instance;
            if (eligible == 0 || !CombatDecision.EnumerateTeam(cm, rm, localId, board, offer))
            {
                Forget();
                return;
            }
            var (ready, humans, smart, capped) = ReadySeats(teams, eligible);
            if (ready == 0) { Forget(); return; }

            int chosen = -1;
            bool wait = false;
            if (capped != 0) ready = capped;
            else
            {
                int plays = SmartClock.HumanPlays(cm, board.State);
                if (!ScoreBoard(rm, plays, now)) return;
                if (held != null)
                {
                    // Compare all *available* next actors. A human potion,
                    // discard or end-turn never causes a hand-based wait.
                    int first = Best(offer.Actions, held, ready | humans);
                    wait = smart != 0 && first >= 0 && offer.Actions[first].Verb == Verb.PlayCard &&
                        (humans & (1 << offer.Actions[first].Seat)) != 0 &&
                        smartClock.Waiting(board.State, plays, now);
                    if (wait) ready &= ~smart;
                    chosen = Best(offer.Actions, held, ready);
                }
            }
            foreach (var team in teams)
                if (team.timing == CombatTiming.Smart)
                    Journal.ReportWait(team, wait && (smart & (1 << team.Seat)) != 0
                        ? SmartWait.Human : SmartWait.None);

            // While waiting on an unchanged board, reuse scores until the
            // deadline. No sleeps and no polling the neural network at 12 Hz.
            if (ready == 0) return;
            Forget();
            Dispatch(teams, cm, ready, chosen, now);
        }

        private (int Ready, int Humans, int Smart, int Capped) ReadySeats(Team[] teams, int eligible)
        {
            int humans = 0, smart = 0, capped = 0;
            foreach (var seat in board.Seats)
            {
                int bit = 1 << seat.Seat;
                if (seat.State != NotReady.Ready) eligible &= ~bit;
                else if (!Lobby.IsBot(seat.Player.NetId)) humans |= bit;
            }
            eligible &= ~humans;
            foreach (var team in teams)
            {
                int bit = 1 << team.Seat;
                if ((bit & eligible) == 0) continue;
                if (team.timing == CombatTiming.Smart) smart |= bit;
                if (team.plays >= PlayLimit && team.combat == board.State &&
                    team.turn == team.Bot.PlayerCombatState?.TurnNumber) capped |= bit;
            }
            return (eligible, humans, smart, capped);
        }

        private bool ScoreBoard(RunManager rm, int plays, ulong now)
        {
            offer.SealForTest(allowAbandon: false);
            var frame = Observe(rm, plays);
            if (pending != frame)
            {
                Forget();
                pending = frame;
            }
            return held != null || policy.TryScores(offer, frame.Round, now, out held);
        }

        private void Dispatch(Team[] teams, CombatManager cm, int eligible, int chosen, ulong now)
        {
            foreach (var team in teams)
            {
                int slot = team.Seat;
                if ((uint)slot >= 4 || (eligible & (1 << slot)) == 0 || !Lobby.IsBot(team.Bot.NetId) ||
                    board.Seats[slot].Player != team.Bot || team.Bot.PlayerCombatState is not { } pcs) continue;
                if (chosen >= 0 && offer.Actions[chosen].Seat != slot) continue;
                if (!team.PrepareSeat(cm, pcs)) return;
                int row = -1;
                if (chosen >= 0)
                {
                    var pick = offer.Actions[chosen];
                    row = team.decision.Actions.FindIndex(a => a.Seat == pick.Seat && a.Verb == pick.Verb &&
                        a.Source.Index == pick.Source.Index && ReferenceEquals(a.Source.Object, pick.Source.Object) &&
                        a.Target.Index == pick.Target.Index && ReferenceEquals(a.Target.Object, pick.Target.Object));
                    if (row < 0) return; // stale, never reinterpret a joint row as a personal index
                }
                team.ExecuteSeat(pcs, row, now);
                nextAction = team.nextThink;
                return;
            }
        }
    }
}
