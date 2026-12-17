namespace DndMcp.Domain.Simulation;

// The shapes of balance_simulate's custom_monsters parameter (Stage 3, 3.1). The parameter is published untyped with a
// shapes-inline description (SimulateTools.CustomMonstersDescription): a typed copy would cost the tool's schema budget.
// The argument guard checks the model's value against the schema generated from these types, so a misspelt field gets a
// did-you-mean, and the host binds the value as CustomStatBlockSpec[]. No [Description] here on purpose: nothing of these
// types is published. Frozen after wave 0: a lane that needs a field asks for it in its OUTSIDE-OWNERSHIP.md.

/// <summary>One homebrew or non-SRD stat block a monster entry can name.</summary>
public sealed class CustomStatBlockSpec
{
    public string? Name { get; init; }
    public string? BasedOn { get; init; }
    public string? Edition { get; init; }
    public object? Cr { get; init; }                       // a number or "1/2"; checked by the converter
    public string? Size { get; init; }
    public string? Type { get; init; }
    public int? Ac { get; init; }
    public int? Hp { get; init; }
    public string? HitDice { get; init; }                  // "12d10+36"
    public Dictionary<string, int>? Abilities { get; init; } // str, dex, con, int, wis, cha
    public Dictionary<string, int>? Saves { get; init; }
    public int? InitiativeBonus { get; init; }
    public Dictionary<string, int>? Speed { get; init; }   // walk, fly, swim, climb, burrow
    public string[]? Resistances { get; init; }
    public string[]? Immunities { get; init; }
    public string[]? Vulnerabilities { get; init; }
    public string[]? ConditionImmunities { get; init; }
    public string[]? Traits { get; init; }
    public CustomRegenerationSpec? Regeneration { get; init; }
    public string? SneakAttack { get; init; }              // dice, "3d6"
    public string? MartialAdvantage { get; init; }         // dice, "2d6"
    public CustomAbsorbsSpellsSpec? AbsorbsSpells { get; init; }
    public string[]? AbsorbDamage { get; init; }           // damage types
    public int? LegendaryResistance { get; init; }
    public int? LegendaryActions { get; init; }
    public Dictionary<string, int>[]? Multiattack { get; init; }
    public CustomActionSpec[]? Actions { get; init; }
    public string[]? NotModelled { get; init; }
    public string[]? Remove { get; init; }
}

public sealed class CustomRegenerationSpec { public int? Hp { get; init; } public string[]? StoppedBy { get; init; } }

public sealed class CustomAbsorbsSpellsSpec { public int? MaxLevel { get; init; } public int? TempHp { get; init; } }

public sealed class CustomActionSpec
{
    public string? Name { get; init; }
    public int? ToHit { get; init; }
    public CustomSaveSpec? Save { get; init; }
    public string? Heal { get; init; }                     // "2d8+4"
    public int? Parry { get; init; }
    public string? Use { get; init; }                      // another action's name
    public string? Damage { get; init; }
    public string? DamageType { get; init; }
    public CustomRiderSpec[]? Riders { get; init; }
    public string? Range { get; init; }                    // melee (default), ranged, both
    public CustomAreaSpec? Area { get; init; }
    public int? Targets { get; init; }
    public CustomConditionSpec? Condition { get; init; }
    public string? Recharge { get; init; }                 // "5-6", "6", "4-6"
    public int? PerDay { get; init; }
    public int? SpellLevel { get; init; }
    public bool? Magical { get; init; }
    public string? Slot { get; init; }                     // action (default), bonus_action
    public int? LegendaryCost { get; init; }
    public CustomChargeSpec? Charge { get; init; }
    public CustomDrainSpec? Drain { get; init; }
}

public sealed class CustomSaveSpec { public string? Ability { get; init; } public int? Dc { get; init; } public string? OnSuccess { get; init; } }

public sealed class CustomAreaSpec { public string? Shape { get; init; } public int? Size { get; init; } }

public sealed class CustomConditionSpec
{
    public string? Name { get; init; }
    public string? Ends { get; init; }                     // save, escape, rounds, start_of_turn, end_of_turn, fight
    public int? Rounds { get; init; }
    public int? EscapeDc { get; init; }
    public bool? EndsOnDamage { get; init; }
}

public sealed class CustomRiderSpec
{
    public string? Damage { get; init; }
    public string? DamageType { get; init; }
    public CustomSaveSpec? Save { get; init; }
    public CustomConditionSpec? Condition { get; init; }
}

public sealed class CustomChargeSpec
{
    public string? Damage { get; init; }
    public string? DamageType { get; init; }
    public CustomSaveSpec? Save { get; init; }
    public CustomConditionSpec? Condition { get; init; }
    public string? FollowUp { get; init; }
}

public sealed class CustomDrainSpec
{
    public CustomSaveSpec? Save { get; init; }
    public string? DamageType { get; init; }
    public bool? HealsSelf { get; init; }
}
