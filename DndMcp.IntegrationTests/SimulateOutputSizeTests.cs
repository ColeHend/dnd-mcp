using System.Text.Json;
using DndMcp.Domain.Simulation;
using DndMcp.Formatting;
using DndMcp.IntegrationTests.Infrastructure;
using DndMcp.IntegrationTests.Srd;
using DndMcp.Repository.Srd;
using DndMcp.Repository.Srd.Combatants;
using Xunit;
using Xunit.Abstractions;

namespace DndMcp.IntegrationTests;

/// <summary>
/// Invariant: a <c>balance_simulate</c> result stays readable — a typical fight under 8,000 characters (about 2,000
/// tokens) and the largest fight the limits allow, with every optional section at its longest, under
/// <see cref="SimulationMarkdown.MaxChars"/> (24,000, about 6,000 tokens; Claude Code warns at 10,000 tokens).
///
/// <para>
/// The worst case is built, not guessed: the 40 combatants the limit allows, as 40 different entries (one table row
/// each), the SRD stat blocks with the most normalization warnings (the most warnings to condense), a dozen distinct
/// archetypes (the longest assumptions), monsters from the other edition than the fight's (a resolution note each),
/// a comparison, and a replay of a 100-round-cap fight (the longest log). If a section grows past its cap, this fails
/// before a user's context does.
/// </para>
/// </summary>
public sealed class SimulateOutputSizeTests : IClassFixture<McpServerHarness>
{
    private readonly McpServerHarness _server;
    private readonly ITestOutputHelper _output;

    public SimulateOutputSizeTests(McpServerHarness server, ITestOutputHelper output)
    {
        _server = server;
        _output = output;
    }

    /// <summary>
    /// Four level 5 archetypes of different classes (trial P01's party): each distinct archetype adds its own assumption
    /// line, so a mixed party is the typical result's long case, where four copies of one build is its short one. 31 of
    /// the 76 successful trial results were 8,000 characters or longer before Stage 1 trimmed those lines (plan §2, D13).
    /// </summary>
    private const string MixedParty =
        """[{"archetype": "fighter", "level": 5}, {"archetype": "cleric", "level": 5}, {"archetype": "wizard", "level": 5}, {"archetype": "rogue", "level": 5}]""";

    public static IEnumerable<object[]> TypicalFights()
    {
        string[] fights =
        [
            """{"party": PARTY, "enemies": [{"monster": "Ogre", "count": 3}], "seed": 1}""",
            """{"party": PARTY, "enemies": [{"monster": "Adult Red Dragon"}], "seed": 1}""",
            """{"party": PARTY, "enemies": [{"monster": "Lich"}, {"monster": "Zombie", "count": 6}], "seed": 1, "surprise": "party"}""",
            """{"party": PARTY, "enemies": [{"monster": "Goblin", "count": 8}, {"monster": "Goblin Boss", "edition": "2014"}], "seed": 1, "enemy_hp": "roll"}""",
        ];
        return fights.SelectMany(f => new[] { new object[] { f, "fighters" }, [f, "mixed"] });
    }

    [Theory]
    [MemberData(nameof(TypicalFights))]
    public async Task CallTool_TypicalFight_StaysUnder8000Characters(string template, string party)
    {
        var members = party == "mixed" ? MixedParty : SimulateToolTests.FighterParty("2024");
        var text = await SimulateToolTests.SimulateAsync(_server, template.Replace("PARTY", members, StringComparison.Ordinal));

        _output.WriteLine($"{text.Length} characters");
        Assert.True(text.Length < 8_000, $"{text.Length} characters:\n{text}");
    }

    [Fact]
    public async Task CallTool_LargestFightWithEveryOptionalSection_StaysUnderTheCeiling()
    {
        var monsters = MostWarned(27);
        var archetypes = new[] { "fighter", "barbarian", "paladin", "ranger", "rogue", "monk", "cleric", "druid", "wizard", "sorcerer", "warlock", "bard" };
        var party = new List<string>
        {
            $$"""{"name": "Fighter", "build": {{SimulateToolTests.Fighter("2024")}}, "hp": 44, "ac": 18}""",
        };
        party.AddRange(archetypes.Select((a, i) => $$"""{"archetype": "{{a}}", "level": {{20 - i}}, "edition": "{{(i % 2 == 0 ? "2024" : "2014")}}"}"""));
        party.AddRange(monsters.Take(7).Select(m => $$"""{"monster": "{{m.Ref}}"}"""));
        var enemies = monsters.Skip(7).Take(20).Select(m => $$"""{"monster": "{{m.Ref}}"}""").ToList();
        Assert.Equal(20, party.Count);
        Assert.Equal(20, enemies.Count);

        var text = await SimulateToolTests.SimulateAsync(
            _server,
            $$"""{"party": [{{string.Join(", ", party)}}], "enemies": [{{string.Join(", ", enemies)}}], "iterations": 100, "round_cap": 100, """ +
            "\"seed\": 99, \"replay\": 1, \"compare\": {\"member\": 1, \"feature\": {\"name\": \"Plus Two\", \"modifiers\": " +
            "[{\"kind\": \"to_hit\", \"amount\": 2}]}}}");

        _output.WriteLine($"{text.Length} characters");
        Assert.True(text.Length <= SimulationMarkdown.MaxChars, $"{text.Length} characters:\n{text}");
        Assert.Contains("### Compare: ", text, StringComparison.Ordinal);
        Assert.Contains("Summary of fight 1: ", text, StringComparison.Ordinal);
        Assert.Contains("Also warned: ", text, StringComparison.Ordinal);
        Assert.Contains("- … and ", text, StringComparison.Ordinal);
        Assert.EndsWith("```\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CallTool_FortyEntriesWithTheLongestNamesAndAReplay_StaysUnderTheCeiling()
    {
        // Names are up to 80 characters; 40 of them lengthen both the table and the replay's summary past what the
        // per-section caps allow for, so the result's final cap has to hold (and close the replay's code block).
        string Name(string side, int i) => $"{side} {i:00} " + new string('n', 80 - side.Length - 4);
        var party = Enumerable.Range(1, 20).Select(i =>
            $$"""{"name": "{{Name("Hero", i)}}", "build": {{SimulateToolTests.Fighter("2024")}}, "hp": 44, "ac": 18}""");
        var enemies = Enumerable.Range(1, 20).Select(i => $$"""{"name": "{{Name("Foe", i)}}", "monster": "Ogre"}""");

        var text = await SimulateToolTests.SimulateAsync(
            _server,
            $$"""{"party": [{{string.Join(", ", party)}}], "enemies": [{{string.Join(", ", enemies)}}], "iterations": 50, "round_cap": 100, "seed": 3, "replay": 2}""");

        _output.WriteLine($"{text.Length} characters");
        Assert.True(text.Length <= SimulationMarkdown.MaxChars, $"{text.Length} characters.");
        Assert.StartsWith("# Fight simulation: ", text, StringComparison.Ordinal);
        Assert.Equal(0, text.Split('\n').Count(l => l.StartsWith("```", StringComparison.Ordinal)) % 2);
    }

    // Check S-C5's stress entries: 27 monster entries, each with a count in its name ("x1") and the other edition on the
    // entry (one Read as line each), and twelve archetypes of different classes.
    private static readonly string[] StressMonsters =
    [
        "Ancient Red Dragon", "Ancient Blue Dragon", "Ancient Green Dragon", "Ancient Black Dragon", "Ancient White Dragon", "Ancient Gold Dragon",
        "Ancient Silver Dragon", "Ancient Bronze Dragon", "Ancient Brass Dragon", "Ancient Copper Dragon", "Adult Red Dragon", "Adult Blue Dragon",
        "Adult Green Dragon", "Adult Black Dragon", "Adult White Dragon", "Adult Gold Dragon", "Adult Silver Dragon", "Adult Bronze Dragon",
        "Adult Brass Dragon", "Adult Copper Dragon", "Lich", "Solar", "Planetar", "Deva", "Kraken", "Tarrasque", "Mummy Lord",
    ];

    private const string StressCompare = """{"member": 1, "feature": {"name": "Plus Two", "modifiers": [{"kind": "to_hit", "amount": 2}]}}""";

    private static (string Party, string Enemies) StressSides()
    {
        var archetypes = new[] { "fighter", "barbarian", "paladin", "ranger", "rogue", "monk", "cleric", "druid", "wizard", "sorcerer", "warlock", "bard" };
        var party = archetypes.Select((a, i) => $$"""{"archetype": "{{a}}", "level": {{20 - i}}, "edition": "2024"}""")
            .Concat(StressMonsters.Take(8).Select(m => $$"""{"monster": "{{m}} x1", "edition": "2014"}"""));
        var enemies = StressMonsters.Skip(8).Select(m => $$"""{"monster": "{{m}} x1", "edition": "2014"}""");
        return ("[" + string.Join(", ", party) + "]", "[" + string.Join(", ", enemies) + "]");
    }

    [Fact]
    public async Task CallTool_ARepairOnEveryEntry_ShowsEveryReadAsLineWithinTheCeiling()
    {
        // Check S-C5 (Stress_replay): the stress entries beside a replay and a comparison. Two Read as lines an entry (count,
        // then edition) made the main text pass the ceiling, and the final cut took the last seven of them; one line an entry
        // fits, and the cut falls on the replay.
        var (party, enemies) = StressSides();

        var text = await SimulateToolTests.SimulateAsync(
            _server,
            $$"""{"party": {{party}}, "enemies": {{enemies}}, "iterations": 100, "round_cap": 100, "seed": 99, "replay": 1, "compare": {{StressCompare}}}""");

        _output.WriteLine($"{text.Length} characters");
        Assert.True(text.Length <= SimulationMarkdown.MaxChars, $"{text.Length} characters.");
        Assert.Equal(StressMonsters.Length, text.Split('\n').Count(l => l.StartsWith("- Read as: ", StringComparison.Ordinal)));
        Assert.Contains(
            "- Read as: enemies item 19 monster \"Mummy Lord x1\" → the 2014 Mummy Lord stat block (the entry's edition), count 1, in this 2024 fight.\n",
            text, StringComparison.Ordinal);
        Assert.Contains("\nSeed 99 (given)", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CallTool_ARepairOnEveryEntryWithEveryObjectArgumentAsAJsonString_KeepsTheArgumentLinesWithinTheCeiling()
    {
        // Stage 1 review F-H1: the argument layer's Read as lines go after the tool's text, and the simulator had already
        // cut that to 24,000, so the stress call with its arguments sent as JSON strings came back at 24,186 to 24,236. The
        // simulator now leaves room for them (ResultRoom): the cut falls on the replay, with the simulator's own note, and
        // the lines follow it whole.
        var (party, enemies) = StressSides();
        static string AsString(string json) => JsonSerializer.Serialize(json);

        var policies = AsString("""{"finish_downed": "true", "pcs_win_ties": "false"}""");
        var rulings = AsString("""{"hew_gets_pb": "true"}""");
        var text = await SimulateToolTests.SimulateAsync(
            _server,
            $$"""{"party": {{AsString(party)}}, "enemies": {{AsString(enemies)}}, "iterations": 100, "round_cap": 100, "seed": 99, "replay": 1, """ +
            $$"""  "compare": {{AsString(StressCompare)}}, "policies": {{policies}}, "rulings": {{rulings}}}""");

        _output.WriteLine($"{text.Length} characters");
        Assert.True(text.Length <= SimulationMarkdown.MaxChars, $"{text.Length} characters.");

        // Eight repairs: five arguments sent as strings and three "true"/"false" inside them; five lines, then the count.
        Assert.Contains("```\n\n*[Cut to keep the result readable: ", text, StringComparison.Ordinal);
        Assert.EndsWith(
            "fit whole.]*\n\n" +
            "Read as: argument 'party' was a JSON string; read it as the array it holds.\n" +
            "Read as: argument 'enemies' was a JSON string; read it as the array it holds.\n" +
            "Read as: argument 'compare' was a JSON string; read it as the object it holds.\n" +
            "Read as: argument 'policies' was a JSON string; read it as the object it holds.\n" +
            "Read as: argument 'policies' field 'finish_downed' was the string \"true\"; read it as the boolean true.\n" +
            "Read as: … and 3 more.\n",
            text,
            StringComparison.Ordinal);
        Assert.Equal(StressMonsters.Length, text.Split('\n').Count(l => l.StartsWith("- Read as: ", StringComparison.Ordinal)));
        Assert.DoesNotContain("Cut to make room for the Read as lines", text, StringComparison.Ordinal);
    }

    /// <summary>The SRD stat blocks with the most warnings, both editions, most first (ties: the longer name first).</summary>
    private static IReadOnlyList<StatBlock> MostWarned(int count)
    {
        var root = VendoredSrdLookup.ContentRoot;
        var normalizer = new MonsterNormalizer(MonsterOverrides.Load(root), SpellOverlay.Load(root));
        return SrdEdition.All
            .SelectMany(e => VendoredSrdLookup.Instance.OfKind(e, SrdKinds.Monster))
            .Select(d => normalizer.Normalize(d, VendoredSrdLookup.Instance))
            .OrderByDescending(b => b.Warnings.Count)
            .ThenByDescending(b => b.Name.Length)
            .Take(count)
            .ToList();
    }
}
