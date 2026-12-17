using DndMcp.Domain.Simulation.Archetypes;
using V = DndMcp.Domain.Features.DslValues;

namespace DndMcp.Domain.Simulation;

/// <summary>
/// Slot pools for archetype casters (Stage 2, 2.1): spending, counting and valuing plan spells.
///
/// <para>
/// <b>The pools</b> are the creature's <see cref="Creature.PoolLeft"/> entries named "slot:N" (and "arcanum:N"), filled
/// by <c>CombatantCompiler.AttachSlots</c>. A slot spent here decrements <see cref="Creature.PoolLeft"/> and increments
/// <see cref="Creature.PoolUsed"/>, exactly as a monster's spell does, so the resources report, a resumed fight's
/// <c>uses_left "slot:N"</c> and the run tally read it unchanged.
/// </para>
/// <para>
/// <b>The reserve</b> (S2-D2, <see cref="SlotPlan.KeepsReserve"/>): a cast that is not Shield or a heal never spends the
/// last remaining slot of the lowest slot level that still has slots, so a wizard keeps one Shield and a cleric one
/// Healing Word. Arcanum pools are not slots and are never reserved.
/// </para>
/// <para>
/// <b>No die is drawn</b> by any choice here: the spell, the slot level, the overkill cap and the reserve are decided from
/// expected values and counts, as <c>WorthSettingUp</c> and the other estimators decide, so a creature without a plan
/// (every build and monster) sees exactly the random stream it saw before.
/// </para>
/// <para>
/// Every body is null-safe: a creature with no <see cref="Creature.SlotState"/> has no slots, spends none and values
/// every plan option at 0.
/// </para>
/// </summary>
internal sealed partial class Fight
{
    /// <summary>Values within this of each other tie (S1.2): the non-slot option, then the lower slot, then table order wins.</summary>
    private const double TieTolerance = 1e-9;

    /// <summary>
    /// Spends one spell slot of a level from <paramref name="minLevel"/> to <paramref name="maxLevel"/>, applying the reserve
    /// for <paramref name="use"/> (S1.7): <see cref="SlotChoice.Highest"/> takes the highest level the reserve allows,
    /// <see cref="SlotChoice.Lowest"/> and <see cref="SlotChoice.Best"/> the lowest (a caller that weighs levels, as the
    /// damage options do, passes one level as both bounds). Returns false, with <paramref name="level"/> 0, when no slot
    /// in the range may be spent, and for a creature with no slot plan. Arcanum pools are never spent here. Draws no die.
    /// </summary>
    internal bool TrySpendSlot(Creature c, int minLevel, int maxLevel, SlotChoice choice, SpellUse use, out int level)
    {
        level = AllowedSlot(c, minLevel, maxLevel, choice, use);
        if (level == 0)
        {
            return false;
        }

        SpendPool(c, c.SlotState!.Plan.SlotPool[level]);
        return true;
    }

    /// <summary>Spell slots of <paramref name="level"/> (1-9) the creature has left; 0 without a slot plan or a pool of that level. The reserve does not change the count.</summary>
    internal int SlotsLeft(Creature c, int level)
    {
        if (c.SlotState is not { } state || level is < 1 or > 9)
        {
            return 0;
        }

        var pool = state.Plan.SlotPool[level];
        return pool < 0 ? 0 : c.PoolLeft[pool];
    }

    /// <summary>The lowest spell slot level the creature has a slot of left, 0 for none (arcanum pools are not slots).</summary>
    internal int LowestSlotLeft(Creature c)
    {
        for (var level = 1; level <= 9; level++)
        {
            if (SlotsLeft(c, level) > 0)
            {
                return level;
            }
        }

        return 0;
    }

    /// <summary>
    /// The expected damage of the best <b>plan</b> Action option this turn (a <see cref="SpellUse.Damage"/> spell at any
    /// slot level it may use), by the estimator <c>PcAction</c> uses: the overkill cap, the reserve and the spells-per-turn
    /// rule (<see cref="SpellAllowed"/>) all apply. With <paramref name="allowSlot"/> false it counts only options that
    /// expend no slot (arcanum casts). FORM's Wild Shape entry rule weighs it.
    /// <para>
    /// It draws no die and does not read <c>ctx.Target</c> (FORM asks before the turn's target is picked): a single-target
    /// option is valued against the up enemy the caster could reach that gives it the highest value, and an area option
    /// counts its targets as <c>PcAction</c> does. DSL options (cantrips, a held bolt, at-will save effects) are not in it.
    /// Returns 0 with no plan or no castable option.
    /// </para>
    /// </summary>
    internal double BestPlanActionValue(Creature pc, PcState state, PcTurnContext ctx, bool allowSlot)
    {
        if (pc.SlotState is not { } slots)
        {
            return 0;
        }

        var best = BestPlanOption(pc, slots, single: null, allowSlot);
        return best.Spell >= 0 ? best.Value : 0;
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Pools and the reserve.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>The slot level <see cref="TrySpendSlot"/> would spend, 0 for none.</summary>
    private int AllowedSlot(Creature c, int minLevel, int maxLevel, SlotChoice choice, SpellUse use)
    {
        if (c.SlotState is null)
        {
            return 0;
        }

        var low = Math.Max(1, minLevel);
        var high = Math.Min(9, maxLevel);
        if (choice == SlotChoice.Highest)
        {
            for (var level = high; level >= low; level--)
            {
                if (SlotAllowed(c, level, use))
                {
                    return level;
                }
            }
        }
        else
        {
            for (var level = low; level <= high; level++)
            {
                if (SlotAllowed(c, level, use))
                {
                    return level;
                }
            }
        }

        return 0;
    }

    /// <summary>A slot of this level is left and the reserve lets <paramref name="use"/> spend it.</summary>
    private bool SlotAllowed(Creature c, int level, SpellUse use)
    {
        var plan = c.SlotState!.Plan;
        var pool = plan.SlotPool[level];
        if (pool < 0 || c.PoolLeft[pool] <= 0)
        {
            return false;
        }

        if (!plan.Plan.KeepsReserve || use is SpellUse.Shield or SpellUse.Heal)
        {
            return true;
        }

        return c.PoolLeft[pool] > 1 || LowestSlotLeft(c) != level;
    }

    private static void SpendPool(Creature c, int pool)
    {
        c.PoolLeft[pool]--;
        c.PoolUsed[pool]++;
    }

    /// <summary>
    /// Gives back the spell slot a countered cast expended (lane ANTI A4, the 2024 Counterspell: "If that spell was cast with
    /// a spell slot, the slot isn't expended"; S51, B44). Only when <see cref="SpellCastInfo.ExpendedSlot"/>: the plan
    /// spell's own pool when it has one (<see cref="PcSlotPlan.SpellPool"/>, a pool that expends a slot), else the slot pool
    /// of the cast's level. A free use or a Mystic Arcanum cast expends no slot, so nothing comes back. Draws no die.
    /// </summary>
    internal void RefundCast(Creature c, in SpellCastInfo cast)
    {
        if (!cast.ExpendedSlot || c.SlotState is not { } slots)
        {
            return;
        }

        var pool = cast.PlanIndex >= 0 && slots.Plan.SpellPool[cast.PlanIndex] is var own && own >= 0
            ? own
            : cast.Level is >= 1 and <= 9 ? slots.Plan.SlotPool[cast.Level] : -1;
        if (pool >= 0 && c.PoolUsed[pool] > 0)
        {
            c.PoolLeft[pool]++;
            c.PoolUsed[pool]--;
        }
    }

    private static string Ordinal(int level) => level switch
    {
        1 => "1st",
        2 => "2nd",
        3 => "3rd",
        _ => $"{level}th",
    };

    // ------------------------------------------------------------------------------------------------------------------
    // Funded DSL modifiers: setups, heals, a save effect's cast, Spiritual Weapon's first use.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Whether plan spell <paramref name="mark"/> can be paid now, and how: a free use first (<see cref="PlanSpell.FreeUses"/>),
    /// else its own pool (arcanum, at its base level), else a slot from BaseLevel to MaxLevel picked by
    /// <paramref name="choice"/> under the reserve. The spells-per-turn rule must allow it too. Draws no die.
    /// </summary>
    private bool CanFund(Creature c, int mark, SlotChoice choice, out bool free, out int level)
    {
        var slots = c.SlotState!;
        var spell = slots.Plan.Plan.Spells[mark];
        free = slots.FreeLeft[mark] > 0;
        level = 0;
        if (free)
        {
            level = spell.BaseLevel;
            return SpellAllowed(c, spell, expendsSlot: false);
        }

        if (slots.Plan.SpellPool[mark] is var own && own >= 0)
        {
            level = spell.BaseLevel;
            return c.PoolLeft[own] > 0 && SpellAllowed(c, spell, slots.Plan.SpellPoolExpends[mark]);
        }

        if (spell.Pool is not null)
        {
            return false; // its own pool is not among the creature's pools
        }

        level = AllowedSlot(c, spell.BaseLevel, spell.MaxLevel, choice, spell.Use);
        return level > 0 && SpellAllowed(c, spell, expendsSlot: true);
    }

    /// <summary>Pays plan spell <paramref name="mark"/> as <see cref="CanFund"/> found it, records its cast level and the cast.</summary>
    private void Fund(Creature c, int mark, bool free, int level)
    {
        var slots = c.SlotState!;
        var spell = slots.Plan.Plan.Spells[mark];
        var expends = false;
        if (free)
        {
            slots.FreeLeft[mark]--;
        }
        else if (slots.Plan.SpellPool[mark] is var own && own >= 0)
        {
            SpendPool(c, own);
            expends = slots.Plan.SpellPoolExpends[mark];
        }
        else
        {
            SpendPool(c, slots.Plan.SlotPool[level]);
            expends = true;
        }

        slots.CastLevel[mark] = level;
        SpellCast(c, spell, expends);
    }

    /// <summary>A log note for a funded cast: " (2nd-level slot)", " (free)" or " (arcanum)".</summary>
    private static string FundNote(PcSlotState slots, int mark, bool free, int level) =>
        free ? " (free)" : slots.Plan.SpellPool[mark] >= 0 ? " (Mystic Arcanum)" : $" ({Ordinal(level)}-level slot)";

    /// <summary>The choice a setup or a first-use cast pays with: its own, with Best read as Lowest (only damage options weigh levels).</summary>
    private static SlotChoice FundChoice(PlanSpell spell) => spell.Choice == SlotChoice.Highest ? SlotChoice.Highest : SlotChoice.Lowest;

    /// <summary>The upcast dice a funded modifier rolls at <paramref name="level"/>, rolled now (0 without a step or at the base level).</summary>
    private int RollUpcast(PcSlotState slots, int mark, int level, int times = 1)
    {
        var step = slots.Plan.Steps[mark];
        var steps = step is null ? 0 : CombatantCompiler.UpcastSteps(slots.Plan.Plan.Spells[mark], level);
        return steps == 0 ? 0 : RollTerms(step!.Dice, steps * times, null, false) + (step.Flat * steps);
    }

    /// <summary>E[the upcast dice] a funded modifier adds at <paramref name="level"/>, with the step's damage type.</summary>
    private static (double Mean, int Type) UpcastMean(PcSlotState slots, int mark, int level)
    {
        var step = slots.Plan.Steps[mark];
        var steps = step is null ? 0 : CombatantCompiler.UpcastSteps(slots.Plan.Plan.Spells[mark], level);
        return steps == 0 ? (0, DamageTypes.Typeless) : (steps * step!.Mean, step.Type);
    }

    /// <summary>
    /// Whether a funded save effect's cast now is a fresh cast that must be paid: not when a setup paid for it (Spirit
    /// Guardians), and not the next bolt of a concentration it already holds (Call Lightning).
    /// </summary>
    private static bool FreshCast(Creature pc, PcBuild build, int s)
    {
        var number = build.SaveEffects[s].Source.Number;
        if (number < build.Gated.Length && build.Gated[number])
        {
            return false;
        }

        return !(build.SaveEffects[s].Concentration && pc.ConcentrationToken != 0 && pc.ConcentrationModifier == number);
    }

    /// <summary>A save effect's funding mark, −1 for none (every build).</summary>
    private static int SaveMarkOf(Creature pc, int s) => pc.SlotState is { } slots ? slots.Plan.SaveMark[s] : -1;

    /// <summary>
    /// The slot level a funded save effect's damage is rolled at: the level its setup or its held concentration was paid
    /// at, or for a fresh cast the level it would pay now (<paramref name="level"/> when the caller weighed one). 0 when
    /// unfunded.
    /// </summary>
    private int SaveCastLevel(Creature pc, PcBuild build, int s, int level = 0)
    {
        var mark = SaveMarkOf(pc, s);
        if (mark < 0)
        {
            return 0;
        }

        var slots = pc.SlotState!;
        if (!FreshCast(pc, build, s))
        {
            return slots.CastLevel[mark];
        }

        if (level > 0)
        {
            return level;
        }

        return CanFund(pc, mark, FundChoice(slots.Plan.Plan.Spells[mark]), out _, out var found) ? found : 0;
    }

    /// <summary>Spiritual Weapon's first use is its cast: false while it is unpaid and cannot be paid now.</summary>
    private bool BonusAttackReady(Creature pc, int attack)
    {
        if (pc.SlotState is not { } slots || slots.Plan.AttackMark[attack] is var mark && (mark < 0 || slots.Paid[mark]))
        {
            return true;
        }

        return !AllyBlocksFirstUse(pc, mark) && // Stage 2 hook (ALLY): a 2024 Spiritual Weapon waits while Bless holds the concentration
               SpellUsable(pc) && // Stage 2 hook (ANTI): no spell from inside a full field
               CanFund(pc, mark, FundChoice(slots.Plan.Plan.Spells[mark]), out _, out _);
    }

    /// <summary>Pays an attack's first-use cast when it is due; false when it cannot be paid (the attack is not made).</summary>
    private bool PayFirstUse(Creature pc, int attack)
    {
        if (pc.SlotState is not { } slots || slots.Plan.AttackMark[attack] is var mark && (mark < 0 || slots.Paid[mark]))
        {
            return true;
        }

        if (AllyBlocksFirstUse(pc, mark) || // Stage 2 hook (ALLY): a 2024 Spiritual Weapon waits while Bless holds the concentration
            !SpellUsable(pc) || // Stage 2 hook (ANTI): no spell from inside a full field
            !CanFund(pc, mark, FundChoice(slots.Plan.Plan.Spells[mark]), out var free, out var level))
        {
            return false;
        }

        Fund(pc, mark, free, level);
        if (FirstUseFails(pc, mark, level, free)) // Stage 2 hook (ANTI): the cast check; the slot stays spent, no weapon appears
        {
            return false;
        }

        slots.Paid[mark] = true;
        if (_log is not null)
        {
            _log.Line($"  casts {slots.Plan.Plan.Spells[mark].Label}{FundNote(slots, mark, free, level)}");
        }

        return true;
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Funded riders (Divine Smite, S1.5).
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>A rider's funding mark, −1 for none (every build).</summary>
    private static int RiderMarkOf(Creature pc, int r) => pc.SlotState is { } slots ? slots.Plan.RiderMark[r] : -1;

    /// <summary>Whether a funded rider could be paid on this hit: a free use, or any slot the reserve allows for a rider.</summary>
    private bool RiderFundable(Creature pc, int mark)
    {
        var slots = pc.SlotState!;
        var spell = slots.Plan.Plan.Spells[mark];
        if (slots.FreeLeft[mark] > 0)
        {
            return SpellAllowed(pc, spell, expendsSlot: false);
        }

        return AllowedSlot(pc, spell.BaseLevel, spell.MaxLevel, SlotChoice.Lowest, spell.Use) > 0 && SpellAllowed(pc, spell, expendsSlot: true);
    }

    /// <summary>Uses a funded rider has left this fight: free uses plus the slots the reserve lets it spend (the optimal policy's "more than one use left").</summary>
    private int RiderUsesLeft(Creature pc, int mark)
    {
        var slots = pc.SlotState!;
        var spell = slots.Plan.Plan.Spells[mark];
        var uses = slots.FreeLeft[mark];
        for (var level = Math.Max(1, spell.BaseLevel); level <= Math.Min(9, spell.MaxLevel); level++)
        {
            var left = SlotsLeft(pc, level);
            if (left > 0)
            {
                uses += SlotAllowed(pc, level, spell.Use) ? left : left - 1;
            }
        }

        return uses;
    }

    /// <summary>
    /// Pays a funded rider the rider policy chose to use, and returns its slot level (S1.5). A free use goes first, at the
    /// base level. Otherwise the lowest level whose mean dice, added to this hit's damage so far, reach the target's
    /// current HP + temp HP (the overkill cap); if none reaches it, the highest level ≤ UpcastCap that is left, then the
    /// lowest above UpcastCap (a 2014 smite never spends a 5th-level slot while a 4th or lower is left). Draws no die.
    /// </summary>
    private int PayRider(Creature pc, int mark, ResolvedRiderMean rider, int[] damage, Creature target, bool crit, bool magical, out bool free)
    {
        var slots = pc.SlotState!;
        var spell = slots.Plan.Plan.Spells[mark];
        // A3.3 (lane POLISH P10, check AX3): a free use is cast at the base level, so it waits while the target would absorb
        // that and a slot past the absorber is left (SmiteLevel finds one).
        free = slots.FreeLeft[mark] > 0 && (_fields is null || !CanAbsorb(pc, target, Math.Max(1, spell.BaseLevel)) ||
                                            SmiteLevel(pc, mark, target) == Math.Max(1, spell.BaseLevel));
        if (free)
        {
            Fund(pc, mark, free: true, spell.BaseLevel);
            return spell.BaseLevel;
        }

        var need = target.T.InfiniteHp ? double.PositiveInfinity : target.Hp + target.TempHp;
        var dealt = 0.0;
        for (var type = 0; type < damage.Length; type++)
        {
            if (damage[type] != 0)
            {
                dealt += damage[type] * Factor(target, type, magical);
            }
        }

        var times = crit && rider.CritDoubles ? 2 : 1;
        // A3.3 (lane POLISH P10, check AX3): with an absorbing creature as the target, no slot it would take in
        // (SmiteLevel's floor, the level the smite was valued at); without fields this is the base level.
        var low = _fields is null ? Math.Max(1, spell.BaseLevel) : SmiteLevel(pc, mark, target);
        var high = Math.Min(9, spell.MaxLevel);
        var chosen = 0;
        for (var level = low; level <= high && chosen == 0; level++)
        {
            if (!SlotAllowed(pc, level, spell.Use))
            {
                continue;
            }

            var (up, _) = UpcastMean(slots, mark, level);
            var mean = ((rider.DiceMean + up) * times) + rider.Flat;
            if (dealt + (mean * Factor(target, rider.Type, magical)) >= need)
            {
                chosen = level;
            }
        }

        for (var level = Math.Min(high, spell.UpcastCap); level >= low && chosen == 0; level--)
        {
            if (SlotAllowed(pc, level, spell.Use))
            {
                chosen = level;
            }
        }

        for (var level = Math.Max(low, spell.UpcastCap + 1); level <= high && chosen == 0; level++)
        {
            if (SlotAllowed(pc, level, spell.Use))
            {
                chosen = level;
            }
        }

        if (chosen > 0)
        {
            Fund(pc, mark, free: false, chosen);
        }

        return chosen;
    }

    /// <summary>What <see cref="PayRider"/> needs of a rider on this attack: E[its dice], its flat part, its type, whether a crit doubles it.</summary>
    private readonly record struct ResolvedRiderMean(double DiceMean, int Flat, int Type, bool CritDoubles);

    // ------------------------------------------------------------------------------------------------------------------
    // Shield (S1.6).
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// An archetype caster's Shield: the monster branch's rule for a creature whose plan has Shield. Its reaction is free,
    /// it is not incapacitated or surprised (the caller checks those), the hit is not a critical one (the caller does not
    /// ask then), +5 turns it into a miss, and a slot is left (Shield may spend the reserve). It spends the lowest slot and
    /// raises <see cref="Creature.ShieldAc"/> until the caster's next turn. Draws no die.
    /// </summary>
    private bool PlanShield(Creature target, int total, int ac)
    {
        if (target.SlotState is not { } slots || slots.Plan.Shield < 0)
        {
            return false;
        }

        var mark = slots.Plan.Shield;
        var spell = slots.Plan.Plan.Spells[mark];
        if (total >= ac + spell.AcBonus || !SpellUsable(target) || // Stage 2 hook (ANTI): no spell from inside a full field
            !CanFund(target, mark, SlotChoice.Lowest, out var free, out var level))
        {
            return false;
        }

        target.ReactionAvailable = false;
        Fund(target, mark, free, level);
        if (ShieldFails(target, mark, level, free)) // Stage 2 hook (ANTI): the cast check; the slot and the reaction stay spent
        {
            return false;
        }

        target.ShieldAc = Math.Max(target.ShieldAc, spell.AcBonus);
        if (_log is not null)
        {
            _log.Line($"    {target.Label} uses {spell.Label} (+{spell.AcBonus} AC until the start of its next turn): the attack misses");
        }

        return true;
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Plan damage spells (S1.2).
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>The caster's spell save DC now: the plan's, plus <see cref="SlotPlan.DcBonusWhileActive"/> while that modifier is up.</summary>
    private static int PlanDc(Creature pc, PcSlotPlan plan) =>
        plan.SpellDc + (plan.DcBonusNumber > 0 && pc.Pc is { } state && state.IsActive(plan.DcBonusNumber) ? plan.DcBonusWhile : 0);

    /// <summary>Whether this spell at this level hits one creature (a spell attack, Magic Missile, a one-target save) rather than an area.</summary>
    private static bool SingleTarget(PlanSpell spell, PlanLevel at) => spell.Delivery != SpellDelivery.Save || at.Targets <= 1;

    /// <summary>Each target's share is capped at its current HP + temp HP (S2-D2 "best value"), except the harness's infinite-HP dummies.</summary>
    private static double Capped(Creature target, double value) =>
        target.T.InfiniteHp ? value : Math.Min(value, target.Hp + target.TempHp);

    /// <summary>
    /// E[damage] of one cast at this level against one creature, before the cap: every part, dart and ray, with resistances
    /// and Evasion; × the field factor in a fight with fields (Stage 2, ANTI A2.4: 0 into or out of a full field, P(pass)
    /// under a check).
    /// </summary>
    private double PlanTargetValue(Creature pc, PcSlotPlan plan, PlanSpell spell, PlanLevel at, Creature target, int level)
    {
        // Stage 3 hook (FEAT-E): 0 at a creature spell immunity covers (or Greater Magic Resistance, for a spell attack), in a fight with no field too.
        var shield = SpellShieldedOpponents(pc) ? SpellShieldFactor(target, level, spell.Delivery == SpellDelivery.Attack, spell.Delivery == SpellDelivery.AutoHit) : 1;
        if (_fields is null)
        {
            return shield <= 0 ? 0 : shield * PlanDamageValue(pc, plan, spell, at, target);
        }

        var factor = shield * SpellFactor(pc, target) * AbsorbFactor(pc, target, level); // Stage 2 hook (ANTI): the field factor; 0 at a creature that absorbs this level
        return factor <= 0 ? 0 : factor * PlanDamageValue(pc, plan, spell, at, target);
    }

    private double PlanDamageValue(Creature pc, PcSlotPlan plan, PlanSpell spell, PlanLevel at, Creature target)
    {
        switch (spell.Delivery)
        {
            case SpellDelivery.Save:
            {
                var ability = spell.SaveAbility ?? V.Abilities.Dex;
                var onSuccess = spell.HalfOnSuccess ? V.OnSuccess.Half : V.OnSuccess.None;
                var fail = SavingThrowFail(target, ability, PlanDc(pc, plan), true);
                var mean = 0.0;
                foreach (var part in at.Parts)
                {
                    mean += part.Mean * Factor(target, part.Type, true);
                }

                var evasion = Evades(target, ability, onSuccess);
                var onFail = evasion ? mean / 2 : mean;
                var onSave = spell.HalfOnSuccess && !evasion ? mean / 2 : 0;
                return at.Count * ((fail * onFail) + ((1 - fail) * onSave));
            }

            case SpellDelivery.Attack:
            {
                var (hit, crit) = PlanOdds(pc, plan, target);
                var normal = 0.0;
                var critical = 0.0;
                foreach (var part in at.Parts)
                {
                    var factor = Factor(target, part.Type, true);
                    normal += part.Mean * factor;
                    critical += ((2 * part.DiceMean) + part.Flat) * factor;
                }

                return at.Count * (((hit - crit) * normal) + (crit * critical));
            }

            default:
            {
                var mean = 0.0;
                foreach (var part in at.Parts)
                {
                    mean += part.Mean * Factor(target, part.Type, true);
                }

                return at.Count * mean;
            }
        }
    }

    /// <summary>The spell attack's hit and crit chances against a creature, for ranking only (a ranged spell attack, no Advantage source).</summary>
    private (double Hit, double Crit) PlanOdds(Creature pc, PcSlotPlan plan, Creature target)
    {
        var mode = AttackMode(pc, target, false, false, false, out var autoCrit, consume: false);
        return Odds(plan.SpellAttack - ExhaustionPenalty(pc), ArmorClass(target), 20, mode, false, false, null, 0, autoCrit);
    }

    /// <summary>
    /// The value of a damage spell at a level: against <paramref name="single"/> for a one-creature spell (with none, the up
    /// enemy it could reach that gives the most), else the area's mean capped share over the standing enemies times the
    /// creatures it catches (as <c>SaveEffectValue</c> counts an area).
    /// </summary>
    private double PlanOptionValue(Creature pc, PcSlotPlan plan, int spellIndex, int level, Creature? single)
    {
        var spell = plan.Plan.Spells[spellIndex];
        var at = plan.Levels[spellIndex][level]!;
        if (SingleTarget(spell, at))
        {
            if (single is not null)
            {
                return Capped(single, PlanTargetValue(pc, plan, spell, at, single, level));
            }

            var best = 0.0;
            foreach (var c in _c)
            {
                if (c.Up && Attackable(pc, c))
                {
                    best = Math.Max(best, Capped(c, PlanTargetValue(pc, plan, spell, at, c, level)));
                }
            }

            return best;
        }

        var count = 0;
        var total = 0.0;
        foreach (var c in _c)
        {
            if (c.Side == pc.Side || !c.Up)
            {
                continue;
            }

            count++;
            total += Capped(c, PlanTargetValue(pc, plan, spell, at, c, level));
        }

        if (count == 0)
        {
            return 0;
        }

        return total / count * Math.Min(at.Targets, _setup.Dummy ? Math.Min(at.Targets, _setup.MainDummies) : count);
    }

    /// <summary>
    /// The best castable (damage spell, slot level) with a value above 0: every level from BaseLevel to MaxLevel with a slot
    /// the reserve allows (or the spell's own arcanum pool, at its base level), the spells-per-turn rule permitting. Ties
    /// within <see cref="TieTolerance"/>: no slot first, then the lower level, then table order. Spell −1: none.
    /// </summary>
    private (int Spell, int Level, double Value, int Rank) BestPlanOption(Creature pc, PcSlotState slots, Creature? single, bool allowSlot)
    {
        var plan = slots.Plan;
        var best = (Spell: -1, Level: 0, Value: 0.0, Rank: int.MaxValue);
        foreach (var i in plan.DamageSpells)
        {
            var spell = plan.Plan.Spells[i];
            var own = plan.SpellPool[i];
            for (var level = Math.Max(1, spell.BaseLevel); level <= Math.Min(9, spell.MaxLevel); level++)
            {
                int rank;
                if (spell.Pool is not null)
                {
                    if (own < 0 || level != spell.BaseLevel || pc.PoolLeft[own] <= 0 || (plan.SpellPoolExpends[i] && !allowSlot) ||
                        !SpellAllowed(pc, spell, plan.SpellPoolExpends[i]))
                    {
                        continue;
                    }

                    rank = plan.SpellPoolExpends[i] ? level : 0;
                }
                else
                {
                    if (!allowSlot || !SlotAllowed(pc, level, SpellUse.Damage) || !SpellAllowed(pc, spell, expendsSlot: true))
                    {
                        continue;
                    }

                    rank = level;
                }

                var value = PlanOptionValue(pc, plan, i, level, single);
                if (value > 0 && Better(value, rank, best.Value, best.Rank))
                {
                    best = (i, level, value, rank);
                }
            }
        }

        return best;
    }

    /// <summary>The S1.2 order: a higher value beyond <see cref="TieTolerance"/>, else on a tie the lower rank (0: no slot; else the slot level).</summary>
    private static bool Better(double value, int rank, double bestValue, int bestRank) =>
        value > bestValue + TieTolerance || (Math.Abs(value - bestValue) <= TieTolerance && rank < bestRank);

    /// <summary>
    /// Casts a damage spell at a level (S1.2): pays the slot (or its arcanum), rolls the damage once for a save spell's
    /// targets (the area as <c>PickArea</c> picks it; one creature: the turn's target), rolls each ray of a spell attack
    /// with the spell attack bonus, and sends every Magic Missile dart at the one target.
    /// </summary>
    /// <param name="value">The policy's value of the cast (the gate's <see cref="SpellCastInfo.Value"/>, for A4's counter policy).</param>
    private void CastPlanSpell(Creature pc, PcTurnContext ctx, int spellIndex, int level, double value = 0)
    {
        var slots = pc.SlotState!;
        var plan = slots.Plan;
        var spell = plan.Plan.Spells[spellIndex];
        var at = plan.Levels[spellIndex][level]!;
        var targets = _saveTargets;
        targets.Clear();
        if (SingleTarget(spell, at))
        {
            var target = ctx.Target is { } t && (Attackable(pc, t) || (_setup.Dummy && !t.Dead)) && MagicReaches(pc, t) // Stage 2 hook (ANTI): not into a full field
                ? t
                : PickTarget(pc, false, magical: _fields is not null);
            if (target is null)
            {
                return;
            }

            targets.Add(target);
        }
        else
        {
            PickArea(pc, at.Targets, targets);
            if (targets.Count == 0)
            {
                return;
            }
        }

        var own = plan.SpellPool[spellIndex];
        if (own >= 0)
        {
            SpendPool(pc, own);
        }
        else
        {
            SpendPool(pc, plan.SlotPool[level]);
        }

        slots.CastLevel[spellIndex] = level;
        SpellCast(pc, spell, expendedSlot: own < 0 || plan.SpellPoolExpends[spellIndex]);
        var how = own >= 0 ? "Mystic Arcanum" : $"{Ordinal(level)}-level slot";
        if (GateNeeded(pc) && // Stage 2 hook (ANTI): the gate (a field, or a counterspeller against it: A4); the slot and the action stay spent
            GateSpell(pc, targets, PlanCast(pc, spellIndex, level, SpellCastKind.Damage, value, own < 0 || plan.SpellPoolExpends[spellIndex]) with { AttackRoll = spell.Delivery == SpellDelivery.Attack }) == SpellGate.Fails)
        {
            _log?.Line($"  casts {spell.Label} ({how}): no effect");
            return;
        }

        switch (spell.Delivery)
        {
            case SpellDelivery.Save:
            {
                var ability = spell.SaveAbility ?? V.Abilities.Dex;
                var dc = PlanDc(pc, plan);
                var rolled = _aoe;
                Array.Clear(rolled);
                foreach (var part in at.Parts)
                {
                    rolled[part.Type] += RollTerms(part.Dice, 1, null, false) + part.Flat;
                }

                if (_log is not null)
                {
                    _log.Line($"  casts {spell.Label} ({how}, DC {dc} {ability}) on {string.Join(", ", targets.Select(t => t.Label))}: rolls {rolled.Sum()}");
                }

                var onSuccess = spell.HalfOnSuccess ? V.OnSuccess.Half : V.OnSuccess.None;
                foreach (var target in targets)
                {
                    ResolveSave(pc, target, ability, dc, onSuccess, true, rolled, null, 0, spell.Label);
                }

                break;
            }

            case SpellDelivery.Attack:
            {
                if (_log is not null)
                {
                    _log.Line($"  casts {spell.Label} ({how})");
                }

                for (var ray = 0; ray < at.Count && targets[0].Up; ray++)
                {
                    PlanSpellAttack(pc, plan, spell, at, targets[0]);
                }

                break;
            }

            default:
            {
                var target = targets[0];
                if (_log is not null)
                {
                    _log.Line($"  casts {spell.Label} ({how}, {at.Count} darts) at {target.Label}");
                }

                for (var dart = 0; dart < at.Count && !target.Dead; dart++)
                {
                    Array.Clear(_hit);
                    foreach (var part in at.Parts)
                    {
                        _hit[part.Type] += RollTerms(part.Dice, 1, null, false) + part.Flat;
                    }

                    ApplyDamage(pc, target, _hit, true, false, false, false, false);
                }

                break;
            }
        }

        CheckOver();
    }

    /// <summary>One spell attack roll of a plan spell: the d20 as a build's attack rolls it (conditions, the attack hooks, a monster's parry), the dice doubled on a crit.</summary>
    private void PlanSpellAttack(Creature pc, PcSlotPlan plan, PlanSpell spell, PlanLevel at, Creature target)
    {
        var mode = AttackMode(pc, target, false, false, false, out var autoCrit);
        var bonus = plan.SpellAttack - ExhaustionPenalty(pc) +
                    MartialAttackBonus(pc, target) + // Stage 2 hook (MARTIAL): Sundering Blow
                    AllyAttackBonus(pc); // Stage 2 hook (ALLY): Bless
        var face = RollD20(mode, false, false, out var faces);
        var ac = ArmorClass(target);
        var critFace = face >= 20;
        if (!critFace && face != 1 && face + bonus < ac)
        {
            bonus += AllyRescueAttack(pc, face + bonus, ac); // Stage 2 hook (ALLY): Bardic Inspiration on a miss
        }

        var hit = critFace || (face != 1 && face + bonus >= ac);
        if (hit && !critFace && Parried(target, false, face + bonus, ac))
        {
            hit = false;
        }

        var crit = hit && (critFace || autoCrit);
        if (_log is not null)
        {
            _log.Line($"  {spell.Label} (spell attack) vs {target.Label}: d20 {faces}{Signed(bonus)} = {face + bonus} vs AC {ac} → {(crit ? "critical hit" : hit ? "hit" : "miss")}");
        }

        if (!hit)
        {
            return;
        }

        Array.Clear(_hit);
        foreach (var part in at.Parts)
        {
            _hit[part.Type] += RollTerms(part.Dice, crit ? 2 : 1, null, false) + part.Flat;
        }

        DeflectHit(target, pc, _hit, true, false); // Stage 3 hook (DEFLECT): a monk's Deflect Energy reduces the hit (a spell attack is ranged, not a weapon)
        ApplyDamage(pc, target, _hit, true, false, false, crit,
                    UncannyDodge(target, pc)); // Stage 2 hook (MARTIAL): Uncanny Dodge halves the hit
    }
}
