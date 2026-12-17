using System.Text.RegularExpressions;
using DndMcp.IntegrationTests.Infrastructure;
using Xunit;
using Xunit.Abstractions;

namespace DndMcp.IntegrationTests;

/// <summary>
/// Invariant (Stage 3, 3.1, lane BLOCK-B): <c>balance_simulate</c>'s <c>custom_monsters</c> reach the converter through the
/// real client. A monster entry that names a block (by name, with a count in the name, or by a <c>custom/…</c> ref copied
/// from an earlier result) is that block; the two trial calls (P03, the Ash Revenant; P04, a mind flayer and three
/// intellect devourers) are accepted on the first try and keep their results inside the typical result's room; every host
/// refusal names the block, quotes the value and gives the fix; the not-found refusal's template runs as given.
/// </summary>
public sealed class SimulateCustomMonsterToolTests : IClassFixture<McpServerHarness>
{
    private const string Prefix = "An error occurred invoking 'balance_simulate': ";

    private const string TwoFighters = """[{"archetype": "fighter", "level": 5, "count": 2}]""";

    /// <summary>U-BLOCK 3.1's P03: a level 7 party against one custom block (no cr, no abilities).</summary>
    private const string RevenantBlock =
        """
        {"name": "Ash Revenant", "ac": 16, "hp": 150, "resistances": ["fire", "nonmagical"], "legendary_resistance": 2,
         "multiattack": [{"Claw": 3}],
         "actions": [
           {"name": "Claw", "to_hit": 8, "damage": "2d8+5", "damage_type": "slashing"},
           {"name": "Cinder Breath", "save": {"ability": "dex", "dc": 16}, "damage": "12d6", "damage_type": "fire",
            "area": {"shape": "cone", "size": 30}, "recharge": "5-6"}]}
        """;

    private const string P03Party =
        """[{"archetype": "paladin", "level": 7}, {"archetype": "ranger", "level": 7}, {"archetype": "bard", "level": 7}, {"archetype": "sorcerer", "level": 7}, {"archetype": "monk", "level": 7}]""";

    private static string P03(string extra = "") =>
        $$"""{"party": {{P03Party}}, "enemies": [{"monster": "Ash Revenant"}], "custom_monsters": [{{RevenantBlock}}], "seed": 1209, "iterations": 2000{{extra}}}""";

    /// <summary>U-BLOCK 3.2's P04, with the misspelt-key variant built from it by the tests that need one.</summary>
    private const string P04Blocks =
        """
        [{"name": "Mind Flayer", "cr": 7, "ac": 15, "hp": 71,
          "abilities": {"str": 11, "dex": 12, "con": 12, "int": 19, "wis": 17, "cha": 17}, "saves": {"int": 7, "wis": 6, "cha": 6},
          "traits": ["magic_resistance"],
          "actions": [
            {"name": "Tentacles", "to_hit": 7, "damage": "2d10+4", "damage_type": "psychic",
             "riders": [{"condition": {"name": "grappled", "ends": "escape", "escape_dc": 15}},
                        {"save": {"ability": "int", "dc": 15}, "condition": {"name": "stunned", "ends": "escape", "escape_dc": 15}}]},
            {"name": "Mind Blast", "save": {"ability": "int", "dc": 15}, "damage": "4d8+4", "damage_type": "psychic",
             "area": {"shape": "cone", "size": 60}, "condition": {"name": "stunned", "ends": "save", "rounds": 10}, "recharge": "5-6"}],
          "not_modelled": ["Extract Brain: kills a grappled, incapacitated humanoid", "Innate Spellcasting: Dominate Monster, Plane Shift"]},
         {"name": "Intellect Devourer", "cr": 2, "size": "Tiny", "ac": 12, "hp": 21,
          "abilities": {"str": 6, "dex": 14, "con": 13, "int": 12, "wis": 11, "cha": 10},
          "traits": ["magic_resistance"], "multiattack": [{"Claws": 1, "Devour Intellect": 1}],
          "actions": [
            {"name": "Claws", "to_hit": 4, "damage": "2d4+2", "damage_type": "slashing"},
            {"name": "Devour Intellect", "save": {"ability": "int", "dc": 12, "on_success": "none"}, "damage": "2d10", "damage_type": "psychic"}],
          "not_modelled": ["Devour Intellect: Intelligence to 0 and stunned when 3d6 beats it", "Body Thief"]}]
        """;

    private const string P04Party =
        """[{"archetype": "fighter", "level": 9}, {"archetype": "wizard", "level": 9}, {"archetype": "cleric", "level": 9}, {"archetype": "rogue", "level": 9}]""";

    private static string P04(string blocks = P04Blocks) =>
        $$"""{"party": {{P04Party}}, "enemies": [{"monster": "Mind Flayer"}, {"monster": "Intellect Devourer", "count": 3}], "custom_monsters": {{blocks}}, "seed": 1209, "iterations": 2000}""";

    private readonly McpServerHarness _server;
    private readonly ITestOutputHelper _output;

    public SimulateCustomMonsterToolTests(McpServerHarness server, ITestOutputHelper output)
    {
        _server = server;
        _output = output;
    }

    private Task<string> Simulate(string call) => SimulateToolTests.SimulateAsync(_server, call);

    private async Task<string> Error(string call) => _server.ErrorText(await _server.CallToolJsonAsync("balance_simulate", call));

    private static string Notes(string text) => text[text.IndexOf("### Notes", StringComparison.Ordinal)..];

    [Fact]
    public async Task P03_IsAcceptedOnTheFirstTry_PrintsTheTwoDefaultedNotes_AndFitsTheTypicalResult()
    {
        var text = await Simulate(P03());

        _output.WriteLine($"P03: {text.Length} characters");
        Assert.StartsWith("# Fight simulation: Paladin, Ranger, Bard and 2 more entries vs Ash Revenant\n", text, StringComparison.Ordinal);
        Assert.Contains("- Ash Revenant (custom_monsters item 1): no cr given, so CR ", text, StringComparison.Ordinal);
        Assert.Contains("- Ash Revenant (custom_monsters item 1): no abilities or saves given, so every save is +0 and initiative +0.", text, StringComparison.Ordinal);
        Assert.Matches(new Regex(@"\| Ash Revenant \| enemy \| (monster custom/[0-9a-f]{8}/ash-revenant|custom block) \|"), text);
        Assert.True(text.Length <= 7_950, $"{text.Length} characters");
    }

    [Fact]
    public async Task P03_ReplayShowsCinderBreathRecharging_AsAnSrdBreathDoes()
    {
        // Fight 2 of seed 1209 lasts long enough for the breath to be spent and rolled for again.
        var text = await Simulate(P03(", \"replay\": 2"));

        Assert.Matches(new Regex(@"recharge Cinder Breath: d6 \d → (ready|not yet)"), text);
    }

    [Fact]
    public async Task P04_IsAcceptedOnTheFirstTry_NamesEachDeclaredGapUnderItsRef_AndTheCaveatNamesOne()
    {
        var text = await Simulate(P04());

        _output.WriteLine($"P04: {text.Length} characters");
        var leftOut = text[text.IndexOf("### What the simulation leaves out", StringComparison.Ordinal)..];
        Assert.Matches(new Regex(@"\*\*Mind Flayer\*\* \(`custom/[0-9a-f]{8}/mind-flayer`, enemies\):"), leftOut);
        Assert.Matches(new Regex(@"\*\*Intellect Devourer\*\* \(`custom/[0-9a-f]{8}/intellect-devourer`, enemies\):"), leftOut);
        Assert.Contains("trait Extract Brain: Given as not modelled in custom_monsters: kills a grappled, incapacitated humanoid.", leftOut, StringComparison.Ordinal);
        Assert.Contains("trait Innate Spellcasting: Given as not modelled in custom_monsters", leftOut, StringComparison.Ordinal);
        Assert.Contains("trait Devour Intellect: Given as not modelled in custom_monsters", leftOut, StringComparison.Ordinal);
        Assert.Contains("trait Body Thief: Given as not modelled in custom_monsters: not simulated.", leftOut, StringComparison.Ordinal);
        Assert.Contains("\nCaveat: Mind Flayer (Extract Brain)", text, StringComparison.Ordinal);
        Assert.True(text.Length <= 7_950, $"{text.Length} characters");
    }

    [Fact]
    public async Task P04_WithAMisspeltKey_IsRefusedWithTheGuardsDidYouMean()
    {
        var blocks = P04Blocks.Replace("\"on_success\"", "\"on_sucess\"", StringComparison.Ordinal);

        var text = await Error(P04(blocks));

        Assert.Contains("on_sucess", text, StringComparison.Ordinal);
        Assert.Contains("did you mean 'on_success'?", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CallTool_ACustomRefFromAnEarlierResult_IsTheBlockItNames()
    {
        // The block has a declared gap, so its ref is printed (under "What the simulation leaves out") whatever the From column says.
        var gapped = RevenantBlock.Replace("\"multiattack\"", "\"not_modelled\": [\"Ash Cloud\"], \"multiattack\"", StringComparison.Ordinal);
        var first = await Simulate($$"""{"party": {{TwoFighters}}, "enemies": [{"monster": "Ash Revenant"}], "custom_monsters": [{{gapped}}], "iterations": 50, "seed": 3}""");
        var reference = Regex.Match(first, @"custom/[0-9a-f]{8}/ash-revenant").Value;
        Assert.NotEmpty(reference);

        var text = await Simulate($$"""{"party": {{TwoFighters}}, "enemies": [{"monster": "{{reference}}"}], "custom_monsters": [{{gapped}}], "iterations": 50, "seed": 3}""");

        Assert.Contains($"- Read as: enemies item 1 monster \"{reference}\" is the custom_monsters block \"Ash Revenant\".", text, StringComparison.Ordinal);
        Assert.Contains("vs Ash Revenant\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CallTool_ACustomRefWithNoBlockGiven_IsRefusedWithTheWayOut()
    {
        var text = await Error($$"""{"party": {{TwoFighters}}, "enemies": [{"monster": "custom/0badf00d/ash-revenant"}], "iterations": 50, "seed": 3}""");

        Assert.Equal(
            Prefix + "Invalid simulation: enemies item 1 monster \"custom/0badf00d/ash-revenant\" names a custom block from an earlier call; give its stat block again in custom_monsters and name it here.",
            text);
    }

    [Theory]
    [InlineData("3 Skirmishers", null)]
    [InlineData("Skirmisher x3", null)]
    [InlineData("Skirmisher", 3)]
    public async Task CallTool_ACountForACustomBlock_IsReadAsForAnSrdMonster(string monster, int? count)
    {
        var field = count is { } n ? $", \"count\": {n}" : string.Empty;
        var text = await Simulate(
            $$"""{"party": {{TwoFighters}}, "enemies": [{"monster": "{{monster}}"{{field}}}], "custom_monsters": [{"name": "Skirmisher", "ac": 14, "hp": 30, "actions": [{"name": "Stab", "to_hit": 5, "damage": "1d6+3", "damage_type": "piercing"}]}], "iterations": 50, "seed": 3}""");

        Assert.Contains("vs Skirmisher ×3\n", text, StringComparison.Ordinal);
        if (count is null)
        {
            Assert.Contains($"- Read as: enemies item 1 monster \"{monster}\" → monster \"Skirmisher\", count 3.", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task CallTool_ACustomNameThatIsAnSrdName_ShadowsItWithNoLine()
    {
        // The block named "Ogre" is the call's own choice: its numbers run, and the result says nothing about the SRD's.
        var text = await Simulate(
            $$"""{"party": {{TwoFighters}}, "enemies": [{"monster": "ogre"}], "custom_monsters": [{"name": "Ogre", "ac": 11, "hp": 5, "actions": [{"name": "Poke", "to_hit": 1, "damage": "1d4", "damage_type": "piercing"}]}], "iterations": 50, "seed": 3}""");

        Assert.DoesNotContain("Read as", text, StringComparison.Ordinal);
        Assert.Matches(new Regex(@"\| Ogre \| enemy \| (monster custom/|custom block)"), text);
    }

    [Fact]
    public async Task CallTool_ABlockOnTheParty_FightsThere()
    {
        var text = await Simulate(
            $$"""{"party": [{"monster": "Helper"}], "enemies": [{"monster": "ogre"}], "custom_monsters": [{"name": "Helper", "ac": 15, "hp": 60, "actions": [{"name": "Strike", "to_hit": 6, "damage": "2d6+3", "damage_type": "slashing"}]}], "iterations": 50, "seed": 3}""");

        Assert.Matches(new Regex(@"\| Helper \| party \| (monster custom/[0-9a-f]{8}/helper|custom block) \|"), text);
    }

    [Fact]
    public async Task CallTool_ABlockNoEntryNames_IsRefusedWithTheEntryToWrite()
    {
        var text = await Error(
            $$"""{"party": {{TwoFighters}}, "enemies": [{"monster": "ogre"}], "custom_monsters": [{"name": "Ash Revenant", "ac": 16, "hp": 150, "actions": [{"name": "Claw", "to_hit": 8, "damage": "2d8+5", "damage_type": "slashing"}]}], "iterations": 50}""");

        Assert.Equal(
            Prefix + "Invalid simulation: custom_monsters item 1 (Ash Revenant) is not used: name it in an entry, e.g. {\"monster\": \"Ash Revenant\"}.",
            text);
    }

    [Fact]
    public async Task CallTool_AnEntryNearABlocksName_GetsTheNotFoundRefusalAndTheEntryToWrite_NoTemplate()
    {
        // Review BB1: a template beside a near block would run an invented creature next to the block, so the refusal names
        // the entry to write instead, and that entry runs.
        var text = await Error($$"""{"party": {{TwoFighters}}, "enemies": [{"monster": "Ash Revnant"}], "custom_monsters": [{{RevenantBlock}}], "iterations": 50}""");

        Assert.StartsWith(Prefix + "enemies item 1 (Ash Revnant): no monster in the 2014 or 2024 SRD is named \"Ash Revnant\".", text, StringComparison.Ordinal);
        Assert.EndsWith(" Did you mean the custom_monsters block \"Ash Revenant\"? Name it exactly, e.g. {\"monster\": \"Ash Revenant\"}.", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\"custom_monsters\": [", text, StringComparison.Ordinal);
        var run = await Simulate($$"""{"party": {{TwoFighters}}, "enemies": [{"monster": "Ash Revenant"}], "custom_monsters": [{{RevenantBlock}}], "iterations": 50, "seed": 3}""");
        Assert.Contains("vs Ash Revenant\n", run, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CallTool_TwoBlocksWithTheSameName_GetOnlyTheCollisionRefusal()
    {
        var text = await Error($$"""{"party": {{TwoFighters}}, "enemies": [{"monster": "Ash Revenant"}], "custom_monsters": [{{RevenantBlock}}, {{RevenantBlock}}], "iterations": 50}""");

        Assert.DoesNotContain("is not used", text, StringComparison.Ordinal);
        Assert.Contains("are both named", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CallTool_APluralBlockNameWithACountOverTheLimit_IsNotToldTheCountIsInItsName()
    {
        var text = await Error($$"""{"party": {{TwoFighters}}, "enemies": [{"monster": "Ash Revenants", "count": 30}], "custom_monsters": [{{RevenantBlock}}], "iterations": 50}""");

        Assert.DoesNotContain("in its name", text, StringComparison.Ordinal);
        Assert.Contains("30", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CallTool_ABasedOnThatIsNotAMonster_IsRefusedWithTheLookupsWordsAndTheWayOut()
    {
        var text = await Error(
            $$"""{"party": {{TwoFighters}}, "enemies": [{"monster": "Pet"}], "custom_monsters": [{"name": "Pet", "based_on": "Wolfe"}], "iterations": 50}""");

        Assert.StartsWith(Prefix + "custom_monsters item 1 (Pet) based_on: no monster in the 2014 or 2024 SRD is named \"Wolfe\". Close SRD names: ", text, StringComparison.Ordinal);
        Assert.EndsWith("Or leave based_on out and give the block's own hp, ac and actions.", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CallTool_ABasedOnBlock_IsEditedAndRuns()
    {
        var text = await Simulate(
            $$"""{"party": {{TwoFighters}}, "enemies": [{"monster": "Tough Ogre"}], "custom_monsters": [{"name": "Tough Ogre", "based_on": "ogre", "hp": 200}], "iterations": 50, "seed": 3}""");

        Assert.Matches(new Regex(@"\| Tough Ogre \| enemy \| custom block \(from 2024/monster/ogre\)|\| Tough Ogre \| enemy \| monster custom/[0-9a-f]{8}/tough-ogre \|"), text);
        Assert.Contains("200.0", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CallTool_CustomMonstersThatIsNotAList_IsRefusedByTheGuard_AndOneObjectIsReadAsAList()
    {
        var text = await Error($$"""{"party": {{TwoFighters}}, "enemies": [{"monster": "ogre"}], "custom_monsters": "Ash Revenant", "iterations": 50}""");
        Assert.Contains("argument 'custom_monsters' should be array but was the string \"Ash Revenant\"", text, StringComparison.Ordinal);

        var one = await Simulate($$"""{"party": {{TwoFighters}}, "enemies": [{"monster": "Ash Revenant"}], "custom_monsters": {{RevenantBlock}}, "iterations": 50, "seed": 3}""");
        Assert.Contains("Read as: argument 'custom_monsters' was one object, not a list; read it as a list of that one object.", one, StringComparison.Ordinal);
        Assert.Contains("vs Ash Revenant\n", one, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CallTool_ACrInQuotes_IsRefusedAsNotAChallengeRating()
    {
        // Check SU1's third form (a cr that is a quoted string): the guard no longer throws on it, the converter refuses it.
        var text = await Error(
            $$"""{"party": {{TwoFighters}}, "enemies": [{"monster": "B"}], "custom_monsters": [{"name": "B", "cr": "\"5\"", "ac": 12, "hp": 20, "actions": [{"name": "Hit", "to_hit": 3, "damage": "1d6", "damage_type": "slashing"}]}], "iterations": 50}""");

        Assert.EndsWith("custom_monsters item 1 (B) cr \"\"5\"\" is not a challenge rating; give 0-30, or 1/8, 1/4, 1/2.", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CallTool_TwoConverterRefusals_ComeBackThroughTheClientTogether()
    {
        // BA4's rows through the real client: an action with two kinds, and an unknown condition end.
        const string Actions =
            """[{"name": "Bite", "to_hit": 4, "save": {"ability": "dex", "dc": 12}, "damage": "1d6", "damage_type": "piercing"}, {"name": "Hex", "save": {"ability": "wis", "dc": 12}, "damage": "1d6", "damage_type": "psychic", "condition": {"name": "frightened", "ends": "sometimes"}}]""";
        var text = await Error(
            $$"""{"party": {{TwoFighters}}, "enemies": [{"monster": "Pet"}], "custom_monsters": [{"name": "Pet", "ac": 12, "hp": 20, "actions": {{Actions}} }], "iterations": 50}""");

        Assert.StartsWith(Prefix + "Invalid simulation (2 problems):", text, StringComparison.Ordinal);
        Assert.Contains("Bite", text, StringComparison.Ordinal);
        Assert.Contains("sometimes", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CallTool_TheNotFoundTemplate_PastedWithItsEntry_RunsAsGiven()
    {
        // Stage 1's 1.8 rule: the template in the refusal is taken out and sent back unchanged.
        var refusal = await Error($$"""{"party": {{TwoFighters}}, "enemies": [{"monster": "Mind Flayer"}], "iterations": 50}""");
        var template = refusal[refusal.IndexOf("\"custom_monsters\": [", StringComparison.Ordinal)..];

        Assert.Contains("{\"name\": \"Mind Flayer\", \"cr\": 5, \"ac\": 15, \"hp\": 104", template, StringComparison.Ordinal);
        var text = await Simulate($$"""{"party": {{TwoFighters}}, "enemies": [{"monster": "Mind Flayer"}], {{template}}, "iterations": 50, "seed": 3}""");
        Assert.StartsWith("# Fight simulation: Fighter ×2 vs Mind Flayer\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CallTool_TheNotFoundTemplateForACountedName_KeepsTheCountAndRuns()
    {
        var refusal = await Error($$"""{"party": {{TwoFighters}}, "enemies": [{"monster": "3 Gloomwraiths"}], "iterations": 50}""");
        var template = refusal[refusal.IndexOf("\"custom_monsters\": [", StringComparison.Ordinal)..];

        Assert.Contains("The name carries a count: for 3 of an SRD monster, give its name or ref alone with \"count\": 3. ", refusal, StringComparison.Ordinal);
        var text = await Simulate($$"""{"party": {{TwoFighters}}, "enemies": [{"monster": "3 Gloomwraiths"}], {{template}}, "iterations": 50, "seed": 3}""");
        Assert.Contains("vs Gloomwraiths ×3\n", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("2014/monster/werewolf", "Werewolf, Human Form")]
    [InlineData("2014/monster/vampire", "Vampire, Vampire Form")]
    public async Task CallTool_ABareSlugOfAShapeChanger_IsItsSharedForm(string reference, string form)
    {
        var text = await Simulate($$"""{"party": {{TwoFighters}}, "enemies": [{"monster": "{{reference}}"}], "edition": "2014", "iterations": 50, "seed": 3}""");

        Assert.Contains($"splits this stat block into forms", text, StringComparison.Ordinal);
        Assert.Contains($"{form} (`{reference}-{(form.Contains("Human", StringComparison.Ordinal) ? "human" : "vampire")}`) is used", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CallTool_ASlugWithNoFormGroup_IsRefusedAsBefore()
    {
        var text = await Error($$"""{"party": {{TwoFighters}}, "enemies": [{"monster": "2014/monster/no-such-thing"}], "iterations": 50}""");

        Assert.Contains("no 2014 monster has the slug \"no-such-thing\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RulesGet_OnACustomRef_SaysTheBlockIsNotStored()
    {
        var text = _server.ErrorText(await _server.CallToolJsonAsync("rules_get", """{"ref": "custom/230ab2d7/ash-revenant"}"""));

        Assert.EndsWith(
            "custom/230ab2d7/ash-revenant names a block given in balance_simulate's custom_monsters; those blocks are not stored, so rules_get cannot show one; " +
            "the block's fields are in the balance_simulate call that gave it.",
            text, StringComparison.Ordinal);
    }
}

/// <summary>
/// Invariant (Stage 3, 3.1, B4, B7): with a stored fight, appended enemies may name custom blocks (the stored combatants
/// never are one), and <c>from_state</c> resumes the fight as it stands, so a block cannot be added to it.
/// </summary>
public sealed class SimulateCustomMonsterEncounterTests : IAsyncLifetime
{
    private const string Block =
        """{"name": "Ash Revenant", "ac": 16, "hp": 150, "actions": [{"name": "Claw", "to_hit": 8, "damage": "2d8+5", "damage_type": "slashing"}]}""";

    private readonly McpServerHarness _server = new();

    public async Task InitializeAsync()
    {
        await _server.InitializeAsync();
        await Campaign.CharacterToolSetup.CreateDeepAsync(_server);
        await Campaign.ScenarioCalls.Call(_server, "combat", """
            {"action": "start", "name": "Vault", "campaign": "deep", "add_party": false,
             "combatants": [{"name": "Warden", "hp": 60, "ac": 16, "side": "party", "cr": 3}, {"name": "Stone Bearer", "hp": 153, "ac": 17, "cr": 5}]}
            """);
        await Campaign.ScenarioCalls.Call(_server, "combat", """{"action": "initiative", "rolls": [{"combatant": "Warden", "total": 15}, {"combatant": "Stone Bearer", "total": 12}]}""");
    }

    public Task DisposeAsync() => _server.DisposeAsync();

    [Fact]
    public async Task Encounter_AnAppendedEnemyNamesACustomBlock()
    {
        var text = await SimulateToolTests.SimulateAsync(
            _server, $$"""{"encounter": "current", "enemies": [{"monster": "Ash Revenant"}], "custom_monsters": [{{Block}}], "iterations": 100, "seed": 2}""");

        Assert.Matches(new Regex(@"\| Ash Revenant \| enemy \| (monster custom/[0-9a-f]{8}/ash-revenant|custom block) \|"), text);
        Assert.Contains("Stone Bearer", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FromState_WithCustomMonsters_IsRefusedWithTheWayOut()
    {
        var text = _server.ErrorText(await _server.CallToolJsonAsync(
            "balance_simulate", $$"""{"from_state": true, "custom_monsters": [{{Block}}], "iterations": 100, "seed": 2}"""));

        Assert.EndsWith(
            "from_state resumes the fight as it stands, so custom_monsters cannot add to it; leave custom_monsters out, or simulate without from_state.",
            text, StringComparison.Ordinal);
    }
}
