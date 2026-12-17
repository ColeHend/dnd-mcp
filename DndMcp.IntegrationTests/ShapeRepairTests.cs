using System.Text.RegularExpressions;
using DndMcp.Hosting;
using DndMcp.IntegrationTests.Infrastructure;
using ModelContextProtocol.Protocol;
using Xunit;

namespace DndMcp.IntegrationTests;

/// <summary>
/// Invariant: the shape repairs made before the argument guard (simulator plan 1.12, D2a) read a call only where it can
/// mean one thing, say so in a "Read as:" line after the result, success or refusal, and leave everything else to the
/// guard's refusal exactly as before.
///
/// <para>
/// Lane B's probes found models sending a list as a JSON string, one entry without its list, and "true" for true; each
/// cost a retry, and a model that met the refusal on its first call sometimes told the user the tool was broken. A
/// repair the model never hears of teaches it nothing, and one that guessed would change a call's meaning unseen: so
/// ambiguous input still refuses, a string field keeps its text however much it looks like JSON, and every repair is
/// reported. ArgumentBindingAgreementTests proves each repaired call binds to what the plain call binds to.
/// </para>
/// </summary>
public sealed class ShapeRepairTests : IClassFixture<TestOnlyToolsServer>
{
    private const string EchoShapePrefix = "An error occurred invoking 'echo_shape': Invalid arguments: ";

    private const string SimulatePrefix = "An error occurred invoking 'balance_simulate': ";

    private const string PartyReadAs = "Read as: argument 'party' was a JSON string; read it as the array it holds.";

    private readonly McpServerHarness _server;

    public ShapeRepairTests(TestOnlyToolsServer fixture)
    {
        _server = fixture.Harness;
    }

    [Theory]
    // A field typed as a string takes the text as sent: a name, a note or a query may hold a bracket or a brace.
    [InlineData("""{"shape":{"name":"[1, 2]"}}""", "name=[1, 2]; more=0")]
    [InlineData("""{"shape":{"name":"{\"a\":1}"}}""", "name={\"a\":1}; more=0")]
    [InlineData("""{"shape":{"name":"a","tags":["[\"x\"]"]}}""", "name=a; more=0")]
    public async Task CallTool_JsonLookingTextInAStringField_IsKeptAsText(string arguments, string bound)
    {
        var text = _server.SuccessText(await _server.CallToolJsonAsync("echo_shape", arguments));

        Assert.Equal(bound, text);
    }

    [Theory]
    // JSON of the wrong kind: a list where one object goes (which item?), as a string or as JSON.
    [InlineData("""{"shape":"[{\"name\":\"a\"}]"}""", "argument 'shape' should be object but was the string \"[{\"name\":\"a\"}]\"")]
    [InlineData("""{"shape":[{"name":"a"}]}""", "argument 'shape' should be object but was an array")]
    // A string that is not JSON, or is broken JSON.
    [InlineData("""{"shape":"a"}""", "argument 'shape' should be object but was the string \"a\"")]
    [InlineData("""{"shape":"{\"name\":\"a\""}""", "argument 'shape' should be object but was the string \"{\"name\":\"a\"\"")]
    [InlineData("""{"shape":{"name":"a"},"more":"b, c"}""", "argument 'more' should be array or null but was the string \"b, c\"")]
    // JSON that is neither a list nor an object, where a list goes.
    [InlineData("""{"shape":{"name":"a"},"more":"3"}""", "argument 'more' should be array or null but was the string \"3\"")]
    public async Task CallTool_AmbiguousShape_StillRefusesWithNoReadAsLine(string arguments, string problem)
    {
        var text = _server.ErrorText(await _server.CallToolJsonAsync("echo_shape", arguments));

        Assert.StartsWith(EchoShapePrefix + problem + ". echo_shape accepts:", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Read as:", text, StringComparison.Ordinal);
    }

    [Theory]
    // "yes" and "1" are not booleans: only "true" and "false", in any case, are read as one (B·O20).
    [InlineData("\"yes\"", "the string \"yes\"")]
    [InlineData("\"1\"", "the string \"1\"")]
    public async Task CallTool_BooleanWordOtherThanTrueOrFalse_StillRefuses(string value, string described)
    {
        var text = _server.ErrorText(await _server.CallToolJsonAsync(
            "balance_simulate", $$$"""{"party":[{"archetype":"fighter"}],"enemies":[{"monster":"ogre"}],"policies":{"finish_downed":{{{value}}}}}"""));

        Assert.Equal(SimulatePrefix + $"Invalid arguments: argument 'policies' field 'finish_downed' should be boolean but was {described}.", text);
    }

    [Fact]
    public async Task CallTool_GuardRefusalAfterARepair_QuotesTheCallAndSaysHowItWasRead()
    {
        // The refusal names the argument the model sent and the field inside it; the line after says the string was read
        // as the list it holds, so the model fixes the field and need not wonder whether the string form was the fault.
        var text = _server.ErrorText(await _server.CallToolJsonAsync(
            "balance_simulate", """{"party":"[{\"class\":\"fighter\",\"level\":5}]","enemies":[{"monster":"ogre"}]}"""));

        Assert.Equal(
            SimulatePrefix + "Invalid arguments: argument 'party' item 1 has unknown field 'class' (did you mean 'archetype'?).\n\n" + PartyReadAs,
            text);
    }

    [Fact]
    public async Task CallTool_ToolRefusalAfterARepair_EndsWithTheReadAsLine()
    {
        var text = _server.ErrorText(await _server.CallToolJsonAsync(
            "balance_simulate", """{"party":"[{\"archetype\":\"fighter\",\"level\":5}]"}"""));

        Assert.StartsWith(SimulatePrefix + "give party and enemies, or encounter", text, StringComparison.Ordinal);
        Assert.EndsWith("\n\n" + PartyReadAs, text, StringComparison.Ordinal);
        Assert.DoesNotContain("\n\n\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CallTool_JsonStringHoldingOneObjectWhereAListGoes_GetsBothRepairsInOneLine()
    {
        // Two repairs of one input are one line (contract 3.1: each repaired input prints exactly one).
        var text = _server.SuccessText(await _server.CallToolJsonAsync("echo_shape", """{"shape":{"name":"a"},"more":"{\"name\":\"b\"}"}"""));

        Assert.Equal(
            "name=a; more=1\n\n" +
            "Read as: argument 'more' was a JSON string holding one object; read it as a list of that one object.",
            text);
    }

    [Fact]
    public async Task CallTool_DuplicateKeyInsideAnEntry_BindsAsBeforeWithNoReadAsLine()
    {
        // The guard and the binder accept a key sent twice (the last value wins), but JsonObject, which the repairs walk,
        // throws on one. A repair must never fail a call: this one came back as the SDK's generic error with no message,
        // on every tool (the Stage 1 check's dup probes). The argument is left as sent, and binds as the plain call does.
        const string Rest = ""","enemies":[{"monster":"ogre"}],"iterations":200,"seed":1}""";
        var plain = _server.SuccessText(await _server.CallToolJsonAsync("balance_simulate", """{"party":[{"archetype":"fighter","level":6}]""" + Rest));

        var text = _server.SuccessText(await _server.CallToolJsonAsync(
            "balance_simulate", """{"party":[{"archetype":"fighter","level":5,"level":6}]""" + Rest));

        Assert.Equal(plain, text);
    }

    [Fact]
    public async Task CallTool_DuplicateKeyInAJsonStringParty_IsTheGuardsRefusalWithNoReadAsLine()
    {
        // The string cannot be read as the list it holds, so it is left a string and refused exactly as before the repairs.
        var text = _server.ErrorText(await _server.CallToolJsonAsync(
            "balance_simulate", """{"party":"[{\"archetype\":\"fighter\",\"level\":5,\"level\":6}]","enemies":[{"monster":"ogre"}]}"""));

        Assert.StartsWith(SimulatePrefix + "Invalid arguments: argument 'party' should be array", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Read as:", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CallTool_DuplicateKeyInOneArgument_StillRepairsTheOthers()
    {
        var text = _server.SuccessText(await _server.CallToolJsonAsync(
            "echo_shape", """{"shape":{"name":"a","name":"z"},"more":"[{\"name\":\"b\"}]"}"""));

        Assert.Equal("name=z; more=1\n\nRead as: argument 'more' was a JSON string; read it as the array it holds.", text);
    }

    [Fact]
    public async Task CallTool_ManyRepairs_ShowsFiveLinesThenACount()
    {
        // A long list of stringified items must not bury the result: five lines, then how many more.
        var items = string.Join(",", Enumerable.Range(1, 7).Select(i => $$"""{"name":"b{{i}}","tags":"[\"t\"]"}"""));

        var text = _server.SuccessText(await _server.CallToolJsonAsync("echo_shape", $$"""{"shape":{"name":"a"},"more":[{{items}}]}"""));

        var lines = text.Split('\n');
        Assert.Equal("name=a; more=7", lines[0]);
        Assert.Equal(string.Empty, lines[1]);
        Assert.Equal(
            Enumerable.Range(1, 5).Select(i => $"Read as: argument 'more' item {i} field 'tags' was a JSON string; read it as the array it holds.")
                .Append("Read as: … and 2 more."),
            lines[2..]);
    }

    [Fact]
    public async Task CallTool_CallNeedingNoRepair_HasNoReadAsLine()
    {
        var text = _server.SuccessText(await _server.CallToolJsonAsync("echo_shape", """{"shape":{"name":"a"},"more":[{"name":"b"}]}"""));

        Assert.Equal("name=a; more=1", text);
    }

    [Fact]
    public async Task CallTool_BalanceSimulateFeaturesAsAStringOrOneObject_AreRepairedAndSaid()
    {
        // [CheckedField] (Stage 3, GUARD): the repair layer reads the spliced schema of a party item's features, so a list
        // sent as a JSON string, or one object where the list goes, is read as the list, with its Read as line, exactly as for
        // a typed field. The repaired call gives the plain call's result.
        const string Fighter = """{"name":"F","build":{"name":"F","level":5,"abilities":{"str":18},"attacks":[{"name":"Greatsword","count":2,"damage":"2d6","damage_type":"slashing","properties":["melee"]}]},"hp":44,"ac":18""";
        string Call(string features) => $$"""{"party":[{{Fighter}},"features":{{features}}}],"enemies":[{"monster":"Goblin"}],"iterations":100,"seed":5}""";
        const string One = """{"name":"X","modifiers":[{"kind":"to_hit","amount":1}]}""";

        var plain = _server.SuccessText(await _server.CallToolJsonAsync("balance_simulate", Call("[" + One + "]")));
        var asString = _server.SuccessText(await _server.CallToolJsonAsync("balance_simulate", Call(System.Text.Json.JsonSerializer.Serialize("[" + One + "]"))));
        var single = _server.SuccessText(await _server.CallToolJsonAsync("balance_simulate", Call(One)));

        Assert.Equal(plain + "\nRead as: argument 'party' item 1 field 'features' was a JSON string; read it as the array it holds.\n", asString);
        Assert.Equal(plain + "\nRead as: argument 'party' item 1 field 'features' was one object, not a list; read it as a list of that one object.\n", single);
    }

    [Fact]
    public void WithReadAs_AResultThatWouldPassItsCeilingWithTheLines_IsCutAtALineWithItsFenceClosed()
    {
        // Stage 1 review F-H1: the lines go after the tool's text and count against the tool's ceiling (contract 3.4). A
        // formatter that fits its ceiling by its own budgets leaves no room for them, so the filter cuts the text at a
        // line, closes the code block it was in, and says how much went; the lines themselves are kept whole.
        var body = "# Log\n\n```\n" + string.Join("\n", Enumerable.Range(1, 400).Select(i => $"line {i:000} " + new string('x', 50))) + "\n```\n";
        var result = new CallToolResult { Content = [new TextContentBlock { Text = body }] };

        var text = ((TextContentBlock)ToolArgumentGuard.WithReadAs(result, [PartyReadAs], ceiling: 10_000).Content[0]).Text;

        Assert.True(text.Length <= 10_000, $"{text.Length} characters.");
        Assert.Matches(@"x\n```\n\*\[Cut to make room for the Read as lines below: [\d,]+ more characters not shown\.\]\*\n\n" + Regex.Escape(PartyReadAs) + "\n$", text);
        Assert.Equal(0, text.Split('\n').Count(l => l.StartsWith("```", StringComparison.Ordinal)) % 2);
    }

    [Fact]
    public void WithReadAs_AResultWithinItsCeilingWithTheLines_IsUncut()
    {
        var result = new CallToolResult { Content = [new TextContentBlock { Text = "# Short\n" }] };

        var text = ((TextContentBlock)ToolArgumentGuard.WithReadAs(result, [PartyReadAs], ceiling: 10_000).Content[0]).Text;

        Assert.Equal("# Short\n\n" + PartyReadAs + "\n", text);
    }

    [Theory]
    // Stage 1 review F-H1: the backstop in WithReadAs fires only for a tool with a ceiling, and that ceiling is the one its
    // own formatter cuts to. A tool with none never has its result trimmed for the lines; a wrong one would cut valid
    // output (rules_get at the campaign tools' 24,000) or let the lines push a result past what the client shows.
    [InlineData("balance_simulate", 24_000)]
    [InlineData("rules_get", 32_000)]
    [InlineData("combat", 24_000)]
    [InlineData("campaign_get", 24_000)]
    [InlineData("campaign_write", 24_000)]
    [InlineData("dice_roll", null)]
    [InlineData("encounter_difficulty", null)]
    [InlineData("balance_dpr", null)]
    [InlineData("rules_search", null)]
    public void ResultCeiling_IsEachToolsOwnCeiling(string tool, int? ceiling)
    {
        Assert.Equal(ceiling, DndMcpServerRegistration.ResultCeiling(tool));
    }
}
