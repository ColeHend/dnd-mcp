using DndMcp.Domain.Features;

namespace DndMcp.Domain.Simulation.Archetypes;

/// <summary>
/// What a party archetype can do beyond its DSL build (Stage 2, S2-D3): spell slots and the spells that spend them, the
/// martial features the DSL cannot say, buffs on allies, and Wild Shape. It reaches the engine only through
/// <c>CombatantCompiler.FromBuild</c>'s <c>traits</c> argument, so builds, monsters, <c>balance_dpr</c> and the closed
/// form never see it: no DSL or schema field carries it.
/// </summary>
/// <remarks>
/// A null or empty set (<see cref="IsEmpty"/>) changes nothing: the template compiles exactly as before, and every engine
/// hook keeps its neutral result, so a trait-free creature sees the same random stream as in 0.7.1.
/// </remarks>
internal sealed record ArchetypeTraits
{
    public SlotPlan? Slots { get; init; }

    public MartialTraits? Martial { get; init; }

    public IReadOnlyList<AllyBuff> Buffs { get; init; } = [];

    public WildShapePlan? WildShape { get; init; }

    /// <summary>
    /// What an anti-magic field changes for this entry (lane ANTI, wave 2b, A1.6 and A2.6): its fallback weapon and the
    /// markers on its magical attacks. Set by the simulator's preparation only when the run has a field, so it is null in
    /// every run without one.
    /// </summary>
    public AntimagicTraits? Antimagic { get; init; }

    public static ArchetypeTraits None { get; } = new();

    public bool IsEmpty => Slots is null && Martial is null && Buffs.Count == 0 && WildShape is null && Antimagic is not { IsEmpty: false };
}

/// <summary>
/// An entry's anti-magic traits (lane ANTI): <see cref="Fallback"/>, a caster archetype's simple weapon for when its
/// spells are refused or worthless (A1.6), compiled as an attack in no queue; and <see cref="Markers"/>, which of its
/// attacks are a magic item or count as magical by a feature (A2.6), by attack name. Empty: no change.
/// </summary>
internal sealed record AntimagicTraits
{
    public ResolvedAttack? Fallback { get; init; }

    public IReadOnlyDictionary<string, AttackMarker> Markers { get; init; } = new Dictionary<string, AttackMarker>();

    public bool IsEmpty => Fallback is null && Markers.Count == 0;
}

/// <summary>
/// What a field takes from one attack (A2.6): a magic weapon's bonus (<see cref="MagicItemBonus"/>, lost with its magic in any
/// field) or a feature's "counts as magical" (<see cref="MagicalByFeature"/>, the 2014 Ki-Empowered Strike: lost in a full
/// field only).
/// </summary>
internal readonly record struct AttackMarker(int MagicItemBonus, bool MagicalByFeature);

/// <summary>What a plan spell is for. <see cref="Counter"/> (lane ANTI, A4: archetype Counterspell) is appended last, so no
/// earlier value changes; nothing serializes it.</summary>
internal enum SpellUse { Damage, Setup, Heal, Rider, BonusAttack, Shield, Buff, Counter }

/// <summary>What casting costs. None: a rider on a hit (2014 Divine Smite).</summary>
internal enum CastTime { Action, BonusAction, Reaction, None }

/// <summary>Which slot a cast spends. Best: every castable level is weighed (damage spells).</summary>
internal enum SlotChoice { Best, Lowest, Highest }

internal enum SpellDelivery { Save, Attack, AutoHit }

/// <summary>One pool: "slot:1".."slot:9" (ExpendsSlot true) or "arcanum:6".."arcanum:9" (Size 1, ExpendsSlot false).</summary>
internal sealed record SlotPool(string Name, int Level, int Size, bool ExpendsSlot);

/// <summary>One damage (or healing) part: dice at the base level ("8d6", "10d6+40"), its type, and the dice each upcast step adds.</summary>
internal sealed record SpellDamage(string Dice, string Type, string? UpcastDice = null);

/// <summary>One spell (or slot-spending feature) of a caster's plan: what it does, what it costs, and how it scales with the slot.</summary>
internal sealed record PlanSpell
{
    /// <summary>The spell's name as reports and uses_left name it ("Fireball").</summary>
    public required string Label { get; init; }

    public required SpellUse Use { get; init; }

    /// <summary>1-9.</summary>
    public required int BaseLevel { get; init; }

    /// <summary>The highest slot it may use.</summary>
    public int MaxLevel { get; init; } = 9;

    public CastTime CastingTime { get; init; } = CastTime.Action;

    /// <summary>False: 2014 Divine Smite (a feature that spends a slot, not a spell).</summary>
    public bool IsSpell { get; init; } = true;

    public bool Concentration { get; init; }

    public SlotChoice Choice { get; init; } = SlotChoice.Best;

    /// <summary>"arcanum:6" for an arcanum spell; null: the slot pools.</summary>
    public string? Pool { get; init; }

    /// <summary>Uses that spend nothing (2024 free smite, 2024 Hunter's Mark).</summary>
    public int FreeUses { get; init; }

    /// <summary>Set: this mark funds the definition's DSL modifier or attack of that name.</summary>
    public string? Modifier { get; init; }

    /// <summary>Heals: the upcast part only ("1d4", "healing").</summary>
    public IReadOnlyList<SpellDamage> Damage { get; init; } = [];

    /// <summary>Slot levels per upcast step.</summary>
    public int UpcastEvery { get; init; } = 1;

    /// <summary>The highest slot level that still adds dice (2014 smite: 4).</summary>
    public int UpcastCap { get; init; } = 9;

    public SpellDelivery Delivery { get; init; } = SpellDelivery.Save;

    /// <summary>"dex", "con", ...</summary>
    public string? SaveAbility { get; init; }

    public bool HalfOnSuccess { get; init; } = true;

    /// <summary>Creatures at BaseLevel (CombatantCompiler.AreaCount of its area, or a count).</summary>
    public int Targets { get; init; } = 1;

    /// <summary>Extra targets per level above BaseLevel (Chain Lightning, Bless).</summary>
    public int UpcastTargets { get; init; }

    /// <summary>Darts or rays per cast (Magic Missile 3).</summary>
    public int Count { get; init; } = 1;

    /// <summary>Extra darts per level (Magic Missile 1).</summary>
    public int UpcastCount { get; init; }

    /// <summary>Shield: 5.</summary>
    public int AcBonus { get; init; }
}

/// <summary>A caster's slots and the spells that spend them.</summary>
internal sealed record SlotPlan
{
    public required IReadOnlyList<SlotPool> Pools { get; init; }

    public required IReadOnlyList<PlanSpell> Spells { get; init; }

    /// <summary>"int", "wis", "cha".</summary>
    public required string CastingAbility { get; init; }

    /// <summary>S2-D2: keep one lowest slot for Shield or a heal.</summary>
    public bool KeepsReserve { get; init; }

    public int DcBonus { get; init; }

    /// <summary>2024 Innate Sorcery: ("Innate Sorcery", 1).</summary>
    public (string Modifier, int Bonus)? DcBonusWhileActive { get; init; }
}

/// <summary>The martial features the DSL cannot say. <see cref="For"/> lives in <c>MartialTraits.cs</c>.</summary>
internal sealed partial record MartialTraits
{
    /// <summary>The DSL advantage modifier's name.</summary>
    public string? RecklessSource { get; init; }

    /// <summary>0, 1 or 2 (d10s).</summary>
    public int BrutalStrikeDice { get; init; }

    /// <summary>0; 1 = Sundering from 13; 2 = Sundering and Staggering from 17.</summary>
    public int BrutalEffects { get; init; }

    public bool UncannyDodge { get; init; }

    public bool Evasion { get; init; }

    public int IndomitableUses { get; init; }

    /// <summary>2024: the fighter level; 2014: 0.</summary>
    public int IndomitableBonus { get; init; }

    /// <summary>The Rage setup modifier, its resistance types, and whether it ends on Incapacitated (2024 and level &lt; 15).</summary>
    public (string Setup, IReadOnlyList<string> Types, bool EndsOnIncapacitated)? Rage { get; init; }
}

internal enum AllyBuffKind { Bless, Inspiration, Aura }

/// <summary>A buff a caster gives its allies: Bless, Bardic Inspiration or Aura of Protection.</summary>
internal sealed record AllyBuff
{
    public required AllyBuffKind Kind { get; init; }

    public required string Label { get; init; }

    /// <summary>Bless: its spell facts (C01, slot, upcast targets); else null.</summary>
    public PlanSpell? Spell { get; init; }

    /// <summary>"1d4"; Inspiration "1d6".."1d12".</summary>
    public string? Dice { get; init; }

    /// <summary>Aura: Cha modifier, min 1.</summary>
    public int Amount { get; init; }

    public bool Attacks { get; init; }

    public bool Saves { get; init; }

    /// <summary>Bless 3 (+1 per slot level above 1st, from Spell.UpcastTargets).</summary>
    public int Targets { get; init; }

    public bool IncludesSelf { get; init; }

    public CastTime Cost { get; init; }

    public bool Concentration { get; init; }

    /// <summary>Inspiration uses; Bless: 0 (a slot).</summary>
    public int Uses { get; init; }

    /// <summary>Aura from 18.</summary>
    public bool WholeParty { get; init; }

    /// <summary>Aura: 2024 true (not incapacitated); 2014 false (conscious).</summary>
    public bool EndsOnIncapacitated { get; init; }
}
