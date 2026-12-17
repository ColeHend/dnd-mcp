using DndMcp.IntegrationTests.Infrastructure;
using Xunit;

namespace DndMcp.IntegrationTests;

/// <summary>
/// Stage 2 lane HOST, leftovers (b) and (c): what a model reads when it names a monster with a kind word or an article.
///
/// <para>
/// Why it matters: "ogres spell" is the name of a spell, not a plural Ogre, so reading it as one ran a fight the model
/// never asked for; and "the Rust Monster" and "the Animated Armor" are SRD monsters whose names end in a kind word, so
/// they were refused as unknown. Rules text: 2014 5e-SRD-Monsters.json "rust-monster", "animated-armor".
/// </para>
/// </summary>
public sealed class SimulateHostLeftoverTests : IClassFixture<McpServerHarness>
{
    private const string Party = """[{"archetype": "fighter", "level": 5, "count": 2}]""";

    private readonly McpServerHarness _server;

    public SimulateHostLeftoverTests(McpServerHarness server)
    {
        _server = server;
    }

    private async Task<string> Simulate(string enemy, string edition) =>
        _server.SuccessText(await _server.CallToolJsonAsync(
            "balance_simulate", $$"""{"party": {{Party}}, "edition": "{{edition}}", "enemies": [{"monster": "{{enemy}}"}], "iterations": 30, "seed": 1}"""));

    private async Task<string> SimulateError(string enemy) =>
        _server.ErrorText(await _server.CallToolJsonAsync(
            "balance_simulate", $$"""{"party": {{Party}}, "enemies": [{"monster": "{{enemy}}"}], "iterations": 30, "seed": 1}"""));

    [Fact]
    public async Task BalanceSimulate_PluralWithASpellWord_IsRefusedAndNamesTheOgre()
    {
        var text = await SimulateError("ogres spell");

        Assert.Contains("ogres spell", text, StringComparison.Ordinal);
        Assert.Contains("Ogre", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Read as", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ogres monster")]
    [InlineData("the ogres stat block")]
    public async Task BalanceSimulate_PluralWithAMonsterWord_IsReadAsTheOgre(string name)
    {
        var text = await Simulate(name, "2024");

        Assert.StartsWith("# Fight simulation: Fighter ×2 vs Ogre\n", text, StringComparison.Ordinal);
        Assert.Contains($"enemies item 1 monster \"{name}\" → monster \"Ogre\", count 1 (a plural with no count is read as one; give count for more).",
            text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("the Rust Monster", "Rust Monster")]
    [InlineData("the Animated Armor", "Animated Armor")]
    public async Task BalanceSimulate_ArticleBeforeAMonsterNameWithAKindWord_IsThatMonsterNotAPlural(string name, string monster)
    {
        var text = await Simulate(name, "2014");

        Assert.StartsWith($"# Fight simulation: Fighter ×2 vs {monster}\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("a plural with no count", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("the Rust Monster", "Rust Monster")]
    [InlineData("the Animated Armor", "Animated Armor")]
    public async Task RulesGet_ArticleBeforeAMonsterNameWithAKindWord_FindsTheMonsterAsALooseMatch(string name, string monster)
    {
        var text = _server.SuccessText(await _server.CallToolJsonAsync("rules_get", $$"""{"name": "{{name}}", "edition": "2014"}"""));

        Assert.Contains(monster, text, StringComparison.Ordinal);
        Assert.DoesNotContain("plural", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RulesGet_PluralWithASpellWord_IsNotTheOgre()
    {
        var result = await _server.CallToolJsonAsync("rules_get", """{"name": "ogres spell", "edition": "2024"}""");
        var text = result.IsError == true ? _server.ErrorText(result) : _server.SuccessText(result);

        Assert.DoesNotContain("# Ogre", text, StringComparison.Ordinal);
    }
}
