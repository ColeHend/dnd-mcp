using DndMcp.Domain.Simulation.Archetypes;

namespace DndMcp.Domain.Simulation;

/// <summary>
/// A buffing archetype's ally buffs, compiled once per run onto <see cref="CombatantTemplate.Allies"/> by
/// <c>CombatantCompiler.AttachAllies</c> and shared read-only by every fight (Stage 2, 2.3).
/// </summary>
internal sealed class AllyTemplate
{
    /// <summary>The Bless it casts (with <see cref="AllyBuff.Spell"/>), or null.</summary>
    public AllyBuff? Bless { get; init; }

    /// <summary>Bless's die: how many and their sides ("1d4": 1, 4).</summary>
    public int BlessCount { get; init; }

    public int BlessSides { get; init; }

    /// <summary>The Bardic Inspiration it gives, or null.</summary>
    public AllyBuff? Inspiration { get; init; }

    /// <summary>The Inspiration die's sides (6, 8, 10 or 12), 0 for none.</summary>
    public int InspirationSides { get; init; }

    /// <summary>The index of the Bardic Inspiration resource in <see cref="PcBuild.Resources"/>, −1 for none.</summary>
    public int InspirationSlot { get; init; } = -1;

    /// <summary>Aura of Protection's bonus to saves (the Charisma modifier, minimum 1), 0 for no aura.</summary>
    public int AuraAmount { get; init; }

    /// <summary>The aura covers every same-side creature (level 18), not only the paladin's own line.</summary>
    public bool AuraWholeParty { get; init; }

    /// <summary>2024: the aura is inactive while the paladin is incapacitated; 2014: while it is unconscious.</summary>
    public bool AuraEndsOnIncapacitated { get; init; }
}

/// <summary>
/// One fight's buffs ON a creature (<see cref="Creature.Allies"/>), which every creature has, so anyone can be blessed or
/// inspired: who blessed it and with which concentration token, the Inspiration die it holds.
///
/// <para>
/// Bless is active exactly while <see cref="BlessCaster"/>'s <see cref="Creature.ConcentrationToken"/> equals
/// <see cref="BlessToken"/>. Every way concentration ends (a failed save, incapacitation, the caster dropping, a new
/// concentration) changes that token, so Bless ends with it and no clean-up code runs. The pair (caster, token) is the
/// identity of one Bless cast.
/// </para>
/// </summary>
internal sealed class AllyState
{
    /// <summary>The creature whose Bless it received last, or null.</summary>
    public Creature? BlessCaster;

    /// <summary>The caster's concentration token when it cast that Bless (never 0 once set).</summary>
    public int BlessToken;

    /// <summary>That Bless's die (from the caster's <see cref="AllyTemplate"/>).</summary>
    public int BlessCount;

    public int BlessSides;

    /// <summary>The sides of the Bardic Inspiration die it holds, 0 for none (one at a time).</summary>
    public int InspirationSides;

    /// <summary>It is blessed now: the caster still holds the concentration it cast Bless with.</summary>
    public bool Blessed => BlessCaster is { } caster && BlessToken != 0 && caster.ConcentrationToken == BlessToken;

    /// <summary>Called from <see cref="Creature.Reset(int)"/> at the start of every fight.</summary>
    public void Reset()
    {
        BlessCaster = null;
        BlessToken = 0;
        BlessCount = 0;
        BlessSides = 0;
        InspirationSides = 0;
    }
}
