using DndMcp.IntegrationTests.Infrastructure;
using Xunit;

namespace DndMcp.IntegrationTests;

/// <summary>
/// Stage 2's tool-side rows (lane REPORT): the <c>magic_weapons</c> argument (item 2.6) as a model meets it, its
/// published description, how a value that is not one is refused, and how the result echoes it; the sensitivity line
/// (item 2.8), the pool line (R2.5) and the general assumptions a fight does not need (plan D13); the major-gaps caveat
/// and the solo note (item 2.7).
/// </summary>
public sealed class SimulateStage2ToolTests : IClassFixture<McpServerHarness>
{
    private const string Prefix = "An error occurred invoking 'balance_simulate': ";

    private const string IronGolemAtLevel10 =
        """
        "party": [{"archetype": "fighter", "level": 10}, {"archetype": "wizard", "level": 10}, {"archetype": "cleric", "level": 10}, {"archetype": "rogue", "level": 10}],
        "enemies": [{"monster": "2014/monster/iron-golem"}], "seed": 7, "iterations": 500
        """;

    private readonly McpServerHarness _server;

    public SimulateStage2ToolTests(McpServerHarness server)
    {
        _server = server;
    }

    [Fact]
    public async Task MagicWeapons_IsPublishedWithItsValuesAndScope()
    {
        // The row a model reads before it sets the argument: every value, the default, and who it does not touch (S8).
        var tool = (await _server.Client.ListToolsAsync()).Single(t => t.Name == "balance_simulate");
        var property = tool.JsonSchema.GetProperty("properties").GetProperty("magic_weapons");

        Assert.Equal(
            "Party archetypes' weapons: \"by_level\" (default: a +1 weapon from level 11), \"none\", or \"+1\", \"+2\" or \"+3\" from level 1. " +
            "Builds, monsters and enemy archetypes keep their own.",
            property.GetProperty("description").GetString());
        Assert.Contains(", magic_weapons (by_level, none, +1, +2, +3).\n", tool.Description, StringComparison.Ordinal);
    }

    [Theory]
    // Suggest, never alias (D2b): the refusal lists the five values and names the one most likely meant.
    [InlineData("\"1\"", "magic_weapons \"1\" is not a value; give one of \"by_level\", \"none\", \"+1\", \"+2\", \"+3\" (did you mean \"+1\"?).")]
    [InlineData("\"+4\"", "magic_weapons \"+4\" is not a value; give one of \"by_level\", \"none\", \"+1\", \"+2\", \"+3\" (did you mean \"+3\"?).")]
    [InlineData("\"0\"", "magic_weapons \"0\" is not a value; give one of \"by_level\", \"none\", \"+1\", \"+2\", \"+3\" (did you mean \"none\"?).")]
    [InlineData("\"default\"", "magic_weapons \"default\" is not a value; give one of \"by_level\", \"none\", \"+1\", \"+2\", \"+3\" (did you mean \"by_level\"?).")]
    public async Task MagicWeapons_NotAValue_IsRefusedWithTheValueMeant(string value, string message)
    {
        var text = _server.ErrorText(await _server.CallToolJsonAsync("balance_simulate", $$"""{{{IronGolemAtLevel10}}, "magic_weapons": {{value}}}"""));

        Assert.Equal(Prefix + "Invalid simulation: " + message, text);
    }

    [Fact]
    public async Task MagicWeapons_ByLevelWithASpace_IsTheDefault()
    {
        // Case, spaces, hyphens and underscores are ignored for every value of this tool ("focus fire" is focus_fire), so
        // "by level" is by_level, not a refusal; the default echoes nothing and the result is the default's, byte for byte.
        var plain = await SimulateToolTests.SimulateAsync(_server, $$"""{{{IronGolemAtLevel10}}}""");
        var spaced = await SimulateToolTests.SimulateAsync(_server, $$"""{{{IronGolemAtLevel10}}, "magic_weapons": "by level"}""");

        Assert.Equal(plain, spaced);
        Assert.DoesNotContain("party magic weapons", plain, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MagicWeapons_PlusOneAtLevel10_IsEchoedAndTheGolemCanBeHurt()
    {
        // The level 10 party cannot hurt the 2014 Iron Golem with mundane weapons (U-CAL 1.1); with "+1" it can, the caveat
        // is gone, the header says which weapons were used, and the shared rules line says so too.
        var text = await SimulateToolTests.SimulateAsync(_server, $$"""{{{IronGolemAtLevel10}}, "magic_weapons": "+1"}""");

        Assert.Contains(" · party magic weapons +1 · seed 7*", text, StringComparison.Ordinal);
        Assert.DoesNotContain("no damage to Iron Golem", text, StringComparison.Ordinal);
        Assert.Contains("no subclass, feats, species traits or magic items (but a +1 weapon);", text, StringComparison.Ordinal);
        Assert.True(SimulateToolTests.Headline(text) >= 0.8, text);
    }

    [Fact]
    public async Task MagicWeapons_InExtraQuotes_IsReadAsTheValue()
    {
        var text = await SimulateToolTests.SimulateAsync(_server, $$"""{{{IronGolemAtLevel10}}, "magic_weapons": "\"none\""}""");

        Assert.Contains("Read as: magic_weapons '\"none\"' had extra quotes; read it as none.", text, StringComparison.Ordinal);
        Assert.Contains("party magic weapons none", text, StringComparison.Ordinal);
        Assert.Contains("(immune to nonmagical weapons; magic_weapons is \"none\"; set it to \"+1\").", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MagicWeapons_WithNoPartyArchetype_SaysItChangedNothing()
    {
        var text = await SimulateToolTests.SimulateAsync(_server, """
            {"party": [{"monster": "ogre"}], "enemies": [{"archetype": "fighter", "level": 5}], "magic_weapons": "+2", "seed": 3, "iterations": 100}
            """);

        Assert.Contains("Read as: magic_weapons \"+2\" changed nothing: it sets only party archetypes' weapons, and this party has none " +
                        "(a build's magic weapon is an attack with the \"magical\" property).", text, StringComparison.Ordinal);
        Assert.Contains("| archetype fighter (level 5, 2024) |", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sensitivity_EveryRunSaysHowMuchTheEnemiesTargetingMatters()
    {
        // Stage 2 item 2.8 (D6), U-CAL's measured cell: 12 Goblin Warriors against a level 3 party won about 48% with the
        // enemies spread and about 18% on focus fire. With the casters' slot spells (lane WIRE: Thunderwave, Burning Hands
        // and the rest at 1st and 2nd level) it is about 96% and 88%: focus fire still costs the party. The tool turns the
        // pass on for every call, and its line sits under the rounds, before the caveats.
        var text = await SimulateToolTests.SimulateAsync(_server, """
            {"party": [{"archetype": "fighter", "level": 3}, {"archetype": "cleric", "level": 3}, {"archetype": "wizard", "level": 3}, {"archetype": "rogue", "level": 3}],
             "enemies": [{"monster": "Goblin Warrior", "count": 12}], "seed": 1, "iterations": 4000}
            """);

        var lines = text.Split('\n');
        var at = Array.FindIndex(lines, l => l.StartsWith("Rounds: mean ", StringComparison.Ordinal));
        Assert.StartsWith("With enemies on focus fire (the same fights): the party wins ", lines[at + 1], StringComparison.Ordinal);
        Assert.StartsWith("Caveat: ", lines[at + 2], StringComparison.Ordinal);
        var main = Percent(lines.Single(l => l.StartsWith("**The party wins ", StringComparison.Ordinal))["**The party wins ".Length..]);
        var focus = Percent(lines[at + 1]["With enemies on focus fire (the same fights): the party wins ".Length..]);
        Assert.InRange(main, 92, 99);
        Assert.InRange(focus, 83, 93);
        Assert.True(focus < main, $"focus fire {focus}% is not below spread {main}%");

        static double Percent(string text) => double.Parse(text[..text.IndexOf('%')], System.Globalization.CultureInfo.InvariantCulture);
    }

    [Fact]
    public async Task Sensitivity_AfterAFocusFireRun_ChecksTheEnemiesSpreadingTheirAttacks()
    {
        var text = await SimulateToolTests.SimulateAsync(_server, """
            {"party": [{"archetype": "fighter", "level": 5}], "enemies": [{"monster": "Ogre", "count": 2}], "policies": {"enemies": "focus_fire"}, "seed": 2, "iterations": 300}
            """);

        Assert.Contains("\nWith enemies spreading their attacks (the same fights): the party wins ", text, StringComparison.Ordinal);
        Assert.DoesNotContain("With enemies on focus fire", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sensitivity_OverHalfTheWorkBudget_IsSkippedWithWhatLeavesRoom()
    {
        // D6: the fights get the budget first. 4 fighters and an ogre to round cap 100 cost 500 a fight: 30,000 fights spend
        // 15 million of the 20 million, so the pass is skipped, never refused, and the line says what leaves room.
        var text = await SimulateToolTests.SimulateAsync(_server, """
            {"party": [{"archetype": "fighter", "level": 5, "count": 4}], "enemies": [{"monster": "Ogre"}], "round_cap": 100, "seed": 2, "iterations": 30000}
            """);

        Assert.Contains("\nSensitivity (enemies on focus fire) skipped: it would exceed the work limit; fewer fights or a lower round_cap leave room.\n",
            text, StringComparison.Ordinal);
    }

    [Theory]
    // Plan D13: three general assumptions print only where they say something about the fight. Ogres have no legendary
    // actions, no spells and no restraint; the 2014 lich has the first two; the 2014 giant constrictor snake restrains
    // with an escape DC.
    [InlineData("Ogre", "2024", false, false, false)]
    [InlineData("Lich", "2014", true, true, false)]
    [InlineData("Giant Constrictor Snake", "2014", false, false, true)]
    public async Task Assumptions_GeneralLinesAFightDoesNotNeed_AreLeftOut(string monster, string edition, bool lair, bool spells, bool escape)
    {
        var text = await SimulateToolTests.SimulateAsync(_server, $$"""
            {"party": [{"archetype": "fighter", "level": 5}], "enemies": [{"monster": "{{monster}}"}], "edition": "{{edition}}", "seed": 1, "iterations": 50}
            """);

        Assert.Equal(lair, text.Contains("\n- No lair actions: the fight is not in a lair", StringComparison.Ordinal));
        Assert.Equal(spells, text.Contains("\n- Monster spells are cast at their own level", StringComparison.Ordinal));
        Assert.Equal(escape, text.Contains("\n- A creature restrained by something with an escape DC", StringComparison.Ordinal));
        Assert.Contains("\n- No grid, movement, cover, light, terrain or morale", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Resources_AMonstersSpellSlots_PrintAsOneItem()
    {
        // Stage 2 item R2.5: a caster's slot levels print as one "spell slots used" item, not one item a level.
        var text = await SimulateToolTests.SimulateAsync(_server, """
            {"party": [{"archetype": "fighter", "level": 5}], "enemies": [{"monster": "Mage"}], "edition": "2014", "seed": 1, "iterations": 100}
            """);

        var line = text.Split('\n').Single(l => l.StartsWith("- **Mage**: ", StringComparison.Ordinal));
        Assert.Matches(@"^- \*\*Mage\*\*: spell slots used 1st \d\.\d\d of 4, 3rd \d\.\d\d of 3, 4th \d\.\d\d of 3, 5th \d\.\d\d of 1$", line);
    }

    [Fact]
    public async Task MajorGaps_TheEnemysSkippedFeature_IsACaveatUnderTheHeadline()
    {
        // Stage 2 item 2.7: the 2014 Behir's swallow is not simulated, which the warnings say near the end; the caveat says it
        // where a model reads before it quotes a figure, after the sensitivity line. (The archetypes' own gap that followed
        // it, "casters stop at 3rd-level spells", is gone with the slot plans: lane WIRE.) Lane POLISH P7 (check RE4): the
        // Purple Worm's swallow is simulated for the rest of the fight, so it gets no such caveat any more.
        const string Party =
            """[{"archetype": "fighter", "level": 12}, {"archetype": "cleric", "level": 12}, {"archetype": "wizard", "level": 12}, {"archetype": "rogue", "level": 12}]""";
        var text = await SimulateToolTests.SimulateAsync(_server, $$"""
            {"party": {{Party}}, "enemies": [{"monster": "Behir", "edition": "2014"}], "seed": 1, "iterations": 300}
            """);

        var lines = text.Split('\n');
        var at = Array.FindIndex(lines, l => l.StartsWith("Rounds: mean ", StringComparison.Ordinal));
        Assert.StartsWith("With enemies on focus fire (the same fights): ", lines[at + 1], StringComparison.Ordinal);
        Assert.Equal("Caveat: Behir (swallow): a feature the simulator skips, so this enemy fights weaker than written.", lines[at + 2]);
        Assert.Equal(string.Empty, lines[at + 3]);

        var worm = await SimulateToolTests.SimulateAsync(_server, $$"""
            {"party": {{Party}}, "enemies": [{"monster": "Purple Worm"}], "seed": 1, "iterations": 300}
            """);
        Assert.DoesNotContain("Caveat: Purple Worm", worm, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SoloNote_IsInTheNotes_AfterTheReadAsLines()
    {
        // Stage 2 item R3.2: one Ettin is High by the budget for four level 3 characters and comes out Low here. The note is
        // not a caveat (the numbers are not off; the label is), so it goes in the notes, after how the call was read.
        var text = await SimulateToolTests.SimulateAsync(_server, """
            {"party": [{"archetype": "fighter", "level": 3}, {"archetype": "cleric", "level": 3}, {"archetype": "wizard", "level": 3}, {"archetype": "rogue", "level": 3}],
             "enemies": [{"monster": "Ettin"}], "surprise": "\"none\"", "seed": 1, "iterations": 1000}
            """);

        var lines = text.Split('\n');
        var notes = Array.IndexOf(lines, "### Notes");
        Assert.StartsWith("- Read as: surprise ", lines[notes + 2], StringComparison.Ordinal);
        Assert.Equal("- One monster against a level 3-8 party: this fight is easier than its XP label (the party's turns outnumber the monster's).", lines[notes + 3]);
        Assert.DoesNotContain(lines, l => l.StartsWith("Caveat: One monster", StringComparison.Ordinal));
    }
}
