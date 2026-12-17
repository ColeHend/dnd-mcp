using V = DndMcp.Domain.Features.DslValues;

namespace DndMcp.Domain.Simulation.Archetypes;

/// <summary>
/// The buffs an archetype gives its allies (Stage 2, 2.3): the cleric's Bless, the bard's Bardic Inspiration and the
/// paladin's Aura of Protection. Archetype-only (S2-D3): no DSL field, so builds, monsters and <c>balance_dpr</c> never
/// see them. The engine half is <c>Fight.Allies.cs</c>.
///
/// <para>
/// The rules followed, by record:
/// <list type="bullet">
/// <item><b>Bless</b> (2014 and 2024 <c>5e-SRD-Spells.json</c> "bless"): 1st level, Action, Concentration; "You bless up to
/// three creatures … Whenever a target makes an attack roll or a saving throw before the spell ends, the target can roll
/// a d4 and add the number rolled" (2024: "the target adds 1d4"); one more target for each slot level above 1st. The
/// cleric casts it at levels 1-4 only (S2-D4), from its slot pools.</item>
/// <item><b>Bardic Inspiration</b> (2014 <c>5e-SRD-Features.json</c> "bardic-inspiration-d6" / "-d8" / "-d10" / "-d12";
/// 2024 "bard-bardic-inspiration"): a Bonus Action, "one creature other than yourself", "A creature can have only one
/// Bardic Inspiration die at a time", a d6, d8 at 5, d10 at 10, d12 at 15, uses equal to the Charisma modifier (minimum
/// 1). The engine gives the uses once per fight.</item>
/// <item><b>Aura of Protection</b> (2014 "aura-of-protection", "aura-improvements"; 2024 "paladin-aura-of-protection",
/// "paladin-aura-expansion"): from 6, "you or a friendly creature within 10 feet" gain "a bonus to the saving throw equal
/// to your Charisma modifier (with a minimum bonus of +1)"; 30 feet at 18. 2014: "You must be conscious to grant this
/// bonus"; 2024: "The aura is inactive while you have the Incapacitated condition" and "a creature can benefit from only
/// one Aura of Protection at a time". With no grid, 10 feet is the paladin's own line (front or back) and 30 feet the
/// whole party (S2-D4).</item>
/// </list>
/// </para>
/// </summary>
internal static class AllyBuffs
{
    /// <summary>The spell's name, as the log names it.</summary>
    public const string Bless = "Bless";

    /// <summary>The resource name "resources used" and a resumed fight's <c>uses_left</c> give Bardic Inspiration.</summary>
    public const string BardicInspiration = "Bardic Inspiration";

    public const string AuraOfProtection = "Aura of Protection";

    /// <summary>The last cleric level that casts Bless (S2-D4): from 5, Spirit Guardians takes the concentration.</summary>
    public const int BlessUntilLevel = 4;

    /// <summary>
    /// Bless's spell facts for the slot APIs and the spells-per-turn rule (C01): a 1st-level Action spell with
    /// Concentration, paid with the lowest slot the reserve allows, one more target per slot level above 1st.
    /// </summary>
    public static PlanSpell BlessSpell { get; } = new()
    {
        Label = Bless,
        Use = SpellUse.Buff,
        BaseLevel = 1,
        CastingTime = CastTime.Action,
        Concentration = true,
        Choice = SlotChoice.Lowest,
        Targets = 3,
        UpcastTargets = 1,
    };

    /// <summary>The buffs of <paramref name="archetype"/> (canonical name) at <paramref name="level"/> in <paramref name="edition"/>; empty for none.</summary>
    public static IReadOnlyList<AllyBuff> For(string archetype, int level, string edition) => archetype switch
    {
        "cleric" when level <= BlessUntilLevel =>
        [
            new AllyBuff
            {
                Kind = AllyBuffKind.Bless,
                Label = Bless,
                Spell = BlessSpell,
                Dice = "1d4",
                Attacks = true,
                Saves = true,
                Targets = BlessSpell.Targets,
                IncludesSelf = true,
                Cost = CastTime.Action,
                Concentration = true,
            },
        ],
        "bard" =>
        [
            new AllyBuff
            {
                Kind = AllyBuffKind.Inspiration,
                Label = BardicInspiration,
                Dice = level < 5 ? "1d6" : level < 10 ? "1d8" : level < 15 ? "1d10" : "1d12",
                Attacks = true,
                Saves = true,
                Targets = 1,
                IncludesSelf = false,
                Cost = CastTime.BonusAction,
                Uses = CharismaBonus(archetype, level, edition),
            },
        ],
        "paladin" when level >= 6 =>
        [
            new AllyBuff
            {
                Kind = AllyBuffKind.Aura,
                Label = AuraOfProtection,
                Amount = CharismaBonus(archetype, level, edition),
                Saves = true,
                IncludesSelf = true,
                Cost = CastTime.None,
                WholeParty = level >= 18,
                EndsOnIncapacitated = edition == V.Editions.E2024,
            },
        ],
        _ => [],
    };

    /// <summary>The archetype's Charisma modifier at the level, minimum 1 (the aura's bonus and Inspiration's uses).</summary>
    private static int CharismaBonus(string archetype, int level, string edition) =>
        Math.Max(1, ArchetypeCatalog.Build(archetype, level, edition).Abilities.Modifier(V.Abilities.Cha));
}
