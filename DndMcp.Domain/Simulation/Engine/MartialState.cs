namespace DndMcp.Domain.Simulation;

/// <summary>
/// A martial archetype's traits, compiled once per run onto <see cref="CombatantTemplate.Martial"/> by
/// <c>CombatantCompiler.AttachMartial</c> and shared read-only by every fight.
/// </summary>
internal sealed class MartialTemplate
{
    /// <summary>Reckless Attack's advantage source: its index in <see cref="PcBuild.Advantage"/> (its bit in the turn's sample), or −1.</summary>
    public int RecklessSource { get; init; } = -1;

    /// <summary>The test seam: a fixed Reckless Attack decision, or null for the policy.</summary>
    public bool? ForceReckless { get; init; }

    /// <summary>Brutal Strike's d10s (2024: 1 from 9, 2 from 17), or 0.</summary>
    public int BrutalDice { get; init; }

    /// <summary>Brutal Strike's effects: 0; 1 = Sundering Blow (from 13); 2 = Sundering and Staggering Blow (from 17).</summary>
    public int BrutalEffects { get; init; }

    public bool UncannyDodge { get; init; }

    /// <summary>The monk level Deflect adds to its reduction, or 0 (no Deflect). The three flags below shape what it can deflect.</summary>
    public int DeflectLevel { get; init; }

    public bool DeflectAnyType { get; init; }

    public bool DeflectRangedWeaponOnly { get; init; }

    /// <summary>Indomitable's resource: its index in <see cref="PcBuild.Resources"/>, or −1.</summary>
    public int IndomitableSlot { get; init; } = -1;

    /// <summary>2024: the fighter level added to the reroll; 2014: 0.</summary>
    public int IndomitableBonus { get; init; }

    /// <summary>The Rage setup's modifier number (<see cref="PcState.Active"/>), or −1.</summary>
    public int RageNumber { get; init; } = -1;

    /// <summary>Per damage type: the resistance code Rage gives while it is active (<see cref="Qualifier.None"/> elsewhere), or null.</summary>
    public int[]? RageResist { get; init; }

    /// <summary>Rage ends when the barbarian becomes incapacitated (2024 below 15), not only when it falls unconscious.</summary>
    public bool RageEndsOnIncapacitated { get; init; }
}

/// <summary>
/// One fight's martial state for a creature with a <see cref="MartialTemplate"/> (<see cref="Creature.Martial"/>): this
/// turn's Reckless Attack and Brutal Strike (keyed by the fight's turn id) and the Brutal Strike marks it left on a target.
/// Indomitable's uses are a build resource (<see cref="PcState.UsesLeft"/>), reset with the build.
/// </summary>
internal sealed class MartialState
{
    public MartialState(MartialTemplate template)
    {
        Template = template;
    }

    public MartialTemplate Template { get; }

    /// <summary>The turn id on which the policy chose Reckless Attack (−1: none yet).</summary>
    public long RecklessTurn = -1;

    /// <summary>The turn id on which Brutal Strike was used (once per turn).</summary>
    public long BrutalTurn = -1;

    /// <summary>The attack roll being made forwent its Advantage for Brutal Strike: its hit adds the dice.</summary>
    public bool BrutalPending;

    /// <summary>Sundering Blow's target: the next attack roll by another creature against it gains +5, until this creature's next turn.</summary>
    public Creature? Sundered;

    /// <summary>This creature's <see cref="Creature.TurnsTaken"/> when it left the Sundering mark: the mark lasts while the count is unchanged.</summary>
    public int SunderedOnTurn;

    /// <summary>Staggering Blow's target: its next saving throw has Disadvantage, until this creature's next turn.</summary>
    public Creature? Staggered;

    public int StaggeredOnTurn;

    /// <summary>Called from <see cref="Creature.Reset(int)"/> at the start of every fight.</summary>
    public void Reset()
    {
        RecklessTurn = -1;
        BrutalTurn = -1;
        BrutalPending = false;
        Sundered = null;
        SunderedOnTurn = 0;
        Staggered = null;
        StaggeredOnTurn = 0;
    }
}
