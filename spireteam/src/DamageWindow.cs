using System;
using System.Collections.Generic;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using SpireHost.Driver;

namespace SpireTeam;

// A small snapshot of attack opportunities, never used to score or order
// actions. A live multiplier is useful only on an enemy we can attack.
internal sealed class DamageWindow
{
    private readonly record struct Effects(bool Vulnerable, int Flanking, int Knockdown, int Repeat)
    {
        internal bool BetterThan(Effects old) => (Vulnerable && !old.Vulnerable) ||
            Flanking > old.Flanking || Knockdown > old.Knockdown || Repeat > old.Repeat;
    }

    private readonly Dictionary<Creature, Effects> targets = new(ReferenceEqualityComparer.Instance);
    private int strength, vigor, poison, doom, zeroBonus;
    private bool zeroCost;
    private bool HasAttack => targets.Count > 0;

    internal static DamageWindow Read(CombatState state, Player actor, IReadOnlyList<LegalAction> actions)
    {
        var window = new DamageWindow();
        foreach (var legal in actions)
        {
            if (legal.Verb != Verb.PlayCard || legal.Source.Card is not { Type: CardType.Attack } attack) continue;
            if (legal.Target.Object is Creature target)
            {
                if (attack.TargetType != TargetType.AnyEnemy) continue;
                window.Include(target, actor.Creature);
            }
            else
            {
                foreach (var enemy in state.Enemies)
                    if (enemy.IsAlive && enemy.IsHittable) window.Include(enemy, actor.Creature);
            }
            if (!window.zeroCost && !attack.EnergyCost.CostsX && attack.EnergyCost.GetWithModifiers(CostModifiers.All) == 0)
                window.zeroCost = true;
        }
        if (!window.HasAttack) return window;
        foreach (var power in actor.Creature.Powers)
        {
            switch (power.Id.Entry)
            {
                case "STRENGTH_POWER": window.strength = power.Amount; break;
                case "VIGOR_POWER": window.vigor = power.Amount; break;
                case "CONCOCT_POWER": window.poison = power.Amount; break;
                case "ONE_FOR_ALL_POWER" when window.zeroCost: window.zeroBonus = power.Amount; break;
            }
        }
        foreach (var other in state.Players)
        {
            if (other == actor || !other.Creature.IsAlive) continue;
            foreach (var power in other.Creature.Powers)
                if (power.Id.Entry == "UNDERWORLD_POWER") window.doom += power.Amount;
        }
        return window;
    }

    private void Include(Creature enemy, Creature self)
    {
        if (targets.ContainsKey(enemy)) return;
        bool vulnerable = false;
        int flank = 0, knockdown = 0, repeat = 0;
        foreach (var power in enemy.Powers)
        {
            if (power.Amount <= 0) continue;
            if (power.Id.Entry == "VULNERABLE_POWER") vulnerable = true;
            if (power.Applier == null || power.Applier == self) continue;
            switch (power.Id.Entry)
            {
                case "FLANKING_POWER": flank = Math.Max(flank, power.Amount); break;
                case "KNOCKDOWN_POWER": knockdown = Math.Max(knockdown, power.Amount); break;
                case "TAG_TEAM_POWER": repeat = Math.Max(repeat, power.Amount); break;
            }
        }
        targets.Add(enemy, new(vulnerable, flank, knockdown, repeat));
    }

    internal bool ImprovedFrom(DamageWindow before)
    {
        if (!HasAttack) return false;
        if (strength > before.strength || vigor > before.vigor || poison > before.poison ||
            doom > before.doom || zeroBonus > before.zeroBonus) return true;
        foreach (var (enemy, effects) in targets)
            if (effects.BetterThan(before.targets.GetValueOrDefault(enemy))) return true;
        return false;
    }
}
