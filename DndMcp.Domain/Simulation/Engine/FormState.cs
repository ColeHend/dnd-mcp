using DndMcp.Domain.Simulation.Archetypes;

namespace DndMcp.Domain.Simulation;

/// <summary>
/// A druid archetype's Wild Shape, compiled once per run onto <see cref="CombatantTemplate.Form"/> by
/// <c>CombatantCompiler.AttachForm</c> and shared read-only by every fight: the form's AC, Str/Dex/Con saves and attacks
/// with their dice parsed, and the edition's rule (what entering costs, the temporary hit points, how the form ends).
/// </summary>
internal sealed class FormTemplate
{
    /// <summary>The plan it was compiled from (<see cref="WildShapeForms.For"/>).</summary>
    public required WildShapePlan Plan { get; init; }

    /// <summary>The beast's name, for the log.</summary>
    public string Name => Plan.Form.Name;

    /// <summary>2014: entering costs the Action and the beast's hit points are the temporary hit points; 2024: the Bonus Action.</summary>
    public bool CostsAction => Plan.Cost == CastTime.Action;

    /// <summary>The form's Str, Dex and Con save bonuses, in <see cref="CombatantTemplate.AbilityIndex"/> order (0-2).</summary>
    public required int[] Saves { get; init; }

    /// <summary>The form's attacks, each made <see cref="FormAttackRoll.Count"/> times, in stat block order.</summary>
    public required FormAttackRoll[] Attacks { get; init; }
}

/// <summary>One compiled attack of a Wild Shape form: always a melee weapon attack, never magical.</summary>
internal sealed class FormAttackRoll
{
    public required string Name { get; init; }

    public required int ToHit { get; init; }

    public required int Count { get; init; }

    /// <summary>Every damage part (the 2024 Giant Spider's piercing and poison), dice doubled on a critical hit.</summary>
    public required RollPart[] Damage { get; init; }

    /// <summary>The condition rider (<see cref="Cond"/>), or −1.</summary>
    public required int Condition { get; init; }

    /// <summary>The rider's save ability, or null with <see cref="SaveDc"/> 0 for a rider with no save (2024 Wolf).</summary>
    public string? SaveAbility { get; init; }

    public int SaveDc { get; init; }

    /// <summary>The largest size the rider works on, or null.</summary>
    public string? MaxSize { get; init; }
}

/// <summary>
/// One fight's Wild Shape state for a creature with a <see cref="FormTemplate"/> (<see cref="Creature.Form"/>): in form
/// or not, uses left, entries this fight.
/// </summary>
internal sealed class FormState
{
    public FormState(FormTemplate template)
    {
        Template = template;
        UsesLeft = template.Plan.Uses;
    }

    public FormTemplate Template { get; }

    /// <summary>In a beast form now: a front-liner with the form's AC and Str/Dex/Con saves, casting nothing.</summary>
    public bool InForm;

    /// <summary>Wild Shape uses left this fight (<see cref="WildShapeForms.Unlimited"/> never runs out).</summary>
    public int UsesLeft;

    /// <summary>How many times it entered a form this fight (internal; WIRE's X6 reads it, nothing prints it).</summary>
    public int EntriesThisFight;

    /// <summary>The round of its first entry this fight, 0 when it never entered.</summary>
    public int FirstEntryRound;

    /// <summary>Called from <see cref="Creature.Reset(int)"/> at the start of every fight, after the creature's Front, AC and saves are reset.</summary>
    public void Reset()
    {
        InForm = false;
        UsesLeft = Template.Plan.Uses;
        EntriesThisFight = 0;
        FirstEntryRound = 0;
    }
}
