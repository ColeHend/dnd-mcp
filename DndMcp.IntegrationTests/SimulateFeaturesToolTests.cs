using DndMcp.IntegrationTests.Infrastructure;
using Xunit;

namespace DndMcp.IntegrationTests;

/// <summary>
/// Invariant (Stage 3, lane ARCH, 3.3): <c>features</c> on an entry reach the simulator through the tool, with the six calls
/// U-ARCH measured on 0.7.2's <c>compare</c> now giving the answers the collision rules settle (C1, C2, C3, C4), and a
/// <c>character</c> entry keeps the features it was given through the sheet's expansion (review B16).
/// </summary>
public sealed class SimulateFeaturesToolTests : IAsyncLifetime
{
    private const string Prefix = "An error occurred invoking 'balance_simulate': ";

    private const string Gwm =
        """{"name": "Great Weapon Master", "modifiers": [{"kind": "bonus_damage", "name": "Great Weapon Master", "amount": "pb", "attack_action_only": true}, {"kind": "extra_attack", "name": "Hew", "attack": "Greatsword", "action": "bonus_action", "trigger": "crit"}]}""";

    private readonly McpServerHarness _server = new();

    public async Task InitializeAsync()
    {
        await _server.InitializeAsync();
        await Campaign.CharacterToolSetup.CreateSkyAsync(_server);
        await Campaign.CharacterToolSetup.BelmakorAsync(_server);
    }

    public Task DisposeAsync() => _server.DisposeAsync();

    private Task<string> Simulate(string arguments) => SimulateToolTests.SimulateAsync(_server, arguments);

    private async Task<string> Refused(string arguments) => _server.ErrorText(await _server.CallToolJsonAsync("balance_simulate", arguments));

    [Theory]
    [InlineData(6, "Ogre", null)]
    [InlineData(11, "Hill Giant", "\"+1 Greatsword\"")]
    public async Task Features_AGwmFighter_RunsAtSixAndElevenWithTheWeaponReadAsItsActiveHalf(int level, string monster, string? active)
    {
        // U-ARCH 1.4: at 11 0.7.2 refused Hew ("it makes Greatsword, which is not active then"). Now it reads as the +1 weapon.
        var text = await Simulate($$"""
            {"party": [{"archetype": "fighter", "level": {{level}}, "edition": "2024", "features": [{{Gwm}}]}, {"archetype": "cleric", "level": {{level}}}, {"archetype": "rogue", "level": {{level}}}, {"archetype": "wizard", "level": {{level}}}],
             "enemies": [{"monster": "{{monster}}", "count": 3}], "iterations": 300, "seed": 42}
            """);

        Assert.Contains($"| Fighter | party | archetype fighter (level {level}, 2024) + Great Weapon Master |", text, StringComparison.Ordinal);
        Assert.Contains("- Features: Fighter: Great Weapon Master", text, StringComparison.Ordinal);
        Assert.Equal(active is not null, text.Contains($"attack \"Greatsword\" is the fighter's {active} at level {level}.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Features_AWarlocksOwnHex_IsRefusedWithAnotherNameToGive()
    {
        var text = await Refused("""
            {"party": [{"archetype": "warlock", "level": 5, "features": [{"name": "Curse", "modifiers": [{"kind": "extra_damage", "name": "Hex", "dice": "1d6", "type": "necrotic"}]}]}],
             "enemies": [{"monster": "Ogre"}], "iterations": 50, "seed": 1}
            """);

        Assert.Contains("party item 1 (warlock) features item 1 modifiers item 1 is named \"Hex\", which the warlock archetype already has (its slots cast it); give it another name.", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Features_AConcentrationFeatureOnARanger_IsRefusedAsAnArchetypeSaysIt()
    {
        var text = await Refused("""
            {"party": [{"archetype": "ranger", "level": 15, "features": [{"name": "Beings", "modifiers": [{"kind": "extra_damage", "name": "Spirit Pack", "dice": "1d6", "type": "force", "concentration": true}]}]}],
             "enemies": [{"monster": "Ogre"}], "iterations": 50, "seed": 1}
            """);

        Assert.Contains("the ranger archetype concentrates on Hunter's Mark at level 15; a feature that needs Concentration needs a build instead.", text, StringComparison.Ordinal);
        Assert.DoesNotContain("compare them as two builds", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Features_AStrNineteenOnAStrTwentyFighter_SaysItReplacedTheScore()
    {
        var text = await Simulate("""
            {"party": [{"archetype": "fighter", "level": 8, "features": [{"name": "Feat", "abilities": {"str": 19}, "modifiers": [{"kind": "bonus_damage", "name": "Feat", "amount": 1}]}]}],
             "enemies": [{"monster": "Ogre"}], "iterations": 50, "seed": 1}
            """);

        Assert.Contains("Read as: party item 1 (fighter) features abilities str 19 replaces the fighter's 20 at level 8", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Features_OneObjectInsteadOfAList_IsReadAsAOneItemList()
    {
        var text = await Simulate("""
            {"party": [{"archetype": "fighter", "level": 5, "features": {"name": "Feat", "modifiers": [{"kind": "bonus_damage", "name": "Feat", "amount": 1}]}}],
             "enemies": [{"monster": "Ogre"}], "iterations": 50, "seed": 1}
            """);

        Assert.True(text.Contains("archetype fighter (level 5, 2014) + Feat |", StringComparison.Ordinal), text);
    }

    [Fact]
    public async Task Features_OnAnEnemyEntry_Work()
    {
        // Entries on the enemy side take features as a party's do (enemies is the party's shape).
        var text = await Simulate("""
            {"party": [{"archetype": "fighter", "level": 5}], "enemies": [{"archetype": "rogue", "level": 5, "features": [{"name": "Feat", "modifiers": [{"kind": "bonus_damage", "name": "Feat", "amount": 1}]}]}],
             "iterations": 50, "seed": 1}
            """);

        Assert.True(text.Contains("| Rogue | enemy | archetype rogue (level 5, 2014) + Feat |", StringComparison.Ordinal), text);
    }

    [Fact]
    public async Task Features_OnAMonster_AreRefusedPointingToCustomMonsters()
    {
        var text = await Refused("""
            {"party": [{"archetype": "fighter", "level": 5}], "enemies": [{"monster": "Ogre", "features": [{"name": "Feat", "modifiers": [{"kind": "bonus_damage", "amount": 1}]}]}],
             "iterations": 50, "seed": 1}
            """);

        Assert.Contains("features go on an archetype, build or character; a monster's come from its stat block (for a homebrew one, use custom_monsters).", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Features_OnACharacterEntry_SurviveTheSheetsExpansion()
    {
        // Review B16: SheetSimulation.Overlay copies a fixed field list, so Expand sets Features itself. Belmakor's sheet
        // has a sim_profile, so he is a build entry; a feature on him must reach the fight.
        const string call = """{"party": [{"character": "character:belmakor" FEATURES}], "enemies": [{"monster": "Ogre"}], "iterations": 100, "seed": 3, "campaign": "sky"}""";
        var plain = await Simulate(call.Replace(" FEATURES", string.Empty, StringComparison.Ordinal));
        var featured = await Simulate(call.Replace(
            " FEATURES", """, "features": [{"name": "Tough", "modifiers": [{"kind": "bonus_damage", "name": "Tough", "amount": 3}]}]""", StringComparison.Ordinal));

        Assert.DoesNotContain("+ Tough", plain, StringComparison.Ordinal);
        Assert.Contains(" + Tough |", featured, StringComparison.Ordinal);
        Assert.Contains("- Features: ", featured, StringComparison.Ordinal);
        Assert.Contains(": Tough", featured, StringComparison.Ordinal);
    }
}
