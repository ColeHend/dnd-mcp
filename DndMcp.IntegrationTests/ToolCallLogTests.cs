using DndMcp.Hosting;
using DndMcp.IntegrationTests.Infrastructure;
using Microsoft.Extensions.Logging;
using Xunit;

namespace DndMcp.IntegrationTests;

/// <summary>
/// Invariant: every tool call logs one Information line naming the argument keys the model sent, and never a value
/// (simulator plan 1.11).
///
/// <para>
/// The SDK logs a call's tool name and outcome, not what was sent, so a user's log of a simulation that "did not work"
/// could not show whether the model had sent a party at all (Stage 0 of the simulator plan). The values stay out because
/// they carry the campaign, secrets included, and a log ends up pasted into bug reports. That the line goes to stderr,
/// never stdout, is StdoutPurityTests' to prove against the built binary; here the in-memory server's log is read.
/// </para>
/// </summary>
public sealed class ToolCallLogTests : IClassFixture<McpServerHarness>
{
    private readonly McpServerHarness _server;

    public ToolCallLogTests(McpServerHarness server)
    {
        _server = server;
    }

    [Fact]
    public async Task CallTool_Success_LogsTheArgumentKeysNeverTheValues()
    {
        _server.SuccessText(await _server.CallToolJsonAsync("rules_search", """{"query":"zqx-secret-of-the-old-king","limit":1}"""));

        Assert.Contains(ToolCallLines(), l => l == "Tool call \"rules_search\" argument keys: query, limit");
        Assert.DoesNotContain(_server.ServerLog.Entries, e => e.Message.Contains("zqx-secret", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CallTool_TheGuardRefuses_IsLoggedToo()
    {
        // A refused call is the one whose keys matter most: they show the misspelt field.
        _server.ErrorText(await _server.CallToolJsonAsync("dice_roll", """{"exprssion":"1d6"}"""));

        Assert.Contains(ToolCallLines(), l => l == "Tool call \"dice_roll\" argument keys: exprssion");
    }

    [Fact]
    public async Task CallTool_KeyWithALineBreak_CannotForgeALogLine()
    {
        // A key is the model's text: its control characters are replaced, so one key is one line, in every entry the call
        // writes (host.5: the SDK's own entry for the refusal split the key across two lines, before refusals stopped
        // being logged).
        var text = _server.ErrorText(await _server.CallToolJsonAsync("dice_roll", """{"expression":"1d6","a\nfake: line":1}"""));

        Assert.Contains(ToolCallLines(), l => l == "Tool call \"dice_roll\" argument keys: expression, a?fake: line");
        Assert.DoesNotContain(_server.ServerLog.Entries, e => EntryText(e).Split('\n').Any(l => l.StartsWith("fake: line", StringComparison.Ordinal)));

        // The refusal the model gets writes the newline as its escape, so it is one line there too.
        Assert.Contains("unknown argument 'a\\nfake: line'", text, StringComparison.Ordinal);
    }

    [Theory]
    // The guard's refusal quotes the value sent (up to 40 characters).
    [InlineData("balance_simulate", """{"party":"SECRETVALUE_zx81qq the traitor is Bob","enemies":[{"monster":"ogre"}]}""", "SECRETVALUE_zx81qq")]
    // A tool's own refusal (a DndInputException) quotes the name it could not find.
    [InlineData("balance_simulate", """{"party":[{"archetype":"fighter","level":5}],"enemies":[{"monster":"Zqxsecretbeast"}]}""", "Zqxsecretbeast")]
    public async Task CallTool_Refused_TheRefusalIsTheResultAndNeverReachesTheLog(string tool, string argumentsJson, string secret)
    {
        // Stage 1 review F-H4: the SDK logged every refusal at Error as an unhandled exception, its text and stack included,
        // and a refusal quotes what the model sent and, since Stage 1, lists the campaign's character handles. A refusal is
        // the tool working as meant: it comes back as the error result with the same text and is not logged.
        var text = _server.ErrorText(await _server.CallToolJsonAsync(tool, argumentsJson));

        Assert.StartsWith($"An error occurred invoking '{tool}': ", text, StringComparison.Ordinal);
        Assert.Contains(secret, text, StringComparison.Ordinal);
        Assert.DoesNotContain(_server.ServerLog.Entries, e => EntryText(e).Contains(secret, StringComparison.Ordinal));
        Assert.DoesNotContain(_server.ServerLog.Entries, e => e.Level >= LogLevel.Error && e.Message.Contains($"\"{tool}\" threw", StringComparison.Ordinal));
    }

    [Theory]
    // U+2028 and U+2029 are not control characters, but a viewer may break a line at them as at a newline.
    [InlineData("\u2028")]
    [InlineData("\u2029")]
    public async Task CallTool_KeyWithAUnicodeLineSeparator_CannotForgeALogLine(string separator)
    {
        _server.ErrorText(await _server.CallToolJsonAsync("dice_roll", $$"""{"expression":"1d6","a{{separator}}fake: line":1}"""));

        Assert.Contains(ToolCallLines(), l => l == "Tool call \"dice_roll\" argument keys: expression, a?fake: line");
    }

    [Fact]
    public async Task CallTool_LongKey_IsCutToFortyCharacters()
    {
        // A pasted page sent as a key must not come back whole in the log.
        var key = new string('k', 50);

        _server.ErrorText(await _server.CallToolJsonAsync("dice_roll", $$"""{"expression":"1d6","{{key}}":1}"""));

        Assert.Contains(ToolCallLines(), l => l == "Tool call \"dice_roll\" argument keys: expression, " + new string('k', 40) + "…");
    }

    [Fact]
    public async Task CallTool_MoreThanThirtyKeys_ShowsThirtyThenACount()
    {
        var keys = Enumerable.Range(1, 31).Select(i => $"k{i}").ToList();

        _server.ErrorText(await _server.CallToolJsonAsync("dice_roll", "{" + string.Join(",", keys.Select(k => $"\"{k}\":1")) + "}"));

        Assert.Contains(ToolCallLines(), l => l == "Tool call \"dice_roll\" argument keys: " + string.Join(", ", keys.Take(30)) + ", and 1 more");
    }

    [Fact]
    public async Task CallTool_NoArguments_SaysNone()
    {
        _server.ErrorText(await _server.CallToolJsonAsync("campaign_get", "{}"));

        Assert.Contains(ToolCallLines(), l => l == "Tool call \"campaign_get\" argument keys: (none)");
    }

    private static string EntryText(CapturedLogEntry entry) => entry.Message + "\n" + entry.Exception;

    private List<string> ToolCallLines() =>
        _server.ServerLog.Entries
            .Where(e => e.Category == ToolCallLog.Category && e.Level == LogLevel.Information)
            .Select(e => e.Message)
            .ToList();
}
