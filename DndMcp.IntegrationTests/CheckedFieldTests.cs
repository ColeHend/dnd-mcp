using DndMcp.IntegrationTests.Infrastructure;
using Xunit;

namespace DndMcp.IntegrationTests;

/// <summary>
/// Invariant (Stage 3, lane GUARD): a field published untyped inside <c>party</c> items (<c>features</c>, marked
/// <c>[CheckedField]</c>) is checked, suggested for and repaired as a typed field would be, on <c>party</c> and on
/// <c>enemies</c> (which has <c>party</c>'s shape); the refusals of three paths carry the fix (G3 inside
/// <c>custom_monsters</c>, G4 a feature given by name, G5 a stat block in <c>monster</c>); and no other path changes.
/// The host ignores <c>features</c> until the archetype lane merges, so a well-formed one only has to be accepted.
/// </summary>
public sealed class CheckedFieldTests : IClassFixture<McpServerHarness>
{
    private readonly McpServerHarness _server;

    public CheckedFieldTests(McpServerHarness server)
    {
        _server = server;
    }

    private const string Fighter = """{"name":"F","build":{"name":"F","level":5,"abilities":{"str":18},"attacks":[{"name":"Greatsword","count":2,"damage":"2d6","damage_type":"slashing","properties":["melee"]}]},"hp":44,"ac":18""";

    private static string OnParty(string features) => $$"""{"party":[{{Fighter}},"features":{{features}}}],"enemies":[{"monster":"Goblin"}],"iterations":50,"seed":3}""";

    private static string OnEnemies(string features) =>
        $$"""{"party":[{{Fighter}}}],"enemies":[{"archetype":"fighter","level":3,"features":{{features}}}],"iterations":50,"seed":3}""";

    private async Task<string> Error(string json) => _server.ErrorText(await _server.CallToolJsonAsync("balance_simulate", json));

    private async Task<string> Success(string json) => _server.SuccessText(await _server.CallToolJsonAsync("balance_simulate", json));

    private const string Good = """[{"name":"Great Weapon Master","attacks":[],"modifiers":[{"kind":"to_hit","amount":1},{"kind":"extra_damage","name":"Rider","dice":"1d4","type":"slashing"}]}]""";

    [Fact]
    public async Task CallTool_WellFormedFeatures_AreAcceptedOnPartyAndEnemies()
    {
        Assert.Contains("fights", await Success(OnParty(Good)), StringComparison.Ordinal);
        Assert.Contains("fights", await Success(OnEnemies(Good)), StringComparison.Ordinal);
        // Empty and null mean no features.
        Assert.Contains("fights", await Success(OnParty("[]")), StringComparison.Ordinal);
        Assert.Contains("fights", await Success(OnParty("null")), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, "argument 'party' item 1 field 'features' item 1 field 'modifiers' item 2 has unknown field 'atack' (did you mean 'attacks' or 'attack'?)")]
    [InlineData(false, "argument 'enemies' item 1 field 'features' item 1 field 'modifiers' item 2 has unknown field 'atack' (did you mean 'attacks' or 'attack'?)")]
    public async Task CallTool_MisspeltFieldInsideAFeature_NamesItsPathAndTheSuggestion(bool party, string problem)
    {
        // The modifier's own fields come from the feature type's schema (FeatureSpec, as compare's feature): "attack" is one.
        const string Feature = """[{"name":"X","modifiers":[{"kind":"to_hit","amount":1},{"kind":"damage","atack":"1d4"}]}]""";

        var text = await Error(party ? OnParty(Feature) : OnEnemies(Feature));

        Assert.True(text.Contains(problem, StringComparison.Ordinal), text);
    }

    [Fact]
    public async Task CallTool_MisspeltFeatureField_IsRefusedWithItsSuggestion()
    {
        var text = await Error(OnParty("""[{"nam":"X"}]"""));

        Assert.Contains("argument 'party' item 1 field 'features' item 1 has unknown field 'nam' (did you mean 'name'?)", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("5", "argument 'party' item 1 field 'features' should be array but was the number 5")]
    [InlineData("""[{"name":"X","modifiers":3}]""", "argument 'party' item 1 field 'features' item 1 field 'modifiers' should be array but was the number 3")]
    public async Task CallTool_WrongTypeInsideFeatures_NamesThePath(string features, string problem)
    {
        var text = await Error(OnParty(features));

        Assert.True(text.Contains(problem, StringComparison.Ordinal), text);
    }

    [Fact]
    public async Task CallTool_AFeatureAsAJsonStringAndASingleObject_AreReadAndSaid()
    {
        var plain = await Success(OnParty(Good));

        var asString = await Success(OnParty("\"" + Good.Replace("\"", "\\\"") + "\""));
        var single = await Success(OnParty("""{"name":"Great Weapon Master","attacks":[],"modifiers":[{"kind":"to_hit","amount":1},{"kind":"extra_damage","name":"Rider","dice":"1d4","type":"slashing"}]}"""));

        Assert.Contains("Read as: argument 'party' item 1 field 'features' was a JSON string; read it as the array it holds.", asString, StringComparison.Ordinal);
        Assert.Contains("Read as: argument 'party' item 1 field 'features' was one object, not a list; read it as a list of that one object.", single, StringComparison.Ordinal);
        Assert.Equal(plain, asString[..plain.Length]);
        Assert.Equal(plain, single[..plain.Length]);
    }

    [Theory]
    [InlineData(true, "argument 'party' item 1 field 'features' item 1 is the name \"Great Weapon Master\"; the simulator has no feat or subclass catalogue, so write the feature out: {\"name\": \"Great Weapon Master\", \"attacks\": [...], \"modifiers\": [...]} (each as balance_compare's feature), or leave it out and say it was not modelled.")]
    [InlineData(false, "argument 'enemies' item 1 field 'features' item 1 is the name \"Great Weapon Master\"; the simulator has no feat or subclass catalogue, so write the feature out: {\"name\": \"Great Weapon Master\", \"attacks\": [...], \"modifiers\": [...]} (each as balance_compare's feature), or leave it out and say it was not modelled.")]
    public async Task CallTool_AFeatureGivenByName_IsRefusedWithTheFix(bool party, string problem)
    {
        var features = "[\"Great Weapon Master\"]";

        var text = await Error(party ? OnParty(features) : OnEnemies(features));

        Assert.True(text.Contains(problem, StringComparison.Ordinal), text);
        Assert.EndsWith(problem, text.TrimEnd(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CallTool_TwoFeaturesGivenByName_ReadAsTwoSeparateProblems()
    {
        var text = await Error(OnParty("""["A","B"]"""));

        Assert.DoesNotContain("modelled..", text, StringComparison.Ordinal);
        Assert.Contains("not modelled; argument 'party' item 1 field 'features' item 2 is the name \"B\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CallTool_FeaturesAsABareName_GetsTheNameRefusalAtTheField()
    {
        // A model sends the name as the whole value more often than as a list item (review GU3).
        var text = await Error(OnParty("\"Great Weapon Master\""));

        Assert.Contains("argument 'party' item 1 field 'features' is the name \"Great Weapon Master\"; the simulator has no feat or subclass catalogue", text, StringComparison.Ordinal);
        Assert.Contains("argument 'enemies' item 1 field 'features' is the name \"Great Weapon Master\"", await Error(OnEnemies("\"Great Weapon Master\"")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CallTool_WrongTypeOutsideCustomMonsters_GetsNoExample()
    {
        // "saves" has an example in G3's table, but the example belongs to custom_monsters only (review GU2).
        var text = await Error($$"""{"party":[{{Fighter}},"saves":"dex 5"}],"enemies":[{"monster":"Goblin"}]}""");

        Assert.Contains("argument 'party' item 1 field 'saves' should be", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Give it as", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, "party")]
    [InlineData(false, "enemies")]
    public async Task CallTool_AStatBlockInMonster_IsRefusedWithTheFix(bool named, string side)
    {
        var block = named ? """{"name":"Mud Drake","hp":60}""" : """{"hp":60}""";
        var name = named ? "Mud Drake" : "Homebrew Monster";
        var json = side == "party"
            ? $$"""{"party":[{"monster":{{block}}}],"enemies":[{"monster":"Goblin"}]}"""
            : $$"""{"party":[{{Fighter}}}],"enemies":[{"monster":{{block}}}]}""";

        var text = await Error(json);

        Assert.Contains($"argument '{side}' item 1 field 'monster' is a stat block: give it in custom_monsters and name it here, e.g. \"custom_monsters\": [{{\"name\": \"{name}\", ...}}] with {{\"monster\": \"{name}\"}}.", text, StringComparison.Ordinal);
        Assert.EndsWith($"with {{\"monster\": \"{name}\"}}.", text.TrimEnd(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"name":"A","hp":30,"actions":[{"name":"Claw","save":"dex 16"}]}""", "argument 'custom_monsters' item 1 (A) field 'actions' item 1 field 'save' should be object but was the string \"dex 16\". Give it as \"save\": {\"ability\": \"dex\", \"dc\": 15, \"on_success\": \"half\"}.")]
    [InlineData("""{"name":"A","hp":30,"multiattack":"two claws"}""", "argument 'custom_monsters' item 1 (A) field 'multiattack' should be array but was the string \"two claws\". Give it as \"multiattack\": [{\"Claw\": 3}].")]
    [InlineData("""{"name":"A","hp":30,"legendary_actions":[{"name":"Claw"}]}""", "argument 'custom_monsters' item 1 (A) field 'legendary_actions' should be integer but was an array. Give it as \"legendary_actions\": 3 (uses a round; each legendary action goes in actions with legendary_cost).")]
    public async Task CallTool_WrongTypeInsideCustomMonsters_CarriesTheFieldsExample(string block, string problem)
    {
        var text = await Error($$"""{"party":[{{Fighter}}}],"enemies":[{"monster":"Goblin"}],"custom_monsters":[{{block}}]}""");

        Assert.True(text.Contains(problem, StringComparison.Ordinal), text);
    }

    [Fact]
    public async Task CallTool_WrongTypeInCustomMonstersInAFieldWithNoExample_KeepsTheBareMessage()
    {
        var text = await Error($$"""{"party":[{{Fighter}}}],"enemies":[{"monster":"Goblin"}],"custom_monsters":[{"name":"A","hp":"many"}]}""");

        Assert.Contains("argument 'custom_monsters' item 1 (A) field 'hp' should be integer but was the string \"many\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Give it as", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CallTool_WrongTypeInAntimagic_IsUnchanged()
    {
        var text = await Error($$$"""{"party":[{{{Fighter}}}}],"enemies":[{"monster":"Goblin"}],"antimagic":{"caster_policy":3}}""");

        Assert.Contains("argument 'antimagic'", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Give it as", text, StringComparison.Ordinal);
    }
}
