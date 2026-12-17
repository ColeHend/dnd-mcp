using System.Globalization;
using DndMcp.Domain.Characters;
using DndMcp.Domain.Features;

namespace DndMcp.Domain.Simulation.Archetypes;

/// <summary>
/// Each caster archetype's <see cref="SlotPlan"/> (Stage 2, S2-D2; lane WIRE X1): its slot pools at a level and the plan
/// spells that spend them. A fight starts with a full day's slots; each turn the caster casts the best-value option, upcast
/// when that pays, and a caster with Shield or a heal keeps one lowest slot for it.
///
/// <para>
/// <b>Pools.</b> From the SRD class table (<see cref="SpellSlotTables"/>, the rows a sheet's slots come from): "slot:1" …
/// "slot:9" for the full casters (wizard, sorcerer, cleric, druid, bard) and the half casters (paladin, ranger, with the
/// edition's level-1 row: none in 2014, two 1st-level slots in 2024); the warlock's Pact Magic as "slot:&lt;pact level&gt;";
/// and Mystic Arcanum as "arcanum:6" … "arcanum:9", one use each that expends no slot, only for a level the plan has a
/// spell for (6 and 7 in both editions, 8 in 2024).
/// </para>
/// <para>
/// <b>Spells.</b> The damage spells and Shield of <see cref="SpellTables.For"/>, then one mark for each levelled spell the
/// definition casts as a DSL modifier or attack (<see cref="PlanSpell.Modifier"/>): setups (Spirit Guardians, Call
/// Lightning, Hex, Hunter's Mark), Spiritual Weapon's first use, the heals and Divine Smite; last, the wizard's, sorcerer's
/// and warlock's Counterspell from level 5 (lane ANTI A4). Every levelled spell an
/// archetype casts is a table spell or a mark, so the per-turn spell rule (2.5) and the pools see every cast. A mark is
/// given only at the levels where its modifier or attack is in the definition.
/// </para>
/// <para>
/// <b>Casting times</b> are each spell's own (<c>5e-SRD-Spells.json</c> <c>casting_time</c>, both editions): Healing Word,
/// Spiritual Weapon, Hex and Hunter's Mark take a Bonus Action, which the 2014 rule reads; Shield a Reaction (in the
/// table); the 2024 Divine Smite a Bonus Action. The 2014 Divine Smite is a feature, not a spell (<c>2014
/// 5e-SRD-Features.json "divine-smite"</c>), with no casting time.
/// </para>
/// </summary>
internal static class SlotPlans
{
    private const string E2014 = "2014";
    private const string E2024 = "2024";

    /// <summary>
    /// The plan of <paramref name="archetype"/> (canonical name) at <paramref name="level"/> in <paramref name="edition"/>,
    /// or null for a class that casts nothing from slots at that level (a non-caster; a paladin or ranger before its first
    /// slot spell).
    /// </summary>
    public static SlotPlan? For(string archetype, int level, string edition)
    {
        if (ClassTable.Find(archetype) is not { IsCaster: true } info || info.Index != archetype ||
            level is < DslLimits.MinLevel or > DslLimits.MaxLevel || edition is not (E2014 or E2024))
        {
            return null;
        }

        var definition = ArchetypeCatalog.Definition(archetype, edition);
        var spells = new List<PlanSpell>(SpellTables.For(archetype, level, edition));
        spells.AddRange(Marks(archetype, level, edition).Where(m => Casts(definition, m.Modifier!, level)));
        if (level >= CounterspellLevel && archetype is "wizard" or "sorcerer" or "warlock")
        {
            spells.Add(Counterspell); // lane ANTI A4: last, so every earlier plan spell keeps its index
        }

        if (spells.Count == 0)
        {
            return null;
        }

        var row = SpellSlotTables.For(info.CasterKind, level, edition);
        var pools = new List<SlotPool>();
        for (var slot = 1; slot <= 9; slot++)
        {
            if (row.At(slot) > 0)
            {
                pools.Add(new SlotPool($"slot:{slot}", slot, row.At(slot), ExpendsSlot: true));
            }
        }

        if (row.Pact is { } pact)
        {
            pools.Add(new SlotPool($"slot:{pact.Level}", pact.Level, pact.Count, ExpendsSlot: true));
        }

        // Mystic Arcanum: one use a day of each level, and no pool for a level the plan casts nothing from.
        foreach (var arcanum in spells.Where(s => s.Pool is not null).Select(s => s.Pool!).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var arcanumLevel = int.Parse(arcanum.AsSpan("arcanum:".Length), NumberStyles.None, CultureInfo.InvariantCulture);
            pools.Add(new SlotPool(arcanum, arcanumLevel, 1, ExpendsSlot: false));
        }

        return new SlotPlan
        {
            Pools = pools,
            Spells = spells,
            CastingAbility = CastingAbility(archetype),
            KeepsReserve = spells.Any(s => s.Use is SpellUse.Shield or SpellUse.Heal),
            // 2024 "sorcerer-innate-sorcery": "The spell save DC of your Sorcerer spells increases by 1" while it is active.
            DcBonusWhileActive = archetype == "sorcerer" && edition == E2024 ? ("Innate Sorcery", 1) : null,
        };
    }

    /// <summary>The class's spellcasting ability (<c>5e-SRD-Classes.json</c> <c>spellcasting.spellcasting_ability</c>).</summary>
    private static string CastingAbility(string archetype) => archetype switch
    {
        "wizard" => DslValues.Abilities.Int,
        "cleric" or "druid" or "ranger" => DslValues.Abilities.Wis,
        _ => DslValues.Abilities.Cha,
    };

    /// <summary>
    /// The marks of an archetype in an edition at a level, before the definition is checked: the plan spells that fund its
    /// DSL modifiers and attacks of the same name. A mark's dice are what each slot level above its base adds (a heal's
    /// mark carries only that part; the DSL modifier rolls the rest).
    /// </summary>
    internal static IReadOnlyList<PlanSpell> Marks(string archetype, int level, string edition)
    {
        var e2024 = edition == E2024;
        return archetype switch
        {
            "cleric" => [SpiritGuardians, e2024 ? SpiritualWeapon with { Concentration = true } : SpiritualWeapon, HealingWord(e2024)],
            "druid" => [CallLightning, CureWounds(e2024)],
            "bard" => [HealingWord(e2024)],
            "warlock" => [Hex],
            "paladin" => [e2024 ? DivineSmite2024 : DivineSmite2014],
            // 2024 "favored-enemy": Hunter's Mark is cast without a slot a number of times a day by the Ranger table's Favored
            // Enemy column (5e-SRD-Levels.json class_specific.favored_enemies: 2/3/4/5/6 at 1/5/9/13/17), then from a slot.
            "ranger" => [e2024 ? HuntersMark with { FreeUses = FavoredEnemies(level) } : HuntersMark],
            _ => [],
        };
    }

    /// <summary>The level from which the wizard, sorcerer and warlock counter (lane ANTI A4: their first 3rd-level slot).</summary>
    internal const int CounterspellLevel = 5;

    // "counterspell" (both editions; classes Sorcerer, Warlock, Wizard): 3rd level, a Reaction. 2014: a spell of the slot's
    // level or lower "fails and has no effect", a higher one needs an ability check against DC 10 + its level; 2024: the
    // caster makes a Constitution save, and on a failure "the spell dissipates with no effect" and a slot it used "isn't
    // expended". Not a damage option and never an Action: the spell gate casts it (Fight.Antimagic.cs).
    internal static readonly PlanSpell Counterspell = new()
    {
        Label = "Counterspell", Use = SpellUse.Counter, BaseLevel = 3, CastingTime = CastTime.Reaction, Choice = SlotChoice.Lowest,
    };

    // The 2024 Ranger table's Favored Enemy count.
    private static int FavoredEnemies(int level) => level switch { >= 17 => 6, >= 13 => 5, >= 9 => 4, >= 5 => 3, _ => 2 };

    // "spirit-guardians" (both editions): Action, Concentration; 3d8 radiant, +1d8 for each slot level above 3rd. The highest
    // slot the reserve allows: its damage grows with the slot and lasts the fight.
    private static readonly PlanSpell SpiritGuardians = new()
    {
        Label = "Spirit Guardians", Modifier = "Spirit Guardians", Use = SpellUse.Setup, BaseLevel = 3, Choice = SlotChoice.Highest,
        Concentration = true, Damage = [new SpellDamage("3d8", "radiant", "1d8")],
    };

    // "call-lightning" (both editions): Action, Concentration; 3d10 lightning, +1d10 for each slot level above 3rd.
    private static readonly PlanSpell CallLightning = new()
    {
        Label = "Call Lightning", Modifier = "Call Lightning", Use = SpellUse.Setup, BaseLevel = 3, Choice = SlotChoice.Highest,
        Concentration = true, Damage = [new SpellDamage("3d10", "lightning", "1d10")],
    };

    // "spiritual-weapon": Bonus Action (2024 also Concentration). Its first attack is the cast, from the lowest slot of 2nd
    // level or higher, never upcast: the higher slots go to damage spells (contract decision 16).
    private static readonly PlanSpell SpiritualWeapon = new()
    {
        Label = "Spiritual Weapon", Modifier = "Spiritual Weapon", Use = SpellUse.BonusAttack, BaseLevel = 2, Choice = SlotChoice.Lowest,
        CastingTime = CastTime.BonusAction,
    };

    // "hex" (2024; the 2014 SRD has no Hex, and the archetype casts it the same way): Bonus Action, Concentration; the lowest
    // slot, which for a warlock is its Pact Magic slot.
    private static readonly PlanSpell Hex = new()
    {
        Label = "Hex", Modifier = "Hex", Use = SpellUse.Setup, BaseLevel = 1, Choice = SlotChoice.Lowest, CastingTime = CastTime.BonusAction,
        Concentration = true,
    };

    // "hunters-mark" (both editions): Bonus Action, Concentration; the lowest slot (2024: after Favored Enemy's free casts).
    private static readonly PlanSpell HuntersMark = new()
    {
        Label = "Hunter's Mark", Modifier = "Hunter's Mark", Use = SpellUse.Setup, BaseLevel = 1, Choice = SlotChoice.Lowest,
        CastingTime = CastTime.BonusAction, Concentration = true,
    };

    // "healing-word": Bonus Action; "the healing increases by 1d4 (2014) / 2d4 (2024) for each slot level above 1st".
    private static PlanSpell HealingWord(bool e2024) => new()
    {
        Label = "Healing Word", Modifier = "Healing Word", Use = SpellUse.Heal, BaseLevel = 1, Choice = SlotChoice.Lowest,
        CastingTime = CastTime.BonusAction, Damage = [new SpellDamage(e2024 ? "2d4" : "1d4", "healing")],
    };

    // "cure-wounds": Action; "the healing increases by 1d8 (2014) / 2d8 (2024) for each slot level above 1st".
    private static PlanSpell CureWounds(bool e2024) => new()
    {
        Label = "Cure Wounds", Modifier = "Cure Wounds", Use = SpellUse.Heal, BaseLevel = 1, Choice = SlotChoice.Lowest,
        Damage = [new SpellDamage(e2024 ? "2d8" : "1d8", "healing")],
    };

    // 2014 "divine-smite" (Features): a feature, not a spell; on a melee hit, expend a slot for 2d8 radiant, +1d8 for each slot
    // level above 1st, "to a maximum of 5d8" (a 4th-level slot).
    private static readonly PlanSpell DivineSmite2014 = new()
    {
        Label = "Divine Smite", Modifier = "Divine Smite", Use = SpellUse.Rider, BaseLevel = 1, CastingTime = CastTime.None, IsSpell = false,
        UpcastCap = 4, Damage = [new SpellDamage("2d8", "radiant", "1d8")],
    };

    // 2024 "divine-smite" (Spells): "Bonus Action, which you take immediately after hitting a target"; 2d8 radiant, "increases
    // by 1d8 for each spell slot level above 1". 2024 "paladins-smite": one cast a day without a slot.
    private static readonly PlanSpell DivineSmite2024 = new()
    {
        Label = "Divine Smite", Modifier = "Divine Smite", Use = SpellUse.Rider, BaseLevel = 1, CastingTime = CastTime.BonusAction, FreeUses = 1,
        Damage = [new SpellDamage("2d8", "radiant", "1d8")],
    };

    /// <summary>Whether the definition has a modifier or an attack named <paramref name="name"/> at <paramref name="level"/>.</summary>
    internal static bool Casts(ArchetypeDefinition definition, string name, int level) =>
        definition.Modifiers.Any(m => m.Name == name && Active(m.FromLevel, m.UntilLevel, level)) ||
        definition.Attacks.Any(a => a.Name == name && Active(a.FromLevel, a.UntilLevel, level));

    private static bool Active(int? from, int? until, int level) => level >= (from ?? DslLimits.MinLevel) && level <= (until ?? DslLimits.MaxLevel);
}
