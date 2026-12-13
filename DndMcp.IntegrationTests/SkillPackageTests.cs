using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace DndMcp.IntegrationTests;

/// <summary>
/// Invariant: the Claude skill shipped beside the server (<c>skill/dnd-mcp</c>) names only tools the server has, names
/// every tool the server has, and is laid out the way the user's other uploaded skills are.
///
/// <para>
/// The skill is prose a model follows, so a renamed or removed tool breaks it silently: the model calls a tool that is
/// not there, or never learns that a new one exists. The server's handshake text is pinned by
/// <see cref="ServerSurfaceTests"/> for the same reason, and Phase 8 adds a tool. These tests read the files only; they
/// start no server and share <see cref="ServerSurfaceTests.ExpectedToolNames"/>, so adding a tool in one place fails
/// here until the skill says what it is for.
/// </para>
/// <para>
/// What this cannot check: that an action name (<c>campaign_history undo</c>) or an argument still exists, or that the
/// advice is still right. The skill says so itself ("trust the tool's own description"); a human re-reads it when a
/// tool's actions change.
/// </para>
/// </summary>
public sealed partial class SkillPackageTests
{
    private const string SkillName = "dnd-mcp";

    public static TheoryData<string> ToolNames => new(ServerSurfaceTests.ExpectedToolNames);

    // A word shaped like one of this server's tool names: snake_case starting with a tool family. `campaign` and `combat`
    // alone are also tool names, but they appear in ordinary prose, so only the underscore forms are matched here.
    [GeneratedRegex(@"(?<![A-Za-z0-9_:/])(?:rules|dice|balance|campaign|encounter)_[a-z]+(?:_[a-z]+)*(?![A-Za-z0-9_])")]
    private static partial Regex ToolLikeWordRegex();

    [Fact]
    public void PluginManifest_IsValidJsonWithTheSkillsNameAndADescription()
    {
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(PluginRoot(), ".claude-plugin", "plugin.json")));

        Assert.Equal(SkillName, manifest.RootElement.GetProperty("name").GetString());
        Assert.False(string.IsNullOrWhiteSpace(manifest.RootElement.GetProperty("description").GetString()));
    }

    [Fact]
    public void SkillMd_Frontmatter_NamesTheSkillAndHasADescription()
    {
        var text = File.ReadAllText(SkillMdPath());
        var frontmatter = Regex.Match(text, @"\A---\r?\n(?<body>.*?)\r?\n---\r?\n", RegexOptions.Singleline);

        Assert.True(frontmatter.Success, "SKILL.md must open with a --- frontmatter block.");
        Assert.Matches(new Regex($@"^name: {SkillName}\s*$", RegexOptions.Multiline), frontmatter.Groups["body"].Value);
        Assert.Matches(new Regex(@"^description: ", RegexOptions.Multiline), frontmatter.Groups["body"].Value);
    }

    [Fact]
    public void SkillMd_Length_StaysUnderTheFiveHundredLinesASkillShouldKeep()
    {
        Assert.True(File.ReadLines(SkillMdPath()).Count() < 500, "SKILL.md is loaded whole whenever the skill triggers; move detail into references/.");
    }

    [Fact]
    public void References_EveryFile_IsLinkedFromSkillMdAndEveryLinkExists()
    {
        var skillMd = File.ReadAllText(SkillMdPath());
        var referencesDirectory = Path.Combine(SkillDirectory(), "references");
        var onDisk = Directory.GetFiles(referencesDirectory, "*.md").Select(f => Path.GetFileName(f)!).OrderBy(n => n, StringComparer.Ordinal).ToList();
        var linked = Regex.Matches(skillMd, @"references/([A-Za-z0-9_.-]+\.md)").Select(m => m.Groups[1].Value)
            .Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal).ToList();

        Assert.NotEmpty(onDisk);
        Assert.Equal(onDisk, linked);
    }

    [Fact]
    public void References_EveryFile_StaysUnderThreeHundredLines()
    {
        foreach (var file in Directory.GetFiles(Path.Combine(SkillDirectory(), "references"), "*.md"))
        {
            Assert.True(File.ReadLines(file).Count() <= 300, $"{Path.GetFileName(file)} is over 300 lines: split it, or give it a contents list and raise this limit on purpose.");
        }
    }

    [Theory]
    [MemberData(nameof(ToolNames))]
    public void SkillMd_EveryTool_IsNamedInBackticks(string name)
    {
        // SKILL.md, not a reference: it is the part always loaded when the skill triggers, and a tool it never names is
        // found only if the model happens to open the right reference.
        Assert.Matches(new Regex($"`{Regex.Escape(name)}[` ]"), File.ReadAllText(SkillMdPath()));
    }

    [Fact]
    public void SkillFiles_EveryToolShapedWord_IsARealTool()
    {
        var real = ServerSurfaceTests.ExpectedToolNames.ToHashSet(StringComparer.Ordinal);
        var unknown = new SortedSet<string>(StringComparer.Ordinal);

        foreach (var file in AllSkillFiles())
        {
            foreach (Match match in ToolLikeWordRegex().Matches(File.ReadAllText(file)))
            {
                if (!real.Contains(match.Value))
                {
                    unknown.Add($"{match.Value} ({Path.GetFileName(file)})");
                }
            }
        }

        Assert.Empty(unknown);
    }

    [Fact]
    public void SkillFiles_DoNotPromiseThePhase8ToolsTheServerDoesNotHave()
    {
        // bootstrap_from_skill is Phase 8's migration prompt, which this server does not have yet; since 0.7.1 the
        // handshake no longer mentions later builds at all. The skill must not tell a model to call something that is
        // not there yet; it may say a job is manual in this version.
        foreach (var file in AllSkillFiles())
        {
            Assert.DoesNotContain("bootstrap_from_skill", File.ReadAllText(file), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void SkillMd_VersionStamp_NamesTheServersVersion()
    {
        // The skill describes one server version's arguments, so a release must make someone re-read it: bumping
        // ServerSurfaceTests.ExpectedVersion fails here until the stamp names the new version. The revision date is how
        // the user tells which copy a client loaded (claude.ai's synced copy, Desktop agent mode's, a hand copy); a
        // letter after it tells apart two revisions made the same day.
        var stamp = Regex.Match(
            Unwrapped(File.ReadAllText(SkillMdPath())),
            @"Written for dnd-mcp (?<version>\d+\.\d+\.\d+) \(skill revision \d{4}-\d{2}-\d{2}[a-z]?\)");

        Assert.True(stamp.Success, "SKILL.md must say which server version and skill revision it was written for.");
        Assert.Equal(ServerSurfaceTests.ExpectedVersion, stamp.Groups["version"].Value);
    }

    [Fact]
    public void SkillFiles_SayASimulationNeedsNoCampaign()
    {
        // With no campaign, a character entry or a campaign_character call is refused with "There are no campaigns yet" and
        // a campaign create call. In Claude Desktop a model asked to simulate the user's party looked for it with
        // campaign_character, met that refusal, and told the user the simulator did not work, while archetype entries (a
        // class and a level each) needed nothing more. Both places a model reads before simulating keep the line.
        Assert.Contains("need no campaign", Unwrapped(File.ReadAllText(SkillMdPath())), StringComparison.Ordinal);
        Assert.Contains(
            "No campaign is needed",
            Unwrapped(File.ReadAllText(Path.Combine(SkillDirectory(), "references", "balance-and-encounters.md"))),
            StringComparison.Ordinal);
    }

    [Fact]
    public void SkillMd_ConsidersBlockedToolsBeforeAMissingServer()
    {
        // Claude Desktop has an allow or block setting per tool (presumably stored in the user's claude.ai account). On
        // the user's machine the 15 tools that predate 0.7.0 were blocked and the two it added (campaign_character,
        // combat) arrived allowed, so a chat asked for a simulation had no balance_simulate. With the old rule ("missing
        // if no balance_simulate, rules_get or campaign") it called the server missing and sent the user to the install
        // steps. No tools at all can mean every tool is blocked, and a partial set most likely means blocked tools; the
        // fix for both is the client's tool settings.
        var skill = Unwrapped(File.ReadAllText(SkillMdPath()));
        Assert.Contains("every one of its tools is blocked in the client's tool settings", skill, StringComparison.Ordinal);
        Assert.Contains("the rest are most likely blocked in the client's tool settings", skill, StringComparison.Ordinal);
    }

    // The skill is hard-wrapped prose: a phrase re-wrapped across two lines still says the same thing.
    private static string Unwrapped(string text) => Regex.Replace(text, @"\s+", " ");

    private static IEnumerable<string> AllSkillFiles() =>
        Directory.GetFiles(SkillDirectory(), "*.md", SearchOption.AllDirectories);

    private static string SkillMdPath() => Path.Combine(SkillDirectory(), "SKILL.md");

    private static string SkillDirectory() => Path.Combine(PluginRoot(), "skills", SkillName);

    // skill/dnd-mcp, found by walking up from the test output to the solution (the layout-proof way ServerSurfaceTests
    // finds DndMcp/.mcp/server.json).
    private static string PluginRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "DndMcp.sln")))
            {
                return Path.Combine(directory.FullName, "skill", SkillName);
            }
        }

        throw new FileNotFoundException($"No DndMcp.sln above {AppContext.BaseDirectory}, so skill/{SkillName} cannot be found.");
    }
}
