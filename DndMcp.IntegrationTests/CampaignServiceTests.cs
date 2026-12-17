using DndMcp.Cli;
using DndMcp.Domain.Core;
using DndMcp.Hosting;
using DndMcp.Repository.Campaign;
using DndMcp.Tools;
using DndMcp.Repository;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DndMcp.IntegrationTests;

/// <summary>
/// Invariant: the host's campaign handle opens nothing until asked, resolves the campaign a call is about per contract
/// §3.7, keeps this process's choice apart from the persisted active campaign, and never lets a missing or unreadable
/// campaigns.db break the tools that only read defaults from it.
///
/// <para>
/// Why it fails silently: a default lookup that created campaigns.db would leave a database behind for every user who
/// only reads rules; one that threw would break rules_search for everyone with a damaged file; and a process choice
/// written only to app_state would let a second Claude session flip the first one's campaign mid-conversation.
/// </para>
/// </summary>
public sealed class CampaignServiceTests : IDisposable
{
    private readonly string _data = Directory.CreateTempSubdirectory("dnd-mcp-campaign-service-").FullName;

    public void Dispose()
    {
        if (Directory.Exists(_data))
        {
            Directory.Delete(_data, recursive: true);
        }
    }

    private CampaignService NewService() =>
        new(new DndMcpServerOptions { DataDirectory = _data }, NullLogger<CampaignService>.Instance,
            NullLogger<Repository.Campaign.CampaignDatabase>.Instance);

    [Fact]
    public void Defaults_NoDatabase_IsNullAndCreatesNothing()
    {
        using var service = NewService();

        Assert.Null(service.Defaults());
        Assert.Null(service.DefaultEdition(out var slug));
        Assert.Null(slug);
        Assert.False(File.Exists(Path.Combine(_data, "campaigns.db")));
    }

    [Fact]
    public void Defaults_UnreadableFile_IsNullRatherThanAnError()
    {
        File.WriteAllText(Path.Combine(_data, "campaigns.db"), "this is not a SQLite database, just some bytes");
        using var service = NewService();

        Assert.Null(service.Defaults());
    }

    /// <summary>
    /// FH2 (R09): "campaigns.db exists but could not be read" is told apart from "no campaign", with the file, so the rules
    /// tools can say their 2024 answer is not the campaign's choice; no file at all is no campaign.
    /// </summary>
    [Fact]
    public void ReadDefaults_UnreadableFile_NamesTheFileButNoFileIsNoCampaign()
    {
        using var none = NewService();
        Assert.Equal(new CampaignDefaultsReading(null, null), none.ReadDefaults());

        var path = Path.Combine(_data, "campaigns.db");
        File.WriteAllText(path, "this is not a SQLite database, just some bytes");
        using var service = NewService();

        Assert.Equal(new CampaignDefaultsReading(null, path), service.ReadDefaults());
    }

    /// <summary>
    /// Kills E04 (FH10, M03): with no home directory and no data-directory override, campaigns.db has no path. The service
    /// says so with the store's own message (what to set), and the defaults the rules tools read are simply absent, as is
    /// any "could not read" note: there is no file to have failed. Escaping as InvalidOperationException, which the call-tool
    /// filter does not translate, every campaign, rules, encounter and balance call would end in the SDK's generic error.
    /// </summary>
    [Fact]
    public void Database_NoPathForCampaignsDb_IsTheStoresMessageAndThereAreNoDefaults()
    {
        using var service = new CampaignService(new DndMcpServerOptions { Paths = () => new DndMcpPaths(_ => null, homeDirectory: null) },
            NullLogger<CampaignService>.Instance, NullLogger<Repository.Campaign.CampaignDatabase>.Instance);

        var ex = Assert.Throws<Repository.Campaign.CampaignStoreUnavailableException>(() => service.Database);

        Assert.StartsWith("dnd-mcp cannot decide where campaigns.db lives", ex.Message, StringComparison.Ordinal);
        Assert.Null(service.Defaults());
        Assert.Null(service.DefaultEdition(out _));
        Assert.Equal(new CampaignDefaultsReading(null, null), service.ReadDefaults());
    }

    /// <summary>
    /// FH1 (R04): a SQLite failure a person can fix (busy, damaged, not a database, I/O, full, read-only) raised by a
    /// statement on this process's campaigns.db becomes the store's message naming the file, never with SQL; any other code
    /// stays unmapped (a bug), and so does every code before this process ever opened campaigns.db (it cannot be the cause).
    /// </summary>
    [Theory]
    [InlineData(5, "is locked by another dnd-mcp process")]
    [InlineData(11, "is damaged or is not a dnd-mcp database")]
    [InlineData(26, "is damaged or is not a dnd-mcp database")]
    [InlineData(10, "A disk I/O error stopped dnd-mcp")]
    [InlineData(1, null)]
    [InlineData(19, null)]
    public void TryMapStoreFailure_AStatementsFailureOnCampaignsDb_IsTheStoresMessageOnlyForWhatAPersonCanFix(int code, string? phrase)
    {
        using var service = NewService();
        var failure = new Microsoft.Data.Sqlite.SqliteException("SQLite Error: near SELECT secret_md FROM entity", code);
        Assert.False(service.TryMapStoreFailure(failure, out _));

        _ = service.Database;
        var mapped = service.TryMapStoreFailure(failure, out var unavailable);

        Assert.Equal(phrase is not null, mapped);
        if (phrase is not null)
        {
            Assert.Contains(phrase, unavailable!.Message, StringComparison.Ordinal);
            Assert.Contains(Path.Combine(_data, "campaigns.db"), unavailable.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("SELECT", unavailable.Message, StringComparison.Ordinal);
            Assert.Same(failure, unavailable.InnerException);
        }
    }

    [Fact]
    public void Resolve_NoCampaigns_SaysHowToCreateOne()
    {
        using var service = NewService();

        var ex = Assert.Throws<DndInputException>(() => service.Resolve(null));

        Assert.Contains("create", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Use_SetsTheProcessCampaign_AndAnotherProcessStartsFromThePersistedOne()
    {
        using var first = NewService();
        var belmakor = first.Store.Create("Belmakor", "player", "2014").Campaign;
        var onePiece = first.Store.Create("One Piece", "dm", "2024").Campaign;

        first.Use("belmakor");
        using var second = NewService();
        second.Use("one-piece");

        // Each process keeps its own choice; the persisted active campaign is the last one chosen anywhere.
        Assert.Equal(belmakor.Id, first.Resolve(null).Id);
        Assert.Equal(onePiece.Id, second.Resolve(null).Id);
        using var third = NewService();
        Assert.Equal(onePiece.Id, third.Resolve(null).Id);
    }

    [Theory]
    [InlineData("2014", "2014")]
    [InlineData("2024", "2024")]
    [InlineData("mixed", null)]
    public void DefaultEdition_TheCampaignsRuleset_OrNullForMixed(string ruleset, string? expected)
    {
        using var service = NewService();
        var campaign = service.Store.Create("Test", "dm", ruleset).Campaign;
        service.Use(campaign.Slug);

        Assert.Equal(expected, service.DefaultEdition(out var slug));
        Assert.Equal(expected is null ? null : campaign.Slug, slug);
    }

    // ---- Stage 2 HOST (a): an ignored DND_MCP_DATA_DIR or DND_MCP_DB refuses campaign writes (the 2026-12-13 incident). ----
    //
    // Why: a relative DND_MCP_DATA_DIR is ignored by design, so the server fell back to the default data directory, which
    // may hold the user's real campaigns, and a probe created two campaigns there. Every test below uses a fake home in a
    // temp directory and an environment that is only what the test lists, so none can reach the real data directory.

    private string FakeHome => Path.Combine(_data, "home");

    private string FakeDataDirectory => Path.Combine(FakeHome, ".local", "share", "dnd-mcp");

    private string FakeDatabase => Path.Combine(FakeDataDirectory, "campaigns.db");

    private DndMcpServerOptions OptionsWithEnvironment(Dictionary<string, string> env, string? dataDirectory = null)
    {
        Directory.CreateDirectory(FakeHome);
        return new DndMcpServerOptions
        {
            DataDirectory = dataDirectory,
            CacheDirectory = Path.Combine(_data, "cache"),
            Paths = () => new DndMcpPaths(name => env.GetValueOrDefault(name), FakeHome),
        };
    }

    private CampaignService RefusedService(string variable = "DND_MCP_DATA_DIR", string value = "rel") =>
        new(OptionsWithEnvironment(new Dictionary<string, string> { [variable] = value }), NullLogger<CampaignService>.Instance,
            NullLogger<Repository.Campaign.CampaignDatabase>.Instance);

    private static CampaignTools ToolsOf(CampaignService service) => new(service, NullLogger<CampaignTools>.Instance);

    private void MakeCurrentDatabaseInFakeHome()
    {
        Directory.CreateDirectory(FakeDataDirectory);
        using var maker = new CampaignService(new DndMcpServerOptions { DataDirectory = FakeDataDirectory },
            NullLogger<CampaignService>.Instance, NullLogger<Repository.Campaign.CampaignDatabase>.Instance);
        maker.Store.Create("Kept", "dm", "2024");
    }

    [Fact]
    public void CampaignWriteRefusal_ReusesTheWarningAndSaysWhatToDoNext()
    {
        var refusal = OptionsWithEnvironment(new Dictionary<string, string> { ["DND_MCP_DATA_DIR"] = "d11" }).CampaignWriteRefusal();

        Assert.NotNull(refusal);
        Assert.StartsWith("Campaign writes are refused", refusal, StringComparison.Ordinal);
        Assert.Contains("DND_MCP_DATA_DIR is \"d11\", which is not an absolute path", refusal, StringComparison.Ordinal);
        Assert.Contains(FakeDatabase, refusal, StringComparison.Ordinal);
        Assert.Contains("restart the server. Nothing was changed.", refusal, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("DND_MCP_CACHE_DIR", "rel")]
    [InlineData("DND_MCP_DATA_DIR", "")]
    [InlineData("DND_MCP_DATA_DIR", "/an/absolute/path")]
    public void CampaignWriteRefusal_NotForTheCacheNorAUsedOrUnsetOverride_IsNull(string variable, string value)
    {
        Assert.Null(OptionsWithEnvironment(new Dictionary<string, string> { [variable] = value }).CampaignWriteRefusal());
    }

    [Fact]
    public void CampaignWriteRefusal_AnIgnoredDatabaseFile_IsRefusedToo()
    {
        var refusal = OptionsWithEnvironment(new Dictionary<string, string> { ["DND_MCP_DB"] = "rel.db" }).CampaignWriteRefusal();

        Assert.Contains("DND_MCP_DB is \"rel.db\"", refusal, StringComparison.Ordinal);
    }

    [Fact]
    public void Create_WithAnIgnoredDataDirectory_IsRefusedAndCreatesNoFile()
    {
        using var service = RefusedService();

        var ex = Assert.Throws<CampaignStoreUnavailableException>(() => service.Store.Create("Test", "dm", "2024"));

        Assert.StartsWith("Campaign writes are refused", ex.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(FakeDataDirectory));
        Assert.False(File.Exists(FakeDatabase));
    }

    [Fact]
    public async Task CampaignTool_CreateWithAnIgnoredDataDirectory_IsRefusedAndCreatesNoFile()
    {
        using var service = RefusedService();

        var ex = await Assert.ThrowsAsync<CampaignStoreUnavailableException>(() =>
            ToolsOf(service).Campaign("create", name: "Test", role: "dm", ruleset: "2024"));

        Assert.Contains("Nothing was changed", ex.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(FakeDataDirectory));
    }

    [Fact]
    public async Task CampaignTool_ListWithNoFile_SaysNoCampaignsAndGivesTheRefusalAsANote()
    {
        using var service = RefusedService();

        var text = await ToolsOf(service).Campaign("list");

        Assert.Contains("There are no campaigns yet.", text, StringComparison.Ordinal);
        Assert.Contains("Note: Campaign writes are refused", text, StringComparison.Ordinal);
        Assert.False(Directory.Exists(FakeDataDirectory));
    }

    [Fact]
    public async Task CampaignTool_ListWithAnExistingCurrentFile_ShowsItsCampaignsAndTheNote()
    {
        MakeCurrentDatabaseInFakeHome();
        using var service = RefusedService();

        var text = await ToolsOf(service).Campaign("list");

        Assert.Contains("`kept`", text, StringComparison.Ordinal);
        Assert.Contains("Note: Campaign writes are refused", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Reads_WithAnExistingCurrentFile_WorkWhileEveryWriteIsRefused()
    {
        MakeCurrentDatabaseInFakeHome();
        var before = File.ReadAllBytes(FakeDatabase);
        using var service = RefusedService();

        Assert.Equal("kept", Assert.Single(service.Store.List()).Slug);
        Assert.Equal("kept", service.Resolve(null).Slug);
        Assert.Throws<CampaignStoreUnavailableException>(() => service.Store.Create("Another", "dm", "2024"));
        Assert.Throws<CampaignStoreUnavailableException>(() => service.Use("kept"));
        Assert.Throws<CampaignStoreUnavailableException>(() => service.Database.Write((_, _) => 1));
        Assert.Equal(["campaigns"], Directory.GetFiles(FakeDataDirectory, "*.db").Select(Path.GetFileNameWithoutExtension));
        Assert.Equal(before, File.ReadAllBytes(FakeDatabase));
        Assert.False(Directory.Exists(Path.Combine(FakeDataDirectory, "backups")));
    }

    [Fact]
    public async Task WriteAsync_WithAnIgnoredDataDirectory_IsRefusedBeforeItTakesTheLock()
    {
        using var service = RefusedService();

        await Assert.ThrowsAsync<CampaignStoreUnavailableException>(() => service.Database.WriteAsync((_, _) => 1));

        Assert.False(Directory.Exists(FakeDataDirectory));
    }

    [Fact]
    public void Defaults_WithAnIgnoredDataDirectoryAndNoFile_AreNoCampaignAndCreateNothing()
    {
        using var service = RefusedService();

        Assert.Equal(new CampaignDefaultsReading(null, null), service.ReadDefaults());
        Assert.False(Directory.Exists(FakeDataDirectory));
    }

    [Fact]
    public void Create_WithAnExplicitDataDirectory_IsNotRefusedWhateverTheEnvironmentSays()
    {
        // The harness and the tests set DataDirectory, which wins over the environment, so the ignored variable is moot.
        var options = OptionsWithEnvironment(new Dictionary<string, string> { ["DND_MCP_DATA_DIR"] = "rel", ["DND_MCP_DB"] = "rel.db" }, _data);
        using var service = new CampaignService(options, NullLogger<CampaignService>.Instance,
            NullLogger<Repository.Campaign.CampaignDatabase>.Instance);

        Assert.Null(options.CampaignWriteRefusal());
        Assert.Equal("t", service.Store.Create("T", "dm", "2024").Campaign.Slug);
        Assert.True(File.Exists(Path.Combine(_data, "campaigns.db")));
    }

    [Fact]
    public void Restore_WithAnIgnoredDataDirectory_IsRefusedAndTouchesNothing()
    {
        var backup = Path.Combine(_data, "backup.db");
        File.WriteAllText(backup, "not read: the refusal comes first");
        var options = OptionsWithEnvironment(new Dictionary<string, string> { ["DND_MCP_DATA_DIR"] = "rel" });
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exit = RestoreCommand.Run([backup], options, output, error);

        Assert.Equal(DndMcpCli.ExitFailed, exit);
        Assert.Contains("restore failed: Campaign writes are refused", error.ToString(), StringComparison.Ordinal);
        Assert.Equal(string.Empty, output.ToString());
        Assert.False(Directory.Exists(FakeDataDirectory));
    }
}
