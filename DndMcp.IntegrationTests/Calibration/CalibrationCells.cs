using DndMcp.Domain.Encounters;

namespace DndMcp.IntegrationTests.Calibration;

/// <summary>One party entry of a calibration cell: an archetype at a level, in copies.</summary>
internal sealed record CellMember(string Archetype, int Level, int Count = 1);

/// <summary>One enemy entry of a calibration cell: an SRD monster by name, in copies (at most 20 an entry, as the tool takes).</summary>
internal sealed record CellFoe(string Monster, int Count);

/// <summary>
/// One cell of the calibration battery (Stage 2 contract 7.1, C3): a fight the simulator runs at seed 42, or a single
/// archetype against the table dummy (<see cref="DummyLevel"/> set), whose number is its damage per round over three
/// rounds. Every party member and every monster is in <see cref="Edition"/>, the fight's rules too.
/// </summary>
internal sealed record CalibrationCell(
    string Id,
    string Block,
    string Edition,
    IReadOnlyList<CellMember> Party,
    IReadOnlyList<CellFoe> Enemies,
    string? MagicWeapons = null,
    int? DummyLevel = null)
{
    public bool IsDpr => DummyLevel is not null;

    /// <summary>10,000 fights a win-rate cell (a 3-point move is about 4 standard deviations), 4,000 a dummy cell (U-BASE's).</summary>
    public int Iterations => IsDpr ? 4_000 : 10_000;

    public string Describe() => IsDpr
        ? $"{Party[0].Archetype} L{Party[0].Level} ({Edition}) vs the dummy"
        : $"{string.Join(", ", Party.Select(p => p.Count > 1 ? $"{p.Count} {p.Archetype} L{p.Level}" : $"{p.Archetype} L{p.Level}"))} vs " +
          $"{string.Join(", ", Enemies.Select(e => $"{e.Count} {e.Monster}"))} ({Edition})";
}

/// <summary>
/// The battery's cells (contract 7.1, C3), built by the same rules as the U-BASE generators (<c>gen1.py</c>,
/// <c>gen234.py</c>, <c>gen2b.py</c>) so that every 2024 cell is exactly a U-BASE call and the 0.7.1 numbers stay
/// comparable. The standard party is a fighter, a cleric, a rogue and a wizard.
/// </summary>
internal static class CalibrationCells
{
    public const string E2014 = "2014";
    public const string E2024 = "2024";

    public static readonly string[] StandardParty = ["fighter", "cleric", "rogue", "wizard"];

    /// <summary>The twelve archetypes, in the order every table prints them.</summary>
    public static readonly string[] Archetypes =
        ["fighter", "barbarian", "paladin", "ranger", "rogue", "monk", "cleric", "druid", "wizard", "sorcerer", "warlock", "bard"];

    /// <summary>The table dummy's AC by level (<c>rules://tables/dpr-targets-by-level</c>), 1-20.</summary>
    public static readonly int[] DummyAc = [13, 13, 13, 14, 15, 15, 15, 16, 16, 17, 17, 17, 18, 18, 18, 18, 19, 19, 19, 19];

    /// <summary>The table dummy's every save bonus by level (the table's typical save), 1-20.</summary>
    public static readonly int[] DummySave = [0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 7, 8, 8, 9, 9];

    // gen1.py's tables: XP by monster, the solo candidates, the levels and their per-character 2024 budgets, and the group
    // and swarm monster per level.
    private static readonly Dictionary<string, int> Xp = new(StringComparer.Ordinal)
    {
        ["Brown Bear"] = 200, ["Bugbear Warrior"] = 200, ["Ogre"] = 450, ["Owlbear"] = 700, ["Ettin"] = 1100, ["Hill Giant"] = 1800,
        ["Chimera"] = 2300, ["Stone Giant"] = 2900, ["Frost Giant"] = 3900, ["Fire Giant"] = 5000, ["Young Red Dragon"] = 5900,
        ["Behir"] = 7200, ["Erinyes"] = 8400, ["Adult White Dragon"] = 10000, ["Adult Black Dragon"] = 11500,
        ["Adult Green Dragon"] = 13000, ["Adult Blue Dragon"] = 15000, ["Adult Red Dragon"] = 18000, ["Balor"] = 22000,
        ["Ancient White Dragon"] = 25000, ["Ancient Black Dragon"] = 33000, ["Ancient Green Dragon"] = 41000,
        ["Ancient Blue Dragon"] = 50000, ["Ancient Red Dragon"] = 62000, ["Bandit"] = 25, ["Goblin Warrior"] = 50, ["Gnoll Warrior"] = 100,
    };

    private static readonly string[] Solos =
    [
        "Brown Bear", "Ogre", "Owlbear", "Ettin", "Hill Giant", "Chimera", "Stone Giant", "Frost Giant", "Fire Giant", "Young Red Dragon",
        "Behir", "Erinyes", "Adult White Dragon", "Adult Black Dragon", "Adult Green Dragon", "Adult Blue Dragon", "Adult Red Dragon",
        "Balor", "Ancient White Dragon", "Ancient Black Dragon", "Ancient Green Dragon", "Ancient Blue Dragon", "Ancient Red Dragon",
    ];

    private static readonly int[] B1Levels = [1, 3, 5, 8, 11, 15, 20];

    private static readonly string[] Bands = ["Low", "Moderate", "High"];

    private static readonly Dictionary<int, string> Group = new()
    {
        [1] = "Gnoll Warrior", [3] = "Bugbear Warrior", [5] = "Ogre", [8] = "Owlbear", [11] = "Hill Giant", [15] = "Frost Giant", [20] = "Adult White Dragon",
    };

    private static readonly Dictionary<int, string> Swarm = new()
    {
        [1] = "Bandit", [3] = "Goblin Warrior", [5] = "Gnoll Warrior", [8] = "Bugbear Warrior", [11] = "Ogre", [15] = "Owlbear", [20] = "Hill Giant",
    };

    /// <summary>The ids of the always-on smoke test's twelve cells (contract 7.1, C2), in its order.</summary>
    public static readonly string[] SmokeIds =
    [
        "B1/L3-Moderate-group",
        "B1/L8-Moderate-group",
        "B1/L15-Moderate-group",
        "B1/L3-Low-swarm",
        "2a/2024/L3-wizard",
        "check/iron-golem-L10",
        "check/iron-golem-L11",
        "check/iron-golem-L10-plus1",
        "2a/2024/L8-druid",
        "2a/2024/L15-bard",
        "2b/2024/L20-wizard",
        "2b/2014/L17-barbarian",
    ];

    public static IReadOnlyList<CalibrationCell> All { get; } = Build();

    public static IReadOnlyDictionary<string, CalibrationCell> ById { get; } = All.ToDictionary(c => c.Id, StringComparer.Ordinal);

    public static IReadOnlyList<CalibrationCell> Smoke { get; } = SmokeIds.Select(id => ById[id]).ToList();

    private static List<CalibrationCell> Build()
    {
        var cells = new List<CalibrationCell>();
        cells.AddRange(B1());
        cells.AddRange(B1For2014());
        cells.AddRange(Parity());
        cells.AddRange(Dummy());
        cells.AddRange(PartySize());
        cells.AddRange(MixedLevel());
        cells.AddRange(Checks());
        return cells;
    }

    private static List<CellMember> Standard(int level) => [.. StandardParty.Select(a => new CellMember(a, level))];

    // gen1.py's ents(): counts above 20 split into entries of 20 and the rest.
    private static List<CellFoe> Entries(string monster, int count)
    {
        var entries = new List<CellFoe>();
        for (var left = count; left > 0; left -= 20)
        {
            entries.Add(new CellFoe(monster, Math.Min(20, left)));
        }

        return entries;
    }

    /// <summary>B1: U-BASE's battery 1 exactly (gen1.py): 7 levels × Low/Moderate/High × solo, group and swarm, 2024.</summary>
    private static IEnumerable<CalibrationCell> B1()
    {
        foreach (var level in B1Levels)
        {
            var perCharacter = EncounterTables2024.XpBudget(level);
            long[] budgets = [perCharacter.Low, perCharacter.Moderate, perCharacter.High];
            for (var b = 0; b < Bands.Length; b++)
            {
                var budget = (int)budgets[b] * 4;
                var solo = Solos.Where(m => Xp[m] <= budget).MaxBy(m => Xp[m])!;
                var group = Group[level];
                var swarm = Swarm[level];
                (string Mix, List<CellFoe> Foes)[] mixes =
                [
                    ("solo", [new CellFoe(solo, 1)]),
                    ("group", Entries(group, Math.Max(budget / Xp[group], 1))),
                    ("swarm", Entries(swarm, Math.Min(36, budget / Xp[swarm]))),
                ];
                foreach (var (mix, foes) in mixes)
                {
                    yield return new CalibrationCell($"B1/L{level}-{Bands[b]}-{mix}", "B1", E2024, Standard(level), foes);
                }
            }
        }
    }

    /// <summary>
    /// B1-2014: the standard party in 2014 against 2014 stat blocks, at levels 3, 5, 8, 11 and 15: a Medium and a Hard group
    /// and a Medium solo, by contract 7.1's worked table (the largest count whose multiplied XP gets the label from
    /// <see cref="Encounter2014.Assess"/>; at level 11 no count of Hill Giants is Medium, so the largest below it). The label
    /// each cell prints is computed from the stat blocks, not copied from here.
    /// </summary>
    private static IEnumerable<CalibrationCell> B1For2014()
    {
        (int Level, string Monster, int Medium, int Hard, string Solo)[] rows =
        [
            (3, "Bugbear", 2, 3, "Owlbear"),
            (5, "Ogre", 3, 4, "Stone Giant"),
            (8, "Owlbear", 3, 5, "Fire Giant"),
            (11, "Hill Giant", 2, 3, "Erinyes"),
            (15, "Frost Giant", 2, 3, "Adult Blue Dragon"),
        ];
        foreach (var (level, monster, medium, hard, solo) in rows)
        {
            yield return new CalibrationCell($"B1-2014/L{level}-Medium-group", "B1-2014", E2014, Standard(level), [new CellFoe(monster, medium)]);
            yield return new CalibrationCell($"B1-2014/L{level}-Hard-group", "B1-2014", E2014, Standard(level), [new CellFoe(monster, hard)]);
            yield return new CalibrationCell($"B1-2014/L{level}-Medium-solo", "B1-2014", E2014, Standard(level), [new CellFoe(solo, 1)]);
        }
    }

    /// <summary>2a: four copies of each archetype at levels 3, 8 and 15 against gen234.py's opponents, in each edition.</summary>
    private static IEnumerable<CalibrationCell> Parity()
    {
        (int Level, CellFoe Foe)[] opponents = [(3, new CellFoe("Ogre", 2)), (8, new CellFoe("Hill Giant", 3)), (15, new CellFoe("Frost Giant", 5))];
        foreach (var edition in new[] { E2024, E2014 })
        {
            foreach (var (level, foe) in opponents)
            {
                foreach (var archetype in Archetypes)
                {
                    yield return new CalibrationCell($"2a/{edition}/L{level}-{archetype}", "2a", edition, [new CellMember(archetype, level, 4)], [foe]);
                }
            }
        }
    }

    /// <summary>2b: each archetype alone against the table dummy at every level 1-20, in each edition (gen2b.py's <c>all-</c> calls).</summary>
    private static IEnumerable<CalibrationCell> Dummy()
    {
        foreach (var edition in new[] { E2024, E2014 })
        {
            for (var level = 1; level <= 20; level++)
            {
                foreach (var archetype in Archetypes)
                {
                    yield return new CalibrationCell($"2b/{edition}/L{level}-{archetype}", "2b", edition, [new CellMember(archetype, level)], [], DummyLevel: level);
                }
            }
        }
    }

    /// <summary>
    /// Party size: three members (fighter, cleric, wizard) and five (the standard party and a bard) at levels 5 and 11, against
    /// the level's group monster filling that party's 2024 Low, Moderate and High budget (count = budget ÷ XP).
    /// </summary>
    private static IEnumerable<CalibrationCell> PartySize()
    {
        (int Size, string[] Members)[] parties = [(3, ["fighter", "cleric", "wizard"]), (5, ["fighter", "cleric", "rogue", "wizard", "bard"])];
        foreach (var (size, members) in parties)
        {
            foreach (var level in new[] { 5, 11 })
            {
                var perCharacter = EncounterTables2024.XpBudget(level);
                long[] budgets = [perCharacter.Low, perCharacter.Moderate, perCharacter.High];
                for (var b = 0; b < Bands.Length; b++)
                {
                    var monster = Group[level];
                    var count = (int)Math.Max(budgets[b] * size / Xp[monster], 1);
                    yield return new CalibrationCell(
                        $"size/{size}/L{level}-{Bands[b]}", "Party size", E2024, [.. members.Select(m => new CellMember(m, level))], Entries(monster, count));
                }
            }
        }
    }

    /// <summary>Mixed level: the standard party at levels 4, 5, 5 and 6 against Ogres filling the summed 2024 budgets.</summary>
    private static IEnumerable<CalibrationCell> MixedLevel()
    {
        int[] levels = [4, 5, 5, 6];
        var budget = levels.Aggregate(XpBudget2024.Zero, (sum, l) => sum + EncounterTables2024.XpBudget(l));
        long[] budgets = [budget.Low, budget.Moderate, budget.High];
        var party = StandardParty.Select((a, i) => new CellMember(a, levels[i])).ToList();
        for (var b = 0; b < Bands.Length; b++)
        {
            yield return new CalibrationCell($"mixed/L4-5-5-6-{Bands[b]}", "Mixed level", E2024, party, [new CellFoe("Ogre", (int)(budgets[b] / Xp["Ogre"]))]);
        }
    }

    /// <summary>
    /// Checks: the 2014 Iron Golem (immune to nonmagical weapons) against the 2014 party at level 10 (plain weapons by
    /// default), level 11 (a +1 weapon from 11) and level 10 with <c>magic_weapons "+1"</c>.
    /// </summary>
    private static IEnumerable<CalibrationCell> Checks()
    {
        CellFoe[] golem = [new CellFoe("Iron Golem", 1)];
        yield return new CalibrationCell("check/iron-golem-L10", "Checks", E2014, Standard(10), golem);
        yield return new CalibrationCell("check/iron-golem-L11", "Checks", E2014, Standard(11), golem);
        yield return new CalibrationCell("check/iron-golem-L10-plus1", "Checks", E2014, Standard(10), golem, MagicWeapons: "+1");
    }
}
