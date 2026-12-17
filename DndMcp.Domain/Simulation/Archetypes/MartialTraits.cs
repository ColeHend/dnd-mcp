using V = DndMcp.Domain.Features.DslValues;

namespace DndMcp.Domain.Simulation.Archetypes;

/// <summary>
/// The provider half of <see cref="MartialTraits"/> (the record is in <c>ArchetypeTraits.cs</c>): what a martial archetype
/// does beyond its DSL build (Stage 2, 2.2 and C06). Each feature follows the edition's class table in
/// <c>5e-SRD-Features.json</c>: Reckless Attack (barbarian 2), Brutal Strike (2024 barbarian 9, improved at 13 and 17),
/// Uncanny Dodge (rogue 5), Evasion (rogue 7, monk 7), Indomitable (fighter 9, 13, 17) and Rage's resistances, which
/// work only while raging.
/// </summary>
internal sealed partial record MartialTraits
{
    /// <summary>The barbarian's DSL advantage modifier that Reckless Attack's policy switches on or off each turn.</summary>
    public const string RecklessAttack = "Reckless Attack";

    /// <summary>The barbarian's Rage setup modifier (its bonus damage), whose <c>Active</c> gates the resistances.</summary>
    public const string RageSetup = "Rage";

    /// <summary>The resource name "resources used" and a resumed fight's <c>uses_left</c> give Indomitable.</summary>
    public const string Indomitable = "Indomitable";

    /// <summary>Rage's three resistances (2014 "rage", 2024 "barbarian-rage": bludgeoning, piercing and slashing).</summary>
    public static IReadOnlyList<string> RageTypes { get; } = ["bludgeoning", "piercing", "slashing"];

    /// <summary>
    /// A test seam: true or false fixes the Reckless Attack decision on every turn; null (the default, and every archetype)
    /// lets the cost-aware policy decide.
    /// </summary>
    public bool? ForceReckless { get; init; }

    /// <summary>
    /// The monk's Deflect Attacks (2024 "monk-deflect-attacks", Monk 3) or Deflect Missiles (2014 "deflect-missiles", level 3):
    /// the monk level that adds to the reduction (1d10 + Dex modifier + this), or 0 for none.
    /// </summary>
    public int DeflectLevel { get; init; }

    /// <summary>2024 Deflect Energy (Monk 13, "monk-deflect-energy"): the reduction applies to damage of any type, not only B/P/S.</summary>
    public bool DeflectAnyType { get; init; }

    /// <summary>2014 Deflect Missiles: only a ranged weapon attack qualifies; 2024 takes any attack roll that hits.</summary>
    public bool DeflectRangedWeaponOnly { get; init; }

    /// <summary>The martial traits of <paramref name="archetype"/> (canonical name) at <paramref name="level"/> in <paramref name="edition"/>, or null.</summary>
    public static MartialTraits? For(string archetype, int level, string edition)
    {
        var e2024 = edition == V.Editions.E2024;
        return archetype switch
        {
            // Every barbarian rages, so its resistances are gated from level 1. 2024 "barbarian-persistent-rage" (15): "Your
            // Rage ends early if you have the Unconscious condition (not just the Incapacitated condition)".
            "barbarian" => new MartialTraits
            {
                RecklessSource = level >= 2 ? RecklessAttack : null,
                BrutalStrikeDice = !e2024 || level < 9 ? 0 : level < 17 ? 1 : 2,
                BrutalEffects = !e2024 || level < 13 ? 0 : level < 17 ? 1 : 2,
                Rage = (RageSetup, RageTypes, e2024 && level < 15),
            },
            "rogue" when level >= 5 => new MartialTraits { UncannyDodge = true, Evasion = level >= 7 },
            // Deflect (3) and Evasion (7): 2024 B/P/S from 3, any type from 13; 2014 ranged weapon attacks only.
            "monk" when level >= 3 => new MartialTraits
            {
                Evasion = level >= 7,
                DeflectLevel = level,
                DeflectAnyType = e2024 && level >= 13,
                DeflectRangedWeaponOnly = !e2024,
            },
            "fighter" when level >= 9 => new MartialTraits
            {
                IndomitableUses = level < 13 ? 1 : level < 17 ? 2 : 3,
                IndomitableBonus = e2024 ? level : 0,
            },
            _ => null,
        };
    }
}
