using DndMcp.IntegrationTests.Infrastructure;
using Xunit;
using Xunit.Abstractions;

namespace DndMcp.IntegrationTests;

/// <summary>
/// Invariant: <c>balance_simulate</c>'s <c>antimagic</c> argument (lane ANTI, Stage 2 item 2.11, contract §4.3b A1) reaches
/// the Domain through the real client: every refusal comes back naming the item, in the Domain's words after the tool's
/// prefix; an empty <c>antimagic</c> changes nothing; the encounter call is accepted and its result carries the antimagic
/// line (each object's figure in it), under the typical result's 8,000 characters.
/// </summary>
public sealed class SimulateAntimagicToolTests : IClassFixture<McpServerHarness>
{
    private const string Prefix = "An error occurred invoking 'balance_simulate': Invalid simulation: ";

    /// <summary>The encounter's enemy carrier (contract A3.5): AC 17, HP 153, initiative +6, three attacks at +9 for 2d6+5 slashing plus 1d10 force.</summary>
    internal const string Bearer =
        """
        {"name": "Stone Bearer", "build": {"name": "Stone Bearer", "edition": "2024", "level": 8,
           "attacks": [{"name": "Greatsword", "count": 3, "to_hit": {"total": 9}, "damage": "2d6+5", "damage_type": "slashing", "ability_to_damage": false, "properties": ["melee"]}],
           "modifiers": [{"kind": "extra_damage", "name": "Force Edge", "dice": "1d10", "type": "force"}]},
         "hp": 153, "ac": 17, "initiative_bonus": 6, "saves": {"str": 9, "dex": 2, "con": 8, "int": 2, "wis": 7, "cha": 1}}
        """;

    /// <summary>The encounter's six skirmishers (contract A3.5): AC 16, HP 65, initiative +6, two attacks at +6 for 1d6+4 piercing, plus 2d6 on the first hit each turn.</summary>
    internal const string Skirmishers =
        """
        {"name": "Skirmisher", "build": {"name": "Skirmisher", "edition": "2024", "level": 5,
           "attacks": [{"name": "Shortsword", "count": 2, "to_hit": {"total": 6}, "damage": "1d6+4", "damage_type": "piercing", "ability_to_damage": false, "properties": ["melee"]}],
           "modifiers": [{"kind": "extra_damage", "name": "Flank", "dice": "2d6", "type": "piercing", "when": "first_hit_per_turn"}]},
         "hp": 65, "ac": 16, "initiative_bonus": 6, "count": 6}
        """;

    /// <summary>Contract A1.1's example: two converging DC 15 check fields, one carried, one free-standing on the enemy front line.</summary>
    internal const string Example =
        """
        {"fields": [
           {"name": "Worn Stone", "kind": "check", "dc": 15, "converge": true, "carried_by": "Stone Bearer",
            "object": {"ac": 17, "hp": 45, "immune": ["spells", "poison", "psychic"], "burst": {"dice": "6d6", "type": "force", "save": "dex", "dc": 15}}},
           {"name": "Set Stone", "kind": "check", "dc": 15, "converge": true,
            "object": {"side": "enemies", "position": "front", "ac": 17, "hp": 45, "immune": ["spells", "poison", "psychic"],
                       "burst": {"dice": "6d6", "type": "force", "save": "dex", "dc": 15}}}],
         "creatures": [{"name": "Stone Bearer", "ignores_fields": true, "hits_end_concentration": true, "absorbs_spells": {"max_level": 3, "temp_hp": 15}}]}
        """;

    /// <summary>Contract A3.5's encounter call: five 2024 level 8 archetypes against the carrier and six skirmishers, seed 1209, 2,000 fights.</summary>
    internal const string EncounterCall =
        "{\"party\": [{\"archetype\": \"barbarian\", \"level\": 8, \"name\": \"Barbarian\"}, {\"archetype\": \"monk\", \"level\": 8, \"name\": \"Monk\"}, " +
        "{\"archetype\": \"fighter\", \"level\": 8, \"name\": \"Fighter\"}, {\"archetype\": \"bard\", \"level\": 8, \"name\": \"Bard\"}, " +
        "{\"archetype\": \"cleric\", \"level\": 8, \"name\": \"Cleric\"}], \"enemies\": [" + Bearer + ", " + Skirmishers + "], " +
        "\"edition\": \"2024\", \"antimagic\": " + Example + ", \"iterations\": 2000, \"seed\": 1209}";

    /// <summary>
    /// Stage 3 E3 (contract 4.4, K3): the same encounter with the carrier and the six skirmishers as <c>custom_monsters</c> stat
    /// blocks (the user's encounter in the form 3.1 gives it); <c>antimagic</c> keeps only the two fields. The abilities are
    /// the ones U-BLOCK's section 4.2 gives; the saves, attacks and hit points are the build form's.
    /// </summary>
    internal const string CustomEncounterCall =
        "{\"party\": [{\"archetype\": \"barbarian\", \"level\": 8, \"name\": \"Barbarian\"}, {\"archetype\": \"monk\", \"level\": 8, \"name\": \"Monk\"}, " +
        "{\"archetype\": \"fighter\", \"level\": 8, \"name\": \"Fighter\"}, {\"archetype\": \"bard\", \"level\": 8, \"name\": \"Bard\"}, " +
        "{\"archetype\": \"cleric\", \"level\": 8, \"name\": \"Cleric\"}], " +
        "\"enemies\": [{\"monster\": \"Stone Bearer\"}, {\"monster\": \"Skirmisher\", \"count\": 6}], " +
        "\"custom_monsters\": [" +
        "{\"name\": \"Stone Bearer\", \"cr\": 9, \"ac\": 17, \"hp\": 153, \"initiative_bonus\": 6, " +
        "\"abilities\": {\"str\": 20, \"dex\": 14, \"con\": 18, \"int\": 14, \"wis\": 16, \"cha\": 12}, " +
        "\"saves\": {\"str\": 9, \"dex\": 2, \"con\": 8, \"int\": 2, \"wis\": 7, \"cha\": 1}, " +
        "\"traits\": [\"ignores_fields\", \"hits_end_concentration\"], \"absorbs_spells\": {\"max_level\": 3, \"temp_hp\": 15}, " +
        "\"multiattack\": [{\"Greatsword\": 3}], " +
        "\"actions\": [{\"name\": \"Greatsword\", \"to_hit\": 9, \"damage\": \"2d6+5\", \"damage_type\": \"slashing\", " +
        "\"riders\": [{\"damage\": \"1d10\", \"damage_type\": \"force\"}]}]}, " +
        "{\"name\": \"Skirmisher\", \"cr\": 3, \"ac\": 16, \"hp\": 65, \"initiative_bonus\": 6, " +
        "\"abilities\": {\"str\": 12, \"dex\": 18, \"con\": 14, \"int\": 12, \"wis\": 14, \"cha\": 10}, " +
        "\"martial_advantage\": \"2d6\", \"multiattack\": [{\"Shortsword\": 2}], " +
        "\"actions\": [{\"name\": \"Shortsword\", \"to_hit\": 6, \"damage\": \"1d6+4\", \"damage_type\": \"piercing\"}]}], " +
        "\"edition\": \"2024\", \"antimagic\": {\"fields\": [" +
        "{\"name\": \"Worn Stone\", \"kind\": \"check\", \"dc\": 15, \"converge\": true, \"carried_by\": \"Stone Bearer\", " +
        "\"object\": {\"ac\": 17, \"hp\": 45, \"immune\": [\"spells\", \"poison\", \"psychic\"], \"burst\": {\"dice\": \"6d6\", \"type\": \"force\", \"save\": \"dex\", \"dc\": 15}}}, " +
        "{\"name\": \"Set Stone\", \"kind\": \"check\", \"dc\": 15, \"converge\": true, " +
        "\"object\": {\"side\": \"enemies\", \"position\": \"front\", \"ac\": 17, \"hp\": 45, \"immune\": [\"spells\", \"poison\", \"psychic\"], " +
        "\"burst\": {\"dice\": \"6d6\", \"type\": \"force\", \"save\": \"dex\", \"dc\": 15}}}]}, \"iterations\": 2000, \"seed\": 1209}";

    private readonly McpServerHarness _server;
    private readonly ITestOutputHelper _output;

    public SimulateAntimagicToolTests(McpServerHarness server, ITestOutputHelper output)
    {
        _server = server;
        _output = output;
    }

    private static string Call(string antimagic) =>
        "{\"party\": [{\"name\": \"Cleric\", \"archetype\": \"cleric\", \"level\": 8}, {\"name\": \"Fighter\", \"archetype\": \"fighter\", \"level\": 8}], " +
        "\"enemies\": [" + Bearer + ", " + Skirmishers + "], \"edition\": \"2024\", \"antimagic\": " + antimagic + ", \"iterations\": 50, \"seed\": 3}";

    private async Task<string> Error(string argumentsJson) => _server.ErrorText(await _server.CallToolJsonAsync("balance_simulate", argumentsJson));

    private const string Covers = """{"kind": "full", "covers": "all"}""";

    public static TheoryData<string, string> Refusals => new()
    {
        {
            """{"fields": [COVERS, {"kind": "null", "covers": "all"}]}""",
            "antimagic fields item 2: kind \"null\" is not a value; give \"check\" (each spell needs a DC check) or \"full\" (no spells at all)."
        },
        { """{"fields": [{"kind": "check", "covers": "all"}]}""", "antimagic fields item 1: kind \"check\" needs dc, 1-30, e.g. 15." },
        { """{"fields": [{"kind": "full", "dc": 15, "covers": "all"}]}""", "antimagic fields item 1: kind \"full\" takes no dc; a full field stops every spell with no check." },
        {
            """{"fields": [{"kind": "full", "carried_by": "Stone Bearer", "covers": "all"}]}""",
            "antimagic fields item 1: give one anchor: carried_by (optionally with object), object, or covers (it has carried_by and covers)."
        },
        {
            """{"fields": [{"kind": "full", "covers": "all", "object": {"ac": 17, "hp": 45}}]}""",
            "antimagic fields item 1: object cannot go with covers; a covers field has no object (give carried_by with object, or object alone)."
        },
        {
            """{"fields": [{"kind": "full", "carried_by": "Stone Bearr"}]}""",
            "antimagic fields item 1: carried_by \"Stone Bearr\" matches no entry; entries are \"Stone Bearer\", \"Skirmisher\", \"Cleric\" … (did you mean \"Stone Bearer\"?)."
        },
        {
            """{"fields": [{"kind": "full", "carried_by": "Skirmisher"}]}""",
            "antimagic fields item 1: carried_by \"Skirmisher\" has count 6; a field is carried by one creature, so split it: one entry with count 1 and its own name, " +
            "the rest in another entry."
        },
        {
            """{"fields": [COVERS, {"kind": "full", "object": {"ac": 17, "hp": 45}}]}""",
            "antimagic fields item 2: a free-standing object needs side, \"party\" or \"enemies\"."
        },
        {
            """{"fields": [{"kind": "full", "carried_by": "Stone Bearer", "object": {"side": "enemies", "ac": 17, "hp": 45}}]}""",
            "antimagic fields item 1: a carried object takes no side or position; it drops into its carrier's line."
        },
        {
            """{"fields": [COVERS, {"kind": "full", "object": {"side": "enemies", "position": "middle", "ac": 17, "hp": 45}}]}""",
            "antimagic fields item 2: object position \"middle\" is not a value; give \"front\" or \"back\"."
        },
        // Lane POLISH P12 (check AN1): Stage 1's synonym table first ("foes", "players", "melee"), then edit distance.
        {
            """{"fields": [{"kind": "full", "covers": "foes"}]}""",
            "antimagic fields item 1: covers \"foes\" is not a value (did you mean \"enemies\"?); give \"all\", \"party\" or \"enemies\"."
        },
        {
            """{"fields": [COVERS, {"kind": "full", "object": {"side": "players", "ac": 17, "hp": 45}}]}""",
            "antimagic fields item 2: object side \"players\" is not a value (did you mean \"party\"?); give \"party\" or \"enemies\"."
        },
        {
            """{"fields": [COVERS, {"kind": "full", "object": {"side": "enemies", "position": "melee", "ac": 17, "hp": 45}}]}""",
            "antimagic fields item 2: object position \"melee\" is not a value (did you mean \"front\"?); give \"front\" or \"back\"."
        },
        {
            """{"fields": [COVERS, {"kind": "full", "object": {"side": "enemies", "ac": 17, "hp": 45, "burst": {"dice": "6d6", "type": "force"}}}]}""",
            "antimagic fields item 2: object burst needs dice, type, save and dc (it has dice and type), e.g. {\"dice\": \"6d6\", \"type\": \"force\", \"save\": \"dex\", \"dc\": 15}."
        },
        {
            """{"fields": [COVERS, {"kind": "full", "object": {"side": "enemies", "ac": 17, "hp": 45, "immune": ["spell"]}}]}""",
            "antimagic fields item 2: object immune \"spell\" is not a value; give damage types or \"spells\" (did you mean \"spells\"?)."
        },
        { """{"fields": [{"kind": "full", "covers": "all", "concentration": true}]}""", "antimagic fields item 1: concentration goes with carried_by only." },
        {
            """{"creatures": [{"name": "Stone Bearr", "ignores_fields": true}]}""",
            "antimagic creatures item 1: name \"Stone Bearr\" matches no entry; entries are \"Stone Bearer\", \"Skirmisher\", \"Cleric\" … (did you mean \"Stone Bearer\"?)."
        },
        {
            """{"creatures": [{"name": "Stone Bearer", "absorbs_spells": {"max_level": 10, "temp_hp": 15}}]}""",
            "antimagic creatures item 1: absorbs_spells max_level 10 is out of range; give 0-9."
        },
        {
            """{"creatures": [{"name": "Stone Bearer", "absorbs_spells": {"max_level": 3, "temp_hp": 0}}]}""",
            "antimagic creatures item 1: absorbs_spells temp_hp 0 is out of range; give 1-100."
        },
        {
            """{"creatures": [{"name": "Stone Bearer", "ignores_fields": true}, {"name": "Skirmisher", "ignores_fields": true}]}""",
            "antimagic creatures item 2: name \"Skirmisher\" has count 6; creature traits go on one creature, so split it: one entry with count 1 and its own name, " +
            "the rest in another entry."
        },
        {
            """{"fields": [COVERS, COVERS, COVERS, COVERS, COVERS]}""",
            "antimagic: at most 4 fields and 8 creatures (it has 5 fields)."
        },
    };

    /// <summary>Contract A1.4's refusals, the examples as written, each alone in its call.</summary>
    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task Antimagic_EveryRefusal_ComesBackNamingTheItem(string antimagic, string message)
    {
        Assert.Equal(Prefix + message, await Error(Call(antimagic.Replace("COVERS", Covers, StringComparison.Ordinal))));
    }

    /// <summary>An empty antimagic (no field, no creature trait) is accepted and changes nothing: the same seed gives the same text.</summary>
    [Fact]
    public async Task Antimagic_Empty_IsTheCallWithoutIt()
    {
        var without = Call("null").Replace(", \"antimagic\": null", string.Empty, StringComparison.Ordinal);

        Assert.Equal(await SimulateToolTests.SimulateAsync(_server, without),
            await SimulateToolTests.SimulateAsync(_server, Call("""{"fields": [], "creatures": []}""")));
    }

    /// <summary>
    /// Contract A3.5's encounter call is accepted; its result opens its notes with the antimagic line, which gives each
    /// object's figure (no object rows under the combatants), and stays a typical result (the size pin itself is
    /// <see cref="SimulateOutputSizeTests"/>').
    /// </summary>
    [Fact]
    public async Task Antimagic_TheEncounterCall_IsAcceptedWithItsLine()
    {
        var text = await SimulateToolTests.SimulateAsync(_server, EncounterCall);
        _output.WriteLine(text);

        Assert.Contains(
            "\n- Antimagic: Worn Stone (DC 15 check, carried by Stone Bearer) and Set Stone (DC 15 check) make a full field " +
            "where both cover (both front lines). Per fight: ", text, StringComparison.Ordinal);
        Assert.Contains("; Worn Stone dropped in ", text, StringComparison.Ordinal);
        Assert.Contains(", Set Stone ", text, StringComparison.Ordinal);
        Assert.Contains(" Rage, monk strikes and non-magical build features are untouched", text, StringComparison.Ordinal);

        // A3: the stone rule destroys the Set Stone and the bearer's hits end concentration; its absorbing mean reads 0.0 since
        // healers heal a dying ally first (POLISH P4), and the unit tests pin that it absorbs.
        Assert.Matches(@"Set Stone destroyed in \d+% \(mean round \d+\.\d\); (Worn Stone's burst[^;]*; )?Set Stone's burst, each time: [^;]*; spells absorbed \d\.\d times \(\+15 temp HP\); hits ended concentration 0\.[1-9] times\.", text);
        Assert.Contains("untouched; bursts hit only the other side's nearest line.", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\n- Worn Stone (object", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\n- Set Stone (object", text, StringComparison.Ordinal);
    }

    /// <summary>
    /// Stage 3 E3 (K3): the encounter as custom stat blocks is accepted, reads "custom block" in the From column, prints the
    /// anti-magic line and wave A's burst clause and no warnings block, and stays a typical result (at most 7,900, under
    /// the pin of 8,000). Its party win rate is pinned from this build. The build form (<see cref="EncounterCall"/>)
    /// gives 17.8% (16.19-19.54%) on the same build, so the two agree within their intervals. The forms still differ: the blocks fight with the monster turn logic (a build uses a player's), the Skirmisher's
    /// Martial Advantage lands once a turn when an ally is engaged with the target (the build's extra damage lands on every
    /// first hit), and the proficiency bonus comes from the CR (9 and 3), not from a level.
    /// </summary>
    [Fact]
    public async Task Antimagic_TheEncounterAsCustomBlocks_IsAcceptedPinnedAndTypicalSize()
    {
        var text = await SimulateToolTests.SimulateAsync(_server, CustomEncounterCall);
        _output.WriteLine($"{text.Length} characters");
        _output.WriteLine(text);

        Assert.Contains("custom block", text, StringComparison.Ordinal);
        Assert.Contains("\n- Antimagic: Worn Stone (DC 15 check, carried by Stone Bearer) and Set Stone (DC 15 check) make a full field ", text, StringComparison.Ordinal);
        Assert.Matches(@"Set Stone's burst, each time: \d+\.\d of the party caught, \d+\.\d HP removed in all, \d\.\d\d dropped to 0 HP", text);
        Assert.DoesNotContain("### What the simulation leaves out", text, StringComparison.Ordinal);
        // Taken from this build (seed 1209, 2,000 fights), not copied from the build form: the party wins 16%, 95% CI 14.46-17.67%
        // (the build form gives 17.8%, 16.19-19.54%: the same encounter within noise; 4.9% was 0.7.2's, before Deflect)
        Assert.Contains("**The party wins 16%** of 2,000 fights (95% CI 14.46–17.67%).", text, StringComparison.Ordinal);
        Assert.True(text.Length <= 7_900, $"{text.Length} characters:\n{text}");
    }

    /// <summary>Names match an entry's name, ignoring case, or its default label (an SRD monster's name).</summary>
    [Fact]
    public async Task Antimagic_NamesMatchAnEntrysNameOrItsDefaultLabel()
    {
        var text = await SimulateToolTests.SimulateAsync(_server,
            "{\"party\": [{\"name\": \"Cleric\", \"archetype\": \"cleric\", \"level\": 8}], \"enemies\": [{\"monster\": \"Ogre\"}], " +
            "\"antimagic\": {\"fields\": [{\"name\": \"Shell\", \"kind\": \"full\", \"carried_by\": \"ogre\"}], \"creatures\": [{\"name\": \"cleric\", \"ignores_fields\": true}]}, " +
            "\"iterations\": 50, \"seed\": 3}");

        Assert.Contains("\n- Antimagic: Shell (full, carried by Ogre)", text, StringComparison.Ordinal);
    }
}

/// <summary>
/// Invariant: with <c>encounter</c>, <c>antimagic</c>'s names match the stored fight's entries; with <c>from_state</c>,
/// every field starts fresh and every object at full HP, and a note says so (the tracker keeps no field state).
/// </summary>
public sealed class SimulateAntimagicEncounterTests : IAsyncLifetime
{
    private readonly McpServerHarness _server = new();

    public async Task InitializeAsync()
    {
        await _server.InitializeAsync();
        await Campaign.CharacterToolSetup.CreateDeepAsync(_server);
    }

    public Task DisposeAsync() => _server.DisposeAsync();

    private Task<string> Combat(string argumentsJson) => Campaign.ScenarioCalls.Call(_server, "combat", argumentsJson);

    private async Task StartAsync(bool initiative)
    {
        await Combat("""
            {"action": "start", "name": "Vault", "campaign": "deep", "add_party": false,
             "combatants": [{"name": "Warden", "hp": 60, "ac": 16, "side": "party", "cr": 3}, {"name": "Stone Bearer", "hp": 153, "ac": 17, "cr": 5}]}
            """);
        if (initiative)
        {
            await Combat("""{"action": "initiative", "rolls": [{"combatant": "Warden", "total": 15}, {"combatant": "Stone Bearer", "total": 12}]}""");
        }
    }

    private const string Field = """{"fields": [{"name": "Worn Stone", "kind": "full", "carried_by": "stone bearer", "object": {"ac": 17, "hp": 45}}]}""";

    [Fact]
    public async Task Encounter_AntimagicNamesMatchTheStoredFightsEntries()
    {
        await StartAsync(initiative: false);

        var text = await SimulateToolTests.SimulateAsync(_server, $$"""{"encounter": "current", "antimagic": {{Field}}, "iterations": 100, "seed": 2}""");

        Assert.Contains("\n- Antimagic: Worn Stone (full, carried by Stone Bearer).", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Antimagic in a resumed fight", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FromState_FieldsStartFresh_AndANoteSaysSo()
    {
        await StartAsync(initiative: true);
        await Combat("""{"action": "damage", "targets": ["Stone Bearer"], "amount": 30, "source": "Warden"}""");

        var text = await SimulateToolTests.SimulateAsync(_server, $$"""{"from_state": true, "antimagic": {{Field}}, "iterations": 100, "seed": 2}""");

        Assert.Contains(
            "\n- Antimagic in a resumed fight: the live fight keeps no field state, so every field starts fresh and every object at full HP.\n",
            text, StringComparison.Ordinal);
    }
}
