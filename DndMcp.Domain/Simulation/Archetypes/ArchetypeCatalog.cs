using System.Globalization;
using DndMcp.Domain.Core;
using DndMcp.Domain.Features;
using V = DndMcp.Domain.Features.DslValues;

namespace DndMcp.Domain.Simulation.Archetypes;

/// <summary>
/// The named party archetypes: twelve subclass-free classes in both editions at levels 1–20, so "simulate this fight
/// for a level 7 party" does not start with the model writing four builds (contract §7, §10).
///
/// <para>
/// <b>What an archetype is.</b> One honest, simple build per class and edition: the class's signature damage routine,
/// a caster's slot spells (<see cref="SlotPlans"/>: a full day's slots, the best-value spell each turn), a heal for
/// healers, and the defensive features the DSL can say (Rage's resistances), with step values for everything that changes
/// by level. The shared rules are stated once and
/// hold for every class: the standard array with +2/+1 and the ASIs in a fixed order (<see cref="AbilityTrack"/>), hit
/// points from the hit die's maximum then its average plus Con (<see cref="ArchetypeHitPoints"/>), armour by the DMG's
/// wealth tiers (<see cref="ArmorPlan"/>), a +1 weapon from 11 (<see cref="ArchetypeParts"/>). No subclasses, feats
/// (2024 origin feats included), species traits or other magic items. Each class's own choices are on its definition
/// (<see cref="MartialArchetypes"/>, <see cref="CasterArchetypes"/>) and in every member's
/// <see cref="ArchetypeMember.Assumptions"/>, so a result can say what it simulated.
/// </para>
/// <para>
/// <b>Validity is a test, not a hope:</b> every archetype resolves with <c>BuildUse.Simulation</c> at every level in both
/// editions (the catalogue tests run all 480). A change to the DSL that breaks one fails there, not in a user's fight.
/// </para>
/// </summary>
public static class ArchetypeCatalog
{
    /// <summary>The archetype names, as a party entry's <c>archetype</c> takes them, in the order messages list them.</summary>
    public static IReadOnlyList<string> Names { get; } =
        ["fighter", "barbarian", "paladin", "ranger", "rogue", "monk", "cleric", "druid", "wizard", "sorcerer", "warlock", "bard"];

    private static readonly DslValueSet Set = new("archetype", Names);

    /// <summary>The archetype names as a value set, for the simulator's reading of a name in extra quotes.</summary>
    internal static DslValueSet Values => Set;

    private static readonly Lazy<IReadOnlyDictionary<(string Name, string Edition), ArchetypeDefinition>> Definitions = new(CreateDefinitions);

    /// <summary>"fighter, barbarian, …, bard": the names as a message or a tool description lists them.</summary>
    public static string NamesList => Set.List;

    /// <summary>
    /// The rules every archetype shares, in one line: what a report states once beside each member's
    /// <see cref="ArchetypeMember.Summary"/>.
    /// </summary>
    public const string SharedRules =
        "Party archetypes: no subclass, feats, species traits or magic items (but a +1 weapon from 11); standard array, +2 " +
        "primary and +1 second, fixed ASIs (+1/+1, primary to 20, then second); HP: hit die maximum at 1, then average, plus " +
        "Con; armour: starting kit at 1-4, the best up to 500 gp at 5-10, any mundane from 11; casters start with a full day's " +
        "slots and cast the best-value spell each turn (upcast when that pays); casters with Shield or a heal keep one " +
        "lowest slot for it.";

    private const string MoonDruid = "Circle of the Moon";

    /// <summary>An example a refusal gives.</summary>
    public const string Example = "{\"archetype\": \"cleric\", \"level\": 5, \"edition\": \"2024\"}";

    /// <summary>The canonical archetype name <paramref name="text"/> stands for (case, spaces, hyphens ignored), if any.</summary>
    public static bool TryMatch(string? text, out string name)
    {
        var matched = Set.TryMatch(text, out var canonical);
        name = canonical ?? string.Empty;
        return matched;
    }

    /// <summary>
    /// The refusal for a name that is not an archetype: names it and lists every archetype with an example. It has no
    /// item prefix, so a caller can add its own ("party item 2: …").
    /// </summary>
    /// <remarks>
    /// A subclass (B·R2–R5, Stage 1 decision D3) is still refused, but the refusal names its class, says what the plain
    /// archetype leaves out and how to model the subclass instead: models that built the subclass features by hand got a
    /// better answer than a bare archetype. A name with one class word in it ("human fighter") or a near spelling
    /// ("figther") is offered that class.
    /// </remarks>
    public static string Refusal(string? archetype)
    {
        if (string.IsNullOrWhiteSpace(archetype))
        {
            return $"archetype is empty; archetypes are {NamesList} (subclass-free, levels 1-20, editions 2014 and 2024), e.g. {Example}.";
        }

        var named = ArchetypeSubclasses.ClassIn(archetype);
        if (ArchetypeSubclasses.Find(archetype) is { } subclass && (named is null || named == subclass.Class))
        {
            // The Moon druid has no features to add: its forms are what the archetype's Wild Shape cannot model (review S21).
            if (subclass.Subclass == MoonDruid)
            {
                return $"archetype \"{DslText.Echo(archetype)}\" names a druid subclass ({MoonDruid}), and archetypes are subclass-free: " +
                       "\"archetype\": \"druid\" plays a plain druid with base Wild Shape (Wolf, Ape, then Giant Spider or Brown Bear); " +
                       $"{MoonDruid}'s forms cannot be modelled, and features apply only out of beast form. Run the plain druid and say so.";
            }

            return $"archetype \"{DslText.Echo(archetype)}\" names a {subclass.Class} subclass ({subclass.Subclass}), and archetypes are subclass-free: " +
                   $"\"archetype\": \"{subclass.Class}\" plays a plain {subclass.Class}, leaving out the {subclass.Subclass} features, feats, " +
                   "species traits and magic items (it gets only a +1 weapon, from level 11). To include those features, keep " +
                   $"\"archetype\": \"{subclass.Class}\" and add \"features\": [{{\"name\": \"{subclass.Subclass}\", \"attacks\": [...], \"modifiers\": [...]}}] " +
                   "(each as balance_compare's feature; the archetype keeps its ability score increases), and say which you modelled.";
        }

        var nearest = named ?? SimulationInput.Nearest(Names, SimulationInput.Key(archetype));
        return $"archetype \"{DslText.Echo(archetype)}\" is not a party archetype{(nearest is null ? string.Empty : $" (did you mean {nearest}?)")}; " +
               $"archetypes are {NamesList} (subclass-free, levels 1-20, editions 2014 and 2024), e.g. {Example}.";
    }

    /// <summary>
    /// The archetype at a level and edition. Every problem (unknown name, missing or out-of-range level, unknown edition)
    /// is reported in one <see cref="DndInputException"/>.
    /// </summary>
    /// <param name="archetype">One of <see cref="Names"/>; case, spaces and hyphens are ignored.</param>
    /// <param name="level">Character level 1–20 (required).</param>
    /// <param name="edition">"2014" or "2024"; null means <see cref="DslValues.Editions.Default"/> (2024).</param>
    public static ArchetypeMember Build(string? archetype, int? level, string? edition = null)
    {
        var problems = new List<string>();
        if (!TryMatch(archetype, out var name))
        {
            problems.Add(Refusal(archetype));
        }

        if (level is null)
        {
            problems.Add($"level is required with an archetype: a character level {DslLimits.MinLevel}-{DslLimits.MaxLevel}, e.g. {Example}.");
        }
        else if (level is < DslLimits.MinLevel or > DslLimits.MaxLevel)
        {
            problems.Add($"level {level.Value.ToString(CultureInfo.InvariantCulture)} is not a character level; archetypes exist at levels " +
                         $"{DslLimits.MinLevel}-{DslLimits.MaxLevel}.");
        }

        var canonicalEdition = V.Editions.Default;
        if (edition is not null && !V.Editions.Set.TryMatch(edition, out canonicalEdition))
        {
            // Not "(default "2024")": left out, an entry's edition is the fight's; with a 2014 or 2024 campaign active the host
            // fills the rest before this runs, from the first party entry's edition, else the campaign's ruleset
            // (CampaignEditionFill); 2024 is only what is left when none of those says. The order is balance_simulate's.
            problems.Add($"edition \"{DslText.Echo(edition)}\" is not an edition; give \"2014\" or \"2024\" (left out: the fight's edition; " +
                         "else, with a 2014 or 2024 campaign active, the first party entry's, else the campaign's; else \"2024\").");
            canonicalEdition = V.Editions.Default;
        }

        if (problems.Count > 0)
        {
            throw new DndInputException(string.Join(" ", problems));
        }

        return Member(Definitions.Value[(name, canonicalEdition!)], level!.Value);
    }

    /// <summary>
    /// Every spell the 0.7.1 archetypes cast once a fight from a slot, by name, one entry per name: how a sheet's
    /// sim_profile modifier or attack of the same name (case and spacing ignored) is read when a fight is resumed. By
    /// edition, because the editions differ: 2024's Hunter's Mark is Favored Enemy's free cast, 2014's a slot.
    /// </summary>
    /// <remarks>
    /// Frozen at 0.7.1 (Stage 2, WIRE X2): the archetypes now spend real slot pools (<see cref="SlotPlans"/>), so nothing
    /// of theirs reads this list any more, but sheets' sim_profile builds are DSL builds with no pools and still match their
    /// modifier names against it. A test pins it.
    /// </remarks>
    public static IReadOnlyList<SlotCastSpell> SlotCastSpells(string? edition) =>
        Canonical(edition) == V.Editions.E2014 ? SpellsCastFromSlots2014 : SpellsCastFromSlots2024;

    private static readonly IReadOnlyList<SlotCastSpell> SpellsCastFromSlots2024 =
    [
        new("Call Lightning", 3), new("Hex", 1), new("Spirit Guardians", 3), new("Spiritual Weapon", 2),
    ];

    private static readonly IReadOnlyList<SlotCastSpell> SpellsCastFromSlots2014 =
    [
        new("Call Lightning", 3), new("Hex", 1), new("Hunter's Mark", 1), new("Spirit Guardians", 3), new("Spiritual Weapon", 2),
    ];

    private static string Canonical(string? edition) =>
        edition is not null && V.Editions.Set.TryMatch(edition, out var matched) ? matched! : V.Editions.Default;

    /// <summary>
    /// Every spell the 0.7.1 archetypes cast from their slots, by modifier name, with the slots that funded it (no extra
    /// uses): how a sheet's sim_profile modifier of the same name (case and spacing ignored) is read when a fight is
    /// resumed, since the build DSL cannot say that a modifier's uses are slots. One entry per name; the editions agree.
    /// Frozen at 0.7.1 like <see cref="SlotCastSpells"/>, for the same reason.
    /// </summary>
    public static IReadOnlyList<SlotFundedUse> SlotFundedSpells { get; } =
    [
        new("Cure Wounds", 1, OrHigher: false), new("Divine Smite", 1, OrHigher: true), new("Fireball", 3, OrHigher: true),
        new("Healing Word", 1, OrHigher: false), new("Lightning Bolt", 3, OrHigher: true), new("Shatter", 2, OrHigher: true),
    ];

    /// <summary>The definition of a canonical archetype name in a canonical edition ("2014" or "2024").</summary>
    internal static ArchetypeDefinition Definition(string archetype, string edition) => Definitions.Value[(archetype, edition)];

    /// <summary>
    /// What the archetype does beyond its DSL build at a level (Stage 2, S2-D3): its slot plan, martial traits, ally
    /// buffs and, for the druid only, Wild Shape, composed from the four providers. <see cref="ArchetypeTraits.None"/>
    /// when all four give nothing, so a trait-free archetype compiles exactly as a build does. <see cref="SpellTables"/>
    /// feeds <see cref="SlotPlans.For"/>, not this.
    /// </summary>
    /// <param name="archetype">The canonical name (one of <see cref="Names"/>).</param>
    /// <param name="edition">"2014" or "2024".</param>
    internal static ArchetypeTraits Traits(string archetype, int level, string edition)
    {
        var slots = SlotPlans.For(archetype, level, edition);
        var martial = MartialTraits.For(archetype, level, edition);
        var buffs = AllyBuffs.For(archetype, level, edition);
        var wildShape = archetype == "druid" ? WildShapeForms.For(level, edition) : null;
        if (slots is null && martial is null && buffs.Count == 0 && wildShape is null)
        {
            return ArchetypeTraits.None;
        }

        return new ArchetypeTraits { Slots = slots, Martial = martial, Buffs = buffs, WildShape = wildShape };
    }

    /// <summary>
    /// The hit points and AC the archetype would have at <paramref name="level"/> with the ability scores
    /// <paramref name="merged"/> (a feature's scores laid over the archetype's, Stage 3 C4): the same rules as
    /// <see cref="Member"/>, from the merged Con and Dex (and Wis, Cha for Unarmored Defense and the like).
    /// </summary>
    internal static (int Hp, int Ac) Rederive(string archetype, string edition, int level, ResolvedAbilities merged)
    {
        var definition = Definition(archetype, edition);
        var track = definition.Abilities.Override(level, merged);
        return (ArchetypeHitPoints.At(definition.HitDie, level, track.Modifier(V.Abilities.Con, level)), definition.Armor.At(level, track).Ac);
    }

    /// <summary>The member a definition makes at a level: the build at that level plus the derived HP, AC and saves.</summary>
    internal static ArchetypeMember Member(ArchetypeDefinition definition, int level)
    {
        var abilities = definition.Abilities;
        var con = abilities.Modifier(V.Abilities.Con, level);
        var hp = ArchetypeHitPoints.At(definition.HitDie, level, con);
        var (ac, acSource) = definition.Armor.At(level, abilities);
        var proficient = definition.SavesAt(level);
        var pb = DslLimits.ProficiencyBonus(level);
        var saveBonus = definition.SaveBonus?.Invoke(level, abilities) ?? 0;
        var saves = V.Abilities.All.ToDictionary(
            a => a, a => abilities.Modifier(a, level) + (proficient.Contains(a) ? pb : 0) + saveBonus);

        var build = new BuildSpec
        {
            Name = $"{definition.Title} archetype ({definition.Edition})",
            Edition = definition.Edition,
            Level = level,
            Abilities = definition.AbilitiesSpec,
            FightingStyle = definition.FightingStyle,
            Attacks = definition.Attacks,
            Modifiers = definition.Modifiers,
        };

        var routine = definition.RoutineAt?.Invoke(level) ?? definition.Routine;
        var notes = definition.NotesAt?.Invoke(level) ?? definition.Notes;
        var average = definition.HitDie / 2 + 1;
        return new ArchetypeMember
        {
            Archetype = definition.Name,
            Edition = definition.Edition,
            Level = level,
            Build = build,
            Abilities = abilities.At(level),
            Hp = hp,
            Ac = ac,
            AcSource = acSource,
            SaveProficiencies = proficient,
            Saves = saves,
            Position = definition.Position,
            Assumptions =
            [
                $"{definition.Title} ({definition.Edition}) level {Number(level)}, no subclass: {routine}.",
                $"Abilities {abilities.Describe(level)}: {abilities.Plan}.",
                $"HP {Number(hp)}: d{Number(definition.HitDie)} maximum at level 1, {Number(average)} per later level, Con " +
                $"{Signed(con)} per level.",
                $"AC {Number(ac)} ({acSource}): starting armour at 1-4, the best trained armour up to 500 gp at 5-10, any mundane " +
                "armour from 11; no magic armour.",
                .. notes,
                "No feats, species traits or magic items except a +1 weapon from level 11 for weapon users.",
            ],
            Summary = $"{definition.Title} ({definition.Edition}) level {Number(level)}: {routine}. " +
                      string.Join(" ", notes.Where(n => n.StartsWith(NotModelled, StringComparison.Ordinal))),
        };
    }

    // The note every definition ends with: what the class has that the archetype leaves out (Summary keeps it).
    private const string NotModelled = "Not modelled: ";

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Signed(int value) => value.ToString("+0;-0;+0", CultureInfo.InvariantCulture);

    private static IReadOnlyDictionary<(string, string), ArchetypeDefinition> CreateDefinitions()
    {
        var byName = new Dictionary<string, Func<string, ArchetypeDefinition>>
        {
            ["fighter"] = MartialArchetypes.Fighter,
            ["barbarian"] = MartialArchetypes.Barbarian,
            ["paladin"] = MartialArchetypes.Paladin,
            ["ranger"] = MartialArchetypes.Ranger,
            ["rogue"] = MartialArchetypes.Rogue,
            ["monk"] = MartialArchetypes.Monk,
            ["cleric"] = CasterArchetypes.Cleric,
            ["druid"] = CasterArchetypes.Druid,
            ["wizard"] = CasterArchetypes.Wizard,
            ["sorcerer"] = CasterArchetypes.Sorcerer,
            ["warlock"] = CasterArchetypes.Warlock,
            ["bard"] = CasterArchetypes.Bard,
        };

        var definitions = new Dictionary<(string, string), ArchetypeDefinition>();
        foreach (var name in Names)
        {
            foreach (var edition in V.Editions.Set.Values)
            {
                var definition = byName[name](edition);
                if (definition.Name != name || definition.Edition != edition)
                {
                    throw new InvalidOperationException($"Archetype {name} ({edition}) is defined as {definition.Name} ({definition.Edition}).");
                }

                definitions.Add((name, edition), definition);
            }
        }

        return definitions;
    }
}
