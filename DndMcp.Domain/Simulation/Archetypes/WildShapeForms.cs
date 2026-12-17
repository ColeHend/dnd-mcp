using V = DndMcp.Domain.Features.DslValues;

namespace DndMcp.Domain.Simulation.Archetypes;

/// <summary>One attack of a Wild Shape form. Condition null: no rider; SaveDc 0: no save.</summary>
internal sealed record FormAttack(string Name, int ToHit, IReadOnlyList<SpellDamage> Damage, int Count,
                                  string? Condition, string? SaveAbility, int SaveDc)
{
    /// <summary>
    /// The largest size the condition rider works on ("Medium": the 2024 Wolf's "If the target is a Medium or smaller
    /// creature, it has the Prone condition"), or null for any size.
    /// </summary>
    public string? MaxSize { get; init; }
}

/// <summary>A beast form: its AC, hit points, its own Str/Dex/Con save bonuses and its attacks.</summary>
internal sealed record WildShapeForm(string Name, int Ac, int Hp, int StrSave, int DexSave, int ConSave,
                                     IReadOnlyList<FormAttack> Attacks);

/// <summary>The druid's Wild Shape at a level: the form it takes, uses per fight, what entering costs, and the edition's hit point rule.</summary>
internal sealed record WildShapePlan(WildShapeForm Form, int Uses, CastTime Cost, bool HpAsTempHp, int TempHp,
                                     bool EndsOnIncapacitated);

/// <summary>
/// The druid archetype's Wild Shape forms by level (Stage 2, 2.4): one beast per band of the Beast Shapes table, a strong
/// SRD beast a subclass-free druid may take there.
///
/// <para>
/// <b>2014</b> (<c>2014 5e-SRD-Features.json</c> "wild-shape-cr-1-4-or-below-no-flying-or-swim-speed" at 2,
/// "wild-shape-cr-1-2-or-below-no-flying-speed" at 4, "wild-shape-cr-1-or-below" at 8): "you can use your action to
/// magically assume the shape of a beast … You can use this feature twice"; "you assume the beast's hit points", and "if
/// you revert as a result of dropping to 0 hit points, any excess damage carries over to your normal form" (the beast's
/// hit points are granted as temporary hit points, which carry damage over by the engine's own rule); "You automatically
/// revert if you fall unconscious, drop to 0 hit points, or die". Archdruid (20): "you can use your Wild Shape an
/// unlimited number of times". The levels file gives <c>wild_shape_max_cr</c> 1 from druid level 7, against the
/// feature's 8; the feature wins.
/// </para>
/// <para>
/// <b>2024</b> ("druid-wild-shape"): "As a Bonus Action, you shape-shift into a Beast form"; "When you assume a Wild Shape
/// form, you gain a number of Temporary Hit Points equal to your Druid level"; you keep your own hit points; the form ends
/// when you "have the Incapacitated condition, or die" (a drop to 0 HP leaves you unconscious, so incapacitated). Uses
/// from the levels file's <c>wild_shape_uses</c>: 2, 3 at 6, 4 at 17.
/// </para>
/// <para>
/// Both editions keep the druid's Int, Wis and Cha and its save proficiencies, which are Int and Wis, so the form's Str,
/// Dex and Con saves are the beast's own ability modifiers (none of these beasts lists a save proficiency). The stat blocks
/// are each edition's <c>5e-SRD-Monsters.json</c>, pinned by <c>WildShapeTests</c>.
/// </para>
/// </summary>
internal static class WildShapeForms
{
    /// <summary>Uses that never run out (2014 Archdruid).</summary>
    public const int Unlimited = int.MaxValue;

    // 2014 "wolf": AC 13, HP 11, Str 12 Dex 15 Con 12; Bite +4, 2d4 + 2 piercing, "it must succeed on a DC 11 Strength
    // saving throw or be knocked prone".
    private static readonly WildShapeForm Wolf2014 = new("Wolf", 13, 11, 1, 2, 1,
        [new FormAttack("Bite", 4, [new SpellDamage("2d4+2", "piercing")], 1, "prone", V.Abilities.Str, 11)]);

    // 2014 "ape": AC 12, HP 19, Str 16 Dex 14 Con 14; Multiattack: two Fist attacks, +5, 1d6 + 3 bludgeoning.
    private static readonly WildShapeForm Ape2014 = new("Ape", 12, 19, 3, 2, 2,
        [new FormAttack("Fist", 5, [new SpellDamage("1d6+3", "bludgeoning")], 2, null, null, 0)]);

    // 2014 "brown-bear": AC 11, HP 34, Str 19 Dex 10 Con 16; Multiattack: Bite +5, 1d8 + 4 piercing, and Claws +5, 2d6 + 4
    // slashing.
    private static readonly WildShapeForm BrownBear2014 = new("Brown Bear", 11, 34, 4, 0, 3,
    [
        new FormAttack("Bite", 5, [new SpellDamage("1d8+4", "piercing")], 1, null, null, 0),
        new FormAttack("Claws", 5, [new SpellDamage("2d6+4", "slashing")], 1, null, null, 0),
    ]);

    // 2024 "wolf": AC 12, HP 11, Str 14 Dex 15 Con 12; Bite +4, 1d6 + 2 piercing, "If the target is a Medium or smaller
    // creature, it has the Prone condition" (no save).
    private static readonly WildShapeForm Wolf2024 = new("Wolf", 12, 11, 2, 2, 1,
        [new FormAttack("Bite", 4, [new SpellDamage("1d6+2", "piercing")], 1, "prone", null, 0) { MaxSize = "Medium" }]);

    // 2024 "ape": AC 12, HP 19, Str 16 Dex 14 Con 14; Multiattack: two Fist attacks, +5, 1d4 + 3 bludgeoning.
    private static readonly WildShapeForm Ape2024 = new("Ape", 12, 19, 3, 2, 2,
        [new FormAttack("Fist", 5, [new SpellDamage("1d4+3", "bludgeoning")], 2, null, null, 0)]);

    // 2024 "giant-spider": AC 14, HP 26, Str 14 Dex 16 Con 12; Bite +5, 1d8 + 3 piercing plus 2d6 poison.
    private static readonly WildShapeForm GiantSpider2024 = new("Giant Spider", 14, 26, 2, 3, 1,
        [new FormAttack("Bite", 5, [new SpellDamage("1d8+3", "piercing"), new SpellDamage("2d6", "poison")], 1, null, null, 0)]);

    /// <summary>The druid's Wild Shape at <paramref name="level"/> in <paramref name="edition"/>, or null below level 2.</summary>
    public static WildShapePlan? For(int level, string edition)
    {
        if (level < 2)
        {
            return null;
        }

        if (edition == V.Editions.E2024)
        {
            var form = level >= 8 ? GiantSpider2024 : level >= 4 ? Ape2024 : Wolf2024;
            var uses = level >= 17 ? 4 : level >= 6 ? 3 : 2;
            return new WildShapePlan(form, uses, CastTime.BonusAction, HpAsTempHp: false, TempHp: level, EndsOnIncapacitated: true);
        }

        var beast = level >= 8 ? BrownBear2014 : level >= 4 ? Ape2014 : Wolf2014;
        return new WildShapePlan(beast, level >= 20 ? Unlimited : 2, CastTime.Action, HpAsTempHp: true, TempHp: beast.Hp, EndsOnIncapacitated: false);
    }
}
