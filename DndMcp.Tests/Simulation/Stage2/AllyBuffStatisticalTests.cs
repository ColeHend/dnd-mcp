using System.Globalization;
using DndMcp.Domain.Simulation;
using DndMcp.Domain.Simulation.Archetypes;
using Xunit;
using Xunit.Abstractions;

namespace DndMcp.Tests.Simulation.Stage2;

/// <summary>
/// Stage 2 lane ALLY, statistical: Bless and Aura of Protection measured over many seeded fights against exact odds worked
/// in the test. Tolerance 4 standard errors, as in <see cref="ClosedFormAgreementTests"/>. Fixed seeds.
/// </summary>
public sealed class AllyBuffStatisticalTests(ITestOutputHelper output)
{
    private const double Tolerance = 4;
    private const int Fights = 20_000;

    // A level 3 cleric whose only weapon hits on a natural 20 (it spends its Action on Bless), Wis 16.
    private const string Priest = """
        { "name": "Priest", "edition": "2024", "level": 3, "abilities": {"wis": 16},
          "attacks": [{ "name": "Poke", "damage": "1", "damage_type": "piercing", "to_hit": {"total": -10}, "properties": ["melee"] }] }
        """;

    // One club swing for a flat 1, so the target took damage exactly when it was hit. Con 14, no save proficiency.
    private const string Fighter = """
        { "name": "Fighter", "edition": "2024", "level": 5, "abilities": {"str": 16, "con": 14},
          "attacks": [{ "name": "Club", "damage": "1", "damage_type": "bludgeoning", "properties": ["melee"] }] }
        """;

    private void AssertWithin(string what, double expected, IReadOnlyList<double> samples)
    {
        var mean = samples.Average();
        var se = Math.Sqrt(samples.Sum(x => (x - mean) * (x - mean)) / (samples.Count - 1) / samples.Count);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{what}: expected {expected:0.0000}, simulated {mean:0.0000} ± {se:0.0000}"));
        Assert.True(Math.Abs(mean - expected) <= Tolerance * se, string.Create(CultureInfo.InvariantCulture, $"{what}: expected {expected}, simulated {mean} ± {se}."));
    }

    /// <summary>
    /// The exact hit chance of an attack roll d20 + <paramref name="bonus"/> (+ <paramref name="bless"/>: + 1d4) against
    /// <paramref name="ac"/>: a natural 20 always hits and a natural 1 always misses (both editions), by counting the 20 (or
    /// 80) equally likely outcomes.
    /// </summary>
    private static double HitChance(int bonus, int ac, bool bless)
    {
        var dice = bless ? new[] { 1, 2, 3, 4 } : [0];
        var hits = 0;
        foreach (var d4 in dice)
        {
            for (var face = 1; face <= 20; face++)
            {
                if (face == 20 || (face != 1 && face + bonus + d4 >= ac))
                {
                    hits++;
                }
            }
        }

        return hits / (20.0 * dice.Length);
    }

    /// <summary>
    /// A blessed attacker's hit rate equals the exact odds with +1d4 ("bless": "roll a d4 and add the number rolled to the
    /// attack roll"). The cleric casts Bless through the engine's own policy in each fight, then the fighter swings once at
    /// an AC 16 target. The unblessed rate, measured the same way, equals the plain odds, so the measurement itself is sound.
    /// </summary>
    [Fact]
    public void BlessedAttacker_HitRate_EqualsTheExactOddsWithD4()
    {
        var traits = new ArchetypeTraits
        {
            Slots = new SlotPlan { Pools = TraitKit.SlotPools((1, 2)), Spells = [], CastingAbility = "wis" },
            Buffs = AllyBuffs.For("cleric", 1, "2024"),
        };
        var spec = TraitKit.Spec([SimKit.Pc(Priest, hp: 500, ac: 18, name: "Priest"), SimKit.Pc(Fighter, hp: 500, ac: 16, name: "Fighter")],
            [SimKit.Monster(TestStatBlocks.Sandbag(ac: 16))], TraitKit.ForNamed("Priest", traits), edition: "2024");
        var fight = new Fight(SimulationPreparation.Prepare(spec).Setup);
        var (priest, fighter, bag) = (fight.Named("Priest"), fight.Named("Fighter"), fight.Named("Sandbag"));
        var bonus = fighter.Pc!.Build.Attacks[0].AttackBonus;
        Assert.Equal(6, bonus);

        var blessed = new double[Fights];
        var plain = new double[Fights];
        for (var i = 0; i < Fights; i++)
        {
            fight.Begin((ulong)(50_000 + i));
            fight.TakeTurn(priest);
            Assert.True(fighter.Allies!.Blessed);
            fight.TakeTurn(fighter);
            blessed[i] = bag.TakenRaw > 0 ? 1 : 0;

            fight.Begin((ulong)(90_000 + i));
            fight.TakeTurn(fighter);
            plain[i] = bag.TakenRaw > 0 ? 1 : 0;
        }

        Assert.Equal(0.675, HitChance(bonus, 16, bless: true), 1e-12); // 54 of 80 outcomes: a face of 10 − k or more (12, 13, 14, 15) for k = 1..4
        AssertWithin("blessed hit rate", HitChance(bonus, 16, bless: true), blessed);
        AssertWithin("unblessed hit rate", HitChance(bonus, 16, bless: false), plain);
    }

    /// <summary>
    /// An aura's save-fail rate: a fighter in the paladin's line (Con save +2, Aura of Protection +3) makes a DC 15
    /// concentration save (30 damage) and fails on a d20 of 9 or less, 45%; without the aura on 12 or less, 60%.
    /// </summary>
    [Fact]
    public void AuraOfProtection_SaveFailRate_EqualsTheExactOdds()
    {
        var aura = new AllyBuff
        {
            Kind = AllyBuffKind.Aura, Label = AllyBuffs.AuraOfProtection, Amount = 3, Saves = true, IncludesSelf = true, Cost = CastTime.None,
        };
        var party = new[] { SimKit.Pc(Fighter, hp: 5_000, ac: 18, name: "Paladin"), SimKit.Pc(Fighter, hp: 5_000, ac: 16, name: "Fighter") };
        double[] Fails(bool withAura)
        {
            var spec = TraitKit.Spec(party, [SimKit.Monster(TestStatBlocks.Sandbag())],
                withAura ? TraitKit.ForNamed("Paladin", new ArchetypeTraits { Buffs = [aura] }) : (_, _) => null, edition: "2024");
            var fight = new Fight(SimulationPreparation.Prepare(spec).Setup);
            var fighter = fight.Named("Fighter");
            Assert.Equal(2, fighter.Saves[CombatantTemplate.AbilityIndex("con")]);
            var fails = new double[Fights];
            for (var i = 0; i < Fights; i++)
            {
                fight.Begin((ulong)(70_000 + i));
                fight.StartConcentration(fighter, "Test", 0, deactivates: false);
                fight.ApplyDamage(null, fighter, Scripted.Damage(30), false, false, false, false, false);
                fails[i] = fighter.ConcentrationToken == 0 ? 1 : 0;
            }

            return fails;
        }

        AssertWithin("fail rate with the aura", 9 / 20.0, Fails(withAura: true));
        AssertWithin("fail rate without", 12 / 20.0, Fails(withAura: false));
    }
}
