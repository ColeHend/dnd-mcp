using System.Globalization;
using DndMcp.Domain.Dice;
using DndMcp.Domain.Dpr;
using DndMcp.Domain.Features;
using DndMcp.Domain.Simulation;
using DndMcp.Domain.Simulation.Archetypes;
using DndMcp.Tests.Simulation.Archetypes;
using Xunit;
using Xunit.Abstractions;

namespace DndMcp.Tests.Simulation.Stage2;

/// <summary>
/// Stage 2 lane WIRE, statistical: the real caster archetypes with their slot plans in the agreement harness
/// (<see cref="DummyDpr.RunWithTraits"/>: infinite-HP dummies with the DMG row for CR = level), round 1 against a value
/// worked from the rules (<see cref="PlanSpellMath"/>, the closed form). Why it matters: the plan's first cast is the
/// best-value option at the right slot, with the dice the rules give, or a caster's whole curve is off. Tolerance 4
/// standard errors; fixed seeds.
/// </summary>
public sealed class CasterStatisticalTests(ITestOutputHelper output)
{
    private const double Tolerance = 4;
    private const int Fights = 20_000;

    private (DummyDprResult Sim, ResolvedBuild Build, ResolvedTarget Target, string Turn) Run(string name, int level, string edition, ulong seed)
    {
        var build = ArchetypeTestKit.Resolve(name, edition, level);
        var target = TargetResolver.Resolve(null, level);
        var traits = ArchetypeCatalog.Traits(name, level, edition);
        var sim = DummyDpr.RunWithTraits(build, target, rounds: 1, Fights, seed, traits);

        // One round 1 turn, logged, to say what was cast.
        var fight = new Fight(DummyDpr.Setup(build, target, 1, traits));
        var log = new CombatLog(1_000_000);
        fight.Begin(seed, log);
        fight.TakeTurn(fight.Creatures[0]);
        return (sim, build, target, log.Finish(string.Empty));
    }

    private void Within(string what, double expected, DummyDprResult sim)
    {
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{what}: expected {expected:0.0000}, simulated {sim.Round1Mean:0.0000} ± {sim.Round1StandardError:0.0000}"));
        Assert.True(Math.Abs(sim.Round1Mean - expected) <= Tolerance * sim.Round1StandardError,
            string.Create(CultureInfo.InvariantCulture, $"{what}: expected {expected}, simulated {sim.Round1Mean} ± {sim.Round1StandardError}."));
    }

    private static PcSlotPlan Plan(ResolvedBuild build, ResolvedTarget target, string name, int level, string edition) =>
        new Fight(DummyDpr.Setup(build, target, 1, ArchetypeCatalog.Traits(name, level, edition))).Creatures[0].SlotState!.Plan;

    /// <summary>
    /// A 2024 level 5 wizard's round 1 is Fireball at its highest slot, 3rd (8d6 fire, Dex half), against the CR 5 row's
    /// one dummy: <see cref="PlanSpellMath.MeanCast"/> at the plan's own DC.
    /// </summary>
    [Fact]
    public void Wizard2024Level5_Round1_IsFireballAtThird()
    {
        var (sim, build, target, turn) = Run("wizard", 5, "2024", 20261213);
        var plan = Plan(build, target, "wizard", 5, "2024");
        var fireball = SpellTables.For("wizard", 5, "2024").Single(s => s.Label == "Fireball");

        Assert.Contains("casts Fireball (3rd-level slot", turn, StringComparison.Ordinal);
        Within("Fireball at 3rd", PlanSpellMath.MeanCast(fireball, 3, 1, plan.SpellDc, plan.SpellAttack, target.ArmorClass, target.SaveBonus("dex")), sim);
    }

    /// <summary>A level 20 wizard's round 1 is Meteor Swarm (20d6 fire + 20d6 bludgeoning, Dex half) from its one 9th-level slot.</summary>
    [Theory]
    [InlineData("2014")]
    [InlineData("2024")]
    public void WizardLevel20_Round1_IsMeteorSwarm(string edition)
    {
        var (sim, build, target, turn) = Run("wizard", 20, edition, 7_919);
        var plan = Plan(build, target, "wizard", 20, edition);
        var swarm = SpellTables.For("wizard", 20, edition).Single(s => s.Label == "Meteor Swarm");

        Assert.Contains("casts Meteor Swarm (9th-level slot", turn, StringComparison.Ordinal);
        Within("Meteor Swarm", PlanSpellMath.MeanCast(swarm, 9, 1, plan.SpellDc, plan.SpellAttack, target.ArmorClass, target.SaveBonus("dex")), sim);
    }

    /// <summary>
    /// C01: a 2014 level 5 cleric's round 1 is Spirit Guardians alone (its Action, a 3rd-level slot), never Spiritual
    /// Weapon beside it (2014: a Bonus Action spell leaves the Action only a cantrip). 3d8 radiant, Wis half, on each of
    /// the harness's three dummies (the DMG table's 3 targets): 3 × (fail × 13.5 + success × E[⌊3d8 / 2⌋]).
    /// </summary>
    [Fact]
    public void Cleric2014Level5_Round1_IsSpiritGuardiansAlone()
    {
        var (sim, build, target, turn) = Run("cleric", 5, "2014", 31);
        var guardians = build.SaveEffects.Single(s => s.Source.Name == "Spirit Guardians");
        var fail = PlanSpellMath.FailChance(guardians.Dc, target.SaveBonus("wis"));

        Assert.Contains("Spirit Guardians", turn, StringComparison.Ordinal);
        Assert.DoesNotContain("Spiritual Weapon", turn, StringComparison.Ordinal);
        Assert.Equal(3, guardians.Targets);
        Within("Spirit Guardians", 3 * ((fail * 13.5) + ((1 - fail) * PlanSpellMath.MeanHalf(3, 8, 0))), sim);
    }

    /// <summary>
    /// A 2014 level 17 paladin smites every hit at its highest slot up to 4th (no hit kills an infinite-HP dummy): 5d8, the
    /// 2014 cap ("to a maximum of 5d8"). The closed form smites every hit at 2d8, so round 1 is the closed form plus 1.5
    /// times its smite (5d8 − 2d8 = 3d8 = 1.5 × 2d8, crits doubling both alike).
    /// </summary>
    [Fact]
    public void Paladin2014Level17_SmitesAtFourthFor5d8()
    {
        var (sim, build, target, turn) = Run("paladin", 17, "2014", 104_729);
        var exact = DprEngine.Evaluate(build, target, DprOptions.Round1, WorkMeter.Unlimited);
        var smite = exact.Riders.Single(r => r.Name == "Divine Smite");

        Assert.DoesNotContain("5th-level slot", turn, StringComparison.Ordinal);
        Within("Divine Smite at 4th", exact.Round1Damage + (1.5 * smite.DamagePerRound), sim);
    }

    /// <summary>
    /// The 2014 paladin spends no 5th-level slot while it has a 4th left (the cap makes a 5th worth no more): over turns
    /// against a big sandbag, its one 5th stays until every 4th is gone.
    /// </summary>
    [Fact]
    public void Paladin2014Level17_NoFifthWhileAFourthIsLeft()
    {
        var bag = SimKit.Monster(TestStatBlocks.Sandbag(hp: 100_000, ac: 10));
        for (ulong seed = 1; seed <= 20; seed++)
        {
            var fight = Scripted.Begin([new SimulationCombatant(new CombatantSpec { Archetype = "paladin", Level = 17, Edition = "2014" })], [bag], seed);
            var paladin = fight.Named("Paladin");
            for (var turn = 0; turn < 8; turn++)
            {
                fight.TakeTurn(paladin);
                Assert.True(fight.SlotsLeft(paladin, 5) == 1 || fight.SlotsLeft(paladin, 4) == 0,
                    $"seed {seed} turn {turn + 1}: a 5th spent with {fight.SlotsLeft(paladin, 4)} 4th left");
            }

            Assert.Equal(0, fight.SlotsLeft(paladin, 4));
        }
    }
}
