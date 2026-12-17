namespace DndMcp.Domain.Simulation.Archetypes;

/// <summary>
/// The closed-form mean of one cast of a <see cref="PlanSpell"/> at a slot level (Stage 2, lane SPELLS). Pure: it draws no
/// die and reads no fight state, so a policy can weigh slot levels with it and a test can compare it with
/// <c>DprEngine</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Save spells.</b> A target fails when d20 + its save bonus is below the DC (a 1 or a 20 is nothing special on a save).
/// A failed save takes the rolled total, a success takes half of it rounded down, or nothing when
/// <see cref="PlanSpell.HalfOnSuccess"/> is false. The halving is done on the whole number of each roll (E[floor(x / 2)]),
/// never as half the mean, exactly as <c>DamageAdjustment</c> does.
/// </para>
/// <para>
/// <b>Attacks.</b> d20 + the attack bonus against the AC; a 20 always hits and doubles the dice, a 1 always misses
/// (the same reading as <c>DprEngine</c>'s <c>HitChance</c> and <c>CritChance</c>).
/// </para>
/// <para>
/// <b>Auto-hit darts</b> (Magic Missile): every dart hits, and one cast's darts are all counted at one target in
/// <see cref="MeanPerTarget"/>; <see cref="MeanCast"/> counts them once however they are spread.
/// </para>
/// <para>
/// <b>Types.</b> The factor maps a damage type to what the target takes of it (0, 0.5, 1 or 2, like
/// <c>Fight.Factor</c>) and multiplies that part's mean after the save; null means 1 for every type. It is a ranking
/// estimate: the engine floors each halving, this multiplies, and they agree when every factor is 1.
/// </para>
/// </remarks>
internal static class PlanSpellMath
{
    /// <summary>
    /// The dice of one damage part at a slot level: the base dice plus the upcast dice for each step the slot allows (the
    /// slot capped at <see cref="PlanSpell.UpcastCap"/>, one step per <see cref="PlanSpell.UpcastEvery"/> levels).
    /// </summary>
    public static (int Count, int Sides, int Flat) Dice(PlanSpell spell, SpellDamage part, int slotLevel)
    {
        var (count, sides, flat) = Parse(part.Dice);
        if (part.UpcastDice is { } up)
        {
            var (upCount, upSides, upFlat) = Parse(up);
            if (upSides != sides || upFlat != 0)
            {
                throw new InvalidOperationException($"{spell.Label}: upcast dice {up} do not add to {part.Dice}.");
            }

            count += upCount * UpcastSteps(spell, slotLevel);
        }

        return (count, sides, flat);
    }

    /// <summary>How many upcast steps a slot level gives (0 at or below the base level).</summary>
    public static int UpcastSteps(PlanSpell spell, int slotLevel) =>
        Math.Max(0, (Math.Min(slotLevel, spell.UpcastCap) - spell.BaseLevel) / Math.Max(1, spell.UpcastEvery));

    /// <summary>Creatures one cast can reach at a slot level: <see cref="PlanSpell.Targets"/> plus one set of extras per level above the base.</summary>
    public static int Targets(PlanSpell spell, int slotLevel) =>
        spell.Targets + (spell.UpcastTargets * Math.Max(0, slotLevel - spell.BaseLevel));

    /// <summary>Darts, rays or attacks one cast makes at a slot level.</summary>
    public static int Count(PlanSpell spell, int slotLevel) =>
        spell.Count + (spell.UpcastCount * Math.Max(0, slotLevel - spell.BaseLevel));

    /// <summary>The chance a target fails a save with this bonus against this DC.</summary>
    public static double FailChance(int dc, int saveBonus) => Math.Clamp((dc - saveBonus - 1) / 20.0, 0, 1);

    /// <summary>
    /// The chance an attack hits (a natural 20 always, a natural 1 never) and the chance it crits.
    /// </summary>
    public static (double Hit, double Crit) AttackChances(int attackBonus, int armorClass) =>
        (Math.Clamp((21 - (armorClass - attackBonus)) / 20.0, 0.05, 0.95), 0.05);

    /// <summary>
    /// The mean damage of one cast at a slot level to ONE target (all of a Magic Missile's darts at that target; every
    /// part of a two-type spell). Zero for a spell with no damage (Shield).
    /// </summary>
    /// <param name="dc">The caster's spell save DC (save spells).</param>
    /// <param name="attackBonus">The caster's spell attack bonus (attack spells).</param>
    /// <param name="armorClass">The target's AC (attack spells).</param>
    /// <param name="saveBonus">The target's bonus on the save the spell asks for.</param>
    /// <param name="factor">What the target takes of a damage type (0, 0.5, 1, 2), or null for 1.</param>
    public static double MeanPerTarget(PlanSpell spell, int slotLevel, int dc, int attackBonus, int armorClass, int saveBonus, Func<string, double>? factor = null)
    {
        var total = 0.0;
        foreach (var part in spell.Damage)
        {
            var (count, sides, flat) = Dice(spell, part, slotLevel);
            var f = factor?.Invoke(part.Type) ?? 1;
            switch (spell.Delivery)
            {
                case SpellDelivery.Save:
                    var fail = FailChance(dc, saveBonus);
                    var onSuccess = spell.HalfOnSuccess ? MeanHalf(count, sides, flat) : 0;
                    total += f * ((fail * Mean(count, sides, flat)) + ((1 - fail) * onSuccess));
                    break;
                case SpellDelivery.Attack:
                {
                    var (hit, crit) = AttackChances(attackBonus, armorClass);
                    var mean = Mean(count, sides, flat);
                    total += f * Count(spell, slotLevel) * ((hit * mean) + (crit * count * (sides + 1) / 2.0));
                    break;
                }

                default:
                    total += f * Count(spell, slotLevel) * Mean(count, sides, flat);
                    break;
            }
        }

        return total;
    }

    /// <summary>
    /// The mean damage of one cast at a slot level against <paramref name="enemies"/> creatures like the target: the
    /// per-target mean times the creatures reached (at most <see cref="Targets"/>). Auto-hit darts count once, however
    /// many creatures they are spread over.
    /// </summary>
    public static double MeanCast(PlanSpell spell, int slotLevel, int enemies, int dc, int attackBonus, int armorClass, int saveBonus, Func<string, double>? factor = null)
    {
        if (enemies < 1)
        {
            return 0;
        }

        var each = MeanPerTarget(spell, slotLevel, dc, attackBonus, armorClass, saveBonus, factor);
        return spell.Delivery == SpellDelivery.AutoHit ? each : each * Math.Min(enemies, Targets(spell, slotLevel));
    }

    /// <summary>E[x] of count d sides + flat.</summary>
    public static double Mean(int count, int sides, int flat) => (count * (sides + 1) / 2.0) + flat;

    /// <summary>E[floor(x / 2)] of count d sides + flat, from the exact distribution of x.</summary>
    public static double MeanHalf(int count, int sides, int flat)
    {
        var pmf = new double[(count * sides) + 1];
        pmf[0] = 1;
        for (var i = 0; i < count; i++)
        {
            var next = new double[pmf.Length];
            for (var v = 0; v <= i * sides; v++)
            {
                if (pmf[v] == 0)
                {
                    continue;
                }

                for (var face = 1; face <= sides; face++)
                {
                    next[v + face] += pmf[v] / sides;
                }
            }

            pmf = next;
        }

        var mean = 0.0;
        for (var v = 0; v < pmf.Length; v++)
        {
            var x = v + flat;
            mean += pmf[v] * (x >= 0 ? x / 2 : -((-x + 1) / 2));
        }

        return mean;
    }

    /// <summary>"8d6", "10d6+40", "1d4+1" or "3d6" to (count, sides, flat).</summary>
    internal static (int Count, int Sides, int Flat) Parse(string dice)
    {
        var plus = dice.IndexOf('+');
        var flat = plus >= 0 ? int.Parse(dice[(plus + 1)..], System.Globalization.CultureInfo.InvariantCulture) : 0;
        var term = plus >= 0 ? dice[..plus] : dice;
        var d = term.IndexOf('d');
        if (d <= 0)
        {
            throw new FormatException($"Not a dice term: {dice}");
        }

        return (
            int.Parse(term[..d], System.Globalization.CultureInfo.InvariantCulture),
            int.Parse(term[(d + 1)..], System.Globalization.CultureInfo.InvariantCulture),
            flat);
    }
}
