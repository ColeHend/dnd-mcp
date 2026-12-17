using System.Text.Json;
using DndMcp.Domain.Simulation;
using Xunit;
using K = DndMcp.Domain.Simulation.StatBlockValues;

namespace DndMcp.Tests.Simulation.Stage3;

/// <summary>
/// Stage 3 S6 (lane SURFACE, plan D13): three more things a result's text leaves out when a fight does not need them,
/// each only in the Markdown. The report's <c>Assumptions</c> and <c>Policies</c> keep every row, so the serialized report
/// (hashed by every golden) is byte for byte what it was; the report's <c>[JsonIgnore]</c> members carry what to leave out.
/// </summary>
public sealed class SurfaceIdleTests
{
    private const ulong Seed = 11;

    private static readonly SimulationCombatant Fighter = SimKit.Pc(SimKit.Fighter2024, hp: 44, ac: 18, name: "Fighter");

    private static SimulationReport Run(params SimulationCombatant[] enemies) =>
        Simulator.Run(SimKit.Spec([Fighter], enemies, iterations: 20), Seed);

    // A monster whose hit frightens: the one condition the frightened line is about (and the monster line's second sentence).
    private static StatBlock Frightener => TestStatBlocks.Create("Frightener", 12, 30, "4d8+12", (14, 12, 16, 8, 10, 10),
        [TestStatBlocks.Attack("Glare", 4, "1d6+2", "psychic", onHit: [new ActionEffect
        {
            Kind = K.EffectKinds.Save,
            Save = new SaveSpec("wis", 12, K.OnSuccess.None),
            Condition = new ConditionEffect { Condition = "frightened", Duration = K.Durations.UntilStartOfSourceTurn },
        }])]);

    [Fact]
    public void Run_OgresOnly_MarkTheFrightenedLineIdleAndKeepItInTheAssumptions()
    {
        // Two ogres frighten and charm no one: the line about frightened and charmed says nothing here.
        var report = Run(SimKit.Monster(TestStatBlocks.Ogre, count: 2));

        Assert.Contains(SimulationPreparation.FrightenedLine, report.IdleAssumptions);
        Assert.Contains(SimulationPreparation.FrightenedLine, report.Assumptions);
    }

    [Fact]
    public void Run_AMonsterThatFrightens_DoesNotMarkTheFrightenedLineIdle()
    {
        var report = Run(SimKit.Monster(Frightener));

        Assert.DoesNotContain(SimulationPreparation.FrightenedLine, report.IdleAssumptions);
    }

    [Fact]
    public void Run_NoLegendaryResistance_MarksThePolicyRowIdleAndTheJsonKeepsIt()
    {
        var report = Run(SimKit.Monster(TestStatBlocks.Ogre));

        Assert.Equal(["legendary_resistance"], report.IdlePolicies);
        Assert.Contains(report.Policies, p => p.Name == "legendary_resistance");
        Assert.Contains("\"legendary_resistance\"", JsonSerializer.Serialize(report), StringComparison.Ordinal);
    }

    [Fact]
    public void Run_ACreatureWithLegendaryResistance_KeepsThePolicyRow()
    {
        var report = Run(SimKit.Monster(TestStatBlocks.Sandbag(legendaryResistance: 3)));

        Assert.Empty(report.IdlePolicies);
    }

    [Fact]
    public void Run_MonstersThatImposeNoCondition_PrintTheMonsterLineAsItsFirstSentence()
    {
        var report = Run(SimKit.Monster(TestStatBlocks.Ogre, count: 2));

        var shorter = Assert.Single(report.ShortAssumptions);
        Assert.Equal(SimulationPreparation.MonsterBehaviourLine, shorter.Key);
        Assert.Equal(SimulationPreparation.MonsterBehaviourShort, shorter.Value);
        // The short form is the whole line cut before its second sentence, so a change to the line shows here.
        Assert.StartsWith(SimulationPreparation.MonsterBehaviourShort + " A condition an action imposes", SimulationPreparation.MonsterBehaviourLine, StringComparison.Ordinal);
        Assert.Contains(SimulationPreparation.MonsterBehaviourLine, report.Assumptions);
    }

    [Fact]
    public void Run_AMonsterThatImposesACondition_PrintsTheMonsterLineWhole()
    {
        Assert.Empty(Run(SimKit.Monster(TestStatBlocks.Wolf)).ShortAssumptions);
        Assert.Empty(Run(SimKit.Monster(Frightener)).ShortAssumptions);
    }

    [Fact]
    public void Run_BuildsOnly_HaveNoShortFormBecauseTheWholeLineIsIdle()
    {
        var rival = SimKit.Pc(SimKit.Fighter2024, hp: 40, ac: 17, name: "Rival");

        Assert.Empty(Run(rival).ShortAssumptions);
    }

    [Fact]
    public void Run_TheIdleRules_LeaveTheSerializedReportAsItWas()
    {
        // The Markdown-only members are [JsonIgnore]: none of their names is in the JSON, and the lines they hide still are.
        var json = JsonSerializer.Serialize(Run(SimKit.Monster(TestStatBlocks.Ogre, count: 2)));

        Assert.DoesNotContain("IdlePolicies", json, StringComparison.Ordinal);
        Assert.DoesNotContain("ShortAssumptions", json, StringComparison.Ordinal);
        Assert.Contains("Frightened and charmed ignore line of sight", json, StringComparison.Ordinal);
        Assert.Contains("A condition an action imposes adds its worth", json, StringComparison.Ordinal);
    }
}
