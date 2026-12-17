using System.Text.Json;
using DndMcp.Domain.Simulation;
using Xunit;
using T = DndMcp.Domain.Simulation.SimulationValues.Targeting;

namespace DndMcp.Tests.Simulation.Stage2;

/// <summary>
/// Stage 2 item 2.8 (D6): the sensitivity pass fights the run's own fights again, on the same seeds, with the enemies on
/// the other targeting policy (focus_fire, or spread when the run used focus_fire). 12 Goblin Warriors against a level 3
/// party win 48% with spread and 18% with focus fire, and nothing in a result said so. The pass must be exactly that
/// other run, must never change the run's own figures, and must get only the work budget the fights left: skipped, never
/// refused.
/// </summary>
public sealed class SensitivityTests
{
    private const ulong Seed = 5;

    private static readonly SimulationCombatant Fighter = SimKit.Pc(SimKit.Fighter2024, hp: 44, ac: 18, name: "Fighter");

    private static readonly SimulationCombatant Second = SimKit.Pc(SimKit.Fighter2024, hp: 30, ac: 16, name: "Squire");

    // Two fighters against ogres and goblins: the enemies' targets decide who drops first, so the two policies differ.
    private static readonly IReadOnlyList<SimulationCombatant> Enemies =
        [SimKit.Monster(TestStatBlocks.Ogre, count: 2), SimKit.Monster(TestStatBlocks.Goblin, count: 4)];

    /// <summary><paramref name="spec"/> with the sensitivity pass on or off, every other field the same.</summary>
    private static SimulationSpec With(SimulationSpec spec, bool sensitivity = true, PolicySpec? policies = null) => new()
    {
        Party = spec.Party,
        Enemies = spec.Enemies,
        Iterations = spec.Iterations,
        RoundCap = spec.RoundCap,
        Edition = spec.Edition,
        Surprise = spec.Surprise,
        EnemyHp = spec.EnemyHp,
        Precision = spec.Precision,
        Replay = spec.Replay,
        Policies = policies ?? spec.Policies,
        Compare = spec.Compare,
        Rulings = spec.Rulings,
        MagicWeapons = spec.MagicWeapons,
        Resume = spec.Resume,
        Lair = spec.Lair,
        Sensitivity = sensitivity,
    };

    private static void AssertSameCounts(SimulationReport other, SensitivityReport pass)
    {
        Assert.False(pass.Skipped);
        Assert.Equal(other.Iterations, pass.Fights);
        Assert.Equal(other.PartyWins, pass.PartyWins);
        Assert.Equal(other.PartyDefeated, pass.PartyDefeated);
        Assert.Equal(other.Draw, pass.Draw);
    }

    [Theory]
    [InlineData(null, T.FocusFire)]
    [InlineData(T.Spread, T.FocusFire)]
    [InlineData(T.Threat, T.FocusFire)]
    [InlineData(T.HealerFirst, T.FocusFire)]
    [InlineData(T.BreakConcentration, T.FocusFire)]
    [InlineData(T.FocusFire, T.Spread)]
    public void Run_Sensitivity_EqualsASeparateRunWithTheOtherEnemyPolicy(string? enemies, string other)
    {
        // The same fights (fight i on IterationSeed(seed, i)) with only the enemies' policy changed: the counts must be the
        // other run's exactly, not near it.
        var spec = SimKit.Spec([Fighter, Second], Enemies, iterations: 3_000, policies: new PolicySpec { Enemies = enemies });
        var report = Simulator.Run(With(spec), Seed);
        var separate = Simulator.Run(With(spec, sensitivity: false, policies: new PolicySpec { Enemies = other }), Seed);

        Assert.Equal(other, report.Sensitivity!.EnemyPolicy);
        AssertSameCounts(separate, report.Sensitivity);
    }

    [Fact]
    public void Run_Sensitivity_MeasuresAPolicyThatMatters()
    {
        // The pass is worth its line only if the policy can move a fight: here focus fire drops the squire far sooner.
        var report = Simulator.Run(With(SimKit.Spec([Fighter, Second], Enemies, iterations: 3_000)), Seed);

        Assert.NotEqual(report.PartyWins.Count, report.Sensitivity!.PartyWins.Count);
    }

    [Fact]
    public void Run_Sensitivity_LeavesTheRunsOwnReportAndReplayUnchanged()
    {
        // A separate pass with its own tally: every figure of the run, the replayed fight included, is the same with it or
        // without it. Off (the Domain's default), the report has no Sensitivity at all, so the goldens cannot move.
        var spec = SimKit.Spec([Fighter, Second], Enemies, iterations: 2_000, replay: 3);
        var on = Simulator.Run(With(spec), Seed);
        var off = Simulator.Run(spec, Seed);

        Assert.False(spec.Sensitivity);
        Assert.Null(off.Sensitivity);
        Assert.NotNull(on.Sensitivity);
        Assert.Equal(JsonSerializer.Serialize(off), JsonSerializer.Serialize(on with { Sensitivity = null }));
        Assert.Equal(off.ReplayLog, on.ReplayLog);
    }

    [Fact]
    public void Run_SensitivityWithCompare_CoversTheBaselineOnly()
    {
        // With compare, the pass is about the fight, not the feature: it fights the baseline only, and the comparison's
        // figures do not change.
        var compare = new CompareSpec { Member = 1, Feature = SimKit.Feature("""{"name": "Plus Two", "modifiers": [{"kind": "to_hit", "amount": 2}]}""") };
        var spec = SimKit.Spec([Fighter, Second], Enemies, iterations: 2_000, compare: compare);
        var on = Simulator.Run(With(spec), Seed);
        var off = Simulator.Run(spec, Seed);
        var baselineFocus = Simulator.Run(SimKit.Spec([Fighter, Second], Enemies, iterations: 2_000, policies: new PolicySpec { Enemies = T.FocusFire }), Seed);

        AssertSameCounts(baselineFocus, on.Sensitivity!);
        Assert.Equal(JsonSerializer.Serialize(off.Compare), JsonSerializer.Serialize(on.Compare));
    }

    [Fact]
    public void Run_SensitivityWithPrecision_CoversTheFightsTheBatchesRan()
    {
        // Precision mode runs the pass after its batches, over the fights they ran: the same as a plain run of that many.
        var spec = SimKit.Spec([Fighter, Second], Enemies, precision: 0.02);
        var report = Simulator.Run(With(spec), Seed);
        var plain = Simulator.Run(SimKit.Spec([Fighter, Second], Enemies, iterations: report.Iterations, policies: new PolicySpec { Enemies = T.FocusFire }), Seed);

        Assert.True(report.PrecisionReached);
        AssertSameCounts(plain, report.Sensitivity!);
    }

    [Fact]
    public void Run_SensitivityFromAState_EqualsTheResumedRunOnFocusFire()
    {
        // A resumed fight (from_state) keeps its order and its round in the pass: only the enemies' policy differs.
        var party = new[] { Fighter, Second };
        var enemies = new[] { SimKit.Monster(TestStatBlocks.Ogre, name: "A"), SimKit.Monster(TestStatBlocks.Ogre, name: "B") };
        SimulationSpec Resumed(string? policy, bool sensitivity) => new()
        {
            Party = party,
            Enemies = enemies,
            Iterations = 2_000,
            Resume = new FightResume([2, 0, 3, 1], 1, 2),
            Policies = new PolicySpec { Enemies = policy },
            Sensitivity = sensitivity,
        };

        var report = Simulator.Run(Resumed(null, sensitivity: true), Seed);
        var focus = Simulator.Run(Resumed(T.FocusFire, sensitivity: false), Seed);

        Assert.True(report.Resumed);
        AssertSameCounts(focus, report.Sensitivity!);
    }

    [Fact]
    public void SensitivityFits_IsExactlyTheWorkTheRunLeft()
    {
        // D6: the fights get the budget first. 5 combatants to round cap 100 cost 500 a fight: 20,000 fights spend 10 million
        // of the 20 million, which leaves exactly room for the pass; one fight more and it is skipped. With compare the run
        // costs twice as much, so the edge is a third of the budget: 13,333 fights fit, 13,334 do not.
        var party = new[] { SimKit.Pc(SimKit.Fighter2024, hp: 44, ac: 18, name: "Fighter", count: 4) };
        var enemies = new[] { SimKit.Monster(TestStatBlocks.Ogre) };
        var compare = new CompareSpec { Member = 1, Feature = SimKit.Feature("""{"name": "Plus One", "modifiers": [{"kind": "to_hit", "amount": 1}]}""") };
        var run = SimulationPreparation.Prepare(With(SimKit.Spec(party, enemies, roundCap: 100)));
        var compared = SimulationPreparation.Prepare(With(SimKit.Spec(party, enemies, roundCap: 100, compare: compare)));

        Assert.Equal(5, run.Combatants);
        Assert.True(Simulator.SensitivityFits(run, 20_000));
        Assert.False(Simulator.SensitivityFits(run, 20_001));
        Assert.True(Simulator.SensitivityFits(compared, 13_333));
        Assert.False(Simulator.SensitivityFits(compared, 13_334));
    }

    [Theory]
    [InlineData(20_000, false)]
    [InlineData(20_001, true)]
    public void Run_SensitivityAtTheBudgetEdge_RunsOrIsSkippedNeverRefused(int iterations, bool skipped)
    {
        var spec = SimKit.Spec([SimKit.Pc(SimKit.Fighter2024, hp: 44, ac: 18, name: "Fighter", count: 4)], [SimKit.Monster(TestStatBlocks.Ogre)],
            iterations: iterations, roundCap: 100);
        var report = Simulator.Run(With(spec), Seed);

        Assert.Equal(iterations, report.Iterations);
        Assert.Equal(skipped, report.Sensitivity!.Skipped);
        Assert.Equal(T.FocusFire, report.Sensitivity.EnemyPolicy);
        Assert.Equal(skipped ? 0 : iterations, report.Sensitivity.Fights);
        Assert.Equal(skipped ? 0 : iterations, report.Sensitivity.PartyWins.Total);
    }

    [Theory]
    // Stage 2 item R2.5 (with R2, in this file): a warlock's arcanum is not a spell slot, so its resource is named for what
    // it is; slot pools keep the name monsters' pools have always had, so their serialized resource names do not move.
    [InlineData("slot:3", "spell slots (slot:3)")]
    [InlineData("slot:9", "spell slots (slot:9)")]
    [InlineData("arcanum:6", "Mystic Arcanum (arcanum:6)")]
    public void PoolLabel_ArcanumIsMysticArcanum_SlotsKeepTheirName(string pool, string label)
    {
        Assert.Equal(label, Simulator.PoolLabel(pool));
    }

    [Fact]
    public void Run_IdleAssumptions_AreMarkedButKeptInTheAssumptions()
    {
        // Plan D13: the host leaves out the general lines a fight does not need, but the report's Assumptions (which the
        // goldens hash) keep every one. Ogres: no legendary creature, no monster spell, no frightening or charming (the
        // frightened line, Stage 3 S6), no restraint with an escape DC.
        var report = Simulator.Run(SimKit.Spec([Fighter], [SimKit.Monster(TestStatBlocks.Ogre, count: 2)], iterations: 50), Seed);
        string[] lines = [SimulationPreparation.NoLairLine, SimulationPreparation.MonsterSpellsLine, SimulationPreparation.FrightenedLine, SimulationPreparation.EscapeLine];

        Assert.Equal(lines, report.IdleAssumptions);
        Assert.All(lines, l => Assert.Contains(l, report.Assumptions));

        var legendary = Simulator.Run(SimKit.Spec([Fighter], [SimKit.Monster(TestStatBlocks.Sandbag(legendaryResistance: 3))], iterations: 5, roundCap: 2), Seed);
        Assert.DoesNotContain(SimulationPreparation.NoLairLine, legendary.IdleAssumptions);
    }
}
