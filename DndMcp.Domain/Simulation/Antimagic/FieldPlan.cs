namespace DndMcp.Domain.Simulation;

/// <summary>A field's kind: each spell needs a DC check, or no magic at all.</summary>
internal enum FieldKind { Check, Full }

/// <summary>What a field is anchored on: a creature that carries it, a free-standing object, or a side it covers.</summary>
internal enum FieldAnchor { Carried, Object, Covers }

/// <summary>
/// One <c>antimagic</c> field as compiled (contract 4.3b, A1.1): what it does and where it is anchored, by creature id and
/// object index, so the engine never reads a name.
/// </summary>
internal sealed class CompiledField
{
    public required string Name { get; init; }

    public required FieldKind Kind { get; init; }

    /// <summary>The check's DC (check fields); 0 for a full field.</summary>
    public int Dc { get; init; }

    public bool Converge { get; init; }

    public required FieldAnchor Anchor { get; init; }

    /// <summary>The carrier's creature id (<see cref="FieldAnchor.Carried"/>), else −1.</summary>
    public int Carrier { get; init; } = -1;

    /// <summary>The field's object, an index into <see cref="FieldPlan.Objects"/> (a free object, or the one a carrier drops), else −1.</summary>
    public int Object { get; init; } = -1;

    /// <summary>A <see cref="FieldAnchor.Covers"/> field's side: 0 the party, 1 the enemies, −1 everyone.</summary>
    public int CoversSide { get; init; } = -1;

    /// <summary>A carried field that ends when its carrier loses concentration.</summary>
    public bool Concentration { get; init; }
}

/// <summary>
/// One creature's <c>antimagic</c> traits (A3 gives them their effect): its own magic ignores fields, its hits end
/// concentration, and it absorbs spells up to a level (<see cref="AbsorbMaxLevel"/> −1: it does not).
/// </summary>
internal sealed record CreatureFieldTraits(int Id, bool IgnoresFields, bool HitsEndConcentration, int AbsorbMaxLevel, int AbsorbTempHp);

/// <summary>
/// A run's compiled <c>antimagic</c> input (<see cref="FightSetup.Fields"/>): the fields, the creatures' traits and the
/// objects. Null on the setup when the input is absent or both its lists are empty, and every ANTI hook returns at its
/// first line then, so a fight without fields draws and computes exactly what it did before lane ANTI.
///
/// <para>
/// <b>Objects are not creatures of the fight's creature array.</b> Each fight builds its own <see cref="Creature"/> per
/// object (<see cref="FieldRun"/>), with ids after every template's, so no loop over the fight's creatures ever sees one:
/// victory and defeat, initiative, targeting, areas, auras, heals, buffs, threat and the per-combatant report leave them
/// out with no check of their own. An object is a target only under A3's stone rule.
/// </para>
/// </summary>
internal sealed class FieldPlan
{
    public required CompiledField[] Fields { get; init; }

    public required CreatureFieldTraits[] Creatures { get; init; }

    /// <summary>The objects' templates (<see cref="CombatantTemplate.IsObject"/>), ids from the fight's template count up.</summary>
    public required CombatantTemplate[] Objects { get; init; }

    /// <summary>Per object: the field it anchors.</summary>
    public required int[] ObjectField { get; init; }

    /// <summary>Per object: its burst at 0 HP, or null.</summary>
    public required TraitEffect?[] Bursts { get; init; }

    /// <summary>Per object: it starts carried (not attackable, in no list) until its carrier drops (A2.3).</summary>
    public required bool[] StartsCarried { get; init; }

    /// <summary>The result line's opening, from the input alone: the fields, what they are anchored on, where they converge.</summary>
    public required string Opening { get; init; }

    /// <summary>Some field can stop a spell outright: a full field, or two converging check fields.</summary>
    public bool CanBeFull { get; init; }

    /// <summary>Some field is a check field.</summary>
    public bool HasCheck { get; init; }

    /// <summary>Notes from the input alone: a build's save effect left at the default "magical" (it counts as a spell in fields).</summary>
    public IReadOnlyList<string> InputNotes { get; init; } = [];

    /// <summary>The fight was resumed from a live state: fields start fresh and objects at full HP.</summary>
    public bool Resumed { get; init; }
}
