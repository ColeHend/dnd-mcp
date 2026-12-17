namespace DndMcp.Domain.Simulation;

/// <summary>
/// <c>balance_simulate</c>'s <c>antimagic</c> (Stage 2 item 2.11, S2-D5): anti-magic fields and the creature traits that go
/// with them. A simulate-only input, off by default: with none (or with both lists empty) nothing in a fight changes. No DSL
/// field carries it, so <c>balance_dpr</c>, <c>balance_compare</c> and the closed form never see it. Published untyped
/// (the tool's <c>CheckedAs</c>): the argument guard checks a value against this type's shape, and
/// <c>AntimagicPreparation</c> checks the values.
/// </summary>
public sealed class AntimagicSpec
{
    /// <summary>At most 4 fields.</summary>
    public IReadOnlyList<AntimagicFieldSpec>? Fields { get; init; }

    /// <summary>At most 8 creatures, each an entry with count 1.</summary>
    public IReadOnlyList<AntimagicCreatureSpec>? Creatures { get; init; }
}

/// <summary>
/// One field: what it does (<see cref="Kind"/>: "check", each spell needs a DC check, or "full", no magic at all) and what
/// it is anchored on: a creature that carries it (optionally with the object it drops), a free-standing object, or a side
/// it covers (<see cref="Covers"/>).
/// </summary>
public sealed class AntimagicFieldSpec
{
    /// <summary>Default "Field 1", "Field 2" … by position.</summary>
    public string? Name { get; init; }

    /// <summary>"check" or "full".</summary>
    public string? Kind { get; init; }

    /// <summary>1-30; required with "check", refused with "full".</summary>
    public int? Dc { get; init; }

    /// <summary>Two converging fields that both cover a creature make a full field there. Default false.</summary>
    public bool? Converge { get; init; }

    /// <summary>The entry (name, else its default label; count 1) that carries the field.</summary>
    public string? CarriedBy { get; init; }

    /// <summary>The field's object: free-standing alone (with a side), or the object a carrier drops.</summary>
    public AntimagicObjectSpec? Object { get; init; }

    /// <summary>"all", "party" or "enemies": the field covers that whole side (or everyone). Never with an object.</summary>
    public string? Covers { get; init; }

    /// <summary>Carried fields only: the field ends when the carrier loses concentration. Default false.</summary>
    public bool? Concentration { get; init; }
}

/// <summary>A field's object: a target with AC and HP that ends its field at 0 HP, with an optional burst.</summary>
public sealed class AntimagicObjectSpec
{
    /// <summary>A free-standing object's side: "party" or "enemies". A carried object takes none.</summary>
    public string? Side { get; init; }

    /// <summary>A free-standing object's line: "front" (default) or "back". A carried object takes none.</summary>
    public string? Position { get; init; }

    /// <summary>1-30.</summary>
    public int? Ac { get; init; }

    /// <summary>1-1,000.</summary>
    public int? Hp { get; init; }

    /// <summary>Damage types it is immune to, and/or "spells" (all damage from spells).</summary>
    public IReadOnlyList<string>? Immune { get; init; }

    /// <summary>What it does when destroyed; all four members required when given.</summary>
    public AntimagicBurstSpec? Burst { get; init; }
}

/// <summary>An object's burst at 0 HP: one roll, a save for half, on the other side's front line.</summary>
public sealed class AntimagicBurstSpec
{
    /// <summary>"6d6".</summary>
    public string? Dice { get; init; }

    /// <summary>A damage type: "force".</summary>
    public string? Type { get; init; }

    /// <summary>The save's ability: "dex".</summary>
    public string? Save { get; init; }

    /// <summary>1-30.</summary>
    public int? Dc { get; init; }
}

/// <summary>Traits of one creature (an entry with count 1) that go with fields.</summary>
public sealed class AntimagicCreatureSpec
{
    /// <summary>The entry's name, else its default label.</summary>
    public string? Name { get; init; }

    /// <summary>Its own spells, items and effects ignore every field. Default false.</summary>
    public bool? IgnoresFields { get; init; }

    /// <summary>Every hit it makes ends the target's concentration, with no save. Default false.</summary>
    public bool? HitsEndConcentration { get; init; }

    /// <summary>A reaction that absorbs a spell of up to a level aimed at it, for temporary hit points.</summary>
    public AbsorbSpellsSpec? AbsorbsSpells { get; init; }
}

/// <summary><c>absorbs_spells</c>: spells of <see cref="MaxLevel"/> or lower (cantrips are 0) give <see cref="TempHp"/>.</summary>
public sealed class AbsorbSpellsSpec
{
    /// <summary>0-9.</summary>
    public int? MaxLevel { get; init; }

    /// <summary>1-100.</summary>
    public int? TempHp { get; init; }
}
