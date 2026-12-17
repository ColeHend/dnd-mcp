using DndMcp.Domain.Simulation.Archetypes;
using V = DndMcp.Domain.Features.DslValues;

namespace DndMcp.Domain.Simulation;

/// <summary>
/// Anti-magic creature features and the stone rule (lane ANTI, builder A3; contract 4.3b A3.1-A3.4), and archetype
/// Counterspell (builder A4; A4.2-A4.3).
///
/// <para>
/// The traits live on each creature's <see cref="FieldState"/> (from <see cref="FieldPlan.Creatures"/>, set when the fight
/// is built), which exists only in a fight with an <c>antimagic</c> input. So every hook here returns at its first line
/// without one: no die, no allocation, no changed branch.
/// </para>
/// <list type="bullet">
/// <item><b><c>ignores_fields</c></b> (A3.1): <see cref="IgnoresFields"/>, which the field engine already consults.</item>
/// <item><b><c>hits_end_concentration</c></b> (A3.2): <see cref="HitEndsConcentration"/> after each hit's damage, and
/// <see cref="PreferConcentrating"/> in targeting.</item>
/// <item><b><c>absorbs_spells</c></b> (A3.3): a reaction when a spell of its level or lower would affect the creature (an
/// enemy's spell: an ally's heal is not taken in). The gate's last step trims it from the targets
/// (<see cref="AbsorbTrim"/>), an ongoing spell's first contact is absorbed for the rest of that instance
/// (<see cref="OngoingAbsorbed"/>), and casters value the creature at 0 for such a spell while its reaction is up
/// (<see cref="AbsorbFactor"/>), so they upcast past it.</item>
/// <item><b>The stone rule</b> (A3.4, S2-D5, decision 49): <see cref="StoneTarget"/> replaces the target of each weapon
/// attack (not a spell) while a reachable enemy object's field covers a caster of the attacker's side.</item>
/// <item><b>Counterspell</b> (A4): <see cref="Countered"/>, the spell gate's middle step. It needs no <c>antimagic</c> input:
/// its guard is that the caster's opponents have a creature that can counterspell (<see cref="FightSetup.CanCounter"/>),
/// so in every other fight it returns at its first line.</item>
/// </list>
/// </summary>
internal sealed partial class Fight
{
    // ------------------------------------------------------------------------------------------------------------------
    // absorbs_spells (A3.3).
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Whether <paramref name="target"/> takes in a spell of <paramref name="level"/> from <paramref name="caster"/> now: it
    /// absorbs that level, the caster is on the other side, and its reaction is available (up, not incapacitated or
    /// surprised, not stopped by Antimagic Susceptibility). Fields only (no creature has the trait without them).
    /// </summary>
    private bool CanAbsorb(Creature caster, Creature target, int level) =>
        target.FieldState is { AbsorbMaxLevel: >= 0 } state && level <= state.AbsorbMaxLevel && caster.Side != target.Side &&
        target.Up && target.ReactionAvailable && !target.Incapacitated && !target.Surprised && !FieldIncapacitated(target);

    /// <summary>
    /// The value factor of a spell of <paramref name="level"/> at <paramref name="target"/> (A3.3): 0 while it would absorb
    /// it, else 1. 1 without fields, and under the test seam <see cref="SpellFactorOverride"/>. Draws no die.
    /// </summary>
    private double AbsorbFactor(Creature caster, Creature target, int level) =>
        _fields is null || SpellFactorOverride is not null || !CanAbsorb(caster, target, level) ? 1 : 0;

    /// <summary>The reaction: no effect on the creature, its temporary hit points (no stacking), and the count.</summary>
    private void Absorb(Creature target)
    {
        var state = target.FieldState!;
        target.ReactionAvailable = false;
        GainTempHp(target, state.AbsorbTempHp);
        _fields!.Absorbed++;
        _fields.AbsorbedTempHp += state.AbsorbTempHp;
        _log?.Line($"    {target.Label} absorbs the spell (reaction): no effect on it, {state.AbsorbTempHp} temporary HP");
    }

    /// <summary>
    /// The gate's last step (after the field part and A4's Counterspell): every target that absorbs a spell of
    /// <paramref name="level"/> drops out of <paramref name="targets"/> (the site's own list). Returns whether any did; the
    /// gate fails the spell when none is left. Draws no die.
    /// </summary>
    private bool AbsorbTrim(Creature caster, List<Creature> targets, int level)
    {
        var any = false;
        for (var i = targets.Count - 1; i >= 0; i--)
        {
            if (CanAbsorb(caster, targets[i], level))
            {
                Absorb(targets[i]);
                targets.RemoveAt(i);
                any = true;
            }
        }

        return any;
    }

    /// <summary>
    /// An ongoing spell instance (Spirit Guardians' aura, a held bolt, Hex or Hunter's Mark's dice, Spiritual Weapon) about
    /// to affect <paramref name="target"/>: true when it has no effect on it, because the creature absorbed this instance
    /// earlier this fight or absorbs it now (its first contact, while its reaction is up). Draws no die.
    /// </summary>
    private bool OngoingAbsorbed(Creature caster, long key, Creature target, int level)
    {
        if (target.FieldState is not { AbsorbMaxLevel: >= 0 } state || caster.Side == target.Side)
        {
            return false;
        }

        if (state.HasAbsorbed(caster.Id, key))
        {
            return true;
        }

        if (!CanAbsorb(caster, target, level))
        {
            return false;
        }

        Absorb(target);
        state.RecordAbsorbed(caster.Id, key);
        return true;
    }

    /// <summary>A later beam of a spell attack (the gate ran at the first, B40) at a creature that absorbs it now: the beam has no effect.</summary>
    private bool BeamAbsorbed(Creature caster, Creature target, int level)
    {
        if (!CanAbsorb(caster, target, level))
        {
            return false;
        }

        Absorb(target);
        return true;
    }

    /// <summary>A spell attack's level for the gate and <c>absorbs_spells</c>: a cantrip 0, a build's non-cantrip spell 1 (A2.4).</summary>
    private static int SpellAttackLevel(PcAttack attack) => attack.A.Cantrip is null ? 1 : 0;

    /// <summary>
    /// AN3: a weapon hit's spell part (Hex or Hunter's Mark's dice; a 2024 smite is never cast at one) adds nothing to an
    /// object immune to "spells", while its weapon dice still hurt it. The rider's dice share the hit's one damage call,
    /// so the spell part is left out of it here, where <see cref="ResolvingSpell"/> would drop the whole call. False for
    /// every creature (objects exist only with fields).
    /// </summary>
    private static bool SpellPartSpared(Creature target) => target.T.ImmuneToSpellDamage;

    // ------------------------------------------------------------------------------------------------------------------
    // hits_end_concentration (A3.2).
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// On a hit (PcHit, MonsterAttack), just before its damage is dealt: a creature with <c>hits_end_concentration</c> ends
    /// the target's concentration with no save (Bless, setups and held spells end through the token rules), and the hit
    /// is counted. Before the damage, not after it, so the damage rolls no concentration save the hit makes moot.
    /// Returns at once without fields. Draws no die.
    /// </summary>
    private void HitEndsConcentration(Creature attacker, Creature target)
    {
        if (_fields is not { } fields || attacker.FieldState is not { HitsEndConcentration: true } || target.Dead || target.ConcentrationToken == 0)
        {
            return;
        }

        fields.ConcentrationEnded++;
        EndConcentration(target, $"is hit by {attacker.Label}, whose hits end concentration");
    }

    /// <summary>
    /// Targeting (A3.2): a creature with <c>hits_end_concentration</c> keeps only the concentrating candidates when there is
    /// one, as the <c>break_concentration</c> policy prefers them, whatever its side's policy; the side's policy then picks
    /// among them, so it draws exactly what it would have. Fields only.
    /// </summary>
    private void PreferConcentrating(Creature attacker)
    {
        if (attacker.FieldState is not { HitsEndConcentration: true })
        {
            return;
        }

        var any = false;
        foreach (var c in _candidates)
        {
            any |= c.Up && c.ConcentrationToken != 0;
        }

        if (any)
        {
            _candidates.RemoveAll(static c => !(c.Up && c.ConcentrationToken != 0));
        }
    }

    // ------------------------------------------------------------------------------------------------------------------
    // The stone rule (A3.4).
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The stone rule (S2-D5; fixed, no policy option): the object a weapon attack of <paramref name="attacker"/> goes to
    /// instead of its creature target, or null. An object qualifies when it stands (not destroyed, not carried), is on the
    /// other side, can be reached (<see cref="Reachable"/>, as for creatures) and its field covers at least one caster (a
    /// creature with any spell option) of the attacker's side; among those, the one covering the most such casters, then
    /// the lowest HP, then entry order. Spells never come here, and the choice of option was already made (decision 49),
    /// so a caster whose best option is a spell keeps casting. Objects are in no creature list, so they come from the
    /// fight's <see cref="FieldRun"/>. Null at once without fields. Draws no die.
    /// </summary>
    internal Creature? StoneTarget(Creature attacker, bool melee)
    {
        if (_fields is not { } fields || fields.Objects.Length == 0)
        {
            return null;
        }

        Creature? best = null;
        var bestCovered = 0;
        for (var i = 0; i < fields.Objects.Length; i++)
        {
            var obj = fields.Objects[i];
            var f = fields.Plan.ObjectField[i];
            if (obj.Dead || fields.Carried[i] || fields.Ended[f] || obj.Side == attacker.Side || !Reachable(attacker, obj, melee))
            {
                continue;
            }

            var covered = 0;
            foreach (var c in _c)
            {
                if (c.Side == attacker.Side && c.FieldState is { Caster: true } && Covers(f, c))
                {
                    covered++;
                }
            }

            if (covered > 0 && (best is null || covered > bestCovered || (covered == bestCovered && obj.Hp < best.Hp)))
            {
                (best, bestCovered) = (obj, covered);
            }
        }

        return best;
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Archetype Counterspell (A4).
    // ------------------------------------------------------------------------------------------------------------------

    // The counterspeller's own target list for its Counterspell's field check (the caster), apart from the gate's lists,
    // which the outer cast is still using.
    private readonly List<Creature> _counterTargets = [];

    /// <summary>Test seam: casts that reached the Counterspell part past its guard (A4's guard test counts none).</summary>
    internal int CounterEvaluations { get; private set; }

    /// <summary>Test seam: Counterspells cast since this fight object was built (the slot and the reaction spent), over every fight it ran.</summary>
    internal int CounterspellsCast { get; private set; }

    /// <summary>Test seam: spells Counterspell stopped since this fight object was built.</summary>
    internal int SpellsCountered { get; private set; }

    /// <summary>A4's guard: the caster's opponents have a creature that can counterspell (<see cref="FightSetup.CanCounter"/>).</summary>
    private bool OpponentsCounter(Creature caster) => _setup.CanCounter(1 - caster.Side);

    /// <summary>
    /// Whether a cast site must call the spell gate: the fight has a field (A2), or the caster's opponents can counter (A4).
    /// False otherwise, so every site keeps its old path, with no die and no allocation.
    /// </summary>
    private bool GateNeeded(Creature caster) => _fields is not null || OpponentsCounter(caster) || SpellShieldedOpponents(caster); // Stage 3 hook (FEAT-E): spell immunity needs the gate too

    /// <summary>
    /// The Counterspell part of the spell gate (A4.2, A4.3), after the field part: whether an opposing wizard, sorcerer or
    /// warlock archetype counters this cast and stops it. It counters a levelled spell (<see cref="SpellCastInfo.SpellProper"/>,
    /// so never a build's save effect, S41) that is not a heal, a reaction (Shield) or itself a Counterspell, and whose
    /// value is known (<see cref="SpellCastInfo.Value"/> above 0; a site that passes 0 is never countered, AT6). A monster
    /// action read as a spell but with no spell level (a "Melee Spell Attack" such as the 2014 lich's Paralyzing Touch) is an
    /// action, not a cast spell, so it is not countered either. Among the
    /// opponents that can react, are not fully covered, have a Counterspell and a slot of 3rd level or higher the reserve
    /// allows, it takes those for whom value × P(stop) is at least their own best damage plan option at the slot they would
    /// spend, against the caster (decision 51); the highest P(stop) counters, then the lowest slot, then entry order. The
    /// choice draws no die; the 2014 check and the 2024 save are the only draws. Range, sight and components are assumed.
    /// </summary>
    private bool Countered(Creature caster, in SpellCastInfo cast)
    {
        if (!OpponentsCounter(caster)) // A4's guard
        {
            return false;
        }

        CounterEvaluations++;
        if (!cast.SpellProper || cast.Level < 1 || cast.Value <= 0 || cast.MonsterAction is { Source.SpellLevel: null } ||
            cast.Kind is SpellCastKind.Heal or SpellCastKind.Reaction or SpellCastKind.Counter)
        {
            return false;
        }

        Creature? best = null;
        var bestStop = 0.0;
        var bestSlot = 0;
        foreach (var c in _c)
        {
            if (c.Side == caster.Side)
            {
                continue;
            }

            if (c.SlotState is not { Plan.Counter: >= 0 } slots)
            {
                if (c.T.Counters.Length > 0 && MonsterCounters(c, caster, cast)) // Stage 3 hook (FEAT-S): a stat block's Counterspell reaction
                {
                    return true;
                }

                continue;
            }

            if (!CanCounterNow(c, slots))
            {
                continue;
            }

            var (slot, stop) = CounterOdds(c, slots.Plan, caster, cast.Level);
            if (slot == 0 || stop <= 0 || cast.Value * stop < CounterCost(c, slots.Plan, caster, slot))
            {
                continue;
            }

            if (best is null || stop > bestStop + TieTolerance || (Math.Abs(stop - bestStop) <= TieTolerance && slot < bestSlot))
            {
                (best, bestStop, bestSlot) = (c, stop, slot);
            }
        }

        return best is not null && CastCounterspell(best, caster, cast, bestSlot);
    }

    /// <summary>
    /// A counterspeller can react now: up, not incapacitated or surprised, its reaction free, not stopped by Antimagic
    /// Susceptibility, not fully covered (a full field allows no spell), and the per-turn rule allows the cast (a reaction
    /// spell is exempt, so it always does: <see cref="SpellAllowed"/>).
    /// </summary>
    private bool CanCounterNow(Creature c, PcSlotState slots) =>
        c.Up && c.ReactionAvailable && !c.Incapacitated && !c.Surprised && !FieldIncapacitated(c) && SpellUsable(c) &&
        SpellAllowed(c, slots.Plan.Plan.Spells[slots.Plan.Counter], expendsSlot: true);

    /// <summary>
    /// The slot a counterspeller would spend on a spell of <paramref name="level"/>, and its chance to stop it (A4.3), from
    /// the slots the reserve allows (<see cref="SpellUse.Counter"/> is neither Shield nor a heal, so the reserve applies).
    /// 2014: the lowest slot of the spell's level or higher (at least 3rd) stops it outright; with none, the highest slot
    /// of 3rd level or higher and an ability check with the casting ability against DC 10 + the spell's level. 2024: the
    /// lowest slot of 3rd level or higher; the caster fails a Constitution save against the counterspeller's spell save DC
    /// (Magic Resistance counts), and the chance is 0 while the caster has a Legendary Resistance use it would spend on that
    /// failure under the policy (<see cref="ResistsCounter"/>, S2-D6), so no slot is spent on a save it will turn. Slot 0:
    /// none.
    /// </summary>
    private (int Slot, double Stop) CounterOdds(Creature c, PcSlotPlan plan, Creature caster, int level)
    {
        var spell = plan.Plan.Spells[plan.Counter];
        if (_setup.Is2024)
        {
            var slot = AllowedSlot(c, spell.BaseLevel, spell.MaxLevel, SlotChoice.Lowest, spell.Use);
            return slot == 0 ? (0, 0) : (slot, ResistsCounter(caster, level) ? 0 : SavingThrowFail(caster, V.Abilities.Con, PlanDc(c, plan), true));
        }

        var outright = AllowedSlot(c, Math.Max(spell.BaseLevel, level), spell.MaxLevel, SlotChoice.Lowest, spell.Use);
        if (outright > 0)
        {
            return (outright, 1);
        }

        var highest = AllowedSlot(c, spell.BaseLevel, spell.MaxLevel, SlotChoice.Highest, spell.Use);
        return highest == 0 ? (0, 0) : (highest, CounterCheckChance(plan.CastingModifier, CounterCheckDc(level)));
    }

    /// <summary>
    /// The lowest level of a countered spell for which the default <c>legendary_resistance</c> policy ("conditions") spends
    /// a use on a failed 2024 Counterspell save (S2-D6, the user's decision): a GM keeps a Fireball or a Power Word Kill from
    /// being stopped. 2014 Counterspell has no save, so this never applies there.
    /// </summary>
    internal const int ResistedCounterLevel = 3;

    /// <summary>
    /// Whether <paramref name="caster"/> would spend Legendary Resistance on a failed 2024 Counterspell save against its spell
    /// of <paramref name="level"/>: it has a use left, and the policy spends one ("always"; the default for a spell of
    /// <see cref="ResistedCounterLevel"/> or higher; never "never"). The same rule as <see cref="SaveAgainst"/>'s.
    /// </summary>
    private bool ResistsCounter(Creature caster, int level) =>
        caster.LegendaryResistanceLeft > 0 && _setup.LegendaryResistance switch
        {
            SimulationValues.LegendaryResistance.Always => true,
            SimulationValues.LegendaryResistance.Never => false,
            _ => level >= ResistedCounterLevel,
        };

    /// <summary>2014 Counterspell's ability check DC against a spell of a level above the slot: 10 + the spell's level.</summary>
    internal static int CounterCheckDc(int level) => 10 + level;

    /// <summary>P(d20 + modifier ≥ DC) for an ability check (no natural 1 or 20 rule).</summary>
    internal static double CounterCheckChance(int modifier, int dc) => Math.Clamp((21 - dc + modifier) / 20.0, 0, 1);

    /// <summary>
    /// What countering costs the counterspeller (decision 51): the value of its best damage plan option at
    /// <paramref name="slot"/> against the casting creature alone (the turn's estimator, capped at the caster's hit points;
    /// an area spell is counted at that one creature), or 0 when it has none at that level. Draws no die.
    /// </summary>
    private double CounterCost(Creature c, PcSlotPlan plan, Creature caster, int slot)
    {
        var best = 0.0;
        foreach (var i in plan.DamageSpells)
        {
            var spell = plan.Plan.Spells[i];
            if (spell.Pool is not null || slot < Math.Max(1, spell.BaseLevel) || slot > Math.Min(9, spell.MaxLevel) || plan.Levels[i][slot] is not { } at)
            {
                continue;
            }

            best = Math.Max(best, Capped(caster, PlanTargetValue(c, plan, spell, at, caster, slot)));
        }

        return best;
    }

    /// <summary>
    /// The counterspeller casts Counterspell at <paramref name="caster"/> with a slot of <paramref name="slot"/> (A4.3): its
    /// reaction and the slot are spent, and the per-turn rule is told (a reaction spell: neither checked nor counted). A check
    /// field gates the Counterspell itself like any spell (a failure spends the slot and the reaction). Then, by the fight's
    /// edition: 2014, it stops a spell of the slot's level or lower outright and a higher one on a successful ability check;
    /// 2024, it stops the spell when the caster fails its Constitution save (Legendary Resistance per the policy, which by
    /// default spends a use against a spell of <see cref="ResistedCounterLevel"/> or higher), and a
    /// spell slot the cast expended comes back (<see cref="RefundCountered"/>). True when the spell is stopped.
    /// </summary>
    internal bool CastCounterspell(Creature cs, Creature caster, in SpellCastInfo cast, int slot)
    {
        var slots = cs.SlotState!;
        var mark = slots.Plan.Counter;
        var spell = slots.Plan.Plan.Spells[mark];
        cs.ReactionAvailable = false;
        TrySpendSlot(cs, slot, slot, SlotChoice.Lowest, spell.Use, out _);
        slots.CastLevel[mark] = slot;
        SpellCast(cs, spell, expendedSlot: true);
        CounterspellsCast++;
        _log?.Line($"    {cs.Label} casts {spell.Label} ({Ordinal(slot)}-level slot, reaction) at {caster.Label}'s level {cast.Level} spell");
        return ResolveCounterspell(cs, caster, cast, spell.Label, slot, slots.Plan.CastingModifier, PlanDc(cs, slots.Plan), mark, null);
    }

    /// <summary>
    /// The resolution half of a Counterspell, shared by an archetype's (<see cref="CastCounterspell"/>) and a stat block's
    /// (<see cref="MonsterCounters"/>), once the reaction and the slot or use are spent and the cast is logged. It starts at
    /// the check-field gate (a field gates the Counterspell itself like any spell: a failure spends what was paid), then, by
    /// the fight's edition: 2014 stops a spell of the slot's level or lower outright and a higher one on a successful ability
    /// check (<paramref name="checkModifier"/>); 2024 stops it when the caster fails its Constitution save against
    /// <paramref name="dc"/> (Legendary Resistance per the policy, which by default spends a use against a spell of
    /// <see cref="ResistedCounterLevel"/> or higher), and a spell slot the cast expended comes back
    /// (<see cref="RefundCountered"/>). True when the spell is stopped.
    /// </summary>
    /// <param name="planIndex">The archetype's Counterspell plan spell, or −1 for a stat block's.</param>
    /// <param name="counterAction">The stat block's counter action, or null for an archetype's.</param>
    private bool ResolveCounterspell(Creature cs, Creature caster, in SpellCastInfo cast, string label, int slot, int checkModifier, int dc, int planIndex, MonsterAction? counterAction)
    {
        if (_fields is not null)
        {
            _counterTargets.Clear();
            _counterTargets.Add(caster);
            if (GateSpell(cs, _counterTargets, new SpellCastInfo(slot, SpellCastKind.Counter, 0, true, true, planIndex, counterAction)) == SpellGate.Fails)
            {
                _log?.Line($"    {label}: no effect");
                return false;
            }
        }

        bool stopped;
        if (!_setup.Is2024)
        {
            if (slot >= cast.Level)
            {
                stopped = true;
            }
            else
            {
                var checkDc = CounterCheckDc(cast.Level);
                var face = D(20);
                var total = face + checkModifier;
                stopped = total >= checkDc;
                _log?.Line($"    {cs.Label}'s check: d20 {face}{Signed(checkModifier)} = {total} vs DC {checkDc} → {(stopped ? "success" : "failure")}");
            }
        }
        else
        {
            stopped = !SaveAgainst(caster, V.Abilities.Con, dc, magical: true, imposesCondition: false, failDamage: null,
                                   halveOnFail: false, label, counteredLevel: cast.Level);
            if (stopped)
            {
                RefundCountered(caster, cast);
            }
        }

        if (stopped)
        {
            SpellsCountered++;
            _log?.Line("    the spell is countered: no effect");
        }

        return stopped;
    }

    /// <summary>
    /// The 2024 refund (S51, B44, B45): "If that spell was cast with a spell slot, the slot isn't expended." Only a spell
    /// slot comes back: a PC's (<see cref="RefundCast"/>, with its turn record cleared by <see cref="ClearRecordedCast"/>, so
    /// it may still spend a slot this turn) or a monster's slot pool (<see cref="RefundMonsterSlot"/>). Daily, free, Mystic
    /// Arcanum, recharge and X/Day uses stay spent, and so does the action used to cast it.
    /// </summary>
    private void RefundCountered(Creature caster, in SpellCastInfo cast)
    {
        if (cast.MonsterAction is { } action)
        {
            RefundMonsterSlot(caster, action);
            return;
        }

        if (caster.SlotState is not { } slots || !cast.ExpendedSlot)
        {
            return;
        }

        RefundCast(caster, cast);
        if ((cast.PlanIndex >= 0 ? slots.Plan.Plan.Spells[cast.PlanIndex] : caster.T.Allies?.Bless?.Spell) is { } spell)
        {
            ClearRecordedCast(caster, spell);
        }
    }
}
