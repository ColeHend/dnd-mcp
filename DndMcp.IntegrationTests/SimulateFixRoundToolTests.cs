using DndMcp.IntegrationTests.Infrastructure;
using Xunit;

namespace DndMcp.IntegrationTests;

/// <summary>
/// Invariant (Stage 3 trial-fix round): the shapes a small model sent in the 0.8.0 trials are read as what they plainly
/// mean, each with one "Read as:" line, and the fight is the canonical form's on the same seed. A <c>traits</c> object of
/// flags is its true keys (a field word moves to its field), a condition's "save_ends" and "never" are <c>save</c> and
/// <c>fight</c>, a burst's save may be the actions' <c>{ability, dc}</c>, an object's side "enemy" is "enemies"; the
/// refusals that remain name the block and say what the model needs.
/// </summary>
public sealed class SimulateFixRoundToolTests : IClassFixture<McpServerHarness>
{
    private const string Party = """[{"archetype": "fighter", "level": 5, "count": 2}]""";

    private readonly McpServerHarness _server;

    public SimulateFixRoundToolTests(McpServerHarness server) => _server = server;

    private Task<string> Simulate(string call) => SimulateToolTests.SimulateAsync(_server, call);

    private async Task<string> Error(string call) => _server.ErrorText(await _server.CallToolJsonAsync("balance_simulate", call));

    // The result with its "Read as:" lines left out: what the fight said, whatever the call's spelling.
    private static string WithoutReadAs(string text) =>
        string.Join('\n', text.Split('\n').Where(l => !l.TrimStart('-', ' ').StartsWith("Read as: ", StringComparison.Ordinal))).TrimEnd();

    private static string ReadAsLines(string text) =>
        string.Join('\n', text.Split('\n').Select(l => l.TrimStart('-', ' ')).Where(l => l.StartsWith("Read as: ", StringComparison.Ordinal)));

    private static string Block(string traits, string extra = "") =>
        $$"""{"name": "Stone Bearer", "ac": 16, "hp": 80, "traits": {{traits}}{{extra}}, "actions": [{"name": "Slam", "to_hit": 6, "damage": "2d8+4", "damage_type": "bludgeoning"}]}""";

    private static string Call(string block) =>
        $$"""{"party": {{Party}}, "enemies": [{"monster": "Stone Bearer"}], "custom_monsters": [{{block}}], "seed": 1209, "iterations": 500}""";

    [Fact]
    public async Task Traits_AsAnObjectOfFlags_AreTheirTrueKeys_AndTheFightIsTheListsOwn()
    {
        var object_ = await Simulate(Call(Block("""{"ignores_fields": true, "hits_end_concentration": true, "pack_tactics": false}""")));
        var list = await Simulate(Call(Block("""["ignores_fields", "hits_end_concentration"]""")));

        Assert.Equal(WithoutReadAs(list), WithoutReadAs(object_));
        Assert.Contains(
            "Read as: custom_monsters item 1 (Stone Bearer) traits: read the object's true keys as the list [\"ignores_fields\", \"hits_end_concentration\"].",
            object_, StringComparison.Ordinal);
        Assert.DoesNotContain("Read as:", list, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Traits_AsAnObject_MoveAFieldWordToItsOwnField()
    {
        var object_ = await Simulate(Call(Block("""{"magic_resistance": true, "sneak_attack": "2d6", "regeneration": {"hp": 5}}""")));
        var canonical = await Simulate(Call(Block("""["magic_resistance"]""", """, "sneak_attack": "2d6", "regeneration": {"hp": 5}""")));

        Assert.Equal(WithoutReadAs(canonical), WithoutReadAs(object_));
        Assert.Contains(
            "Read as: custom_monsters item 1 (Stone Bearer) traits: read the object's true keys as the list [\"magic_resistance\"]; sneak_attack, regeneration moved to their own fields.",
            object_, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Traits_AsAnObject_KeepTheBlocksOwnFieldWhenItHasOne()
    {
        var object_ = await Simulate(Call(Block("""{"sneak_attack": "9d6"}""", """, "sneak_attack": "2d6" """)));
        var canonical = await Simulate(Call(Block("""[]""", """, "sneak_attack": "2d6" """)));

        Assert.Equal(WithoutReadAs(canonical), WithoutReadAs(object_));
        Assert.Contains("traits: read the object's true keys as the list []; sneak_attack \"9d6\" dropped: the block's own sneak_attack (\"2d6\") is kept.", object_, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Traits_AsAnObject_WithAFieldWordThatIsOnlyTrue_AreRefusedWithTheFieldsShape()
    {
        var text = await Error(Call(Block("""{"ignores_fields": true, "absorbs_spells": true}""")));

        Assert.EndsWith(
            "argument 'custom_monsters' item 1 (Stone Bearer) field 'traits' should be array but was an object. " +
            "Give it as \"traits\": [\"ignores_fields\"]. absorbs_spells is a field of its own: \"absorbs_spells\": {\"max_level\": 3, \"temp_hp\": 15}.",
            text.TrimEnd(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"sneak_attack": true}""", """Give it as "traits": []. sneak_attack is a field of its own: "sneak_attack": "3d6" """)]
    [InlineData("""{"martial_advantage": true, "pack_tactics": true}""", """Give it as "traits": ["pack_tactics"]. martial_advantage is a field of its own: "martial_advantage": "2d6" """)]
    [InlineData("""{"absorbs_spells": true, "regeneration": true}""", """absorbs_spells is a field of its own: "absorbs_spells": {"max_level": 3, "temp_hp": 15}. regeneration is a field of its own: "regeneration": {"hp": 10, "stopped_by": ["fire"]} """)]
    public async Task Traits_WithFieldWordsThatAreOnlyTrue_NameEveryOneWithItsShape(string traits, string tail)
    {
        var text = await Error(Call(Block(traits)));

        Assert.EndsWith(tail.TrimEnd() + ".", text.TrimEnd(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Traits_TrueFieldWord_WhenTheBlockHasTheField_IsDroppedWithALine()
    {
        var object_ = await Simulate(Call(Block("""{"sneak_attack": true}""", """, "sneak_attack": "2d6" """)));
        var canonical = await Simulate(Call(Block("""[]""", """, "sneak_attack": "2d6" """)));

        Assert.Equal(WithoutReadAs(canonical), WithoutReadAs(object_));
        Assert.Contains("as the list []; sneak_attack is the block's own field.", object_, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\"yes\"")]
    [InlineData("1")]
    [InlineData("\"true\"")]
    public async Task Traits_TruthyNonBooleans_AreReadAsTrue(string flag)
    {
        var object_ = await Simulate(Call(Block($$"""{"magic_resistance": {{flag}}}""")));
        var canonical = await Simulate(Call(Block("""["magic_resistance"]""")));

        Assert.Equal(WithoutReadAs(canonical), WithoutReadAs(object_));
        Assert.Contains($"as the list [\"magic_resistance\"]; magic_resistance {flag} read as true.", object_, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("false")]
    [InlineData("\"no\"")]
    [InlineData("0")]
    [InlineData("null")]
    public async Task Traits_FalsyValues_AreDropped(string flag)
    {
        var object_ = await Simulate(Call(Block($$"""{"magic_resistance": {{flag}}, "pack_tactics": true}""")));
        var canonical = await Simulate(Call(Block("""["pack_tactics"]""")));

        Assert.Equal(WithoutReadAs(canonical), WithoutReadAs(object_));
    }

    [Fact]
    public async Task OneStepRecoveries_OfTheStoneRefusals_RunTheirFights()
    {
        var carrier = """{"party": [{"archetype": "fighter", "level": 5}], "enemies": [{"monster": "Boss"}, {"build": {"name": "Stone", "level": 5}, "hp": 45, "ac": 17}], "custom_monsters": [""" + Boss + """], "antimagic": {"fields": [{"name": "Stone Field", "kind": "check", "dc": 15, "carried_by": "Stone"}]}, "iterations": 200, "seed": 1209}""";
        var refused = await Error(carrier);
        Assert.Contains("remove this entry and the field's carried_by, and give the field \"object\": {\"side\": \"enemies\", \"position\": \"front\", \"ac\": 17, \"hp\": 45} (add \"burst\" when it bursts).", refused, StringComparison.Ordinal);

        var followed = """{"party": [{"archetype": "fighter", "level": 5}], "enemies": [{"monster": "Boss"}], "custom_monsters": [""" + Boss + """], "antimagic": {"fields": [{"name": "Stone Field", "kind": "check", "dc": 15, "object": {"side": "enemies", "position": "front", "ac": 17, "hp": 45, "burst": {"dice": "6d6", "type": "force", "save": "dex", "dc": 15}}}]}, "iterations": 200, "seed": 1209}""";
        Assert.StartsWith("# Fight simulation:", await Simulate(followed), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ObjectKeptBesideCarriedBy_SaysAnObjectStandsAlone()
    {
        var call = $$$"""{"party": {{{Party}}}, "enemies": [{"monster": "Boss"}], "custom_monsters": [{{{Boss}}}], "antimagic": {"fields": [{"name": "Stone Field", "kind": "check", "dc": 15, "carried_by": "Stone", "object": {"ac": 17, "hp": 45}}]}}""";

        var text = await Error(call);

        Assert.Contains("antimagic fields item 1 (Stone Field): carried_by \"Stone\"", text, StringComparison.Ordinal);
        Assert.Contains("; an object stands alone: give object without carried_by.", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ABlockWithNoActions_IsToldWhereAStoneGoes_InBothRefusals()
    {
        var call = $$"""{"party": {{Party}}, "enemies": [{"monster": "Boss"}], "custom_monsters": [{{Boss}}, {"name": "Stone", "ac": 17, "hp": 45, "not_modelled": ["Burst: 6d6 force"]}]}""";

        var text = await Error(call);

        Assert.Contains("custom_monsters item 2 (Stone) is not used: name it in an entry, e.g. {\"monster\": \"Stone\"}; a stone or other object is no creature: remove this block and the field's carried_by, and give the field \"object\":", text, StringComparison.Ordinal);
        Assert.Contains("\"damage_type\": \"bludgeoning\"}]}; a stone or other object is no creature: remove this block and its entry and the field's carried_by", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ObjectBesideCovers_IsToldWithTheShapeProblems()
    {
        var call = $$$"""{"party": {{{Party}}}, "enemies": [{"monster": "Boss"}], "custom_monsters": [{{{Boss}}}], "antimagic": {"fields": [{"kind": "check", "dc": 15, "covers": "all", "object": {"side": "enemies", "ac": 17, "hp": 45, "burst": {"dice": "6d6", "type": "force", "save": "dex", "dc": 15, "area": "x"} } }]}}""";

        var text = await Error(call);

        Assert.Contains("has unknown field 'area'", text, StringComparison.Ordinal);
        Assert.Contains("antimagic fields item 1: object cannot go with covers", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SideOnAnEntry_IsToldAboutObjects()
    {
        var call = $$"""{"party": {{Party}}, "enemies": [{"monster": "Boss"}, {"monster": "Stone", "side": "enemies"}], "custom_monsters": [{{Boss}}]}""";

        var text = await Error(call);

        Assert.Contains("argument 'enemies' item 2 has unknown field 'side'; a stone or other object is no creature: remove this entry", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BurstSave_InTheActionsFullShape_IsReadAndAnythingElseGetsTheExample()
    {
        var full = await Simulate(Stone("""{"dice": "6d6", "type": "force", "save": {"ability": "dex", "dc": 15, "on_success": "half"}}"""));
        var plain = await Simulate(Stone("""{"dice": "6d6", "type": "force", "save": "dex", "dc": 15}"""));
        Assert.Equal(WithoutReadAs(plain), WithoutReadAs(full));

        var text = await Error(Stone("""{"dice": "6d6", "type": "force", "dc": 12, "save": {"ability": "dex", "dc": 15}}"""));
        Assert.Contains("field 'save' should be string but was an object. Give it as \"save\": \"dex\", \"dc\": 15", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EndsAlias_OnARefusedBlock_StillPrintsItsLine()
    {
        var block = """{"name": "Stone Bearer", "ac": 16, "hp": 80, "actions": [{"name": "Gaze", "to_hit": 6, "damage": "2d6", "damage_type": "psychic", "condition": {"name": "stunned", "ends": "save_ends"}}]}""";

        var text = await Error(Call(block));

        Assert.Contains("actions item 1 (Gaze) condition ends \"save_ends\" is not an ends value; read it as \"save\".", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GuardRefusals_NameTheBlock()
    {
        var text = await Error(Call(Block("""["magic_resistance"]""").Replace("\"hp\": 80", "\"hp\": \"lots\"", StringComparison.Ordinal)));

        Assert.Contains("argument 'custom_monsters' item 1 (Stone Bearer) field 'hp'", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TraitsWord_ThatTheBlockAlreadyHasAsAField_IsToldToLeaveTraits()
    {
        var text = await Error(Call(Block("""["sneak_attack"]""", """, "sneak_attack": "2d6" """)));

        Assert.Contains(
            "traits \"sneak_attack\": the block's own \"sneak_attack\" field already gives it; remove \"sneak_attack\" from traits.",
            text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TraitsWord_ThatTheBlockLacks_IsStillToldToGiveTheField()
    {
        var text = await Error(Call(Block("""["sneak_attack"]""")));

        Assert.Contains("traits \"sneak_attack\" is a field of its own: give \"sneak_attack\": \"3d6\" on the block.", text, StringComparison.Ordinal);
    }

    private static string SaveBlock(string ends) =>
        $$$"""{"name": "Stone Bearer", "ac": 16, "hp": 80, "actions": [{"name": "Gaze", "save": {"ability": "wis", "dc": 14}, "damage": "2d6", "damage_type": "psychic", "condition": {"name": "stunned", "ends": "{{{ends}}}", "rounds": 3}}]}""";

    [Theory]
    [InlineData("save_ends", "save")]
    [InlineData("save ends", "save")]
    [InlineData("until_save", "save")]
    public async Task EndsAliases_ForSave_AreReadWithALine(string given, string canonical)
    {
        var aliased = await Simulate(Call(SaveBlock(given)));
        var plain = await Simulate(Call(SaveBlock(canonical)));

        Assert.Equal(WithoutReadAs(plain), WithoutReadAs(aliased));
        Assert.Contains(
            $"Read as: custom_monsters item 1 (Stone Bearer) actions item 1 (Gaze) condition ends \"{given}\" is not an ends value; read it as \"{canonical}\".",
            ReadAsLines(aliased), StringComparison.Ordinal);
        Assert.DoesNotContain("Read as:", plain, StringComparison.Ordinal);
    }

    private static string FightBlock(string ends) =>
        $$$"""{"name": "Stone Bearer", "ac": 16, "hp": 80, "actions": [{"name": "Gaze", "to_hit": 6, "damage": "2d6", "damage_type": "psychic", "condition": {"name": "frightened", "ends": "{{{ends}}}"}}]}""";

    [Theory]
    [InlineData("never")]
    [InlineData("permanent")]
    [InlineData("until_cured")]
    public async Task EndsAliases_ForFight_AreReadWithALine(string given)
    {
        var aliased = await Simulate(Call(FightBlock(given)));
        var plain = await Simulate(Call(FightBlock("fight")));

        Assert.Equal(WithoutReadAs(plain), WithoutReadAs(aliased));
        Assert.Contains(
            $"Read as: custom_monsters item 1 (Stone Bearer) actions item 1 (Gaze) condition ends \"{given}\" is not an ends value; read it as \"fight\".",
            ReadAsLines(aliased), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ends_ThatIsNoValueAndNoAlias_IsStillRefusedWithTheValues()
    {
        var text = await Error(Call(FightBlock("sometimes")));

        Assert.Contains("\"sometimes\"", text, StringComparison.Ordinal);
        Assert.Contains("is not an ends value; give save, escape, rounds, start_of_turn, end_of_turn or fight.", text, StringComparison.Ordinal);
    }

    private const string Boss = """{"name": "Boss", "ac": 16, "hp": 90, "actions": [{"name": "Slam", "to_hit": 6, "damage": "2d8+4", "damage_type": "bludgeoning"}]}""";

    private static string Stone(string burst, string side = "enemies") =>
        $$$"""{"party": {{{Party}}}, "enemies": [{"monster": "Boss"}], "custom_monsters": [{{{Boss}}}], "seed": 1209, "iterations": 500, "antimagic": {"fields": [{"kind": "check", "dc": 15, "object": {"side": "{{{side}}}", "position": "front", "ac": 17, "hp": 20, "burst": {{{burst}}}}}]}}""";

    [Fact]
    public async Task BurstSave_AsTheActionsShape_IsTheAbilityAndItsDc()
    {
        var shaped = await Simulate(Stone("""{"dice": "6d6", "type": "force", "save": {"ability": "dex", "dc": 15}}"""));
        var plain = await Simulate(Stone("""{"dice": "6d6", "type": "force", "save": "dex", "dc": 15}"""));

        Assert.Equal(WithoutReadAs(plain), WithoutReadAs(shaped));
        Assert.Contains(
            "Read as: antimagic fields item 1 object burst save was {\"ability\":\"dex\",\"dc\":15}; read it as save \"dex\" with dc 15.",
            shaped, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BurstSave_WithTwoDifferentDcs_IsLeftForTheRefusal()
    {
        var text = await Error(Stone("""{"dice": "6d6", "type": "force", "dc": 12, "save": {"ability": "dex", "dc": 15}}"""));

        Assert.Contains("should be string but was an object", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("enemy", "enemies")]
    [InlineData("pc", "party")]
    [InlineData("party member", "party")]
    public async Task ObjectSide_EnemyAndPc_AreReadWithALine(string given, string canonical)
    {
        var burst = """{"dice": "6d6", "type": "force", "save": "dex", "dc": 15}""";
        var aliased = await Simulate(Stone(burst, given));
        var plain = await Simulate(Stone(burst, canonical));

        Assert.Equal(WithoutReadAs(plain), WithoutReadAs(aliased));
        Assert.Contains(
            $"Read as: antimagic fields item 1 object side \"{given}\" is not a value; read it as \"{canonical}\".", aliased, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ObjectWithNoStats_IsToldToAnchorWithCovers()
    {
        var call = $$$"""{"party": {{{Party}}}, "enemies": [{"monster": "Boss"}], "custom_monsters": [{{{Boss}}}], "antimagic": {"fields": [{"kind": "check", "dc": 15, "object": {"side": "enemies", "position": "front"}}]}}""";

        var text = await Error(call);

        Assert.Contains("object needs ac, 1-30, e.g. 17.", text, StringComparison.Ordinal);
        Assert.Contains("object needs hp, 1-1,000, e.g. 45; or, with no stats, replace object with covers \"enemies\".", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ABuildWithNoAttack_InASimulation_IsToldWhereAStoneGoes()
    {
        var call = $$"""{"party": {{Party}}, "enemies": [{"build": {"name": "Stone", "level": 5}, "hp": 45, "ac": 17}]}""";

        var text = await Error(call);

        Assert.Contains(
            "or a preset; a stone or other object is no creature: remove this entry and the field's carried_by, and give the field \"object\": " +
            "{\"side\": \"enemies\", \"position\": \"front\", \"ac\": 17, \"hp\": 45} (add \"burst\" when it bursts).",
            text, StringComparison.Ordinal);
    }
}
