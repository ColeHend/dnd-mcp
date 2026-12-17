using System.Text.Json;
using DndMcp.Domain.Core;
using DndMcp.Domain.Features;
using DndMcp.Domain.Simulation;
using Xunit;
using K = DndMcp.Domain.Simulation.StatBlockValues;

namespace DndMcp.Tests.Simulation.Stage3;


/// <summary>
/// Stage 3 item 3.5: <c>policies creatures</c> gives one entry, or one creature, its own targeting policy in place of its
/// side's. The map must read by the labels the simulator gives, change nothing for a creature it does not name, keep to the
/// order the engine already picks in (a creature's policy replaces its side's only at the last step), and be refused in
/// words a small model can act on.
/// </summary>
public sealed class CreatureTargetingTests
{
    private static readonly SimulationCombatant Fighter = SimKit.Pc(SimKit.Fighter2024, hp: 44, ac: 18, name: "Fighter");

    private static PolicySpec Creatures(params (string Key, string Policy)[] map) =>
        new() { Creatures = map.ToDictionary(m => m.Key, m => m.Policy) };

    private static string Refusal(SimulationSpec spec) => Assert.Throws<DndInputException>(() => SimulationPreparation.Prepare(spec)).Message;

    private static string Row(PolicyEcho e) => $"- {e.Name} {e.Value}: {e.Meaning}";

    private static SimulationCombatant Cleric => SimKit.Pc("""
        { "name": "Cleric", "edition": "2024", "level": 5, "abilities": {"wis": 16},
          "attacks": [{ "name": "Mace", "damage": "1d6", "damage_type": "bludgeoning", "properties": ["melee"] }],
          "modifiers": [{ "kind": "heal", "name": "Cure Wounds", "dice": "2d8", "amount": "wis" }] }
        """, hp: 30, ac: 18, name: "Cleric");

    private static SimulationCombatant Warlock => SimKit.Pc("""
        { "name": "Warlock", "edition": "2024", "level": 5, "abilities": {"cha": 16},
          "attacks": [{ "name": "Pact blade", "damage": "1d8", "damage_type": "slashing", "properties": ["melee"] }],
          "modifiers": [{ "kind": "extra_damage", "name": "Hex", "dice": "1d6", "type": "necrotic", "concentration": true }] }
        """, hp: 30, ac: 18, name: "Warlock");

    [Theory]
    [InlineData("focus_fire", "Commoner")]
    [InlineData("threat", "Fighter")]
    [InlineData("healer_first", "Cleric")]
    [InlineData("break_concentration", "Warlock")]
    public void PartyTargeting_PicksPerPolicy(string policy, string expected)
    {
        var hero = SimKit.Pc(SimKit.Fighter2024, hp: 44, ac: 18, name: "Hero");
        var enemies = new[] { SimKit.Pc(SimKit.Commoner, hp: 4, ac: 10, name: "Commoner"), Fighter, Cleric, Warlock };
        var fight = Scripted.Begin([hero], enemies, policies: new PolicySpec { Party = policy });

        Assert.Equal(expected, fight.PickTarget(fight.Named("Hero"), melee: true)!.Label);
    }

    [Fact]
    public void CreaturePolicy_BeatsItsSide_AndOnlyForItsOwnCreatures()
    {
        // Three party members at different HP. Enemy "Keyed" is on focus_fire, "Other" keeps the side's spread.
        var party = new[] { SimKit.Pc(SimKit.Commoner, hp: 4, ac: 10, name: "Low"), SimKit.Pc(SimKit.Commoner, hp: 20, ac: 10, name: "Mid"), SimKit.Pc(SimKit.Commoner, hp: 40, ac: 10, name: "High") };
        var enemies = new[] { SimKit.Pc(SimKit.Fighter2024, hp: 50, ac: 15, name: "Keyed"), SimKit.Pc(SimKit.Fighter2024, hp: 50, ac: 15, name: "Other") };
        var spec = SimKit.Spec(party, enemies, policies: new PolicySpec { Enemies = "spread", Creatures = new Dictionary<string, string> { ["keyed"] = "focus_fire" } });
        var fight = Scripted.Begin(spec);
        var keyed = fight.Named("Keyed");
        var other = fight.Named("Other");

        var keyedPicks = Enumerable.Range(0, 50).Select(_ => fight.PickTarget(keyed, melee: true)!.Label).ToList();
        var otherPicks = Enumerable.Range(0, 50).Select(_ => fight.PickTarget(other, melee: true)!.Label).ToList();

        Assert.All(keyedPicks, l => Assert.Equal("Low", l));
        Assert.Contains(otherPicks, l => l != "Low"); // a miss has odds of about (1/3)^50
    }

    [Fact]
    public void Labels_AreTheSimulatorsOwn_AndACopyKeyBeatsItsEntryKey()
    {
        var entries = new[] { SimKit.Monster(TestStatBlocks.Goblin, count: 2, name: "Goblin"), SimKit.Monster(TestStatBlocks.Goblin, count: 1, name: "Goblin") };
        string?[]? Own(params (string, string)[] map) => SimulationPreparation.Prepare(SimKit.Spec([Fighter], entries, policies: Creatures(map))).Setup.CreatureTargeting;
        var templates = SimulationPreparation.Prepare(SimKit.Spec([Fighter], entries)).Setup.Templates;

        // The labels are computed from the templates, not assumed: an entry key covers every Goblin, a copy key beats it.
        var expected = templates.Select(t => t.Side == 0 ? null : t.Label.ToLowerInvariant() switch { "goblin 2" => "spread", "goblin 3" => "threat", _ => "focus_fire" }).ToArray();
        Assert.Equal(["Fighter", "Goblin", "Goblin 2", "Goblin 3"], templates.Select(t => t.Label));
        Assert.Equal(expected, Own(("Goblin", "focus_fire"), ("Goblin 2", "spread"), ("goblin 3", "threat")));
        Assert.Equal(expected, Own(("goblin 3", "threat"), ("Goblin 2", "spread"), ("Goblin", "focus_fire")));
    }

    [Fact]
    public void AnEmptyMap_IsNoMap()
    {
        var spec = SimKit.Spec([Fighter], [SimKit.Monster(TestStatBlocks.Ogre)], policies: new PolicySpec { Creatures = new Dictionary<string, string>() });

        var run = SimulationPreparation.Prepare(spec);

        Assert.Null(run.Setup.CreatureTargeting);
        Assert.Equal(["party", "enemies", "legendary_resistance", "healing", "finish_downed", "pcs_win_ties"], run.Policies.Select(p => p.Name));
    }

    [Fact]
    public void RestatingEachSidesOwnPolicy_ChangesNothing()
    {
        var plain = SimKit.Spec([Fighter], [SimKit.Monster(TestStatBlocks.Ogre, count: 2), SimKit.Monster(TestStatBlocks.Goblin, count: 4)], iterations: 300);
        var restated = SimKit.Spec(
            [Fighter], [SimKit.Monster(TestStatBlocks.Ogre, count: 2), SimKit.Monster(TestStatBlocks.Goblin, count: 4)], iterations: 300,
            policies: Creatures(("Fighter", "focus_fire"), ("Ogre", "spread"), ("Goblin", "spread")));

        Assert.Equal(WithoutPolicies(Simulator.Run(plain, 7)), WithoutPolicies(Simulator.Run(restated, 7)));
    }

    private static string WithoutPolicies(SimulationReport report) => JsonSerializer.Serialize(report with { Policies = [] });

    [Fact]
    public void TheEncounter_BearerOnBreakConcentrationAndSkirmishersOnSpread_IsTheNoMapRun()
    {
        // The Bearer has hits_end_concentration and only weapon attacks, so its draws are the same as its side's spread.
        var plain = Stage2.AntimagicEncounterTests.Spec(300);
        var mapped = Stage2.AntimagicEncounterTests.Spec(300);
        mapped = new SimulationSpec
        {
            Party = mapped.Party, Enemies = mapped.Enemies, Iterations = mapped.Iterations, Edition = mapped.Edition, Antimagic = mapped.Antimagic,
            Policies = Creatures(("Stone Bearer", "break_concentration"), ("Skirmisher", "spread")),
        };

        Assert.Equal(WithoutPolicies(Simulator.Run(plain, 1209)), WithoutPolicies(Simulator.Run(mapped, 1209)));
    }

    [Fact]
    public void Sensitivity_FlipsEveryEnemy_OverridesIncluded_AndKeepsPartyOverrides()
    {
        var enemies = new[] { SimKit.Monster(TestStatBlocks.Ogre, count: 2), SimKit.Monster(TestStatBlocks.Goblin, count: 4) };
        static SimulationSpec Sens(IReadOnlyList<SimulationCombatant> enemies, PolicySpec? policies) =>
            new() { Party = [Fighter], Enemies = enemies, Iterations = 200, Policies = policies, Sensitivity = true };
        var plain = Simulator.Run(Sens(enemies, null), 5);
        var overridden = Simulator.Run(Sens(enemies, Creatures(("Ogre", "threat"))), 5);

        Assert.Equal(JsonSerializer.Serialize(plain.Sensitivity), JsonSerializer.Serialize(overridden.Sensitivity));

        var both = SimulationPreparation.Prepare(Sens(enemies, Creatures(("Ogre", "threat"), ("Fighter", "spread"))));
        var sens = both.Sensitivity!.CreatureTargeting!;
        Assert.Equal("spread", sens[0]);
        Assert.All(sens.Skip(1), p => Assert.Null(p));
        Assert.Null(SimulationPreparation.Prepare(Sens(enemies, Creatures(("Ogre", "threat")))).Sensitivity!.CreatureTargeting);
    }

    [Fact]
    public void AMonsterSaveOnTwoCreatures_KeyedFocusFire_TakesTheTwoLowestHp()
    {
        var blast = TestStatBlocks.Create("Blaster", 12, 100, "10d10", (10, 10, 10, 10, 10, 10),
            [TestStatBlocks.SaveAction("Bolts", "dex", 30, "20", "fire", targets: 2)], initiative: 20);
        var party = new[] { SimKit.Pc(SimKit.Commoner, hp: 100, ac: 10, name: "A"), SimKit.Pc(SimKit.Commoner, hp: 90, ac: 10, name: "B"), SimKit.Pc(SimKit.Commoner, hp: 80, ac: 10, name: "C"), SimKit.Pc(SimKit.Commoner, hp: 70, ac: 10, name: "D") };
        for (ulong seed = 1; seed <= 20; seed++)
        {
            var fight = Scripted.Begin(
                SimKit.Spec(party, [SimKit.Monster(blast)], policies: new PolicySpec { Enemies = "spread", Creatures = new Dictionary<string, string> { ["Blaster"] = "focus_fire" } }), seed);
            fight.TakeTurn(fight.Named("Blaster"));

            Assert.True(fight.Named("D").Hp < 70 && fight.Named("C").Hp < 80, $"seed {seed}");
            Assert.True(fight.Named("A").Hp == 100 && fight.Named("B").Hp == 90, $"seed {seed}");
        }
    }

    [Fact]
    public void CleaveSecondTarget_UnderACreatureKey_IsTheLowestHpOne()
    {
        const string cleaver = """
            { "name": "Cleaver", "edition": "2024", "level": 5, "abilities": {"str": 10},
              "attacks": [{ "name": "Greataxe", "to_hit": {"total": 30}, "damage": "1d6", "damage_type": "slashing", "properties": ["melee", "heavy", "two-handed"], "mastery": "cleave" }] }
            """;
        var enemies = new[] { SimKit.Monster(TestStatBlocks.Ogre, name: "Bottom", hp: 100), SimKit.Monster(TestStatBlocks.Ogre, name: "Middle", hp: 200), SimKit.Monster(TestStatBlocks.Ogre, name: "Top", hp: 300) };
        var cleaves = 0;
        for (ulong seed = 1; seed <= 12; seed++)
        {
            var spec = SimKit.Spec([SimKit.Pc(cleaver, hp: 50, ac: 15, name: "Cleaver")], enemies,
                policies: new PolicySpec { Party = "spread", Creatures = new Dictionary<string, string> { ["Cleaver"] = "focus_fire" } });
            var fight = new Fight(SimulationPreparation.Prepare(spec).Setup);
            var log = new CombatLog(1_000_000);
            fight.Begin(seed, log);
            fight.TakeTurn(fight.Named("Cleaver"));
            var text = log.Finish(string.Empty);
            if (text.Contains("(Cleave attack) vs", StringComparison.Ordinal))
            {
                cleaves++;
                Assert.Contains("(Cleave attack) vs Middle", text, StringComparison.Ordinal);
            }
        }

        Assert.True(cleaves > 0);
    }

    [Fact]
    public void Compare_TheVariantKeepsTheMap()
    {
        var spec = SimKit.Spec([Fighter], [SimKit.Monster(TestStatBlocks.Ogre)], policies: Creatures(("Ogre", "threat")),
            compare: new CompareSpec { Member = 1, Feature = new FeatureSpec { Name = "Plus Two", Modifiers = [new ModifierSpec { Kind = "to_hit", Amount = 2 }] } });

        var run = SimulationPreparation.Prepare(spec);

        Assert.NotNull(run.Variant);
        Assert.Equal(run.Setup.CreatureTargeting, run.Variant!.CreatureTargeting);
    }

    [Fact]
    public void QuotedValue_KeepsTheMap()
    {
        var spec = SimKit.Spec([Fighter], [SimKit.Monster(TestStatBlocks.Ogre)],
            policies: new PolicySpec { Enemies = "\"spread\"", Creatures = new Dictionary<string, string> { ["Ogre"] = "threat" } });

        var run = SimulationPreparation.Prepare(spec);

        Assert.Contains(run.InputNotes!, n => n.StartsWith("Read as: policies enemies", StringComparison.Ordinal));
        Assert.Equal("threat", run.Setup.CreatureTargeting![1]);
        Assert.Contains("- Ogre threat: the reachable enemy with the highest expected damage per round", run.Policies.Select(Row));
    }

    [Fact]
    public void AMapSentAsAJsonString_IsRead_AndOtherStringsAreRefused()
    {
        var spec = SimKit.Spec([Fighter], [SimKit.Monster(TestStatBlocks.Ogre)], policies: new PolicySpec { Creatures = JsonSerializer.SerializeToElement("{\"Ogre\": \"threat\"}") });
        var run = SimulationPreparation.Prepare(spec);

        Assert.Contains("Read as: policies creatures was a JSON string; read it as the object it holds.", run.InputNotes!);
        Assert.Equal("threat", run.Setup.CreatureTargeting![1]);

        var refused = Refusal(SimKit.Spec([Fighter], [SimKit.Monster(TestStatBlocks.Ogre)], policies: new PolicySpec { Creatures = JsonSerializer.SerializeToElement("Ogre") }));
        Assert.Contains("policies creatures must be an object of entry names to targeting policies, e.g. {\"Ogre\": \"focus_fire\"}.", refused);
        Assert.Contains("must be an object", Refusal(SimKit.Spec([Fighter], [SimKit.Monster(TestStatBlocks.Ogre)], policies: new PolicySpec { Creatures = JsonSerializer.SerializeToElement(new[] { 1 }) })));
    }

    [Fact]
    public void Refusals_AreTheExactTexts()
    {
        var enemies = new[] { SimKit.Monster(TestStatBlocks.Ogre, name: "Stone Bearer"), SimKit.Monster(TestStatBlocks.Goblin, count: 6, name: "Skirmisher") };
        string Refuse(string json) => Refusal(SimKit.Spec([Fighter], enemies, policies: new PolicySpec { Creatures = JsonDocument.Parse(json).RootElement.Clone() }));

        Assert.Contains("policies creatures \"Skirmisher\": give the policy as a string, e.g. \"spread\".", Refuse("{\"Skirmisher\": 3}"));
        Assert.Contains("policies creatures \"Stone Bearr\" matches no entry; entries are \"Stone Bearer\", \"Skirmisher\", \"Fighter\" (did you mean \"Stone Bearer\"?).", Refuse("{\"Stone Bearr\": \"spread\"}"));
        Assert.Contains("policies creatures \"Stone Bearer\": \"concentration\" is not a targeting policy (did you mean break_concentration?); give focus_fire, spread, threat, healer_first or break_concentration.", Refuse("{\"Stone Bearer\": \"concentration\"}"));
        Assert.Contains("policies creatures \"skirmisher\" names the same creatures as \"Skirmisher\"; give each once.", Refuse("{\"Skirmisher\": \"spread\", \"skirmisher\": \"threat\"}"));
        Assert.Contains("policies creatures must be an object of entry names to targeting policies, e.g. {\"Stone Bearer\": \"focus_fire\"}.", Refusal(SimKit.Spec([Fighter], enemies, policies: new PolicySpec { Creatures = JsonDocument.Parse("true").RootElement.Clone() })));
        Assert.Contains("policies party \"focus\" is not a targeting policy (did you mean focus_fire?); give focus_fire, spread, threat, healer_first or break_concentration.",
            Refusal(SimKit.Spec([Fighter], enemies, policies: new PolicySpec { Party = "focus" })));
    }

    [Fact]
    public void AHugeCount_WithAMap_IsRefusedForItsCount_NotLooped()
    {
        var spec = SimKit.Spec([Fighter], [new SimulationCombatant(new CombatantSpec { Name = "Goblin", Monster = "Goblin", Count = 2_000_000_000 }, TestStatBlocks.Goblin)], policies: Creatures(("Goblin", "focus_fire")));

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var message = Refusal(spec);

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5));
        Assert.Contains("count is", message, StringComparison.Ordinal);
    }

    [Fact]
    public void EchoRows_AreExact()
    {
        var fields = Stage2.AntimagicEncounterTests.Spec(10);

        string[] Rows(PolicySpec? policies) => SimulationPreparation.Prepare(new SimulationSpec
        {
            Party = fields.Party, Enemies = fields.Enemies, Iterations = 10, Edition = "2024", Antimagic = fields.Antimagic, Policies = policies,
        }).Policies.Select(Row).Skip(2).Where(r => !r.StartsWith("- legendary", StringComparison.Ordinal) && !r.StartsWith("- healing", StringComparison.Ordinal)
            && !r.StartsWith("- finish", StringComparison.Ordinal) && !r.StartsWith("- pcs", StringComparison.Ordinal)).ToArray();

        Assert.Equal(["- Stone Bearer spread: concentrating enemies first (hits_end_concentration), then at random"], Rows(null));
        Assert.Equal(
            ["- Stone Bearer break_concentration: concentrating enemies first, then at random", "- Skirmisher spread: a reachable enemy at random for each turn"],
            Rows(Creatures(("Stone Bearer", "break_concentration"), ("Skirmisher", "spread"))));
        Assert.Equal(
            ["- Stone Bearer focus_fire: concentrating enemies first (hits_end_concentration), then the lowest current HP"],
            Rows(Creatures(("Stone Bearer", "focus_fire"))).Take(1));
        Assert.Equal(
            ["- Skirmisher focus_fire: the reachable enemy with the lowest current HP", "- Stone Bearer spread: concentrating enemies first (hits_end_concentration), then at random"],
            Rows(Creatures(("Skirmisher", "focus_fire"))));
    }

    [Fact]
    public void EchoRows_ABuildOnSpreadPicksPerTurn_AMonsterPerAttack()
    {
        var run = SimulationPreparation.Prepare(SimKit.Spec(
            [SimKit.Pc(SimKit.Fighter2024, hp: 44, ac: 18, name: "Skirmisher")], [SimKit.Monster(TestStatBlocks.Ogre)],
            policies: Creatures(("Skirmisher", "spread"), ("Ogre", "spread"))));

        var rows = run.Policies.Select(Row).ToList();

        Assert.Contains("- Skirmisher spread: a reachable enemy at random for each turn", rows);
        Assert.Contains("- Ogre spread: a reachable enemy at random for each attack", rows);
    }

    [Fact]
    public void EchoRows_APlaceholderGetsNoTraitRow_AndItsKeyIsAcceptedSilently()
    {
        var json = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
        var antimagic = JsonSerializer.Deserialize<AntimagicSpec>(
            """{"creatures": [{"name": "Gone", "hits_end_concentration": true}, {"name": "Live", "hits_end_concentration": true}]}""", json);
        var gone = new SimulationCombatant(new CombatantSpec { Name = "Gone" }, Start: new CombatantStart { Placeholder = true });
        var live = SimKit.Pc(SimKit.Fighter2024, hp: 44, ac: 18, name: "Live");
        var spec = new SimulationSpec
        {
            Party = [Fighter], Enemies = [SimKit.Monster(TestStatBlocks.Ogre), gone, live], Iterations = 10, Antimagic = antimagic,
            Policies = Creatures(("Gone", "threat")),
        };

        var run = SimulationPreparation.Prepare(spec);
        var rows = run.Policies.Select(Row).ToList();

        Assert.DoesNotContain(rows, r => r.StartsWith("- Gone", StringComparison.Ordinal));
        Assert.Contains("- Live spread: concentrating enemies first (hits_end_concentration), then at random", rows);
        Assert.Null(run.Setup.CreatureTargeting);
    }

    private static readonly System.Reflection.MethodInfo ActionValue =
        typeof(Fight).GetMethod("ActionValue", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;

    // The two monster valuation lines (Fight.Monster.cs, the attack and the kill-aimed value) read the creature's own policy.
    private static void AssertValuationFollowsTheCreature(StatBlock block, string action)
    {
        SimulationCombatant[] party =
        [
            SimKit.Pc(SimKit.Commoner, hp: 5, ac: 8, name: "Low"),
            SimKit.Pc(SimKit.Fighter2024, hp: 25, ac: 22, name: "Mid"),
            SimKit.Pc(SimKit.Fighter2024, hp: 200, ac: 25, name: "High"),
        ];

        double Value(PolicySpec policies)
        {
            var fight = Scripted.Begin(SimKit.Spec(party, [SimKit.Monster(block)], policies: policies), 3);
            var m = fight.Named(block.Name);
            var a = m.T.Actions.Concat(m.T.Limited).First(x => x.Name == action);
            return (double)ActionValue.Invoke(fight, [m, a, 0])!;
        }

        var keyed = Value(new PolicySpec { Enemies = "spread", Creatures = new Dictionary<string, string> { [block.Name] = "focus_fire" } });
        var sideFocus = Value(new PolicySpec { Enemies = "focus_fire" });
        var sideSpread = Value(new PolicySpec { Enemies = "spread" });
        var keyedSpread = Value(new PolicySpec { Enemies = "focus_fire", Creatures = new Dictionary<string, string> { [block.Name] = "spread" } });
        Assert.NotEqual(sideFocus, sideSpread);
        Assert.Equal(sideFocus, keyed);
        Assert.Equal(sideSpread, keyedSpread);
    }

    [Fact]
    public void AttackValuation_UsesTheCreaturesPolicy() => AssertValuationFollowsTheCreature(TestStatBlocks.Ogre, TestStatBlocks.Ogre.Actions[0].Name);

    [Fact]
    public void KillAimedValuation_UsesTheCreaturesPolicy()
    {
        var word = TestStatBlocks.SaveAction("Word", "wis", 30, "1d4", "psychic") with { KillAtOrBelowHp = 30 };
        AssertValuationFollowsTheCreature(TestStatBlocks.Create("Killer", 12, 100, "10d10", (10, 10, 10, 10, 10, 10), [word]), "Word");
    }
}
