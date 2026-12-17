using System.Text;
using System.Text.Json;
using DndMcp.IntegrationTests.Infrastructure;
using Xunit;
using Xunit.Abstractions;

namespace DndMcp.IntegrationTests;

/// <summary>
/// Invariant (Stage 3, lane SURFACE): <c>balance_simulate</c>'s published strings and its result room are what the
/// contract measured. The schema is counted as a client reads it (S1); <c>custom_monsters</c> and an entry's
/// <c>features</c> bind (wave 0: read by nothing yet); and a result no longer spends characters on lines that say nothing
/// about the fight (S6: the frightened line, the <c>legendary_resistance</c> policy row, and the monster-behaviour line's
/// second sentence when no stat-block monster imposes a condition). The JSON report keeps every line
/// (<c>SurfaceIdleTests</c>).
/// </summary>
public sealed class SimulateStage3SurfaceTests : IClassFixture<McpServerHarness>
{
    private const string FrightenedLine = "Frightened and charmed ignore line of sight";

    private const string ConditionSentence = "A condition an action imposes";

    private readonly McpServerHarness _server;
    private readonly ITestOutputHelper _output;

    public SimulateStage3SurfaceTests(McpServerHarness server, ITestOutputHelper output)
    {
        _server = server;
        _output = output;
    }

    private Task<string> Simulate(string call) => SimulateToolTests.SimulateAsync(_server, call);

    /// <summary>
    /// What Python's <c>json.dumps(value, separators=(',', ':'), ensure_ascii=False)</c> writes, counted by hand: the
    /// reference the contract measured the budget with (22,409 on 0.7.2). Only quotes, backslashes and control characters
    /// are escaped; everything else, non-ASCII included, counts as itself.
    /// </summary>
    private static int PythonLength(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Object => 2 + e.EnumerateObject().Sum(p => StringLength(p.Name) + 1 + PythonLength(p.Value)) + Math.Max(0, e.EnumerateObject().Count() - 1),
        JsonValueKind.Array => 2 + e.EnumerateArray().Sum(PythonLength) + Math.Max(0, e.GetArrayLength() - 1),
        JsonValueKind.String => StringLength(e.GetString()!),
        _ => e.GetRawText().Length,
    };

    private static int StringLength(string text) => 2 + text.Sum(c => c switch
    {
        '"' or '\\' or '\n' or '\r' or '\t' or '\b' or '\f' => 2,
        < ' ' => 6,
        _ => 1,
    });

    [Fact]
    public void DecodedLength_IsWhatTheReferenceCounts()
    {
        // Known cases first: a quote costs 2 escaped and the relaxed writer keeps the rest as written.
        var small = JsonDocument.Parse("""{"a": ["x\"y", "<&+é>", 1.5, true, null, {}], "b": "\n"}""").RootElement;
        Assert.Equal("""{"a":["x\"y","<&+é>",1.5,true,null,{}],"b":"\n"}""".Length, PythonLength(small));
        Assert.Equal(PythonLength(small), ServerSurfaceTests.DecodedLength(small));
    }

    [Fact]
    public async Task DecodedLength_OnThePublishedSchema_EqualsTheReferenceCount()
    {
        // Contract S1: the helper the schema pin uses must count what the reference counts on the real schema. 23,621 is
        // the figure measured with Python on the wave 0 build; a later lane that moves the schema moves it on purpose.
        var schema = (await _server.Client.ListToolsAsync()).Single(t => t.Name == "balance_simulate").JsonSchema;

        var decoded = ServerSurfaceTests.DecodedLength(schema);
        _output.WriteLine($"balance_simulate schema: {decoded} decoded, {schema.GetRawText().Length} escaped");
        Assert.Equal(PythonLength(schema), decoded);
        Assert.True(decoded < schema.GetRawText().Length, "the decoded measure is the shorter one");
    }

    [Fact]
    public async Task CallTool_EmptyCustomMonstersAndFeaturesOnAnEntry_BindAndRun()
    {
        // An empty custom_monsters changes nothing; features are read since wave 1 (lane ARCH) and name the feature.
        const string feature = """[{"name": "Great Weapon Master", "modifiers": [{"kind": "bonus_damage", "name": "GWM", "amount": 1}]}]""";
        var plain = await Simulate("""{"party": [{"archetype": "fighter", "level": 3}], "enemies": [{"monster": "ogre"}], "iterations": 50, "seed": 4}""");
        var featured = await Simulate($$"""{"party": [{"archetype": "fighter", "level": 3, "features": {{feature}}}], "enemies": [{"monster": "ogre"}], "iterations": 50, "seed": 4}""");
        var withBoth = await Simulate($$"""{"party": [{"archetype": "fighter", "level": 3, "features": {{feature}}}], "enemies": [{"monster": "ogre"}], "custom_monsters": [], "iterations": 50, "seed": 4}""");

        Assert.Equal(featured, withBoth);
        Assert.DoesNotContain("+ Great Weapon Master", plain, StringComparison.Ordinal);
        Assert.Contains("archetype fighter (level 3, 2024) + Great Weapon Master |", withBoth, StringComparison.Ordinal);
        Assert.Contains("- Features: Fighter: Great Weapon Master", withBoth, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CallTool_AntimagicEncounters_LeaveOutTheFrightenedLineAndTheLegendaryResistanceRow()
    {
        // 3.5's E1 and E2: five builds' archetypes and two builds' worth of stat-block-free enemies frighten no one and have
        // no Legendary Resistance, so the two lines (101 and 104 characters) are not spent. E1 was 7,806 and E2 7,857 at wave A.
        var e1 = await Simulate(SimulateAntimagicToolTests.EncounterCall);
        var e2 = await Simulate(SimulateAntimagicToolTests.EncounterCall.Replace(
            "\"iterations\": 2000", "\"policies\": {\"creatures\": {\"Stone Bearer\": \"break_concentration\", \"Skirmisher\": \"spread\"}}, \"iterations\": 2000", StringComparison.Ordinal));

        _output.WriteLine($"E1 {e1.Length}, E2 {e2.Length}");
        foreach (var text in new[] { e1, e2 })
        {
            Assert.DoesNotContain(FrightenedLine, text, StringComparison.Ordinal);
            Assert.DoesNotContain("- legendary_resistance ", text, StringComparison.Ordinal);
        }

        Assert.True(e1.Length <= 7_806 - 205 + 37, $"E1 is {e1.Length}");
        Assert.True(e2.Length <= 7_857 - 205 + 37, $"E2 is {e2.Length}");
    }

    [Fact]
    public async Task CallTool_AgainstOgres_PrintsTheMonsterLineAsItsFirstSentenceOnly()
    {
        var text = await Simulate("""{"party": [{"archetype": "fighter", "level": 5}], "enemies": [{"monster": "ogre", "count": 2}], "iterations": 100, "seed": 1}""");

        Assert.Contains("- Monsters choose by expected damage (greedy) against the targets their side's policy picks, heal an ally at 25% HP or less, and Dodge when nothing is usable.\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain(ConditionSentence, text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CallTool_AgainstALich_PrintsTheMonsterLineWholeAndKeepsTheLegendaryResistanceRow()
    {
        // A lich has Legendary Resistance, and its Paralyzing Touch imposes a condition.
        var text = await Simulate("""{"party": [{"archetype": "fighter", "level": 5}], "enemies": [{"monster": "Lich"}], "iterations": 100, "seed": 1}""");

        Assert.Contains(ConditionSentence, text, StringComparison.Ordinal);
        Assert.Contains("- legendary_resistance ", text, StringComparison.Ordinal);
        // Its Frightening Gaze does not count: the frightened line stays idle (the -101 the Lich budget plans for).
        Assert.DoesNotContain(FrightenedLine, text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""[{"name": "B", "cr": 3, "ac": 12, "hp": 20, "actions": [{"name": "Hit", "to_hit": 3, "damage": "1d6", "damage_type": "slashing"}]}]""")]
    [InlineData("""[{"name": "B", "cr": "1/2", "ac": 12, "hp": 20, "actions": [{"name": "Hit", "to_hit": 3, "damage": "1d6", "damage_type": "slashing"}]}]""")]
    public async Task CallTool_CustomMonstersWithACr_BindAndRun(string blocks)
    {
        // Check SU1: Cr is an object? member with no description, so its schema is the boolean `true`; the guard used to
        // throw on it. Since wave 2 the block is read: the entry that names it runs it, whatever form its cr is written in.
        const string call = """{"party": [{"archetype": "fighter", "level": 3}], "enemies": [{"monster": "B"}], "iterations": 50, "seed": 4}""";
        var withBlocks = await Simulate(call.Replace("\"iterations\"", "\"custom_monsters\": " + blocks + ", \"iterations\"", StringComparison.Ordinal));

        Assert.StartsWith("# Fight simulation: Fighter vs B\n", withBlocks, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CallTool_ACustomBlockWithACrAndNoActions_IsRefusedWithTheBlocksOwnProblem()
    {
        // Since wave 2 the entry that names the block is the block, and the converter's refusal names what it lacks: not a crash.
        var error = _server.ErrorText(await _server.CallToolJsonAsync("balance_simulate",
            """{"party": [{"archetype": "fighter", "level": 3}], "enemies": [{"monster": "Bog Brute"}], "custom_monsters": [{"name": "Bog Brute", "cr": 3, "hp": 20}], "iterations": 50}"""));

        Assert.DoesNotContain("An error occurred invoking 'balance_simulate'.", error.Replace("An error occurred invoking 'balance_simulate': ", ""), StringComparison.Ordinal);
        Assert.Contains("custom_monsters item 1 (Bog Brute): without based_on, give hp, ac and at least one action", error, StringComparison.Ordinal);
    }
}
