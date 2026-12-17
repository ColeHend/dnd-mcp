using V = DndMcp.Domain.Features.DslValues;

namespace DndMcp.Domain.Simulation;

/// <summary>
/// Everything about a run that every fight shares, compiled once and read-only across threads: the creatures, the
/// entries they came from, the fight's rules and the policies.
/// </summary>
internal sealed class FightSetup
{
    public required CombatantTemplate[] Templates { get; init; }

    /// <summary>Per entry (party entries first): the ids of its creatures. Identical creatures of one entry share an initiative roll.</summary>
    public required int[][] Entries { get; init; }

    /// <summary>"2014" or "2024": surprise, exhaustion, the concentration DC cap and 2024 Grappled's penalty follow it.</summary>
    public required string Edition { get; init; }

    public bool Is2024 => Edition == V.Editions.E2024;

    public required string Surprise { get; init; }

    public required int RoundCap { get; init; }

    public required string PartyTargeting { get; init; }

    public required string EnemyTargeting { get; init; }

    public required string LegendaryResistance { get; init; }

    public required string Healing { get; init; }

    public required bool FinishDowned { get; init; }

    public required bool PcsWinTies { get; init; }

    /// <summary>
    /// A resumed fight's turn order (creature ids, <see cref="FightResume"/>), used instead of rolling initiative; null rolls
    /// it. Skipping the roll entirely (not just its result) matters: the roll draws a die and a tiebreak per entry, so a
    /// half skip would shift every later draw.
    /// </summary>
    public int[]? FixedOrder { get; init; }

    /// <summary>The position in the order whose turn the first round starts at (a resume's turn-holder; 0 in a fresh fight).</summary>
    public int StartAt { get; init; }

    /// <summary>The round the fight starts in, for the log (the round cap and the reported rounds count it as 1).</summary>
    public int StartRound { get; init; } = 1;

    /// <summary>
    /// Some creature starts from a live state (<see cref="CombatantTemplate.Start"/>) or the order is fixed: the fight is
    /// checked for a side already beaten before its first turn. A fresh fight never is, so its first turn is untouched.
    /// </summary>
    public bool Seeded { get; init; }

    /// <summary>The dummy harness: fixed turn order, the build always attacks dummy 0, the fight never ends early.</summary>
    public bool Dummy { get; init; }

    /// <summary>The harness: the chance Cleave finds its second creature on a turn (the closed form's second_target_rate).</summary>
    public double SecondTargetRate { get; init; }

    /// <summary>The harness: the id of Cleave's second creature (no starting condition), or −1.</summary>
    public int CleaveDummy { get; init; } = -1;

    /// <summary>The harness: how many dummies share the target's stats (a save effect's target count).</summary>
    public int MainDummies { get; init; } = 1;

    /// <summary>
    /// The compiled <c>antimagic</c> input (lane ANTI): fields, creature traits and objects. Null when the input is absent or
    /// both its lists are empty; every ANTI hook that needs a field returns at its first line then.
    /// </summary>
    public FieldPlan? Fields { get; init; }

    /// <summary>
    /// Per creature id, its own targeting policy (<c>policies creatures</c>, Stage 3 item 3.5); null where its side's applies,
    /// and null when the run has no map.
    /// </summary>
    public string?[]? CreatureTargeting { get; init; }

    public string Targeting(int side) => side == 0 ? PartyTargeting : EnemyTargeting;

    /// <summary>
    /// The policy <paramref name="c"/> picks its targets by: its own when the run's map names it, else its side's. The bounds
    /// check matters because objects have ids after the templates (they never pick targets, but a stray call must not throw).
    /// </summary>
    public string Targeting(Creature c) => CreatureTargeting is { } own && c.Id < own.Length && own[c.Id] is { } p ? p : Targeting(c.Side);

    // CanCounter's answer per side, bit 0 the party and bit 1 the enemies; −1 until first asked. Worked out from the templates,
    // which never change, so a race between fights on two threads only writes the same value twice.
    private int _counterSides = -1;

    /// <summary>
    /// Whether side <paramref name="side"/> has a creature that can counterspell (lane ANTI A4, decision 57, B46): a template
    /// on that side whose slot plan holds a <c>SpellUse.Counter</c> spell. A4's guard: when a caster's opponents have none,
    /// the Counterspell part of the spell gate returns at its first line. Derived from <see cref="Templates"/> on first use
    /// (so no site that builds a setup needs a change) and cached; draws no die.
    /// </summary>
    public bool CanCounter(int side)
    {
        var sides = _counterSides;
        if (sides < 0)
        {
            sides = 0;
            foreach (var t in Templates)
            {
                if (t.Pc?.Slots is { Counter: >= 0 } || t.Counters.Length > 0) // Stage 3: a monster's Counterspell reaction
                {
                    sides |= 1 << t.Side;
                }
            }

            _counterSides = sides;
        }

        return (sides & (1 << side)) != 0;
    }

    // SpellShielded's answer per side, bit 0 the party and bit 1 the enemies; −1 until first asked (as _counterSides).
    private int _shieldSides = -1;

    /// <summary>
    /// Stage 3: whether side <paramref name="side"/> has a creature that spells can fail against: a template with a spell
    /// immunity level or Greater Magic Resistance. The guard of every spell-shield hook (H7): a fight where it is false takes
    /// today's path with no new work and no die. Derived from <see cref="Templates"/> on first use and cached.
    /// </summary>
    public bool SpellShielded(int side)
    {
        var sides = _shieldSides;
        if (sides < 0)
        {
            sides = 0;
            foreach (var t in Templates)
            {
                if (t.SpellImmuneUpTo >= 0 || t.GreaterMagicResistance)
                {
                    sides |= 1 << t.Side;
                }
            }

            _shieldSides = sides;
        }

        return (sides & (1 << side)) != 0;
    }
}

/// <summary>How one fight ended.</summary>
internal readonly record struct FightOutcome(string Outcome, int Rounds);
