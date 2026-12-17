using System.Text.Json;
using Xunit;

namespace DndMcp.IntegrationTests;

/// <summary>
/// Contract Stage 1, 1.7 and 1.13 through the tool: an entry's own <c>current_hp</c>, <c>temp_hp</c> and <c>uses_left</c>.
/// Trial P12 ("fighter at 20/44 HP … wizard out of 3rd-level slots … who wins from here?") had no way to say a member was
/// wounded or spent: models lowered <c>hp</c>, which is the maximum, or called <c>combat</c> without a live fight.
/// </summary>
public sealed partial class SimulateToolTests
{
    /// <summary>P12's fight as a model would send it once the fields exist.</summary>
    private const string MidFight = """
        {"party": [{"archetype": "fighter", "level": 5, "hp": 44, "current_hp": 20},
                   {"archetype": "cleric", "level": 5, "hp": 38, "current_hp": 30},
                   {"archetype": "wizard", "level": 5, "hp": 27, "current_hp": 5, "uses_left": {"slot:3": 0}},
                   {"archetype": "rogue", "level": 5}],
         "enemies": [{"monster": "ogre", "name": "Wounded ogre", "current_hp": 30}, {"monster": "ogre", "count": 2}],
         "iterations": 500, "seed": 12}
        """;

    [Fact]
    public async Task CallTool_P12WoundedMembers_StartWhereTheEntriesSayAndTheTableShowsIt()
    {
        var text = await Simulate(MidFight);

        Assert.Contains("| Combatant | Side | From | AC | HP at start |", text, StringComparison.Ordinal);
        Assert.Contains("| Fighter | party | archetype fighter (level 5, 2024) | 17 | 20.0 |", text, StringComparison.Ordinal);
        Assert.Contains("| Wizard | party | archetype wizard (level 5, 2024) | 14 | 5.0 |", text, StringComparison.Ordinal);
        Assert.Contains("| Wounded ogre | enemy | monster 2024/monster/ogre | 11 | 30.0 |", text, StringComparison.Ordinal);
        // Stage 1, 1.4: the header's start line, under the meta line, says who starts how (no longer an assumption).
        Assert.Contains(
            "seed 12*\nStarting state from the entries: Fighter at 20 of 44 HP; Cleric at 30 of 38 HP; Wizard at 5 of 27 HP, with uses left slot:3 0; " +
            "Wounded ogre at 30 of 68 HP. Everyone else starts at full HP with every resource; HP at start and HP lost count from that start, and healing " +
            "can restore up to each maximum.\n\n### Per combatant",
            text, StringComparison.Ordinal);
        Assert.DoesNotContain(DndMcp.Domain.Simulation.SimulationReport.FreshStart, text, StringComparison.Ordinal);
        // Stage 2 (WIRE X5): the slot key is the wizard's 3rd-level pool, which none of its slot spells may spend.
        Assert.Contains("- **Wizard**: spell slots used 1st ", text, StringComparison.Ordinal);
        Assert.Contains(", 3rd 0.00\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CallTool_P12_LoweringHpInsteadIsADifferentFight()
    {
        // Lowering hp lowers the maximum: healing stops there and the table cannot say who was wounded. current_hp is not that.
        var wounded = await Simulate("""{"party": [{"archetype": "fighter", "level": 5, "current_hp": 10}, {"archetype": "cleric", "level": 5}], "enemies": [{"monster": "ogre", "count": 2}], "iterations": 500, "seed": 4}""");
        var lowered = await Simulate("""{"party": [{"archetype": "fighter", "level": 5, "hp": 10}, {"archetype": "cleric", "level": 5}], "enemies": [{"monster": "ogre", "count": 2}], "iterations": 500, "seed": 4}""");

        Assert.Contains("| Fighter | party | archetype fighter (level 5, 2024) | 17 | 10.0 |", wounded, StringComparison.Ordinal);
        Assert.Contains("Fighter at 10 of 49 HP", wounded, StringComparison.Ordinal);
        Assert.DoesNotContain("Starting state", lowered, StringComparison.Ordinal);
        Assert.NotEqual(wounded[wounded.IndexOf("**The party", StringComparison.Ordinal)..wounded.IndexOf('\n', wounded.IndexOf("**The party", StringComparison.Ordinal))],
                        lowered[lowered.IndexOf("**The party", StringComparison.Ordinal)..lowered.IndexOf('\n', lowered.IndexOf("**The party", StringComparison.Ordinal))]);
    }

    [Fact]
    public async Task CallTool_SlotKeys_AreThePoolsTheyName()
    {
        // Check S-C8 (U_paladin): "slot:1 0 → Divine Smite 1 use, slot:2 0 → Divine Smite 1 use" read as two uses. Since
        // Stage 2 (WIRE X5) the keys are the paladin's slot pools themselves, said as given (its free 2024 smite is no slot).
        var text = await Simulate("""{"party": [{"archetype": "paladin", "level": 5, "uses_left": {"slot:1": 0, "slot:2": 0}}], "enemies": [{"monster": "ogre"}], "iterations": 30, "seed": 1}""");

        Assert.Contains("Starting state from the entries: Paladin with uses left slot:1 0, slot:2 0. ", text, StringComparison.Ordinal);
        Assert.Contains("- **Paladin**: Lay on Hands 0.00 of 1 · spell slots used 1st 0.00, 2nd 0.00\n", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"archetype": "fighter", "level": 5, "current_hp": 60}""",
        "party item 1 (fighter): current_hp is 60, above its hit point maximum, 49 (the level 5 fighter archetype's); give current_hp 49 or less, or set hp to give it a higher maximum.")]
    [InlineData("""{"archetype": "fighter", "level": 5, "count": 3, "current_hp": 20}""",
        "party item 1 (fighter): current_hp is one creature's, but count is 3; give that creature an entry of its own with count 1 (and the others another entry, count 2).")]
    [InlineData("""{"archetype": "wizard", "level": 5, "uses_left": {"3rd level slots": 0}}""",
        "party item 1 (wizard): uses_left \"3rd level slots\" is none of its limited uses or spell slots; its keys are \"slot:1\" (4), \"slot:2\" (3), \"slot:3\" (2).")]
    [InlineData("""{"archetype": "fighter", "level": 5, "uses_left": {"Action Surge": 2}}""",
        "party item 1 (fighter): uses_left \"Action Surge\" is 2, but it has 1 use in a fresh fight; give 0 to 1.")]
    [InlineData("""{"archetype": "barbarian", "level": 5, "uses_left": {"Rage": 0}}""",
        "party item 1 (barbarian): uses_left \"Rage\" is none of its limited uses or spell slots; it has none the simulation counts, so leave uses_left out.")]
    public async Task CallTool_EntryStartThatCannotBe_IsRefusedWithTheFix(string member, string expected)
    {
        var text = await Error($$"""{"party": [{{member}}], "enemies": [{"monster": "ogre"}], "iterations": 30, "seed": 1}""");

        Assert.Equal(Prefix + "Invalid simulation: " + expected, text);
    }

    [Fact]
    public async Task CallTool_EnemyGivenAsAMonsterAtZero_IsRefusedInTheEntrysWords()
    {
        var text = await Error("""{"party": [{"archetype": "fighter", "level": 5}], "enemies": [{"monster": "ogre", "current_hp": 0}], "iterations": 30, "seed": 1}""");

        Assert.Equal(
            Prefix + "Invalid simulation: enemies item 1 (ogre): current_hp is 0, but it makes no death saves and dies at 0 HP; give current_hp 1 or more, " +
            "leave it out of the fight, or give death_saves true for a named NPC who would be dying.",
            text);
    }

    [Fact]
    public async Task ListTools_EntryStartFields_AreInThePartySchemaAndSayCountOne()
    {
        var tools = await _server.Client.ListToolsAsync();
        var schema = tools.Single(t => t.Name == Tool).JsonSchema;
        var entry = schema.GetProperty("properties").GetProperty("party").GetProperty("items").GetProperty("properties");

        foreach (var field in new[] { "current_hp", "temp_hp", "uses_left" })
        {
            Assert.Contains("Count 1 only", entry.GetProperty(field).GetProperty("description").GetString()!, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Contains("\"slot:N\"", entry.GetProperty("uses_left").GetProperty("description").GetString()!, StringComparison.Ordinal);
        Assert.Contains("with count 1, current_hp, temp_hp, uses_left", tools.Single(t => t.Name == Tool).Description!, StringComparison.Ordinal);
        // The budget is the decoded measure a client reads (Stage 3 S1, S3-D1), as ServerSurfaceTests pins it.
        Assert.True(ServerSurfaceTests.DecodedLength(schema) < 24_000);
    }
}
