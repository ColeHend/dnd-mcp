using V = DndMcp.Domain.Features.DslValues;
using K = DndMcp.Domain.Simulation.StatBlockValues;

namespace DndMcp.Domain.Simulation;

/// <summary>
/// Stage 3 monster riders, hooks H3 to H6 (lane FEAT-E; lane VOCAB placed the calls): a charge rider and its follow-up, and
/// the hit point maximum drain. Each method returns early for a creature or rider without the feature, draws no die and
/// allocates nothing. The call sites are marked <c>// Stage 3 hook (FEAT-E)</c>.
///
/// <para>
/// <b>Charge</b> (the 2014 Charge, Pounce and Trampling Charge; the 2024 "moved 20+ feet straight toward it"): the engine has
/// no grid, so a creature charges with <b>its first attack roll with an attack that carries a charge rider, on its first
/// turn of the fight</b>. <see cref="Creature.ChargeReady"/> is true at fight start. It is spent by that roll, hit or miss
/// (a centaur whose Hooves roll first still charges with its Pike), and a first turn with no such attack spends it too: it is
/// valid only while <see cref="Creature.TurnsTaken"/> is 1 or less, so a first turn that is skipped (surprised, losing its
/// turns) or spent on another attack ends it without any hook at the end of the turn. The hook that clears it
/// (<see cref="AfterMonsterAttack"/>) runs before the rider loops of the same attack, so it records the charge in
/// <see cref="_charging"/> for <see cref="SkipRider"/> to read; and it cannot know yet whether the target is prone, so a
/// follow-up is recorded there and run from <see cref="BonusActionTaken"/>, which runs after the whole action.
/// </para>
/// </summary>
internal sealed partial class Fight
{
    /// <summary>The attack being resolved is the charge: its <c>Charge</c> riders apply. Set by <see cref="AfterMonsterAttack"/> before the riders are read.</summary>
    private bool _charging;

    /// <summary>The target of the charging attack, for the size limit some 2024 charge damage carries ("a Large or smaller creature").</summary>
    private Creature? _chargeTarget;

    /// <summary>A charge hit that may be followed up (<see cref="AfterMonsterAttack"/> records it, <see cref="BonusActionTaken"/> runs it): the attacker, its target and the action's name.</summary>
    private Creature? _followBy;

    private Creature? _followAt;

    private string? _followName;

    /// <summary>Whether this creature may still charge now (its first turn, before its charge roll).</summary>
    private static bool ChargeLive(Creature c)
    {
        if (c.ChargeReady && c.TurnsTaken > 1)
        {
            c.ChargeReady = false; // its first turn has passed (or never came): the charge is gone
        }

        return c.ChargeReady;
    }

    private static bool CarriesCharge(MonsterAction action)
    {
        foreach (var effect in action.OnHit)
        {
            if (effect.Charge)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>H3: a charge rider applies only to the charging attack (<see cref="_charging"/>); every other rider always applies.</summary>
    internal bool SkipRider(Creature attacker, MonsterOnHit effect) =>
        effect.Charge && (!_charging || (effect.Kind == K.EffectKinds.Damage && _chargeTarget is { } target && !FitsSize(target, effect.MaxSize)));

    /// <summary>
    /// H4, <c>MonsterAttack</c>'s save and condition rider loop: a hit point maximum reduction (2014 specter, wight and the
    /// vampires; the 2024 drainers) is handled here. The amount is the hit's effective damage (only its
    /// <see cref="MonsterOnHit.DrainType"/> part when set). A failed save (or none) lowers the target's maximum by it; its
    /// hit points follow the maximum down, and a target brought to 0 HP goes through the same 0-HP path as damage. A 2014
    /// drain that brings the maximum to 0 kills ("The target dies if this effect reduces its hit point maximum to 0"); no
    /// 2024 drainer says so, so a 2024 target stays at 0 HP with a maximum of 0. <c>HealsSource</c> heals the attacker by the
    /// amount drained. Every other rider returns false.
    /// </summary>
    internal bool MonsterRider(Creature attacker, Creature target, MonsterOnHit effect, DamageResult dealt)
    {
        if (effect.Kind != K.EffectKinds.MaxHpReduction)
        {
            return false;
        }

        var amount = dealt.Effective;
        if (effect.DrainType is { } drainType)
        {
            // _adjusted holds the per-type damage of the hit just applied; trust it only when it is that hit's (a rider that
            // dealt damage of its own, or a burst, may have written it since).
            var sum = 0;
            foreach (var part in _adjusted)
            {
                sum += part;
            }

            amount = sum == dealt.Dealt ? Math.Min(_adjusted[DamageTypes.Of(drainType)], dealt.Effective) : dealt.Effective;
        }

        if (amount <= 0 || target.T.InfiniteHp)
        {
            return true;
        }

        if (effect.Save is { } save &&
            SaveAgainst(target, save.Ability, save.Dc, false, true, null, false, "its hit point maximum drain", advantage: SaveWithAdvantage(target, save)))
        {
            return true;
        }

        var drained = Math.Min(amount, target.MaxHp);
        if (drained > 0)
        {
            target.MaxHp -= drained;
            var wasUp = target.Hp > 0;
            if (target.Hp > target.MaxHp)
            {
                target.Hp = target.MaxHp;
            }

            if (_log is not null)
            {
                _log.Line($"    {target.Label}'s hit point maximum drops by {drained} to {target.MaxHp}");
            }

            if (target.MaxHp == 0 && attacker.T.Edition == V.Editions.E2014)
            {
                if (_log is not null)
                {
                    _log.Line($"    {target.Label}'s hit point maximum is 0: it dies");
                }

                Die(target, attacker);
            }
            else if (wasUp && target.Hp == 0)
            {
                DropToZero(target, attacker, leftover: -1); // not massive damage: nothing was left over
            }
        }

        if (effect.HealsSource && drained > 0 && attacker.Up)
        {
            var before = attacker.Hp;
            attacker.Hp = Math.Min(attacker.MaxHp, attacker.Hp + drained);
            if (_log is not null)
            {
                _log.Line($"    {attacker.Label} regains {attacker.Hp - before} HP from the drain → {Status(attacker)}");
            }
        }

        return true;
    }

    /// <summary>
    /// H5, <c>MonsterAttack</c> once the attack roll is resolved, hit or miss, before the riders. The first roll of an attack
    /// that carries a charge rider, on its first turn, is the charge: it spends <see cref="Creature.ChargeReady"/> and sets
    /// <see cref="_charging"/> for <see cref="SkipRider"/>. A charge hit with a follow-up is recorded for
    /// <see cref="BonusActionTaken"/>. A creature with no charge only clears <see cref="_charging"/>.
    /// </summary>
    internal void AfterMonsterAttack(Creature attacker, MonsterAction action, Creature target, bool hit)
    {
        _charging = false;
        // Only an attack of its own turn charges: a reaction made before that turn must not spend the charge.
        if (!attacker.ChargeReady || _active != attacker.Id || !ChargeLive(attacker) || !CarriesCharge(action))
        {
            return;
        }

        _charging = true;
        _chargeTarget = target;
        attacker.ChargeReady = false;
        if (!hit)
        {
            return;
        }

        foreach (var effect in action.OnHit)
        {
            if (effect.Charge && effect.FollowUp is { } name)
            {
                (_followBy, _followAt, _followName) = (attacker, target, name);
                return;
            }
        }
    }

    /// <summary>
    /// H5, <c>MonsterTurn</c> after the Action, before its Bonus Action block: a charge hit that left its target prone makes
    /// its follow-up attack at that target (the 2014 Pounce and Trampling Charge: "one bite attack against it as a bonus
    /// action"). It runs here, true for the 2014 follow-up because it spends the Bonus Action, so the block after it is
    /// skipped. A 2024 follow-up ("the allosaurus can make one Bite attack against it") is part of the action: it runs here
    /// too but returns false, the Bonus Action stays free. No die is drawn unless a follow-up runs.
    /// </summary>
    internal bool BonusActionTaken(Creature c)
    {
        if (_followName is null)
        {
            return false;
        }

        var (by, target, name) = (_followBy, _followAt, _followName);
        (_followBy, _followAt, _followName) = (null, null, null);
        if (by != c || target is null || c.Dead || !c.Up || c.Incapacitated || !target.Has(Cond.Prone) || target.Dead || !CanStillAct(c))
        {
            return false;
        }

        var follow = FindAction(c, name);
        if (follow is null || !follow.IsAttack)
        {
            return false;
        }

        if (_log is not null)
        {
            _log.Line($"  {follow.Name} at the prone {target.Label} ({(c.T.Edition == V.Editions.E2014 ? "bonus action" : "part of the action")})");
        }

        MonsterAttack(c, follow, target, MeleeUse(c, follow));
        return c.T.Edition == V.Editions.E2014;
    }

    /// <summary>The creature's action of this name (case ignored), else one whose name contains it: the follow-up an action's rider names.</summary>
    private static MonsterAction? FindAction(Creature c, string name)
    {
        MonsterAction? partial = null;
        foreach (var action in c.T.Actions)
        {
            if (string.Equals(action.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return action;
            }

            if (partial is null && action.Name.Contains(name, StringComparison.OrdinalIgnoreCase))
            {
                partial = action;
            }
        }

        foreach (var action in c.T.BonusActions)
        {
            if (string.Equals(action.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return action;
            }

            if (partial is null && action.Name.Contains(name, StringComparison.OrdinalIgnoreCase))
            {
                partial = action;
            }
        }

        return partial;
    }

    /// <summary>
    /// H6, <c>AttackValue</c>: the charge riders' mean while the attacker may still charge (its first turn, before the charge
    /// roll), so the first attack is ranked with the extra damage and the condition it will carry. V4 keeps the rider out of
    /// every other sum, so a spent charge is worth nothing. 0 for any other attack.
    /// </summary>
    internal double ChargeValue(Creature attacker, MonsterAction action, Creature target)
    {
        if (_valuingFollowUp || !attacker.ChargeReady || !ChargeLive(attacker) || !CarriesCharge(action))
        {
            return 0;
        }

        var melee = MeleeUse(attacker, action);
        var mode = AttackMode(attacker, target, melee, TraitAdvantage(attacker, target, melee), false, out var autoCrit, consume: false);
        var (hit, crit) = Odds(action.AttackBonus - ExhaustionPenalty(attacker), ArmorClass(target), 20, mode, false, false, null, 0, autoCrit);
        var value = 0.0;
        foreach (var effect in action.OnHit)
        {
            if (!effect.Charge || target.IsImmuneToEffect(attacker.Id, effect.ImmunityIndex))
            {
                continue;
            }

            var fits = FitsSize(target, effect.MaxSize);
            if (effect.Kind == K.EffectKinds.Damage)
            {
                if (!fits)
                {
                    continue; // "a Large or smaller creature": no extra damage on a bigger target
                }

                foreach (var part in effect.Damage)
                {
                    var factor = Factor(target, part.Type, MonsterMagical(attacker, action, target));
                    value += ((hit * part.Mean) + (crit * part.DiceMean)) * factor;
                }
            }
            else if (effect.Kind == K.EffectKinds.Save && effect.Save is { } save)
            {
                var fail = SavingThrowFail(target, save.Ability, save.Dc, action.Magical, SaveWithAdvantage(target, save));
                if (effect.Damage.Length > 0)
                {
                    var mean = effect.Damage.Sum(d => d.Mean) * Factor(target, effect.Damage[0].Type, action.Magical);
                    value += hit * ((fail * mean) + ((1 - fail) * (save.OnSuccess == K.OnSuccess.Half ? mean / 2 : 0)));
                }

                if (fits)
                {
                    value += hit * fail * ConditionsValue(target, effect.Condition, effect.ExtraConditions);
                    value += hit * fail * FollowUpValue(attacker, effect, target);
                }
            }
            else if (effect.Kind == K.EffectKinds.Condition && fits)
            {
                value += hit * ConditionsValue(target, effect.Condition, effect.ExtraConditions);
                value += hit * FollowUpValue(attacker, effect, target);
            }
        }

        return value;
    }

    /// <summary>
    /// What the follow-up attack of a charge rider adds when the rider lands (the 2014 Pounce's bite, the 2024 allosaurus's Bite):
    /// the follow-up's own attack value at the target. Without it the charge attack looked worth less than the follow-up alone
    /// and the allosaurus never charged. The follow-up may be the charging attack itself (the 2014 warhorse's Trampling Charge:
    /// "another attack with its hooves"), so it is valued with the charge already spent, as it is when it runs
    /// (<see cref="AfterMonsterAttack"/> clears <see cref="Creature.ChargeReady"/> first): no recursion. 0 when the rider names none.
    /// </summary>
    private double FollowUpValue(Creature attacker, MonsterOnHit effect, Creature target)
    {
        if (effect.FollowUp is not { } name || effect.Condition is not { Condition: Cond.Prone } || FindAction(attacker, name) is not { IsAttack: true } follow)
        {
            return 0;
        }

        _valuingFollowUp = true;
        try
        {
            return AttackValue(attacker, follow, target, MeleeUse(attacker, follow));
        }
        finally
        {
            _valuingFollowUp = false;
        }
    }

    /// <summary>True while <see cref="FollowUpValue"/> values a follow-up: <see cref="ChargeValue"/> is then 0, the charge being spent.</summary>
    private bool _valuingFollowUp;
}
