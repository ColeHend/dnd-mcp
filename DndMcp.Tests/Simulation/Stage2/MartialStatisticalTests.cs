using System.Globalization;
using DndMcp.Domain.Dice;
using DndMcp.Domain.Dpr;
using DndMcp.Domain.Features;
using DndMcp.Domain.Probability;
using DndMcp.Domain.Simulation;
using DndMcp.Domain.Simulation.Archetypes;
using DndMcp.Tests.Simulation.Archetypes;
using Xunit;
using Xunit.Abstractions;
using K = DndMcp.Domain.Simulation.StatBlockValues;

namespace DndMcp.Tests.Simulation.Stage2;

/// <summary>
/// Stage 2 lane MARTIAL, statistical: the martial features measured over many seeded fights against an exact value worked
/// in the test. Tolerance 4 standard errors, as in <see cref="ClosedFormAgreementTests"/>. Fixed seeds.
/// </summary>
public sealed class MartialStatisticalTests(ITestOutputHelper output)
{
    private const double Tolerance = 4;
    private const int Fights = 20_000;

    private void AssertWithin(string what, double expected, IReadOnlyList<double> samples)
    {
        var mean = samples.Average();
        var se = Math.Sqrt(samples.Sum(x => (x - mean) * (x - mean)) / (samples.Count - 1) / samples.Count);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{what}: expected {expected:0.0000}, simulated {mean:0.0000} ± {se:0.0000}"));
        Assert.True(Math.Abs(mean - expected) <= Tolerance * se, string.Create(CultureInfo.InvariantCulture, $"{what}: expected {expected}, simulated {mean} ± {se}."));
    }

    /// <summary>
    /// Reckless Attack makes the archetype's closed form and its simulation agree again: the DSL source is rate 1, and
    /// against the inert dummies the policy's cost is 0, so it goes reckless every turn. 2024 barbarian 5 against the DMG
    /// row for CR 5, round 1.
    /// </summary>
    [Fact]
    public void Barbarian2024Level5_DummyRound1_EqualsTheClosedForm()
    {
        var member = ArchetypeCatalog.Build("barbarian", 5, "2024");
        var build = ArchetypeTestKit.Resolve(member);
        var target = TargetResolver.Resolve(null, 5);
        var exact = DprEngine.Evaluate(build, target, DprOptions.Round1, WorkMeter.Unlimited).DamagePerRound;

        var sim = DummyDpr.RunWithTraits(build, target, rounds: 1, iterations: Fights, seed: 20261213, ArchetypeCatalog.Traits("barbarian", 5, "2024"));

        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"exact {exact:0.0000}, simulated {sim.Round1Mean:0.0000} ± {sim.Round1StandardError:0.0000}"));
        Assert.Equal(23.205, exact, 1e-9); // 2 × (0.78 × 12.5 + 0.0975 × 19): +7 vs AC 15 with Advantage
        Assert.True(Math.Abs(sim.Round1Mean - exact) <= Tolerance * sim.Round1StandardError, $"exact {exact}, simulated {sim.Round1Mean} ± {sim.Round1StandardError}.");
    }

    /// <summary>
    /// Brutal Strike against an AC 16 dummy, round 1, by hand: the first greataxe attack forgoes Advantage for the dice
    /// (a normal roll's hit plus 1d10 or 2d10, doubled on a crit), the second keeps Advantage. The odds come from
    /// <see cref="AttackRoll.Odds"/>; the attack's bonus and flat damage from the compiled build.
    /// </summary>
    [Theory]
    [InlineData(9, 1)]
    [InlineData(17, 2)]
    public void BrutalStrike_AgainstAnAc16Dummy_EqualsTheHandExpectedValue(int level, int dice)
    {
        var build = ArchetypeTestKit.Resolve(ArchetypeCatalog.Build("barbarian", level, "2024"));
        var target = TargetResolver.Resolve(SimKit.Target("""{ "ac": 16 }"""), level);
        var pc = CombatantCompiler.CompileBuild(build);
        Assert.Equal(2, pc.ActionQueue.Length);
        var attack = pc.Attacks[pc.ActionQueue[0]];
        var normal = attack.DiceMean + attack.Flat[(int)LineKind.Action];
        var critical = (2 * attack.DiceMean) + attack.Flat[(int)LineKind.Action];
        var extra = dice * 5.5;
        var withAdvantage = AttackRoll.Odds(attack.AttackBonus, 16, 20, new D20Options(D20Mode.Advantage));
        var plain = AttackRoll.Odds(attack.AttackBonus, 16, 20, new D20Options(D20Mode.Normal));
        var keep = ((withAdvantage.Hit - withAdvantage.Crit) * normal) + (withAdvantage.Crit * critical);
        var forgo = ((plain.Hit - plain.Crit) * (normal + extra)) + (plain.Crit * (critical + (2 * extra)));
        Assert.True(forgo > keep, $"Brutal Strike should pay at {level}: {forgo} vs {keep}.");

        var sim = DummyDpr.RunWithTraits(build, target, rounds: 1, iterations: Fights, seed: (ulong)(4_000 + level), ArchetypeCatalog.Traits("barbarian", level, "2024"));

        var expected = forgo + keep;
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"level {level}: hand {expected:0.0000}, simulated {sim.Round1Mean:0.0000} ± {sim.Round1StandardError:0.0000}"));
        Assert.True(Math.Abs(sim.Round1Mean - expected) <= Tolerance * sim.Round1StandardError, $"hand {expected}, simulated {sim.Round1Mean} ± {sim.Round1StandardError}.");
    }

    /// <summary>
    /// Uncanny Dodge against two attacks of a flat 10 (+5 against AC 15: p = 0.55). The first hit is halved, the second
    /// whole only when the first one hit: E = 5p + p(10p + 5(1 − p)) = 10p + 5p².
    /// </summary>
    [Fact]
    public void UncannyDodge_MeanDamageTaken_EqualsTheClosedForm()
    {
        const string Rogue = """
            { "name": "Rogue", "edition": "2024", "level": 5, "abilities": {"dex": 16},
              "attacks": [{ "name": "Shortsword", "damage": "1d6", "damage_type": "piercing", "properties": ["melee", "finesse"] }] }
            """;
        var stabber = TestStatBlocks.Create("Stabber", 12, 500, "50d8", (10, 10, 10, 10, 10, 10), [TestStatBlocks.Attack("Stab", 5, "10", "piercing")],
            multiattacks: [TestStatBlocks.Multiattack(("Stab", 2))]);
        var spec = TraitKit.Spec([SimKit.Pc(Rogue, hp: 5_000, ac: 15, name: "Rogue")], [SimKit.Monster(stabber)],
            TraitKit.ForAll(new ArchetypeTraits { Martial = new MartialTraits { UncannyDodge = true } }));
        var fight = new Fight(SimulationPreparation.Prepare(spec).Setup);
        var rogue = fight.Named("Rogue");

        var taken = new double[Fights];
        for (var i = 0; i < Fights; i++)
        {
            fight.Begin((ulong)(9_000 + i));
            fight.TakeTurn(fight.Named("Stabber"));
            taken[i] = rogue.TakenRaw;
        }

        const double p = 0.55;
        AssertWithin("Uncanny Dodge", (10 * p) + (5 * p * p), taken);
    }

    /// <summary>
    /// C06: a 2d8+4 slashing auto-hitter acting before and after the barbarian's first turn. Before Rage it takes the whole
    /// roll, E = 13.0; raging, the floored half, E[⌊(2d8+4)/2⌋] = 6.25, worked here from the 64 outcomes.
    /// </summary>
    [Fact]
    public void Rage_AutoHitter_FullBeforeTheFirstTurn_HalfAfter()
    {
        var slash = new StatBlockAction
        {
            Name = "Slash",
            Kind = K.ActionKinds.AutoHit,
            Slot = K.ActionSlots.Action,
            Damage = [TestStatBlocks.Roll("2d8+4", "slashing")],
            Text = "Slash",
        };
        var slasher = TestStatBlocks.Create("Slasher", 12, 50_000, "50d8", (10, 10, 10, 10, 10, 10), [slash]);
        var barbarianEntry = new SimulationCombatant(new CombatantSpec { Archetype = "barbarian", Level = 3, Edition = "2024", Hp = 500 });
        var fight = new Fight(SimulationPreparation.Prepare(SimKit.Spec([barbarianEntry], [SimKit.Monster(slasher)])).Setup);
        var barbarian = fight.Named("Barbarian");
        var monster = fight.Named("Slasher");

        var before = new double[Fights];
        var after = new double[Fights];
        for (var i = 0; i < Fights; i++)
        {
            fight.Begin((ulong)(31_000 + i));
            fight.TakeTurn(monster);
            before[i] = barbarian.TakenRaw;
            fight.TakeTurn(barbarian);
            fight.TakeTurn(monster);
            after[i] = barbarian.TakenRaw - before[i];
        }

        var halved = (from a in Enumerable.Range(1, 8) from b in Enumerable.Range(1, 8) select (double)((a + b + 4) / 2)).Average();
        Assert.Equal(6.25, halved, 1e-12);
        AssertWithin("before Rage", 13.0, before);
        AssertWithin("raging", halved, after);
    }
}
