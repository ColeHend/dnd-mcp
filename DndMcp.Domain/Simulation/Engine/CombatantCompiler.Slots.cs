using DndMcp.Domain.Features;
using DndMcp.Domain.Simulation.Archetypes;

namespace DndMcp.Domain.Simulation;

internal static partial class CombatantCompiler
{
    /// <summary>
    /// Stage 2 (SLOTS, S1.1): gives an archetype caster its slot pools and <see cref="PcBuild.Slots"/>.
    /// <see cref="FromBuild"/> calls it only when the traits are not empty; a null plan changes nothing.
    ///
    /// <para>
    /// The pools go into <see cref="CombatantTemplate.PoolNames"/> and <see cref="CombatantTemplate.PoolSizes"/> in the
    /// plan's order ("slot:1" … "slot:9", a warlock's "slot:&lt;pact level&gt;", "arcanum:6" … "arcanum:9"), the arrays a
    /// monster's spell slots use, so spending one shows wherever pools are read today. A DSL modifier a mark funds
    /// (<see cref="PlanSpell.Modifier"/>) loses its own <see cref="PcResource"/>: its uses are the pools now, and its slot
    /// index becomes −1 (the resources after it move down one, and every index array is renumbered in place; the arrays
    /// belong to this template alone).
    /// </para>
    /// </summary>
    private static void AttachSlots(CombatantTemplate template, SlotPlan? slots)
    {
        if (slots is null || template.Pc is not { } pc)
        {
            return;
        }

        template.PoolNames = slots.Pools.Select(p => p.Name).ToArray();
        template.PoolSizes = slots.Pools.Select(p => Math.Max(0, p.Size)).ToArray();

        var build = pc.Build;
        var spells = slots.Spells;
        var plan = new PcSlotPlan(slots);
        for (var i = 0; i < slots.Pools.Count; i++)
        {
            var pool = slots.Pools[i];
            if (pool.ExpendsSlot && pool.Level is >= 1 and <= 9 && plan.SlotPool[pool.Level] < 0)
            {
                plan.SlotPool[pool.Level] = i;
            }
        }

        var setupMark = Unmarked(pc.Setups.Length);
        var saveMark = Unmarked(pc.SaveEffects.Length);
        var healMark = Unmarked(pc.Heals.Length);
        var riderMark = Unmarked(pc.Riders.Length);
        var attackMark = Unmarked(pc.Attacks.Length);
        var funded = new bool[pc.Resources.Length];
        var damage = new List<int>();
        for (var i = 0; i < spells.Count; i++)
        {
            var spell = spells[i];
            if (spell.Pool is { } own)
            {
                plan.SpellPool[i] = Array.IndexOf(template.PoolNames, own);
                plan.SpellPoolExpends[i] = plan.SpellPool[i] >= 0 && slots.Pools[plan.SpellPool[i]].ExpendsSlot;
            }

            if (spell.Use == SpellUse.Shield && spell.Modifier is null)
            {
                plan.Shield = plan.Shield < 0 ? i : plan.Shield;
                continue;
            }

            if (spell.Use == SpellUse.Counter && spell.Modifier is null) // lane ANTI A4: a reaction, never an Action option
            {
                plan.Counter = plan.Counter < 0 ? i : plan.Counter;
                continue;
            }

            if (spell.Modifier is not { } name)
            {
                if (spell.Use == SpellUse.Damage)
                {
                    damage.Add(i);
                    plan.Levels[i] = LevelsOf(spell);
                }

                continue;
            }

            plan.Steps[i] = StepOf(spell);
            Mark(setupMark, pc.Setups, s => s.Source.Label == name, i, null, null);
            Mark(saveMark, pc.SaveEffects, s => s.Source.Label == name, i, pc.SaveSlot, funded);
            if (spell.Use == SpellUse.Heal)
            {
                Mark(healMark, pc.Heals, h => h.Source.Label == name, i, pc.HealSlot, funded);
            }

            if (spell.Use == SpellUse.Rider)
            {
                Mark(riderMark, pc.Riders, r => r.Source.Label == name, i, pc.RiderSlot, funded);
            }

            Mark(attackMark, pc.Attacks, a => a.A.Name == name, i, null, null);
        }

        plan.DamageSpells = damage.ToArray();
        plan.SetupMark = setupMark;
        plan.SaveMark = saveMark;
        plan.HealMark = healMark;
        plan.RiderMark = riderMark;
        plan.AttackMark = attackMark;

        var modifier = build.Abilities.Modifier(slots.CastingAbility);
        plan.SpellDc = 8 + build.ProficiencyBonus + modifier + slots.DcBonus;
        plan.SpellAttack = build.ProficiencyBonus + modifier;
        plan.CastingModifier = modifier;
        if (slots.DcBonusWhileActive is { } whileActive)
        {
            plan.DcBonusNumber = NumberOf(build, whileActive.Modifier);
            plan.DcBonusWhile = plan.DcBonusNumber > 0 ? whileActive.Bonus : 0;
        }

        DropFundedResources(pc, funded);
        pc.Slots = plan;
    }

    private static int[] Unmarked(int count) => Enumerable.Repeat(-1, count).ToArray();

    /// <summary>Points each item <paramref name="matches"/> picks at plan spell <paramref name="spell"/>, and flags the resource it had as funded.</summary>
    private static void Mark<T>(int[] marks, T[] items, Func<T, bool> matches, int spell, int[]? slotOf, bool[]? funded)
    {
        for (var k = 0; k < items.Length; k++)
        {
            if (marks[k] >= 0 || !matches(items[k]))
            {
                continue;
            }

            marks[k] = spell;
            if (slotOf is not null && slotOf[k] >= 0)
            {
                funded![slotOf[k]] = true;
            }
        }
    }

    /// <summary>Removes the funded resources and renumbers every slot index array (a funded one becomes −1, no resource).</summary>
    private static void DropFundedResources(PcBuild pc, bool[] funded)
    {
        if (!funded.Contains(true))
        {
            return;
        }

        var renumber = new int[funded.Length];
        var kept = new List<PcResource>();
        for (var r = 0; r < funded.Length; r++)
        {
            renumber[r] = funded[r] ? -1 : kept.Count;
            if (!funded[r])
            {
                kept.Add(pc.Resources[r]);
            }
        }

        foreach (var slots in new[] { pc.RiderSlot, pc.ExtraSlot, pc.SaveSlot, pc.ConditionSlot, pc.HealSlot })
        {
            for (var k = 0; k < slots.Length; k++)
            {
                if (slots[k] >= 0)
                {
                    slots[k] = renumber[slots[k]];
                }
            }
        }

        pc.Resources = kept.ToArray();
    }

    /// <summary>The number of the build's modifier with this label (any kind), 0 when it has none.</summary>
    private static int NumberOf(ResolvedBuild build, string label) =>
        build.SetupCosts.Select(s => s.Source)
            .Concat(build.AdvantageSources.Select(a => a.Source))
            .Concat(build.Riders.Select(r => r.Source))
            .Concat(build.ExtraAttacks.Select(e => e.Source))
            .Concat(build.SaveEffects.Select(s => s.Source))
            .Concat(build.ConditionsOnHit.Select(c => c.Source))
            .Concat(build.PowerAttacks.Select(p => p.Source))
            .Concat(build.DamageRerolls.Select(d => d.Source))
            .Concat(build.Heals.Select(h => h.Source))
            .FirstOrDefault(s => s.Label == label)?.Number ?? 0;

    /// <summary>
    /// A damage spell's dice, targets and darts at every slot level it can use (S1.2): the base dice plus
    /// ⌊(min(L, UpcastCap) − BaseLevel) / UpcastEvery⌋ times each part's upcast dice; Targets + (L − BaseLevel) ×
    /// UpcastTargets creatures; Count + (L − BaseLevel) × UpcastCount darts.
    /// </summary>
    private static PlanLevel?[] LevelsOf(PlanSpell spell)
    {
        var levels = new PlanLevel?[10];
        var parts = spell.Damage.Select(d => (
            Base: DamageFormula.ParseDamage(d.Dice, $"{spell.Label} damage"),
            Up: d.UpcastDice is { } up ? DamageFormula.ParseDamage(up, $"{spell.Label} upcast damage") : null,
            Type: DamageTypes.Of(d.Type))).ToArray();
        for (var level = Math.Max(1, spell.BaseLevel); level <= Math.Min(spell.MaxLevel, 9); level++)
        {
            var steps = UpcastSteps(spell, level);
            var above = level - spell.BaseLevel;
            levels[level] = new PlanLevel
            {
                Parts = parts.Select(p => Scaled(p.Base, p.Up, steps, p.Type)).ToArray(),
                Targets = Math.Max(1, spell.Targets + (above * spell.UpcastTargets)),
                Count = Math.Max(1, spell.Count + (above * spell.UpcastCount)),
            };
        }

        return levels;
    }

    /// <summary>Upcast steps at a slot level: ⌊(min(level, UpcastCap) − BaseLevel) / UpcastEvery⌋, never below 0.</summary>
    internal static int UpcastSteps(PlanSpell spell, int level) =>
        Math.Max(0, (Math.Min(level, spell.UpcastCap) - spell.BaseLevel) / Math.Max(1, spell.UpcastEvery));

    private static RollPart Scaled(DamageFormula dice, DamageFormula? up, int steps, int type)
    {
        if (up is null || steps == 0)
        {
            return new RollPart(dice.Dice, dice.Flat, type);
        }

        var more = Enumerable.Repeat(up.Dice, steps).SelectMany(d => d);
        var sum = DamageFormula.Of(dice.Dice.Concat(more), dice.Flat + (up.Flat * steps));
        return new RollPart(sum.Dice, sum.Flat, type);
    }

    /// <summary>What one upcast step adds to the modifier a mark funds (see <see cref="PcSlotPlan.Steps"/>).</summary>
    private static RollPart? StepOf(PlanSpell spell)
    {
        if (spell.Damage.Count == 0)
        {
            return null;
        }

        var part = spell.Damage[0];
        var dice = part.UpcastDice ?? (spell.Use == SpellUse.Heal ? part.Dice : null);
        if (dice is null)
        {
            return null;
        }

        var formula = DamageFormula.ParseDamage(dice, $"{spell.Label} upcast");
        return new RollPart(formula.Dice, formula.Flat, DamageTypes.Of(part.Type));
    }
}
