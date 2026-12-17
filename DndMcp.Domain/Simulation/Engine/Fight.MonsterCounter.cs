using DndMcp.Domain.Features;
using K = DndMcp.Domain.Simulation.StatBlockValues;

namespace DndMcp.Domain.Simulation;

/// <summary>
/// Stage 3 monster Counterspell (FEAT-S), hook H11: a stat block's reaction of kind counter (the 2014 mage's and lich's
/// Counterspell, the 2024 "Protective Magic" of the mage, archmage and lich). It follows the archetype's rule (decision 51
/// of Stage 2): counter when <c>value × P(stop) ≥ cost</c>, where the cost is what the same slot would otherwise cast, and
/// keep the last use shared with Shield for Shield. Every choice is made from expected values and draws no die; the 2014
/// ability check and the 2024 save are the only draws.
/// </summary>
internal sealed partial class Fight
{
    /// <summary>
    /// H11, <see cref="Countered"/>'s opponent loop, for a creature with no slot plan and a counter reaction: this creature
    /// counters <paramref name="caster"/>'s spell. It can react when it is up, not incapacitated or surprised, its reaction is
    /// free, no full field covers it and it can cast where it stands; its counter action must be available; the rule above
    /// must hold. True when the spell is stopped (a failed check or save leaves the reaction and the use spent).
    /// </summary>
    internal bool MonsterCounters(Creature counter, Creature caster, in SpellCastInfo cast)
    {
        if (!counter.Up || !counter.ReactionAvailable || counter.Incapacitated || counter.Surprised || FieldIncapacitated(counter) || !SpellUsable(counter))
        {
            return false;
        }

        foreach (var action in counter.T.Counters)
        {
            var shield = SharedShield(counter, action);
            if (!(shield is null ? Available(counter, action) : SharedUseAllows(counter, action, shield)))
            {
                continue;
            }

            var stop = CounterStopChance(action, caster, cast.Level);
            if (stop <= 0 || cast.Value * stop < CounterUseCost(counter, action, caster))
            {
                continue;
            }

            return CastMonsterCounterspell(counter, action, shield, caster, cast);
        }

        return false;
    }

    /// <summary>
    /// The Shield (a parry) that shares this counter's daily use, or null: the 2024 "Protective Magic" is one reaction with
    /// 3 uses a day that casts Counterspell or Shield (both read from the same usage). The count that matters is the Shield
    /// action's, which the parry code already spends.
    /// </summary>
    private static MonsterAction? SharedShield(Creature counter, MonsterAction action)
    {
        if (action.Source.Usage.Kind != K.UsageKinds.PerDay)
        {
            return null;
        }

        foreach (var parry in counter.T.Parries)
        {
            if (parry.UsageSlot >= 0 && parry.Source.Usage == action.Source.Usage)
            {
                return parry;
            }
        }

        return null;
    }

    /// <summary>The last shared use is kept for Shield (S2-D2's reserve): a counter needs two uses left, and the cast must be allowed here (a full field, a pool).</summary>
    private bool SharedUseAllows(Creature counter, MonsterAction action, MonsterAction shield) =>
        counter.UsesLeft[shield.UsageSlot] >= 2 && (action.PoolSlot < 0 || counter.PoolLeft[action.PoolSlot] > 0) &&
        (_fields is null || FieldAllows(counter, action));

    /// <summary>
    /// P(this counter stops a spell of <paramref name="level"/>) against <paramref name="caster"/>. 2014: the counter's own
    /// level (a monster casts at its spell's level) stops a spell of that level or lower outright, else a d20 check with its
    /// spellcasting modifier against 10 + the spell's level. 2024: the caster's Constitution save against the counter's DC,
    /// worth 0 while Legendary Resistance would turn it (<see cref="ResistsCounter"/>). By the fight's edition, as an
    /// archetype's. Draws no die.
    /// </summary>
    private double CounterStopChance(MonsterAction action, Creature caster, int level)
    {
        if (!_setup.Is2024)
        {
            return level <= (action.Source.SpellLevel ?? 3) ? 1 : CounterCheckChance(action.CounterCheckBonus ?? 0, CounterCheckDc(level));
        }

        return ResistsCounter(caster, level) ? 0 : SavingThrowFail(caster, DslValues.Abilities.Con, action.CounterDc ?? 10, true);
    }

    /// <summary>
    /// What countering costs the monster (decision 51): the value, against the casting creature alone, of its best damaging
    /// action that spends the same slot pool (2014), or 0 for a use that is per day, at will or a recharge (2024's Protective
    /// Magic). Capped at the caster's hit points, as an archetype's.
    /// </summary>
    private double CounterUseCost(Creature counter, MonsterAction action, Creature caster)
    {
        if (action.PoolSlot < 0)
        {
            return 0;
        }

        var best = 0.0;
        foreach (var other in counter.T.Actions.Concat(counter.T.BonusActions))
        {
            if (other.PoolSlot != action.PoolSlot || other.IsHeal || other.IsUseActions || !Available(counter, other))
            {
                continue;
            }

            var value = other.IsAttack ? other.AttackRolls * AttackValue(counter, other, caster, MeleeUse(counter, other))
                : other.IsSave ? SaveValue(counter, other, caster) * other.Targets
                : other.IsAutoHit ? AutoHitValue(counter, other, caster) * other.Targets
                : 0;
            best = Math.Max(best, Capped(caster, value));
        }

        return best;
    }

    /// <summary>
    /// The monster casts Counterspell at <paramref name="caster"/>: its reaction and the use are spent (a shared use too),
    /// then the resolution half of Counterspell (<see cref="ResolveCounterspell"/>) runs, starting at its check-field gate.
    /// Monster spells are cast at their own level.
    /// </summary>
    private bool CastMonsterCounterspell(Creature counter, MonsterAction action, MonsterAction? shield, Creature caster, in SpellCastInfo cast)
    {
        counter.ReactionAvailable = false;
        Consume(counter, action);
        if (shield is not null)
        {
            counter.UsesLeft[shield.UsageSlot]--; // the use Protective Magic shares with Shield
        }

        CounterspellsCast++;
        var level = action.Source.SpellLevel ?? 3;
        _log?.Line($"    {counter.Label} casts {action.Name} (reaction) at {caster.Label}'s level {cast.Level} spell");
        return ResolveCounterspell(counter, caster, cast, action.Name, level, action.CounterCheckBonus ?? 0, action.CounterDc ?? 10, -1, action);
    }
}
