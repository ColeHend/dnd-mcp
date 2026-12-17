namespace DndMcp.Domain.Simulation;

/// <summary>
/// Stage 3 monster traits, hooks H1, H2, H7 and H8 (lane FEAT-E; lane VOCAB placed the calls). Every method returns early
/// for a creature without the feature (a flag, a mask or an empty list), draws no die and allocates nothing, so a fight with
/// no creature that uses a Stage 3 feature runs exactly as before. The call sites are marked
/// <c>// Stage 3 hook (FEAT-E)</c>.
/// </summary>
internal sealed partial class Fight
{
    /// <summary>The absorbed damage types of the hit <see cref="AbsorbDamage"/> last measured (a mask), for the log line of <see cref="HealAbsorbed"/>.</summary>
    private int _absorbedTypes;

    /// <summary>
    /// H1, <see cref="ApplyDamage"/>, before <c>Adjust</c>: the amount an absorbing creature turns into healing. It only
    /// computes (the dice of the types in <see cref="CombatantTemplate.AbsorbTypes"/>, halved when <paramref name="halve"/>)
    /// and never writes to <paramref name="perType"/>, which an area shares between its targets (review R4): every absorber
    /// is immune to its type (SRD data; a custom block's absorb_damage adds the immunity), so <c>Adjust</c> deals none of it.
    /// Neutral: 0.
    /// </summary>
    internal int AbsorbDamage(Creature target, int[] perType, bool halve)
    {
        var mask = target.T.AbsorbTypes;
        if (mask == 0)
        {
            return 0;
        }

        var sum = 0;
        _absorbedTypes = 0;
        for (var type = 0; type < DamageTypes.Count; type++)
        {
            if ((mask & (1 << type)) == 0 || type == DamageTypes.Typeless || perType[type] <= 0)
            {
                continue;
            }

            sum += halve ? FloorHalf(perType[type]) : perType[type];
            _absorbedTypes |= 1 << type;
        }

        return sum;
    }

    /// <summary>
    /// H1, right after <c>Adjust</c> and before its no-damage return, so an all-absorbed hit (an iron golem in fire, which
    /// leaves nothing to deal) still heals: the creature regains the absorbed amount, capped at its maximum (review B5).
    /// Called only when <see cref="AbsorbDamage"/> returned above 0.
    /// </summary>
    internal void HealAbsorbed(Creature target, int amount)
    {
        if (amount <= 0 || target.Dead)
        {
            return;
        }

        var before = target.Hp;
        target.Hp = Math.Min(target.MaxHp, target.Hp + amount);
        if (_log is not null)
        {
            var names = new List<string>();
            for (var type = 0; type < DamageTypes.Count; type++)
            {
                if ((_absorbedTypes & (1 << type)) != 0)
                {
                    names.Add(DamageTypes.Name(type));
                }
            }

            _log.Line($"    {target.Label} absorbs {amount} {string.Join(" and ", names)}: regains {target.Hp - before} HP → {Status(target)}");
        }
    }

    /// <summary>
    /// H2, <see cref="ApplyDamage"/>, once any hit points or temporary hit points were removed: every condition that ends
    /// when its holder takes damage ends (2014 "until it takes damage"), then a condition with a new save on each hit
    /// (Dominate) makes that save and ends on a success. The save is magical, with no Advantage (Advantage is on the first
    /// save only), and draws a die only for such a condition. Neutral without either kind of condition.
    /// </summary>
    internal void EndOnDamage(Creature target)
    {
        if (target.Dead || target.Conditions.Count == 0)
        {
            return;
        }

        for (var i = target.Conditions.Count - 1; i >= 0; i--)
        {
            var template = target.Conditions[i].Template;
            if (template.EndsOnDamage)
            {
                if (_log is not null)
                {
                    _log.Line($"  {target.Label} is no longer {Cond.Name(target.Conditions[i].Condition)} (it took damage)");
                }

                RemoveAt(target, i);
            }
        }

        for (var i = target.Conditions.Count - 1; i >= 0; i--)
        {
            var active = target.Conditions[i];
            if (!active.Template.SaveOnDamage || active.Template.SaveAbility is null)
            {
                continue;
            }

            var success = SavingThrow(target, active.Template.SaveAbility, active.Template.SaveDc, active.Template.SaveMagical, out var text);
            if (_log is not null)
            {
                _log.Line($"  {target.Label} saves against {Cond.Name(active.Condition)} on taking damage: {text} → {(success ? "ends it" : "still " + Cond.Name(active.Condition))}");
            }

            if (!success && IndomitableReroll(target, active.Template.SaveAbility, active.Template.SaveDc, active.Template.SaveMagical, false, null, false,
                                              active.Condition, Cond.Name(active.Condition))) // Stage 2 hook (MARTIAL): Indomitable
            {
                success = true;
            }

            if (success)
            {
                RemoveAt(target, i);
            }
        }
    }

    /// <summary>
    /// H7: the caster's opponents have a creature spells can fail against (<see cref="FightSetup.SpellShielded"/>). The flag
    /// every spell-shield call site tests first, so a fight without such a creature pays one cached flag test.
    /// </summary>
    internal bool SpellShieldedOpponents(Creature caster) => _setup.SpellShielded(1 - caster.Side);

    /// <summary>
    /// H7 (b), <see cref="GateSpell"/> after the Counterspell step: drops from the cast the opposing creatures it cannot
    /// affect (<see cref="SpellShielded"/> at the level it is cast at), logging each; true when it dropped at least one. The
    /// gate fails the spell only when it dropped one and none is left, so a cast with no targets (a setup, Shield) never
    /// fails here (review R7). Only a spell proper at an opposing creature is trimmed: a heal or a buff on its own side, and
    /// a magical effect that is not a spell, are not. Draws no die.
    /// </summary>
    internal bool ShieldTrim(Creature caster, List<Creature> targets, in SpellCastInfo cast)
    {
        if (!cast.SpellProper || cast.Kind is SpellCastKind.Heal or SpellCastKind.Reaction or SpellCastKind.Counter)
        {
            return false;
        }

        var any = false;
        for (var i = targets.Count - 1; i >= 0; i--)
        {
            var target = targets[i];
            if (target.Side != caster.Side && SpellShielded(target, cast.Level, cast.AttackRoll))
            {
                _log?.Line($"    {target.Label} is not affected by the spell");
                targets.RemoveAt(i);
                any = true;
            }
        }

        return any;
    }

    /// <summary>
    /// H7 (c), (e), (f): whether a spell of <paramref name="level"/> cannot affect <paramref name="target"/>. 2014 Limited
    /// Magic Immunity: "can't be affected ... by spells of 6th level or lower" (a cantrip counts as level 0); 2024 Greater
    /// Magic Resistance: "the attack rolls of spells automatically miss it" (a spell that makes an attack roll only: its
    /// saves are the automatic successes of <see cref="AutoSucceedsMagicalSave"/>, and Magic Missile hits).
    /// </summary>
    internal bool SpellShielded(Creature target, int level, bool attackRoll)
    {
        var t = target.T;
        return (t.SpellImmuneUpTo >= 0 && level <= t.SpellImmuneUpTo) || (attackRoll && t.GreaterMagicResistance);
    }

    /// <summary>
    /// H7 (c), (d): a build's own Hex or Hunter's Mark rider is shielded at <paramref name="target"/>. It finds the rider's
    /// setup as <c>NewFieldState</c> does (the setup of the same spell, paid for by a slot) and reads the level it was cast
    /// at, so it needs no field state (review R3). A rider with no setup (a build's own, with no slot plan) is never shielded.
    /// </summary>
    internal bool RiderShielded(Creature pc, PcBuild build, int r, Creature target)
    {
        if (target.Side == pc.Side || pc.SlotState is not { } slots)
        {
            return false;
        }

        var plan = slots.Plan;

        for (var k = 0; k < build.Setups.Length; k++)
        {
            if (build.Setups[k].Source.Number == build.Riders[r].Source.Number && plan.SetupMark[k] >= 0)
            {
                return SpellShielded(target, slots.CastLevel[plan.SetupMark[k]], false);
            }
        }

        return false;
    }

    /// <summary>H7 (d): the valuation factor of a spell: 0 for spell immunity at that level or Greater Magic Resistance against a spell attack, else 1.</summary>
    internal double SpellShieldFactor(Creature target, int level, bool attackRoll, bool autoHit) => SpellShielded(target, level, attackRoll && !autoHit) ? 0 : 1;

    /// <summary>
    /// H8, <see cref="SavingThrow"/> and <see cref="SavingThrowFail"/>: a creature with Greater Magic Resistance succeeds on
    /// every save against a spell or magical effect (2024 "Greater Magic Resistance"), so no die is rolled.
    /// </summary>
    internal bool AutoSucceedsMagicalSave(Creature c, bool magical) => magical && c.T.GreaterMagicResistance;

    /// <summary>The monster spell action whose next target pick should leave out creatures it cannot affect (<see cref="AimSpell"/>), consumed by <see cref="DropShielded"/>.</summary>
    private MonsterAction? _aim;

    /// <summary>
    /// H7 (f), added with the check fix FE3: called just before a ray's or dart's <c>PickTarget</c>. A spell cast against a side
    /// with a spell-shielded creature asks the next pick to leave that creature out while another candidate remains, so under
    /// focus_fire or threat the rays and darts are not all spent on the one creature they cannot affect. Neutral: clears the field.
    /// </summary>
    internal void AimSpell(Creature m, MonsterAction action) => _aim = action.IsSpell && SpellShieldedOpponents(m) ? action : null;

    /// <summary>H7 (f): in <c>PickTarget</c>, drops the candidates the aimed spell cannot affect, keeping at least one. Consumes the aim. Draws no die.</summary>
    internal void DropShielded()
    {
        if (_aim is not { } action)
        {
            return;
        }

        _aim = null;
        var level = action.Source.SpellLevel ?? 1;
        var kept = 0;
        foreach (var c in _candidates)
        {
            if (!SpellShielded(c, level, action.IsAttack))
            {
                kept++;
            }
        }

        if (kept == 0 || kept == _candidates.Count)
        {
            return;
        }

        for (var i = _candidates.Count - 1; i >= 0; i--)
        {
            if (SpellShielded(_candidates[i], level, action.IsAttack))
            {
                _candidates.RemoveAt(i);
            }
        }
    }

    /// <summary>
    /// FE4, the top of <c>Heal</c>: a creature whose hit point maximum a drain brought to 0 (2024: it does not die) cannot be
    /// healed, so it stays down and keeps rolling death saves instead of waking at 0 HP with no way to die. Neutral: no creature
    /// has a maximum of 0 unless a drain put it there.
    /// </summary>
    internal bool HealBlocked(Creature target) => target.MaxHp <= 0;
}
