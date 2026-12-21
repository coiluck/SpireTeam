using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Runs;
using SpireHost.Driver;

namespace SpireMate;

internal sealed partial class Team
{
    private JointCombat? joint;

    // One coordinator per Universal run, invoked on the main thread after
    // pending selections, undo probes and each seat's timing gate. A human
    // may be the preferred *next* actor but can never supply a sent action.
    private sealed class JointCombat(Policy policy)
    {
        private readonly CombatContext board = new();
        private readonly Decision offer = new();
        private int offered;
        private ulong nextAction;
        private Frame? pending;
        private float[]? held;
        internal Policy Model => policy;

        internal void Offer(Team seat)
        {
            int slot = seat.Run.GetPlayerSlotIndex(seat.Bot);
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
            if (now < nextAction) return;
            var cm = CombatManager.Instance;
            if (eligible == 0 || !CombatDecision.EnumerateTeam(cm, rm, localId, board, offer))
            {
                Forget();
                return;
            }
            int humans = 0, smart = 0, capped = 0;
            foreach (var seat in board.Seats)
            {
                int bit = 1 << seat.Seat;
                if (seat.State != NotReady.Ready) eligible &= ~bit;
                else if (!Lobby.IsBot(seat.Player.NetId)) humans |= bit;
            }
            eligible &= ~humans;
            if (eligible == 0) { Forget(); return; }
            foreach (var team in teams)
            {
                int bit = 1 << team.Run.GetPlayerSlotIndex(team.Bot);
                if ((bit & eligible) == 0) continue;
                if (team.timing == CombatTiming.Smart) smart |= bit;
                if (team.plays >= PlayLimit && team.combat == board.State &&
                    team.turn == team.Bot.PlayerCombatState?.TurnNumber) capped |= bit;
            }

            int chosen = -1;
            bool wait = false;
            if (capped != 0) eligible = capped;
            else
            {
                offer.SealForTest(allowAbandon: false);
                int plays = SmartClock.HumanPlays(cm, board.State);
                var frame = Observe(rm, plays);
                if (pending != frame)
                {
                    Forget();
                    pending = frame;
                }
                if (held == null && !policy.TryScores(offer, frame.Round, now, out held)) return;
                if (held != null)
                {
                    // Compare all *available* next actors. A human potion,
                    // discard or end-turn never causes a hand-based wait.
                    int first = Best(offer.Actions, held, eligible | humans);
                    wait = smart != 0 && first >= 0 && offer.Actions[first].Verb == Verb.PlayCard &&
                        (humans & (1 << offer.Actions[first].Seat)) != 0 &&
                        teams[0].smartClock.Waiting(board.State, plays, now);
                    if (wait) eligible &= ~smart;
                    chosen = Best(offer.Actions, held, eligible);
                }
            }
            foreach (var team in teams)
                if (team.timing == CombatTiming.Smart)
                    Journal.ReportWait(team, wait && (smart & (1 << team.Run.GetPlayerSlotIndex(team.Bot))) != 0
                        ? SmartWait.Human : SmartWait.None);

            // While waiting on an unchanged board, reuse scores until the
            // deadline. No sleeps and no polling the neural network at 12 Hz.
            if (eligible == 0) return;
            Forget();
            foreach (var team in teams)
            {
                int slot = team.Run.GetPlayerSlotIndex(team.Bot);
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
