using System.Collections.Concurrent;
using System.Text.Json.Serialization;
using DndMcp.Domain.Encounters;
using DndMcp.Domain.Features;
using DndMcp.Domain.Simulation;
using DndMcp.Hosting;

namespace DndMcp.IntegrationTests.Calibration;

/// <summary>
/// What one cell measured, as the snapshot keeps it: percentages and rounds for a fight, damage per round for a dummy cell,
/// rounded to two decimals. <see cref="Label"/> (the XP budget's word for the fight, mapped to D8's four bands) is
/// recomputed on every run and never compared.
/// </summary>
internal sealed record CellResult
{
    [JsonPropertyName("win")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Win { get; init; }

    [JsonPropertyName("defeat")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Defeat { get; init; }

    [JsonPropertyName("dies_or_dying")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? DiesOrDying { get; init; }

    /// <summary>The party's win with the enemies on focus fire (the sensitivity pass); null when the pass was skipped.</summary>
    [JsonPropertyName("win_ff")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? WinFocusFire { get; init; }

    [JsonPropertyName("defeat_ff")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? DefeatFocusFire { get; init; }

    [JsonPropertyName("rounds")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Rounds { get; init; }

    [JsonPropertyName("dpr")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Dpr { get; init; }

    [JsonIgnore]
    public string? Label { get; init; }
}

/// <summary>
/// Runs calibration cells in-process (contract 7.1, C1): each cell becomes a <see cref="SimulationSpec"/> built with the
/// public Domain API (archetype entries, seed 42), its monsters normalized by the host's <see cref="StatBlockService"/> (the
/// stat blocks <c>balance_simulate</c> fights), and its numbers are read from the <see cref="SimulationReport"/> object,
/// never from the result's text. Win-rate cells run with <see cref="SimulationSpec.Sensitivity"/> on, as the tool does,
/// so the snapshot also keeps the win with the enemies on focus fire.
/// </summary>
internal sealed class CalibrationRunner(StatBlockService statBlocks)
{
    public const ulong Seed = 42;

    private const int DummyRounds = 3;

    private readonly ConcurrentDictionary<(string Monster, string Edition), StatBlock> _blocks = new();

    public async Task<StatBlock> BlockAsync(string monster, string edition)
    {
        if (_blocks.TryGetValue((monster, edition), out var cached))
        {
            return cached;
        }

        var block = (await statBlocks.ResolveAsync(monster, edition, null, CancellationToken.None)).Block;
        if (block.Edition != edition)
        {
            throw new InvalidOperationException($"{monster} resolved to {block.Ref}, not a {edition} stat block.");
        }

        return _blocks[(monster, edition)] = block;
    }

    public async Task<SimulationSpec> SpecAsync(CalibrationCell cell)
    {
        var party = cell.Party
            .Select(m => new SimulationCombatant(new CombatantSpec { Archetype = m.Archetype, Level = m.Level, Edition = cell.Edition, Count = m.Count }))
            .ToList();
        var enemies = new List<SimulationCombatant>();
        if (cell.DummyLevel is { } level)
        {
            enemies.Add(new SimulationCombatant(Dummy(level, cell.Edition)));
        }

        foreach (var foe in cell.Enemies)
        {
            var block = await BlockAsync(foe.Monster, cell.Edition);
            enemies.Add(new SimulationCombatant(new CombatantSpec { Monster = foe.Monster, Count = foe.Count, Edition = cell.Edition }, block));
        }

        return new SimulationSpec
        {
            Party = party,
            Enemies = enemies,
            Iterations = cell.Iterations,
            RoundCap = cell.IsDpr ? DummyRounds : SimulationLimits.DefaultRoundCap,
            Edition = cell.Edition,
            MagicWeapons = cell.MagicWeapons,
            Sensitivity = !cell.IsDpr,
        };
    }

    public async Task<CellResult> RunAsync(CalibrationCell cell)
    {
        var report = Simulator.Run(await SpecAsync(cell), Seed);
        if (cell.IsDpr)
        {
            return DprResult(report);
        }

        var sensitivity = report.Sensitivity is { Skipped: false } s ? s : null;
        return new CellResult
        {
            Win = Percent(report.PartyWins.Estimate),
            Defeat = Percent(report.PartyDefeated.Estimate),
            DiesOrDying = Percent(report.AnyPartyDeadOrDying.Estimate),
            WinFocusFire = sensitivity is null ? null : Percent(sensitivity.PartyWins.Estimate),
            DefeatFocusFire = sensitivity is null ? null : Percent(sensitivity.PartyDefeated.Estimate),
            Rounds = Round(report.Rounds.Mean.Mean),
            Label = await LabelAsync(cell),
        };
    }

    /// <summary>A dummy cell's number: the party member's mean damage dealt a fight ÷ the 3-round cap.</summary>
    public static CellResult DprResult(SimulationReport report) =>
        new() { Dpr = Round(report.Combatants.First(c => c.Side == "party").DamageDealt.Mean / DummyRounds) };

    /// <summary>
    /// The fight's XP label as one of D8's four bands (contract 7.1, Labels): 2024 from the domain's budget (Beyond High is
    /// Deadly); 2014 from <see cref="Encounter2014.Assess"/> (Trivial and Easy are Low, Medium Moderate, Hard High).
    /// </summary>
    public async Task<string> LabelAsync(CalibrationCell cell)
    {
        var levels = cell.Party.SelectMany(m => Enumerable.Repeat(m.Level, m.Count)).ToList();
        var monsters = new List<EncounterMonster>();
        foreach (var foe in cell.Enemies)
        {
            var block = await BlockAsync(foe.Monster, cell.Edition);
            monsters.Add(new EncounterMonster(block.Name, block.Ref, block.ChallengeRating, block.Xp, foe.Count));
        }

        var difficulty = cell.Edition == CalibrationCells.E2024 ? Encounter2024.Assess(levels, monsters).Difficulty : Encounter2014.Assess(levels, monsters).Difficulty;
        return difficulty switch
        {
            EncounterDifficulty.Trivial or EncounterDifficulty.Easy or EncounterDifficulty.Low => D8.Bands[0],
            EncounterDifficulty.Medium or EncounterDifficulty.Moderate => D8.Bands[1],
            EncounterDifficulty.Hard or EncounterDifficulty.High => D8.Bands[2],
            _ => D8.Bands[3],
        };
    }

    /// <summary>
    /// U-BASE's table dummy (gen2b.py): a 5,000 HP build whose one attack cannot hit (so it never takes the Dodge), with the
    /// level's AC and every save at the level's typical bonus.
    /// </summary>
    private static CombatantSpec Dummy(int level, string edition)
    {
        var editionField = edition == CalibrationCells.E2014 ? "\"edition\": \"2014\", " : string.Empty;
        var build = DslJson.Deserialize<BuildSpec>(
            $$"""{ "name": "Dummy", "level": 1, {{editionField}}"attacks": [{ "name": "Poke", "damage": "1", "to_hit": { "total": -10 } }] }""", "build");
        var save = CalibrationCells.DummySave[level - 1];
        return new CombatantSpec
        {
            Name = "Dummy",
            Build = build,
            Hp = 5_000,
            Ac = CalibrationCells.DummyAc[level - 1],
            Saves = new SavesSpec { Str = save, Dex = save, Con = save, Int = save, Wis = save, Cha = save },
        };
    }

    private static double Percent(double share) => Round(share * 100);

    private static double Round(double value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
}

/// <summary>
/// Lane D's D8 bands from the party-defeated rate: Low under 2%, Moderate under 15%, High 15-40%, Deadly over 40%.
/// </summary>
internal static class D8
{
    public static readonly string[] Bands = ["Low", "Moderate", "High", "Deadly"];

    public static int Band(double defeatPercent) => defeatPercent < 2 ? 0 : defeatPercent < 15 ? 1 : defeatPercent <= 40 ? 2 : 3;

    public static int Index(string band) => Array.IndexOf(Bands, band);

    /// <summary>"=" when the band is the label, else "harsher+N" or "easier-N".</summary>
    public static string Agreement(string label, double defeatPercent)
    {
        var off = Band(defeatPercent) - Index(label);
        return off == 0 ? "=" : off > 0 ? $"harsher+{off}" : $"easier{off}";
    }
}
