using System.Text.RegularExpressions;
using DndMcp.IntegrationTests.Infrastructure;
using Xunit;

namespace DndMcp.IntegrationTests;

/// <summary>
/// Invariant: <c>balance_simulate</c>'s per-creature targeting (Stage 3 item 3.5) and its idle-line trim reach the Domain
/// through the real client. The anti-magic encounter has only builds and archetypes, so the monster-behaviour line, which
/// is about stat-block monsters, is not in its text. <c>policies creatures</c> reads names as the encounter's entries,
/// prints one row per key, refuses what it cannot read in the Domain's words, and a per-entry <c>targeting</c> field is
/// pointed at it.
/// </summary>
public sealed class SimulateTargetingToolTests : IClassFixture<McpServerHarness>
{
    private const string Prefix = "An error occurred invoking 'balance_simulate': Invalid simulation: ";

    private const string UserMap = """{"creatures": {"Stone Bearer": "break_concentration", "Skirmisher": "spread"}}""";

    private readonly McpServerHarness _server;

    public SimulateTargetingToolTests(McpServerHarness server) => _server = server;

    private static string Call(string policies) =>
        SimulateAntimagicToolTests.EncounterCall.Replace("\"iterations\": 2000", $"\"policies\": {policies}, \"iterations\": 2000", StringComparison.Ordinal);

    private Task<string> Simulate(string call) => SimulateToolTests.SimulateAsync(_server, call);

    private async Task<string> Error(string call) => _server.ErrorText(await _server.CallToolJsonAsync("balance_simulate", call));

    private static string Headline(string text) => Regex.Match(text, @"\*\*The party wins [^\n]*").Value;

    private static double Wins(string text) => double.Parse(Regex.Match(text, @"\*\*The party wins ([0-9.]+)%").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public async Task CallTool_EncounterWithNoStatBlockMonster_LeavesTheMonsterBehaviourLineOut()
    {
        var text = await Simulate(SimulateAntimagicToolTests.EncounterCall);

        Assert.DoesNotContain("Monsters choose by expected damage", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CallTool_EncounterWithNoMap_PrintsTheBearersTraitRow_AndStaysUnderTheSizePin()
    {
        var text = await Simulate(SimulateAntimagicToolTests.EncounterCall);

        Assert.Contains("\n- Stone Bearer spread: concentrating enemies first (hits_end_concentration), then at random\n", text, StringComparison.Ordinal);
        Assert.True(text.Length < 8_000, $"{text.Length} characters");
    }

    [Fact]
    public async Task CallTool_TheUsersMap_PrintsBothRows_AndChangesNoNumber()
    {
        var plain = await Simulate(SimulateAntimagicToolTests.EncounterCall);
        var mapped = await Simulate(Call(UserMap));

        Assert.Contains("\n- Stone Bearer break_concentration: concentrating enemies first, then at random\n", mapped, StringComparison.Ordinal);
        Assert.Contains("\n- Skirmisher spread: a reachable enemy at random for each turn\n", mapped, StringComparison.Ordinal);
        Assert.Equal(Headline(plain), Headline(mapped));
        // Both of the user's asks in one result (wave A merge): who targets how, and what the Set Stone's burst cost the
        // party each time it went off (lane BURST's group, which this lane's clone could not see).
        Assert.Matches(@"Set Stone's burst, each time: \d+\.\d of the party caught, \d+\.\d HP removed in all, \d\.\d\d dropped to 0 HP", mapped);
        Assert.True(mapped.Length < 8_000, $"{mapped.Length} characters");
    }

    [Fact]
    public async Task CallTool_SkirmishersOnFocusFire_LandBetweenTheNoMapRunAndTheFocusFireSensitivity()
    {
        var plain = await Simulate(SimulateAntimagicToolTests.EncounterCall);
        var keyed = await Simulate(Call("""{"creatures": {"Skirmisher": "focus_fire"}}"""));
        var sensitivity = double.Parse(
            Regex.Match(plain, @"With enemies on focus fire \(the same fights\): the party wins ([0-9.]+)%").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);

        Assert.True(Wins(keyed) < Wins(plain), $"{Wins(keyed)} vs {Wins(plain)}");
        Assert.True(Wins(keyed) > sensitivity, $"{Wins(keyed)} vs {sensitivity}");
        Assert.True(keyed.Length < 8_000, $"{keyed.Length} characters");
    }

    [Theory]
    [InlineData("""{"creatures": {"Stone Bearr": "spread"}}""", "policies creatures \"Stone Bearr\" matches no entry; entries are \"Stone Bearer\", \"Skirmisher\", \"Barbarian\" … (did you mean \"Stone Bearer\"?).")]
    [InlineData("""{"creatures": {"Stone Bearer": "concentration"}}""", "policies creatures \"Stone Bearer\": \"concentration\" is not a targeting policy (did you mean break_concentration?); give focus_fire, spread, threat, healer_first or break_concentration.")]
    [InlineData("""{"creatures": {"Skirmisher": 3}}""", "policies creatures \"Skirmisher\": give the policy as a string, e.g. \"spread\".")]
    [InlineData("""{"creatures": {"Skirmisher": "spread", "skirmisher": "threat"}}""", "policies creatures \"skirmisher\" names the same creatures as \"Skirmisher\"; give each once.")]
    [InlineData("""{"creatures": ["Stone Bearer"]}""", "policies creatures must be an object of entry names to targeting policies, e.g. {\"Stone Bearer\": \"focus_fire\"}.")]
    [InlineData("""{"party": "focus"}""", "policies party \"focus\" is not a targeting policy (did you mean focus_fire?); give focus_fire, spread, threat, healer_first or break_concentration.")]
    public async Task CallTool_AMapRefusal_ComesBackInTheDomainsWords(string policies, string message)
    {
        Assert.Contains(Prefix + message, await Error(Call(policies)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CallTool_AMapSentAsAString_IsReadWithANote()
    {
        var text = await Simulate(Call("""{"creatures": "{\"Stone Bearer\": \"threat\"}"}"""));

        Assert.Contains("Read as: policies creatures was a JSON string; read it as the object it holds.", text, StringComparison.Ordinal);
        Assert.Contains("\n- Stone Bearer threat: ", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"party": [{"archetype": "fighter", "level": 5}], "enemies": [{"name": "Stone Bearer", "monster": "ogre", "targeting": "break_concentration"}]}""",
        "has unknown field 'targeting' (per-creature targeting goes in policies: {\"creatures\": {\"Stone Bearer\": \"break_concentration\"}})")]
    [InlineData("""{"party": [{"archetype": "fighter", "level": 5}], "enemies": [{"monster": "2014/monster/ogre", "targeting": "sideways"}]}""",
        "has unknown field 'targeting' (per-creature targeting goes in policies: {\"creatures\": {\"Ogre\": \"focus_fire\"}})")]
    [InlineData("""{"party": [{"archetype": "fighter", "level": 5}], "enemies": [{"name": "Kobold's Écu", "monster": "ogre", "targeting": "threat"}]}""",
        "has unknown field 'targeting' (per-creature targeting goes in policies: {\"creatures\": {\"Kobold's Écu\": \"threat\"}})")]
    public async Task CallTool_APerEntryTargetingField_GetsAPointerToPolicies(string call, string hint)
    {
        Assert.Contains(hint, await Error(call), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CallTool_APerEntryTargetingField_IsNotRepeatedInTheUnknownFieldList()
    {
        var text = await Error("""{"party": [{"archetype": "fighter", "level": 5}], "enemies": [{"monster": "Ogre", "targeting": "threat", "bogus": 1}]}""");

        Assert.Contains("{\"creatures\": {\"Ogre\": \"threat\"}})", text, StringComparison.Ordinal);
        Assert.Contains("unknown field 'bogus' (fields:", text, StringComparison.Ordinal);
        Assert.DoesNotContain("'targeting', 'bogus'", text, StringComparison.Ordinal);
    }
}

/// <summary>
/// Invariant: with <c>encounter</c> and <c>from_state</c>, the map's names match the stored fight's entries.
/// </summary>
public sealed class SimulateTargetingEncounterTests : IAsyncLifetime
{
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
    public async Task Encounter_TheMapsNamesMatchTheStoredFightsEntries()
    {
        var text = await SimulateToolTests.SimulateAsync(_server, """{"encounter": "current", "policies": {"creatures": {"stone bearer": "threat"}}, "iterations": 100, "seed": 2}""");

        Assert.Contains("\n- Stone Bearer threat: ", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FromState_AcceptsTheMap()
    {
        var text = await SimulateToolTests.SimulateAsync(_server, """{"from_state": true, "policies": {"creatures": {"Stone Bearer": "threat"}}, "iterations": 100, "seed": 2}""");

        Assert.Contains("\n- Stone Bearer threat: ", text, StringComparison.Ordinal);
    }
}
