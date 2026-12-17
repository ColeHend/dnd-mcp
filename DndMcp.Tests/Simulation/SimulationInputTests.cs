using System.Text.Json;
using DndMcp.Domain.Core;
using DndMcp.Domain.Features;
using DndMcp.Domain.Simulation;
using Xunit;

namespace DndMcp.Tests.Simulation;

/// <summary>
/// How the simulator reads what models actually send (contract Stage 1, 1.5 and 1.8): an unknown value is refused naming
/// the nearest valid one, never read as it (decision D2b); a value in extra quotes and a count in a monster's name are
/// read as plainly meant, each with one <c>Read as: </c> line on the report; and the build offered for a creature the SRD
/// lacks runs as given. (The extra_attack repair is pinned in <c>BuildResolverTests</c>, the save_effect refusal in
/// <see cref="SimulatorValidationTests"/>.)
/// </summary>
public sealed class SimulationInputTests
{
    private static readonly SimulationCombatant Fighter = SimKit.Pc(SimKit.Fighter2024, hp: 44, ac: 18, name: "Fighter");
    private static readonly SimulationCombatant Ogre = SimKit.Monster(TestStatBlocks.Ogre);

    private static string Refusal(SimulationSpec spec) => Assert.Throws<DndInputException>(() => Simulator.Run(spec, 1)).Message;

    [Theory]
    // B·O6, O8, O9: the words models use for a side ("players", "monsters") are suggested, not accepted.
    [InlineData("players", "surprise \"players\" is not a surprise (did you mean party?); give none, party or enemies.")]
    [InlineData("enemy", "surprise \"enemy\" is not a surprise (did you mean enemies?); give none, party or enemies.")]
    [InlineData("monsters", "surprise \"monsters\" is not a surprise (did you mean enemies?); give none, party or enemies.")]
    [InlineData("partty", "surprise \"partty\" is not a surprise (did you mean party?); give none, party or enemies.")]
    // B·O4: both sides surprised is not a typo of anything; the refusal says it is not modelled.
    [InlineData("both", "surprise \"both\" is not a surprise: surprise on both sides is not modelled; give none, party or enemies (none is closest: neither side gets the first-round edge).")]
    [InlineData("sideways", "surprise \"sideways\" is not a surprise; give none, party or enemies.")]
    public void Surprise_NotOne_IsRefusedWithTheNearest(string surprise, string expected) =>
        Assert.Equal("Invalid simulation: " + expected, Refusal(SimKit.Spec([Fighter], [Ogre], surprise: surprise)));

    [Theory]
    // B·E2, E3, E4, E10: an edition written inside other words names its year; "5e" names both and suggests neither (B·E1).
    [InlineData("2024 rules", "2024")]
    [InlineData("5.5e", "2024")]
    [InlineData("2014e", "2014")]
    [InlineData("SRD 5.2", "2024")]
    [InlineData("One D&D", "2024")]
    [InlineData("SRD 5.1", "2014")]
    [InlineData("5e", null)]
    [InlineData("2014 or 2024", null)]
    // Review tests.3: "2034" is one edit from both years, so neither is closer and neither is offered; a guess here would run
    // the wrong edition's monsters.
    [InlineData("2034", null)]
    public void Edition_NotOne_SuggestsTheYearItNames(string edition, string? suggested)
    {
        var message = Refusal(SimKit.Spec([Fighter], [Ogre], edition: edition));

        Assert.Equal(
            $"Invalid simulation: edition \"{edition}\" is not an edition{(suggested is null ? string.Empty : $" (did you mean {suggested}?)")}; give 2014 or 2024.",
            message);
    }

    [Theory]
    // B·O11, O14: maximum hit points are not on offer, and the refusal says how to get more instead of looking like a typo.
    [InlineData("max")]
    [InlineData("maximum")]
    public void EnemyHp_Max_SaysItIsNotOffered(string enemyHp) =>
        Assert.Equal(
            $"Invalid simulation: enemy_hp \"{enemyHp}\" is not an enemy_hp: maximum hit points are not offered; give average or roll. To give a monster more hit points, set hp on its entry.",
            Refusal(SimKit.Spec([Fighter], [Ogre], enemyHp: enemyHp)));

    [Fact]
    public void PoliciesAndPosition_NotOne_SuggestTheNearest()
    {
        var front = new SimulationCombatant(new CombatantSpec { Name = "Fighter", Build = SimKit.Build(SimKit.Fighter2024), Hp = 44, Ac = 18, Position = "melee" });

        var message = Refusal(SimKit.Spec([front], [Ogre], policies: new PolicySpec { Party = "focus", Enemies = "healers" }));

        Assert.Contains("policies party \"focus\" is not a targeting policy (did you mean focus_fire?); give focus_fire, spread, threat, healer_first or break_concentration.", message);
        Assert.Contains("policies enemies \"healers\" is not a targeting policy (did you mean healer_first?); give focus_fire, spread, threat, healer_first or break_concentration.", message);
        Assert.Contains("party item 1 (Fighter): position \"melee\" is not a position (did you mean front?); give front or back.", message);
    }

    [Fact]
    public void ValuesInExtraQuotes_AreUnwrappedWithAReadAsLineEach()
    {
        // sonnet P05 sent surprise "\"party\"": one wasted call for a value it plainly meant. A value sent in single quotes
        // is echoed in them once, not as ''back'' (review n2).
        var fighter = new SimulationCombatant(new CombatantSpec { Archetype = "\"fighter\"", Level = 5, Position = "'back'" });
        var spec = SimKit.Spec([fighter], [Ogre], iterations: 50, surprise: "\"party\"", enemyHp: "“roll”", edition: "`2014`",
            policies: new PolicySpec { Enemies = "\"focus_fire\"" });

        var report = Simulator.Run(spec, 1);

        Assert.Equal(
            [
                "Read as: edition '`2014`' had extra quotes; read it as 2014.",
                "Read as: surprise '\"party\"' had extra quotes; read it as party.",
                "Read as: enemy_hp '“roll”' had extra quotes; read it as roll.",
                "Read as: policies enemies '\"focus_fire\"' had extra quotes; read it as focus_fire.",
                "Read as: party item 1 (\"fighter\") archetype '\"fighter\"' had extra quotes; read it as fighter.",
                "Read as: party item 1 (\"fighter\") position 'back' had extra quotes; read it as back.",
            ],
            report.InputNotes);
        Assert.Equal("party", report.Surprise);
        Assert.Equal("roll", report.EnemyHp);
        Assert.Equal("2014", report.Edition);
    }

    [Fact]
    public void AValueNotOneEvenUnwrapped_IsRefusedQuotingWhatWasSent() =>
        // Check S-C7: the suggestion is made for the inner text, as for the unquoted value (B·O6). Review ux.9: echoed in
        // single quotes, as its Read as line echoes a quoted value, not as ""players"".
        Assert.Equal("Invalid simulation: surprise '\"players\"' is not a surprise (did you mean party?); give none, party or enemies.",
            Refusal(SimKit.Spec([Fighter], [Ogre], surprise: "\"players\"")));

    [Fact]
    public void NothingReadDifferently_LeavesInputNotesEmpty() =>
        Assert.Empty(Simulator.Run(SimKit.Spec([Fighter], [Ogre], iterations: 20, surprise: "party"), 1).InputNotes);

    [Theory]
    // B·G1, G2: the counts models write into a name.
    [InlineData("Ogre x3", "Ogre", 3)]
    [InlineData("Ogre ×3", "Ogre", 3)]
    [InlineData("Ogre (x3)", "Ogre", 3)]
    [InlineData("Ogre*12", "Ogre", 12)]
    [InlineData("3 ogres", "ogres", 3)]
    [InlineData("3x Ogre", "Ogre", 3)]
    [InlineData("  2 × Giant Spider ", "Giant Spider", 2)]
    public void CountInName_ReadsTheCountAndThePlainName(string monster, string name, int count) =>
        Assert.Equal((name, count), SimulationInput.CountInName(monster));

    [Theory]
    // A name that merely ends in x, or holds a number that is not a count, is not cut.
    [InlineData("Ogre")]
    [InlineData("Sphinx")]
    [InlineData("Hydra x")]
    [InlineData("Ogre x0")]
    [InlineData("0 ogres")]
    [InlineData("12")]
    [InlineData("")]
    [InlineData(null)]
    public void CountInName_WithoutACount_IsNull(string? monster) => Assert.Null(SimulationInput.CountInName(monster));

    [Theory]
    // Check S-C2: plurals that are more than an added s get their singular as a second form. Review F-S1: an added s and
    // -es come off too, since the lookup reads "ogres" but not a singular it finds only as a form or a slug ("vampires",
    // "vampire-mists") nor "liches"; Latin -i becomes -us ("Pegasi"). The caller takes the first form that resolves.
    [InlineData("wolves", new[] { "wolves", "wolf", "wolfe", "wolve" })]
    [InlineData("Dire Wolves", new[] { "Dire Wolves", "Dire Wolf", "Dire Wolfe", "Dire Wolve" })]
    [InlineData("harpies", new[] { "harpies", "harpy", "harpie" })]
    [InlineData("ogres", new[] { "ogres", "ogre", "ogr" })]
    [InlineData("Ogre", new[] { "Ogre" })]
    [InlineData("eyes", new[] { "eyes", "eye" })]
    [InlineData("liches", new[] { "liches", "liche", "lich" })]
    [InlineData("vampire-mists", new[] { "vampire-mists", "vampire-mist" })]
    [InlineData("werewolf-hybrids", new[] { "werewolf-hybrids", "werewolf-hybrid" })]
    [InlineData("Pegasi", new[] { "Pegasi", "Pegasus" })]
    [InlineData("Glass", new[] { "Glass" })]
    // Review R5.1: the trailing s and i are read in any case, and trailing punctuation is left off the singulars, so
    // "OGRES", "Ogres." and "PEGASI" have one; "GLASS" keeps the ss guard.
    [InlineData("OGRES", new[] { "OGRES", "OGRE", "OGR" })]
    [InlineData("Ogres.", new[] { "Ogres.", "Ogre", "Ogr" })]
    [InlineData("Trolls?", new[] { "Trolls?", "Troll" })]
    [InlineData("Dire Wolves !", new[] { "Dire Wolves !", "Dire Wolf", "Dire Wolfe", "Dire Wolve" })]
    [InlineData("PEGASI", new[] { "PEGASI", "PEGASUS" })]
    [InlineData("HARPIES", new[] { "HARPIES", "HARPY", "HARPIE" })]
    [InlineData("GLASS", new[] { "GLASS" })]
    public void NameForms_AddTheSingularOfAnIrregularPlural(string name, string[] forms) => Assert.Equal(forms, SimulationInput.NameForms(name));

    [Theory]
    [InlineData(3, "\"count\": 3, ")]
    [InlineData(1, null)]
    [InlineData(30, null)]
    public void NotFoundBuild_CarriesACountFrom2To20OnTheEntry(int count, string? expected)
    {
        // Check S-C2: "Glorp x3" becomes three Glorps, not one creature named "Glorp x3"; a count the simulator refuses is left out.
        var (json, _) = SimulationInput.NotFoundBuild("Glorp", "2024", null, null, null, count);

        var entry = JsonSerializer.Deserialize<CombatantSpec>(json, DslJson.Options)!;
        Assert.Equal(expected is null ? null : count, entry.Count);
        if (expected is not null)
        {
            Assert.StartsWith("{\"name\": \"Glorp\", " + expected + "\"build\": ", json, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("\"party\"", "party")]
    [InlineData("'front'", "front")]
    [InlineData("“roll”", "roll")]
    [InlineData(" `2014` ", "2014")]
    [InlineData("party", null)]
    [InlineData("\"party", null)]
    [InlineData("\"\"", null)]
    [InlineData("\"a\"b\"", null)]
    public void Unquote_TakesOffOnePairOfQuotes(string text, string? expected) => Assert.Equal(expected, SimulationInput.Unquote(text));

    [Theory]
    // B·M11 and 1.8: sized from the entry's level as a CR, else the CR whose typical HP is nearest its hp, else CR 5.
    [InlineData(null, null, null, 5)]
    [InlineData(9, null, null, 9)]
    [InlineData(null, 30, null, 1)]
    [InlineData(2, 300, 19, 2)]
    public void NotFoundBuild_IsAWholeBuildSizedByCr(int? level, int? hp, int? ac, int cr)
    {
        var (json, rating) = SimulationInput.NotFoundBuild("Mind Flayer", "2024", level, hp, ac);

        Assert.Equal(cr, rating);
        var entry = JsonSerializer.Deserialize<CombatantSpec>(json, DslJson.Options)!;
        Assert.Equal("Mind Flayer", entry.Name);
        Assert.Equal("Mind Flayer", entry.Build!.Name);
        if (hp is not null)
        {
            Assert.Equal(hp, entry.Hp);
        }

        if (ac is not null)
        {
            Assert.Equal(ac, entry.Ac);
        }

        // It runs as given, as the refusal promises.
        var report = Simulator.Run(SimKit.Spec([Fighter], [new SimulationCombatant(entry)], iterations: 50), 1);
        Assert.Equal(50, report.Iterations);
        Assert.True(report.Combatants.Single(c => c.Name == "Mind Flayer").DamageDealt.Mean > 0);
    }

    [Fact]
    public void NotFoundBuild_EscapesTheNameAndKeepsItWithinTheLimit()
    {
        var (json, _) = SimulationInput.NotFoundBuild("The \"Big\" One \\ " + new string('x', 100), "2014", null, null, null);

        var entry = JsonSerializer.Deserialize<CombatantSpec>(json, DslJson.Options)!;
        Assert.StartsWith("The \"Big\" One \\ xxx", entry.Name, StringComparison.Ordinal);
        Assert.Equal(DslLimits.MaxBuildNameLength, entry.Name!.Length);
    }
}
