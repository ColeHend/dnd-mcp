using System.Text.Json;
using DndMcp.Domain.Core;
using DndMcp.Domain.Simulation;
using Xunit;

namespace DndMcp.Tests.Simulation.Stage3;

/// <summary>
/// Stage 3, lane BLOCK-C (3.1): a custom block in the Domain wiring. Its "From" text, the refusal of an edition on its entry,
/// and the three creature features (<c>ignores_fields</c>, <c>hits_end_concentration</c>, <c>absorbs_spells</c>) reaching the
/// compiled plan from the block itself, with no <c>antimagic</c> input. Blocks come from <see cref="CustomStatBlocks.Build"/>.
/// Rules cited: none; these are the tool's own rules (U-BLOCK 2.4, 2.6, 2.7).
/// </summary>
public sealed class CustomBlockWiringTests
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
    };

    private const string Claw = """{"name": "Claw", "to_hit": 7, "damage": "2d8+4", "damage_type": "slashing"}""";

    private static string BlockJson(string name, string extra = "") =>
        $$"""{"name": "{{name}}", "ac": 15, "hp": 90, "actions": [{{Claw}}]{{extra}}}""";

    private static StatBlock Block(string json, StatBlock? basis = null)
    {
        var problems = new List<string>();
        var spec = JsonSerializer.Deserialize<CustomStatBlockSpec>(json, Json)!;
        var blocks = CustomStatBlocks.Build([spec], [basis], "2024", problems, []);
        Assert.Empty(problems);
        return blocks.Single();
    }

    private static SimulationCombatant Enemy(StatBlock block, int? count = null, string? edition = null) =>
        new(new CombatantSpec { Monster = block.Name, Count = count, Edition = edition }, block);

    private static SimulationCombatant Fighter() =>
        new(new CombatantSpec { Archetype = "fighter", Level = 5, Edition = "2024" });

    private static SimulationCombatant Wizard() =>
        new(new CombatantSpec { Archetype = "wizard", Level = 5, Edition = "2024", Position = "back" });

    private static SimulationSpec Spec(IReadOnlyList<SimulationCombatant> enemies, string? antimagic = null, int iterations = 100) => new()
    {
        Party = [Fighter(), Wizard()],
        Enemies = enemies,
        Iterations = iterations,
        Edition = "2024",
        Antimagic = antimagic is null ? null : JsonSerializer.Deserialize<AntimagicSpec>(antimagic, Json),
    };

    private static string Refusal(SimulationSpec spec) => Assert.Throws<DndInputException>(() => SimulationPreparation.Prepare(spec)).Message;

    // ---- C1: From ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void From_ACustomBlock_SaysCustomBlock()
    {
        var report = Simulator.Run(Spec([Enemy(Block(BlockJson("Ash Revenant")))]), 5);

        Assert.Equal("custom block", report.Combatants.Single(c => c.Name == "Ash Revenant").Source);
    }

    [Fact]
    public void From_ACustomBlockWithABase_NamesTheBase()
    {
        var basis = TestStatBlocks.Ogre;
        var block = Block("""{"name": "Ash Revenant", "based_on": "2024/monster/ogre", "hp": 120}""", basis);
        Assert.Equal(basis.Ref, block.BasedOn);

        var report = Simulator.Run(Spec([Enemy(block)]), 5);

        Assert.Equal($"custom block (from {basis.Ref})", report.Combatants.Single(c => c.Name == "Ash Revenant").Source);
    }

    [Fact]
    public void From_AnSrdMonster_KeepsItsText()
    {
        var report = Simulator.Run(Spec([SimKit.Monster(TestStatBlocks.Ogre)]), 5);

        Assert.Equal($"monster {TestStatBlocks.Ogre.Ref}", report.Combatants.Single(c => c.Side == "enemies").Source);
    }

    // ---- C0: A4's refusal reads the ref through IsCustomRef --------------------------------------------------------------

    [Fact]
    public void Features_OnABuiltCustomBlock_PointToItsOwnBlock()
    {
        var block = Block(BlockJson("Ash Revenant"));
        var entry = new SimulationCombatant(new CombatantSpec { Monster = block.Name }, block, Features: [SimKit.Feature("""{"name": "Extra", "modifiers": [{"kind": "bonus_damage", "name": "Extra", "amount": "1d4"}]}""")]);

        var ex = Refusal(Spec([entry]));

        Assert.Contains("enemies item 1 (Ash Revenant): features go on an archetype, build or character; a custom block's features go in its custom_monsters block.", ex);
    }

    // ---- C2: CheckEntry ---------------------------------------------------------------------------------------------------

    [Fact]
    public void CheckEntry_AnEditionOnACustomBlocksEntry_IsRefused()
    {
        var block = Block(BlockJson("Ash Revenant"));
        var ex = Refusal(Spec([Enemy(block, edition: "2014")]));

        // The host puts the block's name in monster, so the entry is named by it.
        Assert.Contains($"enemies item 1 ({block.Name}): a custom block's edition goes in custom_monsters; leave edition out.", ex);
    }

    [Fact]
    public void CheckEntry_AnEditionOnAnSrdMonstersEntry_IsStillAccepted()
    {
        var entry = new SimulationCombatant(new CombatantSpec { Monster = TestStatBlocks.Ogre.Name, Edition = "2024" }, TestStatBlocks.Ogre);

        Assert.NotNull(SimulationPreparation.Prepare(Spec([entry])).Setup);
    }

    [Fact]
    public void CheckEntry_SaveProficienciesOnACustomBlocksEntry_AreRefusedAsForAnyMonster()
    {
        var block = Block(BlockJson("Ash Revenant"));
        var entry = new SimulationCombatant(new CombatantSpec { Monster = block.Name, SaveProficiencies = ["wis"] }, block);

        Assert.Contains("save_proficiencies needs a build", Refusal(Spec([entry])));
    }

    // ---- C3: the three creature features on a block ----------------------------------------------------------------------

    [Fact]
    public void Traits_OnACountSixBlock_ReachAllSixCopies_WithNoAntimagicInput()
    {
        var block = Block(BlockJson("Skirmisher", """, "traits": ["hits_end_concentration", "ignores_fields"], "absorbs_spells": {"max_level": 3, "temp_hp": 15}"""));

        var plan = SimulationPreparation.Prepare(Spec([Enemy(block, count: 6)])).Setup.Fields;

        Assert.NotNull(plan);
        Assert.Empty(plan.Fields);
        Assert.Equal(6, plan.Creatures.Length);
        Assert.Equal(6, plan.Creatures.Select(c => c.Id).Distinct().Count());
        Assert.All(plan.Creatures, c =>
        {
            Assert.True(c.IgnoresFields);
            Assert.True(c.HitsEndConcentration);
            Assert.Equal(3, c.AbsorbMaxLevel);
            Assert.Equal(15, c.AbsorbTempHp);
        });
    }

    [Fact]
    public void Traits_OnABlockWithNone_BuildNoPlan()
    {
        var plain = Block(BlockJson("Ash Revenant", """, "traits": ["magic_resistance"]"""));

        Assert.Null(SimulationPreparation.Prepare(Spec([Enemy(plain, count: 2)])).Setup.Fields);
        Assert.Null(SimulationPreparation.Prepare(Spec([Enemy(plain)], antimagic: """{"fields": [], "creatures": []}""")).Setup.Fields);
    }

    [Fact]
    public void Traits_OnlyTheCarrierEntryGetsThem()
    {
        var carrier = Block(BlockJson("Skirmisher", """, "traits": ["hits_end_concentration"]"""));
        var other = Block(BlockJson("Stone Bearer"));

        var setup = SimulationPreparation.Prepare(Spec([Enemy(carrier, count: 2), Enemy(other, count: 2)])).Setup;

        Assert.Equal(2, setup.Fields!.Creatures.Length);
        Assert.All(setup.Fields.Creatures, c => Assert.StartsWith("Skirmisher", setup.Templates[c.Id].Label));
    }

    [Fact]
    public void Traits_AlsoNamedInAntimagicCreatures_AreTheUnion()
    {
        var block = Block(BlockJson("Skirmisher", """, "traits": ["ignores_fields"], "absorbs_spells": {"max_level": 3, "temp_hp": 15}"""));
        var antimagic = """{"creatures": [{"name": "Skirmisher", "hits_end_concentration": true, "absorbs_spells": {"max_level": 3, "temp_hp": 15}}]}""";

        var creature = Assert.Single(SimulationPreparation.Prepare(Spec([Enemy(block)], antimagic)).Setup.Fields!.Creatures);

        Assert.True(creature.IgnoresFields);
        Assert.True(creature.HitsEndConcentration);
        Assert.Equal(3, creature.AbsorbMaxLevel);
        Assert.Equal(15, creature.AbsorbTempHp);
    }

    [Fact]
    public void Traits_AbsorbsSpellsGivenOnceInAntimagic_AndNotOnTheBlock_StaysAsGiven()
    {
        var block = Block(BlockJson("Skirmisher", """, "traits": ["ignores_fields"]"""));
        var antimagic = """{"creatures": [{"name": "Skirmisher", "absorbs_spells": {"max_level": 5, "temp_hp": 20}}]}""";

        var creature = Assert.Single(SimulationPreparation.Prepare(Spec([Enemy(block)], antimagic)).Setup.Fields!.Creatures);

        Assert.True(creature.IgnoresFields);
        Assert.Equal(5, creature.AbsorbMaxLevel);
        Assert.Equal(20, creature.AbsorbTempHp);
    }

    [Fact]
    public void Traits_TwoDifferentAbsorbsSpells_AreRefused()
    {
        var block = Block(BlockJson("Skirmisher", """, "absorbs_spells": {"max_level": 3, "temp_hp": 15}"""));
        var antimagic = """{"creatures": [{"name": "Skirmisher", "absorbs_spells": {"max_level": 5, "temp_hp": 20}}]}""";

        var ex = Refusal(Spec([Enemy(block)], antimagic));

        Assert.Contains("Skirmisher has absorbs_spells in both custom_monsters (max_level 3, temp_hp 15) and antimagic creatures (max_level 5, temp_hp 20); give it once.", ex);
    }

    [Fact]
    public void Traits_IgnoresFieldsAlone_BuildsNoPlan_WithoutAField()
    {
        var block = Block(BlockJson("Skirmisher", """, "traits": ["ignores_fields"]"""));

        Assert.Null(SimulationPreparation.Prepare(Spec([Enemy(block, count: 2)])).Setup.Fields);

        // With a field the trait is still given to every copy.
        var withField = SimulationPreparation.Prepare(Spec([Enemy(block, count: 2)], """{"fields": [{"kind": "full", "covers": "all"}]}""")).Setup.Fields!;
        Assert.Equal(2, withField.Creatures.Count(c => c.IgnoresFields));
    }

    [Fact]
    public void Echo_ACountSixBlockWithHitsEndConcentration_GivesOneRow_AndTheResultStaysSmall()
    {
        var six = Block(BlockJson("Skirmisher", """, "traits": ["hits_end_concentration"]"""));
        var one = Block(BlockJson("Skirmisher", """, "traits": ["hits_end_concentration"]"""));

        var rows = Simulator.Run(Spec([Enemy(six, count: 6)]), 3).Policies.Where(p => p.Name.StartsWith("Skirmisher", StringComparison.Ordinal)).ToList();
        var single = Simulator.Run(Spec([Enemy(one)]), 3).Policies.Where(p => p.Name.StartsWith("Skirmisher", StringComparison.Ordinal)).ToList();

        var row = Assert.Single(rows);
        Assert.Equal("Skirmisher", row.Name);
        Assert.Equal(single.Single(), row);
    }

    [Fact]
    public void Traits_TheAntimagicCountRefusal_StaysForACreatureNamedWithCopies()
    {
        var block = Block(BlockJson("Skirmisher", """, "traits": ["ignores_fields"]"""));
        var antimagic = """{"creatures": [{"name": "Skirmisher", "ignores_fields": true}]}""";

        Assert.Contains("has count 2", Refusal(Spec([Enemy(block, count: 2)], antimagic)));
    }

    /// <summary>
    /// The feature on a block and the same feature given through <c>antimagic.creatures</c> on a one-copy entry are the same
    /// plan, so one seed gives the same numbers (the wizard's concentration spells are what the trait aims at).
    /// </summary>
    [Fact]
    public void Traits_HitsEndConcentration_OnABlock_PlaysLikeTheSameTraitInAntimagicCreatures()
    {
        var withTrait = Block(BlockJson("Stone Bearer", """, "traits": ["hits_end_concentration"]"""));
        var without = Block(BlockJson("Stone Bearer"));

        var viaBlock = Simulator.Run(Spec([Enemy(withTrait)], iterations: 200), 42);
        var viaInput = Simulator.Run(Spec([Enemy(without)], """{"creatures": [{"name": "Stone Bearer", "hits_end_concentration": true}]}""", 200), 42);
        var neither = Simulator.Run(Spec([Enemy(without)], iterations: 200), 42);

        Assert.Equal(viaInput.PartyWins.Count, viaBlock.PartyWins.Count);
        Assert.Equal(viaInput.PartyDefeated.Count, viaBlock.PartyDefeated.Count);
        Assert.Equal(JsonSerializer.Serialize(viaInput.Rounds), JsonSerializer.Serialize(viaBlock.Rounds));
        Assert.Contains(viaBlock.RunNotes, n => n.StartsWith("Antimagic creature traits, per fight: ", StringComparison.Ordinal));
        Assert.DoesNotContain(neither.RunNotes, n => n.StartsWith("Antimagic creature traits", StringComparison.Ordinal));
    }
}
