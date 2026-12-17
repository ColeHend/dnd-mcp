using DndMcp.Domain.Simulation.Archetypes;

namespace DndMcp.Domain.Simulation;

/// <summary>
/// A caster archetype's slot plan, compiled once per run onto <see cref="PcBuild.Slots"/> by
/// <c>CombatantCompiler.AttachSlots</c> and shared read-only by every fight (Stage 2, 2.1).
///
/// <para>
/// The pools themselves are the template's <see cref="CombatantTemplate.PoolNames"/> and
/// <see cref="CombatantTemplate.PoolSizes"/>, the arrays monsters' spell slots already use, so a spent slot shows in
/// <see cref="Creature.PoolUsed"/>, the resources report and a resumed fight's <c>uses_left "slot:N"</c> with no new code.
/// This class holds what the turn needs to spend them: which pool is which slot level, the plan's damage options with
/// their dice worked out per slot level, and which DSL modifier each mark funds.
/// </para>
/// </summary>
internal sealed class PcSlotPlan
{
    public PcSlotPlan(SlotPlan plan)
    {
        Plan = plan;
        var spells = plan.Spells.Count;
        SpellPool = Enumerable.Repeat(-1, spells).ToArray();
        SpellPoolExpends = new bool[spells];
        Levels = new PlanLevel?[spells][];
        Steps = new RollPart?[spells];
    }

    public SlotPlan Plan { get; }

    /// <summary>Per slot level 0-9: the index of its "slot:N" pool, −1 when the caster has none of that level.</summary>
    public int[] SlotPool { get; } = Enumerable.Repeat(-1, 10).ToArray();

    /// <summary>Per plan spell: the index of its own pool (an arcanum spell's "arcanum:N"), −1 when it spends the slot pools.</summary>
    public int[] SpellPool { get; }

    /// <summary>
    /// Per plan spell: its own pool expends a spell slot (<see cref="SlotPool.ExpendsSlot"/>), so a cast from it counts for
    /// the 2024 one-slot rule. False for an arcanum pool, and for a spell that spends the slot pools (those always expend one).
    /// </summary>
    public bool[] SpellPoolExpends { get; }

    /// <summary>The plan spells with <see cref="SpellUse.Damage"/> and no <see cref="PlanSpell.Modifier"/>: the Action options of <c>PcAction</c>, in table order.</summary>
    public int[] DamageSpells { get; set; } = [];

    /// <summary>Per plan spell and slot level 0-9: a damage spell's dice, targets and darts at that level (null where it has none).</summary>
    public PlanLevel?[][] Levels { get; }

    /// <summary>
    /// Per plan spell: the dice one upcast step adds to the DSL modifier it funds: <see cref="SpellDamage.UpcastDice"/> of
    /// its first part, or for a heal that part's <see cref="SpellDamage.Dice"/> when it gives no upcast dice (a heal's mark
    /// carries only its upcast part). Null: no upcast.
    /// </summary>
    public RollPart?[] Steps { get; }

    /// <summary>The plan's Shield (<see cref="SpellUse.Shield"/>), −1 when it has none.</summary>
    public int Shield { get; set; } = -1;

    /// <summary>The plan's Counterspell (<see cref="SpellUse.Counter"/>, lane ANTI A4), −1 when it has none.</summary>
    public int Counter { get; set; } = -1;

    /// <summary>Per setup cost (<see cref="PcBuild.Setups"/>): the plan spell that funds it, or −1.</summary>
    public int[] SetupMark { get; set; } = [];

    /// <summary>Per save effect: the plan spell that funds it (Call Lightning's cast, Spirit Guardians' upcast dice), or −1.</summary>
    public int[] SaveMark { get; set; } = [];

    /// <summary>Per heal: the plan spell that funds it, or −1.</summary>
    public int[] HealMark { get; set; } = [];

    /// <summary>Per rider: the plan spell with <see cref="SpellUse.Rider"/> that funds it (Divine Smite), or −1.</summary>
    public int[] RiderMark { get; set; } = [];

    /// <summary>Per attack: the plan spell that pays its first use (Spiritual Weapon), or −1.</summary>
    public int[] AttackMark { get; set; } = [];

    /// <summary>The caster's spell save DC before <see cref="SlotPlan.DcBonusWhileActive"/>: 8 + PB + casting modifier + <see cref="SlotPlan.DcBonus"/>.</summary>
    public int SpellDc { get; set; }

    /// <summary>The caster's spell attack bonus: PB + casting modifier.</summary>
    public int SpellAttack { get; set; }

    /// <summary>The caster's spellcasting ability modifier: the 2014 Counterspell's ability check adds it (lane ANTI A4).</summary>
    public int CastingModifier { get; set; }

    /// <summary>The modifier number whose being up adds <see cref="DcBonusWhile"/> to the DC (2024 Innate Sorcery), or 0.</summary>
    public int DcBonusNumber { get; set; }

    public int DcBonusWhile { get; set; }
}

/// <summary>One damage spell at one slot level: its parts with the upcast dice added, how many creatures and darts.</summary>
internal sealed class PlanLevel
{
    public required RollPart[] Parts { get; init; }

    /// <summary>Creatures it can catch at this level (the enemies present cap it in the fight).</summary>
    public required int Targets { get; init; }

    /// <summary>Darts or rays per cast at this level (Magic Missile 3 at 1st, 4 at 2nd).</summary>
    public required int Count { get; init; }
}

/// <summary>
/// One fight's slot state for a creature with a <see cref="PcSlotPlan"/> (<see cref="Creature.SlotState"/>): the level each
/// funded modifier was cast at, the free uses left, which first-use casts are paid. Reset per fight.
/// </summary>
internal sealed class PcSlotState
{
    public PcSlotState(PcSlotPlan plan)
    {
        Plan = plan;
        var spells = plan.Plan.Spells.Count;
        CastLevel = new int[spells];
        FreeLeft = new int[spells];
        Paid = new bool[spells];
        Reset();
    }

    public PcSlotPlan Plan { get; }

    /// <summary>Per plan spell: the slot level it was last cast at this fight (0: not cast). A setup's ongoing damage reads it.</summary>
    public int[] CastLevel { get; }

    /// <summary>Per plan spell: <see cref="PlanSpell.FreeUses"/> not yet spent this fight.</summary>
    public int[] FreeLeft { get; }

    /// <summary>Per plan spell: its first-use cast is paid (Spiritual Weapon attacks free after that).</summary>
    public bool[] Paid { get; }

    // The spells-per-turn rule (Stage 2, 2.5, C01; Fight.Spells.cs). The flags belong to the turn SpellTurn names (the fight's
    // turn counter); on any other turn they read as clear, so nothing needs clearing at the start of a turn.

    /// <summary>The turn (<c>Fight._turnId</c>) the flags below were set on; −1 before the first spell this fight.</summary>
    public long SpellTurn { get; set; } = -1;

    /// <summary>2024: a spell slot was expended to cast a spell on <see cref="SpellTurn"/>.</summary>
    public bool SlotSpent { get; set; }

    /// <summary>2014: a spell was cast with a bonus action on <see cref="SpellTurn"/>.</summary>
    public bool BonusSpell { get; set; }

    /// <summary>2014: a spell other than an Action cantrip was cast on <see cref="SpellTurn"/> (plan spells are never cantrips).</summary>
    public bool OtherSpell { get; set; }

    /// <summary>Called from <see cref="Creature.Reset(int)"/> at the start of every fight.</summary>
    public void Reset()
    {
        Array.Clear(CastLevel);
        Array.Clear(Paid);
        SpellTurn = -1;
        SlotSpent = false;
        BonusSpell = false;
        OtherSpell = false;
        for (var i = 0; i < FreeLeft.Length; i++)
        {
            FreeLeft[i] = Plan.Plan.Spells[i].FreeUses;
        }
    }
}
