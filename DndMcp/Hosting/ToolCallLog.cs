using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DndMcp.Hosting;

/// <summary>
/// One Information line per tool call naming the argument keys the model sent, never their values (simulator plan 1.11):
/// <c>Tool call "balance_simulate" argument keys: party, enemies, iterations</c>.
///
/// <para>
/// <b>Why the keys.</b> The SDK already logs each call's tool name and outcome (<c>"balance_simulate" completed. IsError =
/// False.</c>) with the client on the line before, but not what was sent, so when Stage 0 of the simulator plan read a
/// user's log for a call that "did not work" it could not tell whether the model had sent a party at all. The keys say
/// which form the model tried (party and enemies, an encounter, a misspelt field) without the values.
/// </para>
/// <para>
/// <b>Why never the values.</b> They carry the user's campaign: secrets, notes, character names. The log is stderr, which
/// Claude Code keeps in files a user may paste into a bug report. A key is the model's text too, so each is cut to 40
/// characters with its control characters and line separators replaced (a key holding a newline must not forge a log line), and a call with
/// more than <see cref="MaxKeys"/> keys logs a count of the rest. stdout is the protocol stream: the console logger writes
/// every level to stderr (<c>DndMcpCli.AddServerLogging</c>), which StdoutPurityTests checks against the built binary.
/// </para>
/// <para>
/// <b>What else a call logs.</b> The SDK's own lines: the call's tool name and outcome, and, for a failure the server did
/// not expect (an exception no handler maps: a bug, an unreadable rules index, an unusable campaigns.db), that exception
/// with its stack. A refusal (the argument guard's, or a tool's <c>DndInputException</c>) is not such a failure: the call
/// filter returns it as the error result (<c>DndMcpServerRegistration.Refusal</c>), so its text, which quotes what the model
/// sent and may list the campaign's character handles and encounter names, never reaches the log (Stage 1 review F-H4;
/// ToolCallLogTests).
/// </para>
/// </summary>
internal static class ToolCallLog
{
    /// <summary>The logger category, so a user can filter these lines in or out.</summary>
    public const string Category = "DndMcp.ToolCalls";

    private const int MaxKeys = 30;

    private const int MaxKeyLength = 40;

    /// <summary>Logs the argument keys of one call of <paramref name="toolName"/>; nothing when no logger is registered.</summary>
    public static void ArgumentKeys(IServiceProvider? services, string toolName, IDictionary<string, JsonElement>? arguments)
    {
        var logger = services?.GetService<ILoggerFactory>()?.CreateLogger(Category);
        if (logger is null || !logger.IsEnabled(LogLevel.Information))
        {
            return;
        }

        logger.LogInformation("Tool call \"{Tool}\" argument keys: {Keys}", toolName, Keys(arguments));
    }

    /// <summary>"party, enemies, iterations", "(none)" for a call with no arguments, "…, and 4 more" past the cap.</summary>
    internal static string Keys(IDictionary<string, JsonElement>? arguments)
    {
        if (arguments is null || arguments.Count == 0)
        {
            return "(none)";
        }

        var keys = arguments.Keys.Take(MaxKeys).Select(Clean).ToList();
        if (arguments.Count > MaxKeys)
        {
            keys.Add($"and {(arguments.Count - MaxKeys).ToString(CultureInfo.InvariantCulture)} more");
        }

        return string.Join(", ", keys);
    }

    private static string Clean(string key)
    {
        var cut = key.Length <= MaxKeyLength ? key : key[..MaxKeyLength] + "…";
        return new string(cut.Select(c => char.IsControl(c) || IsLineBreak(c) ? '?' : c).ToArray());
    }

    // U+2028 and U+2029 are not control characters, but a log viewer may start a new line at them as at a newline.
    private static bool IsLineBreak(char c) =>
        CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;
}
