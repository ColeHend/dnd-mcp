using DndMcp.Domain.Simulation;
using Xunit;

namespace DndMcp.Tests.Simulation.Stage3;

/// <summary>
/// Stage 3 item T0 (plan D13): the line "Monsters choose by expected damage ..." describes how stat-block monsters pick
/// their actions. A fight of builds and archetypes has none, so the host leaves the line out of the text (400 characters a
/// result). The report's Assumptions keep it, so the serialized report and the goldens that hash it do not change.
/// </summary>
public sealed class IdleMonsterLineTests
{
    private const ulong Seed = 7;

    private static readonly SimulationCombatant Fighter = SimKit.Pc(SimKit.Fighter2024, hp: 44, ac: 18, name: "Fighter");

    private static readonly SimulationCombatant Rival = SimKit.Pc(SimKit.Fighter2024, hp: 40, ac: 17, name: "Rival");

    [Fact]
    public void Run_BuildsOnly_MarkTheMonsterLineIdleAndKeepItInTheAssumptions()
    {
        var report = Simulator.Run(SimKit.Spec([Fighter], [Rival], iterations: 20), Seed);

        Assert.Contains(SimulationPreparation.MonsterBehaviourLine, report.IdleAssumptions);
        Assert.Contains(SimulationPreparation.MonsterBehaviourLine, report.Assumptions);
    }

    [Fact]
    public void Run_WithAnOgre_DoesNotMarkTheMonsterLineIdle()
    {
        var report = Simulator.Run(SimKit.Spec([Fighter], [SimKit.Monster(TestStatBlocks.Ogre, count: 2)], iterations: 20), Seed);

        Assert.DoesNotContain(SimulationPreparation.MonsterBehaviourLine, report.IdleAssumptions);
        Assert.Contains(SimulationPreparation.MonsterBehaviourLine, report.Assumptions);
    }
}
