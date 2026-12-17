using DndMcp.IntegrationTests.Infrastructure;
using Xunit;

namespace DndMcp.IntegrationTests;

/// <summary>
/// Invariant: a party of named archetypes (<c>ArchetypeCatalog</c>, Phase 5 stage 2) reaches the simulator through the
/// tool and fights: the description's own example runs, and the contract's sanity fight — four level 5 archetypes against
/// three ogres — is won nearly always in both editions.
///
/// <para>
/// Kept apart from <see cref="SimulateToolTests"/> because it depends on the archetypes, which landed after the host was
/// written: these are the tests to check after merging the two. The host adds nothing for archetypes (the Domain expands
/// them), so a failure here is an archetype or merge problem, not a host one.
/// </para>
/// </summary>
public sealed class SimulateArchetypeToolTests : IClassFixture<McpServerHarness>
{
    private readonly McpServerHarness _server;

    public SimulateArchetypeToolTests(McpServerHarness server)
    {
        _server = server;
    }

    [Fact]
    public async Task CallTool_TheDescriptionsExample_Runs()
    {
        // The one example the model copies must work as written. It is the smallest call, on the description's second line
        // (contract Stage 1, 1.2): at the end, a model that read "my party" as a campaign never reached it (Stage 0).
        var tool = (await _server.Client.ListToolsAsync()).Single(t => t.Name == "balance_simulate");
        var lines = tool.Description.Split('\n');
        Assert.Contains("Needs no campaign", lines[0], StringComparison.Ordinal);
        Assert.StartsWith("Example: ", lines[1], StringComparison.Ordinal);
        var example = lines[1]["Example: ".Length..];

        var text = await SimulateToolTests.SimulateAsync(_server, example);

        Assert.StartsWith("# Fight simulation: Fighter vs Ogre\n", text, StringComparison.Ordinal);
        Assert.Contains("| archetype fighter (level 5, 2024) |", text, StringComparison.Ordinal);
        Assert.Contains("(drawn at random)", text, StringComparison.Ordinal);
    }

    [Theory]
    // Four level 5 archetypes (a fighter, rogue, cleric and wizard: Extra Attack, Sneak Attack, Spirit Guardians and
    // Fireball) against three ogres (CR 2 each, 450 XP; a "Moderate" 2024 fight for four level 5s, "Medium" by the 2014 DMG).
    // The archetypes' own Domain test sees ~100% wins in about two rounds; 97% and 2-4 rounds leave room for seed noise
    // and any tuning of the archetypes while still failing if the party or the ogres were wired wrong.
    [InlineData("2024")]
    [InlineData("2014")]
    public async Task CallTool_FourLevel5ArchetypesAgainstThreeOgres_ThePartyWinsNearlyAlways(string edition)
    {
        var party = string.Join(", ", new[] { "fighter", "rogue", "cleric", "wizard" }.Select(a => $$"""{"archetype": "{{a}}", "level": 5}"""));

        var text = await SimulateToolTests.SimulateAsync(
            _server, $$"""{"party": [{{party}}], "enemies": [{"monster": "ogre", "count": 3}], "edition": "{{edition}}", "seed": 5150}""");

        Assert.True(SimulateToolTests.Headline(text) >= 0.97, text);
        Assert.InRange(SimulateToolTests.MeanRounds(text), 1.5, 4.0);
        Assert.Contains($"| monster {edition}/monster/ogre |", text, StringComparison.Ordinal);
        Assert.Contains($"| archetype wizard (level 5, {edition}) |", text, StringComparison.Ordinal);
        Assert.True(text.Length < 8_000, $"{text.Length} characters: a typical result must stay under 8,000.");
    }

    [Fact]
    public async Task CallTool_IronGolemAtLevel10_CaveatsSitUnderTheHeadline()
    {
        // Contract Stage 1, 1.3, main/golem.jsonl's call: at level 10 the fighter and rogue deal 0 damage to the golem
        // (immune to nonmagical weapons) and the party won 12% (about 97% since the casters' slot plans, lane WIRE); one level
        // later, with +1 weapons, 100%. The result must say so where a model reads before it quotes a figure, not only in a
        // per-member assumption at the end.
        var text = await SimulateToolTests.SimulateAsync(_server, """
            {"party": [{"archetype": "fighter", "level": 10}, {"archetype": "wizard", "level": 10}, {"archetype": "cleric", "level": 10}, {"archetype": "rogue", "level": 10}],
             "enemies": [{"monster": "2014/monster/iron-golem"}], "seed": 7, "iterations": 1000}
            """);

        var head = text[..text.IndexOf("\n\n*2024 rules", StringComparison.Ordinal)];
        Assert.EndsWith(
            "\nCaveat: Fighter, Rogue: no damage to Iron Golem (immune to nonmagical weapons; archetypes get a +1 weapon at level 11, or set magic_weapons to \"+1\").",
            head, StringComparison.Ordinal);
        // Directly under the Rounds line and the sensitivity line (Stage 2 item 2.8), which sits between them.
        // (The wizard's "only Acid Splash" line is gone: its slot spells hurt the golem, lane WIRE X4.)
        Assert.StartsWith("With enemies on focus fire (the same fights): the party wins ", head.Split('\n')[^2], StringComparison.Ordinal);
        Assert.Contains("90th percentile", head.Split('\n')[^3], StringComparison.Ordinal);
    }

    [Theory]
    // P01 / P13 (four level 5 characters against two owlbears) sits where the simulator is believable: no caveat. The
    // lane D cells outside that range carry one: a horde at 3. Since the casters' slot plans (lane WIRE X4) the
    // cantrip-only, "casters stop at 3rd-level spells" and the wizard's "only Acid Splash" against a red dragon are gone.
    [InlineData("""[{"monster": "owlbear", "count": 2}]""", 5, null)]
    [InlineData("""[{"monster": "goblin warrior", "count": 12}]""", 3, "Caveat: 12 enemies against 4 party members: many-enemy fights come out harsher")]
    // Exactly 2 per member since lane CAL's C6 (the calibration battery's level 3 High group: 81% party defeat, High by XP).
    [InlineData("""[{"monster": "bugbear warrior", "count": 8}]""", 3, "Caveat: 8 enemies against 4 party members: many-enemy fights come out harsher")]
    [InlineData("""[{"monster": "young red dragon"}]""", 8, null)]
    [InlineData("""[{"monster": "adult red dragon"}]""", 15, null)]
    public async Task CallTool_MixedParty_CarriesTheCaveatsItsFightCalls(string enemies, int level, string? caveat)
    {
        var party = string.Join(", ", new[] { "fighter", "cleric", "wizard", "rogue" }.Select(a => $$"""{"archetype": "{{a}}", "level": {{level}}}"""));

        var text = await SimulateToolTests.SimulateAsync(_server, $$"""{"party": [{{party}}], "enemies": {{enemies}}, "seed": 42, "iterations": 500}""");

        if (caveat is null)
        {
            Assert.DoesNotContain("Caveat:", text, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains("\n" + caveat, text[..text.IndexOf("\n\n*2024 rules", StringComparison.Ordinal)], StringComparison.Ordinal); // in the headline block
        }
    }

    [Theory]
    // Stage 1, 1.4 (C05): a troll at 0 HP is down until its turn, not dead, so the table's "the rest die at 0 HP" is left
    // out beside one; beside an ogre it is true and stays.
    [InlineData("troll", false)]
    [InlineData("ogre", true)]
    public async Task CallTool_TableNote_SaysTheRestDieAt0HpOnlyWithoutARegenerator(string monster, bool said)
    {
        var text = await SimulateToolTests.SimulateAsync(_server, $$"""{"party": [{"archetype": "fighter", "level": 5}], "enemies": [{"monster": "{{monster}}"}], "seed": 1, "iterations": 200}""");

        Assert.Contains("copies of an entry are pooled and share one initiative roll.", text, StringComparison.Ordinal);
        Assert.Equal(said, text.Contains("(the rest die at 0 HP)", StringComparison.Ordinal));
    }
}
