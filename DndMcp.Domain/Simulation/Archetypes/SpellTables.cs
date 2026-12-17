using K = DndMcp.Domain.Simulation.StatBlockValues;

namespace DndMcp.Domain.Simulation.Archetypes;

/// <summary>
/// The damage spells and Shield a caster archetype knows at a level, as <see cref="PlanSpell"/>s in table order (the
/// order ties fall back to). Lane SPELLS (Stage 2, wave 1); <see cref="SlotPlans.For"/> reads it. Nothing is wired yet.
/// </summary>
/// <remarks>
/// <para>
/// <b>What is in it.</b> Damage options and Shield only: no setups, heals or riders (WIRE marks those), no concentration
/// spell that deals damage (Moonbeam, Call Lightning, Spirit Guardians: they are setups), and no Harm (its "can't
/// reduce the target's hit points below 1" cannot be said, and leaving it out understates).
/// </para>
/// <para>
/// <b>Known from.</b> A spell is known from the character level at which its BaseLevel slot first appears: for the
/// full casters slot level n appears at character level 2n - 1; a warlock's Pact Magic slots are all one level
/// (1 at levels 1-2, 2 at 3-4, 3 at 5-6, 4 at 7-8, 5 from 9); Mystic Arcanum gives one 6th, 7th and 8th level spell
/// at warlock levels 11, 13 and 15 (<c>5e-SRD-Levels.json</c>, both editions). A spell never appears above the highest
/// slot its caster has.
/// </para>
/// <para>
/// <b>Where the numbers are from.</b> Every dice, save, area and upcast value below is written out once, here. The data
/// tests (<c>SpellTablesTests</c>) re-read <c>content/</c> and fail on any difference: a 2014 value is the record's
/// field with <c>overrides/spells.2014.json</c> applied; a 2024 spell in <c>overrides/spells.2024.json</c> takes its whole
/// profile from the override; the ten 2024 spells missing from the overrides (or whose records drop dice) are written
/// from the record's own description, quoted beside each one.
/// </para>
/// <para>
/// <b>Magic Missile</b> is the one spell whose <see cref="PlanSpell.Targets"/> is not "creatures hit by each cast": its
/// darts (<see cref="PlanSpell.Count"/>, plus <see cref="PlanSpell.UpcastCount"/> per level) may be spread over up to
/// <see cref="PlanSpell.Targets"/> creatures, and the cast's total damage is the same however they are spread. Use
/// <see cref="PlanSpellMath.MeanCast"/>, which counts it once.
/// </para>
/// </remarks>
internal static class SpellTables
{
    private const string E2014 = "2014";
    private const string E2024 = "2024";

    /// <summary>The spells of <paramref name="archetype"/> (canonical name) at <paramref name="level"/> in <paramref name="edition"/>; empty for none.</summary>
    public static IReadOnlyList<PlanSpell> For(string archetype, int level, string edition)
    {
        if (level < 1 || (edition != E2014 && edition != E2024) || !Classes.TryGetValue(archetype, out var table))
        {
            return [];
        }

        level = Math.Min(level, 20);
        var maxSlot = MaxSlotLevel(archetype, level);
        var known = new List<PlanSpell>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in table.Rows)
        {
            if (row.Edition is not null && row.Edition != edition)
            {
                continue;
            }

            if (Of(row.Index, edition) is { } spell && spell.BaseLevel <= maxSlot && level >= row.FromLevel && seen.Add(row.Index))
            {
                known.Add(spell);
            }
        }

        if (archetype == "bard" && level >= 10)
        {
            foreach (var index in MagicalSecrets(level, edition))
            {
                if (Of(index, edition) is { } spell && spell.BaseLevel <= maxSlot && seen.Add(index))
                {
                    known.Add(spell);
                }
            }
        }

        var arcanumLevel = ArcanumLevel(archetype, level);
        foreach (var (index, slot, onlyEdition) in table.Arcanum)
        {
            if (slot <= arcanumLevel && (onlyEdition is null || onlyEdition == edition) && Of(index, edition) is { } spell)
            {
                known.Add(spell with { Pool = $"arcanum:{slot}", MaxLevel = slot });
            }
        }

        // Stable by slot level: within one level the table's own order stands, so equal values break the same way every run.
        return known.Select((s, i) => (s, i)).OrderBy(p => p.s.BaseLevel).ThenBy(p => p.i).Select(p => p.s).ToArray();
    }

    /// <summary>The highest slot level the archetype has at the level (a warlock's Pact Magic slot level), 0 for a non-caster.</summary>
    internal static int MaxSlotLevel(string archetype, int level) => archetype switch
    {
        "wizard" or "sorcerer" or "cleric" or "druid" or "bard" => Math.Clamp((level + 1) / 2, 0, 9),
        "warlock" => Math.Clamp((level + 1) / 2, 0, 5),
        _ => 0,
    };

    /// <summary>A warlock's highest Mystic Arcanum level at the level: 6 at 11, 7 at 13, 8 at 15 (9 at 17, unused), else 0.</summary>
    internal static int ArcanumLevel(string archetype, int level) =>
        archetype != "warlock" ? 0 : level >= 17 ? 9 : level >= 15 ? 8 : level >= 13 ? 7 : level >= 11 ? 6 : 0;

    /// <summary>
    /// One spell by its record index ("fireball") in an edition, or null when the edition has no such spell or the tables
    /// leave it out. For the data tests.
    /// </summary>
    internal static PlanSpell? Of(string index, string edition) =>
        (edition == E2014 ? Cache2014 : Cache2024).GetValueOrDefault(index);

    /// <summary>The record indexes of every spell the tables define in an edition.</summary>
    internal static IEnumerable<string> Indexes(string edition) => (edition == E2014 ? Cache2014 : Cache2024).Keys;

    private sealed record Row(string Index, string? Edition = null, int FromLevel = 1);

    private sealed record ClassTable(IReadOnlyList<Row> Rows, IReadOnlyList<(string Index, int Slot, string? Edition)> Arcanum);

    private static ClassTable Table(params Row[] rows) => new(rows, []);

    private static Row R(string index, string? edition = null) => new(index, edition);

    // Each class's rows are in table order. 2014 and 2024 rows share one list; a row with an edition applies only there.
    private static readonly Dictionary<string, ClassTable> Classes = new(StringComparer.Ordinal)
    {
        ["wizard"] = Table(
            R("burning-hands"), R("thunderwave"), R("magic-missile"), R("shield"),
            R("shatter"),
            R("fireball"), R("lightning-bolt"),
            R("blight"),
            R("cone-of-cold"),
            R("chain-lightning"), R("disintegrate"), R("freezing-sphere", E2014), R("circle-of-death", E2024),
            R("finger-of-death"),
            R("sunburst"), R("befuddlement", E2024),
            R("meteor-swarm")),
        // The wizard's table, but 2014 has Circle of Death where the wizard has Freezing Sphere (Freezing Sphere is on the
        // 2014 wizard list only), 2024 has both (both are on the 2024 sorcerer list), Fire Storm at 7th, and no
        // Befuddlement (not on the 2024 sorcerer list).
        ["sorcerer"] = Table(
            R("burning-hands"), R("thunderwave"), R("magic-missile"), R("shield"),
            R("shatter"),
            R("fireball"), R("lightning-bolt"),
            R("blight"),
            R("cone-of-cold"),
            R("chain-lightning"), R("disintegrate"), R("circle-of-death"), R("freezing-sphere", E2024),
            R("finger-of-death"), R("fire-storm"),
            R("sunburst"),
            R("meteor-swarm")),
        // 2014 Shatter at Pact Magic 2nd (it is on the 2014 warlock list, not the 2024 one); Blight from 4th; arcanum below.
        ["warlock"] = new ClassTable(
            [R("shatter", E2014), R("blight")],
            [("circle-of-death", 6, null), ("finger-of-death", 7, null), ("befuddlement", 8, E2024)]),
        ["cleric"] = Table(
            R("guiding-bolt"), R("inflict-wounds"),
            R("flame-strike"),
            R("fire-storm"),
            R("sunburst", E2024)),
        ["druid"] = Table(
            R("thunderwave"),
            R("blight"), R("ice-storm"),
            R("cone-of-cold", E2024),
            R("fire-storm"),
            R("sunburst"), R("befuddlement", E2024)),
        ["bard"] = Table(
            R("thunderwave"), R("dissonant-whispers", E2024),
            R("shatter"),
            R("befuddlement", E2024)),
        ["paladin"] = Table(),
        ["ranger"] = Table(),
    };

    /// <summary>
    /// A bard's Magical Secrets from level 10. 2014: Fireball and Cone of Cold at 10, Disintegrate and Finger of Death at
    /// 14, Meteor Swarm and Sunburst at 18. 2024: from 10, every damage option of the 2024 wizard's table the bard can cast.
    /// </summary>
    private static IEnumerable<string> MagicalSecrets(int level, string edition)
    {
        if (edition == E2024)
        {
            return Classes["wizard"].Rows.Where(r => (r.Edition is null or E2024) && r.Index != "shield").Select(r => r.Index);
        }

        return new (int From, string Index)[]
            {
                (10, "fireball"), (10, "cone-of-cold"), (14, "disintegrate"), (14, "finger-of-death"), (18, "meteor-swarm"), (18, "sunburst"),
            }
            .Where(s => level >= s.From)
            .Select(s => s.Index);
    }

    // Declared before the caches: static fields initialise in source order.
    private static readonly string[] AllIndexes =
    [
        "burning-hands", "thunderwave", "magic-missile", "shield", "dissonant-whispers", "guiding-bolt", "inflict-wounds",
        "shatter", "fireball", "lightning-bolt", "blight", "ice-storm", "cone-of-cold", "flame-strike",
        "chain-lightning", "disintegrate", "freezing-sphere", "circle-of-death", "finger-of-death", "fire-storm",
        "sunburst", "befuddlement", "meteor-swarm",
    ];

    private static readonly IReadOnlyDictionary<string, PlanSpell> Cache2014 = Build(E2014);

    private static readonly IReadOnlyDictionary<string, PlanSpell> Cache2024 = Build(E2024);

    private static Dictionary<string, PlanSpell> Build(string edition)
    {
        var all = new Dictionary<string, PlanSpell>(StringComparer.Ordinal);
        foreach (var index in AllIndexes)
        {
            if (Define(index, edition) is { } spell)
            {
                all[index] = spell;
            }
        }

        return all;
    }


    private static int Area(string shape, int size) => CombatantCompiler.AreaCount(new AreaSpec(shape, size));

    private static SpellDamage D(string dice, string type, string? upcast = null) => new(dice, type, upcast);

    private static PlanSpell Save(string label, int level, string ability, int targets, bool half, params SpellDamage[] parts) => new()
    {
        Label = label,
        Use = SpellUse.Damage,
        BaseLevel = level,
        Delivery = SpellDelivery.Save,
        SaveAbility = ability,
        HalfOnSuccess = half,
        Targets = targets,
        Damage = parts,
    };

    private static PlanSpell Attack(string label, int level, params SpellDamage[] parts) => new()
    {
        Label = label,
        Use = SpellUse.Damage,
        BaseLevel = level,
        Delivery = SpellDelivery.Attack,
        HalfOnSuccess = false,
        Damage = parts,
    };

    /// <summary>
    /// One spell's profile in one edition, or null when the edition has no such spell. 2014: the record plus
    /// <c>overrides/spells.2014.json</c>. 2024: the override where there is one, else the record and the description
    /// words quoted at each hard-coded value.
    /// </summary>
    private static PlanSpell? Define(string index, string edition)
    {
        var y24 = edition == E2024;
        switch (index)
        {
            case "magic-missile":
                // Both editions' override: three auto-hitting darts of 1d4+1 force, targets 3, upcast_targets 1.
                // 2014 desc: "creates three darts"; 2024: "three glowing darts ... A dart deals 1d4 + 1 Force damage";
                // "one more dart for each slot level above 1st".
                return new PlanSpell
                {
                    Label = "Magic Missile", Use = SpellUse.Damage, BaseLevel = 1, Delivery = SpellDelivery.AutoHit, HalfOnSuccess = false,
                    Damage = [D("1d4+1", "force")], Count = 3, UpcastCount = 1, Targets = 3, UpcastTargets = 1,
                };
            case "shield":
                return new PlanSpell
                {
                    Label = "Shield", Use = SpellUse.Shield, BaseLevel = 1, CastingTime = CastTime.Reaction, Delivery = SpellDelivery.AutoHit,
                    HalfOnSuccess = false, AcBonus = 5,
                };
            case "burning-hands":
                // 2024 record has dice and upcast (3d6, +1d6); save and area hard-coded from its description: "A thin sheet of
                // flames shoots forth from you. Each creature in a 15-foot Cone makes a Dexterity saving throw, taking 3d6 Fire
                // damage on a failed save or half as much damage on a successful one."
                return Save("Burning Hands", 1, "dex", Area(K.Shapes.Cone, 15), true, D("3d6", "fire", "1d6"));
            case "thunderwave":
                return Save("Thunderwave", 1, "con", Area(K.Shapes.Cube, 15), true, D("2d8", "thunder", "1d8"));
            case "dissonant-whispers":
                // 2024 only (not in the 2014 SRD). Record: 3d6 psychic, +1d6. Description: "The target makes a Wisdom saving
                // throw. On a failed save, it takes 3d6 Psychic damage ... On a successful save, the target takes half as much
                // damage only."
                return y24 ? Save("Dissonant Whispers", 1, "wis", 1, true, D("3d6", "psychic", "1d6")) : null;
            case "guiding-bolt":
                // The advantage it gives the next attack against the target is not modelled (the override says so too).
                return Attack("Guiding Bolt", 1, D("4d6", "radiant", "1d6"));
            case "inflict-wounds":
                return y24
                    ? Save("Inflict Wounds", 1, "con", 1, true, D("2d10", "necrotic", "1d10"))
                    : Attack("Inflict Wounds", 1, D("3d10", "necrotic", "1d10"));
            case "shatter":
                return Save("Shatter", 2, "con", Area(K.Shapes.Sphere, 10), true, D("3d8", "thunder", "1d8"));
            case "fireball":
                return Save("Fireball", 3, "dex", Area(K.Shapes.Sphere, 20), true, D("8d6", "fire", "1d6"));
            case "lightning-bolt":
                return Save("Lightning Bolt", 3, "dex", Area(K.Shapes.Line, 100), true, D("8d6", "lightning", "1d6"));
            case "blight":
                // 2024 record: 8d8 necrotic, +1d8. Description: "makes a Constitution saving throw, taking 8d8 Necrotic damage
                // on a failed save or half as much damage on a successful one."
                return Save("Blight", 4, "con", 1, true, D("8d8", "necrotic", "1d8"));
            case "ice-storm":
                // The upcast adds to the bludgeoning part only, in both editions.
                return y24
                    ? Save("Ice Storm", 4, "dex", Area(K.Shapes.Cylinder, 20), true, D("2d10", "bludgeoning", "1d10"), D("4d6", "cold"))
                    : Save("Ice Storm", 4, "dex", Area(K.Shapes.Cylinder, 20), true, D("2d8", "bludgeoning", "1d8"), D("4d6", "cold"));
            case "cone-of-cold":
                return Save("Cone of Cold", 5, "con", Area(K.Shapes.Cone, 60), true, D("8d8", "cold", "1d8"));
            case "flame-strike":
                // The record's 40-foot cylinder is its height: the area is a 10-foot radius. 2014 upcast: "the fire damage or
                // the radiant damage (your choice) increases by 1d6", taken as radiant; 2024: both increase by 1d6.
                return y24
                    ? Save("Flame Strike", 5, "dex", Area(K.Shapes.Cylinder, 10), true, D("5d6", "fire", "1d6"), D("5d6", "radiant", "1d6"))
                    : Save("Flame Strike", 5, "dex", Area(K.Shapes.Cylinder, 10), true, D("4d6", "fire"), D("4d6", "radiant", "1d6"));
            case "chain-lightning":
                return Save("Chain Lightning", 6, "dex", 4, true, D("10d8", "lightning")) with { UpcastTargets = 1 };
            case "disintegrate":
                // 2024 record has damage: {} (dice only in the description): "On a failed save, the target takes 10d6 + 40 Force
                // damage." Nothing on a success; upcast "The damage increases by 3d6 for each spell slot level above 6."
                return Save("Disintegrate", 6, "dex", 1, false, D("10d6+40", "force", "3d6"));
            case "freezing-sphere":
                // 2014 wizard only and 2024 sorcerer and wizard. 2024 desc: "explodes in a 60-foot-radius Sphere. Each creature in
                // that area makes a Constitution saving throw, taking 10d6 Cold damage on failed save or half as much".
                return Save("Freezing Sphere", 6, "con", Area(K.Shapes.Sphere, 60), true, D("10d6", "cold", "1d6"));
            case "circle-of-death":
                // 2024 desc: "60-foot-radius Sphere ... Constitution saving throw, taking 8d8 Necrotic damage on a failed save or
                // half as much"; upcast "2d8 for each spell slot level above 6". 2014: 8d6, +2d6.
                return y24
                    ? Save("Circle of Death", 6, "con", Area(K.Shapes.Sphere, 60), true, D("8d8", "necrotic", "2d8"))
                    : Save("Circle of Death", 6, "con", Area(K.Shapes.Sphere, 60), true, D("8d6", "necrotic", "2d6"));
            case "finger-of-death":
                // 2024 record has no damage; description: "7d8 + 30 Necrotic damage on a failed save or half as much damage on a
                // successful one"; no Higher-Level clause.
                return Save("Finger of Death", 7, "con", 1, true, D("7d8+30", "necrotic"));
            case "fire-storm":
                // No area anywhere in the data: "up to ten 10-foot Cubes", two creatures per 10-foot cube (the DMG count), so 20.
                // 7d10 fire, Dexterity save, half on a success; no upcast.
                return Save("Fire Storm", 7, "dex", 10 * Area(K.Shapes.Cube, 10), true, D("7d10", "fire"));
            case "sunburst":
                // 2024 desc: "60-foot-radius Sphere ... Constitution saving throw. On a failed save, a creature takes 12d6 Radiant
                // damage ... On a successful save, it takes half as much damage only." 2014 record: cylinder 60 = radius 60.
                return Save("Sunburst", 8, "con", Area(K.Shapes.Sphere, 60), true, D("12d6", "radiant"));
            case "befuddlement":
                // 2024 only. Description: "The target makes an Intelligence saving throw. On a failed save, the target takes 10d12
                // Psychic damage ... On a successful save, the target takes half as much damage only."
                return y24 ? Save("Befuddlement", 8, "int", 1, true, D("10d12", "psychic")) : null;
            case "meteor-swarm":
                // 2024 record lists only the fire part; description: "Each creature in a 40-foot-radius Sphere ... Dexterity saving
                // throw. A creature takes 20d6 Fire damage and 20d6 Bludgeoning damage on a failed save or half as much".
                return Save("Meteor Swarm", 9, "dex", Area(K.Shapes.Sphere, 40), true, D("20d6", "fire"), D("20d6", "bludgeoning"));
            default:
                return null;
        }
    }
}
