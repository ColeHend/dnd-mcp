using DndMcp.IntegrationTests.Infrastructure;
using Xunit;
using Xunit.Abstractions;

namespace DndMcp.IntegrationTests;

/// <summary>
/// Invariant (Stage 3 item 3.4): through the real client, the anti-magic result line says what each stone's burst did, a
/// monster with a death burst gets a note with what its burst did per burst, the replay shows an object's burst with its own
/// totals, and the encounter stays a typical result under 8,000 characters.
/// </summary>
public sealed class SimulateBurstToolTests : IClassFixture<McpServerHarness>
{
    private readonly McpServerHarness _server;
    private readonly ITestOutputHelper _output;

    public SimulateBurstToolTests(McpServerHarness server, ITestOutputHelper output)
    {
        _server = server;
        _output = output;
    }

    /// <summary>The encounter call gives the Set Stone's burst figures, and its length stays under the typical result's 8,000.</summary>
    [Fact]
    public async Task EncounterCall_SaysWhatTheSetStonesBurstDid_AndStaysUnder8000()
    {
        var text = await SimulateToolTests.SimulateAsync(_server, SimulateAntimagicToolTests.EncounterCall);

        _output.WriteLine($"{text.Length} characters");
        Assert.Matches(@"Set Stone's burst, each time: \d+\.\d of the party caught, \d+\.\d HP removed in all, \d\.\d\d dropped to 0 HP", text);
        Assert.Contains("untouched; bursts hit only the other side's nearest line.", text, StringComparison.Ordinal);
        Assert.True(text.Length < 8_000, $"{text.Length} characters");
    }

    /// <summary>Four 2024 Magma Mephits against a level 3 party: the death-burst note, once, with its figures and the creature count.</summary>
    [Fact]
    public async Task MagmaMephits_GetADeathBurstNote()
    {
        var text = await SimulateToolTests.SimulateAsync(_server,
            """{"party": [{"archetype": "fighter", "level": 3}, {"archetype": "cleric", "level": 3}, {"archetype": "wizard", "level": 3}, {"archetype": "rogue", "level": 3}],""" +
            """ "enemies": [{"monster": "Magma Mephit", "count": 4}], "edition": "2024", "iterations": 500, "seed": 7}""");

        _output.WriteLine(text);
        Assert.Matches(@"Magma Mephit's Death Burst went off \d\.\d times a fight \(4 creatures\); each time: \d\.\d of the party caught, \d+\.\d HP removed in all, \d\.\d\d dropped to 0 HP", text);
        var example = text.Split('\n').First(l => l.Contains("Magma Mephit's Death Burst went off", StringComparison.Ordinal));
        _output.WriteLine($"death-burst note: {example.Length} characters");
    }

    /// <summary>
    /// The replay of an antimagic run shows the stone's header (not the doubled name), its own totals line, and a summary line
    /// per object; a death burst's replay lines are as they were (no total line).
    /// </summary>
    [Fact]
    public async Task Replay_ShowsTheStonesBurst_WithItsTotals()
    {
        var text = await SimulateToolTests.SimulateAsync(_server, SimulateAntimagicToolTests.EncounterCall.Replace("\"seed\": 1209", "\"seed\": 1209, \"replay\": 1", StringComparison.Ordinal));

        Assert.DoesNotContain("Set Stone's Set Stone", text, StringComparison.Ordinal);
        Assert.Contains("\n  Set Stone bursts\n", text, StringComparison.Ordinal);
        Assert.Contains("\n    Set Stone's burst: 4 caught, 46 HP removed, none dropped to 0 HP\n", text, StringComparison.Ordinal);
        Assert.Contains("\n- Worn Stone (enemy object): carried, not destroyed\n- Set Stone (enemy object): destroyed in round 1; its burst caught 4 and removed 46 HP", text, StringComparison.Ordinal);
    }

    /// <summary>A death burst's replay log has the old header and no total line.</summary>
    [Fact]
    public async Task Replay_OfADeathBurst_KeepsItsOldLines()
    {
        var text = await SimulateToolTests.SimulateAsync(_server,
            """{"party": [{"archetype": "fighter", "level": 3}, {"archetype": "cleric", "level": 3}], "enemies": [{"monster": "Magma Mephit", "count": 2}],""" +
            """ "edition": "2024", "iterations": 50, "seed": 7, "replay": 1}""");

        Assert.Contains("\n  Magma Mephit's Death Burst\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("'s burst:", text, StringComparison.Ordinal);
    }
}
