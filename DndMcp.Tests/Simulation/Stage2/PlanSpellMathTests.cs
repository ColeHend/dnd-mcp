using System.Globalization;
using DndMcp.Domain.Dpr;
using DndMcp.Domain.Simulation.Archetypes;
using DndMcp.Tests.Dpr;
using Xunit;

namespace DndMcp.Tests.Simulation.Stage2;

/// <summary>
/// Stage 2 lane SPELLS (contract P3, P5): <see cref="PlanSpellMath"/>, the closed-form mean of one cast. Why it matters: the
/// slot policy (lane SLOTS) ranks slot levels and spells by these numbers, so they must be the numbers the rules give. The
/// reference is <c>DprEngine</c>: every single-type save spell and spell attack in the tables is built as the equivalent DSL
/// <c>save_effect</c> or attack, and the means must agree to 1e-9. Halving is on the whole roll (floor(x / 2)), so a mean of
/// halves is not half a mean; the second half of this file checks that against a brute-force enumeration.
/// </summary>
public sealed class PlanSpellMathTests
{
    private const double Exact = 1e-9;

    private static readonly string[] Editions = ["2014", "2024"];

    // ---- P5: agreement with DprEngine ----

    public static IEnumerable<object[]> SaveSpells() =>
        Editions.SelectMany(e => SpellTables.Indexes(e)
            .Select(i => (Edition: e, Index: i, Spell: SpellTables.Of(i, e)!))
            .Where(s => s.Spell.Delivery == SpellDelivery.Save && s.Spell.Damage.Count == 1)
            .Select(s => new object[] { s.Edition, s.Index }));

    public static IEnumerable<object[]> AttackSpells() =>
        Editions.SelectMany(e => SpellTables.Indexes(e)
            .Select(i => (Edition: e, Index: i, Spell: SpellTables.Of(i, e)!))
            .Where(s => s.Spell.Delivery == SpellDelivery.Attack && s.Spell.Damage.Count == 1)
            .Select(s => new object[] { s.Edition, s.Index }));

    private static readonly (int Dc, int SaveBonus)[] SaveGrid = [(13, 0), (15, 3), (17, -1), (8, 10), (30, 0), (21, 0), (16, 12)];

    [Theory]
    [MemberData(nameof(SaveSpells))]
    public void MeanPerTarget_SaveSpell_AgreesWithDprEngine(string edition, string index)
    {
        var spell = SpellTables.Of(index, edition)!;
        var part = spell.Damage.Single();
        foreach (var slot in Enumerable.Range(spell.BaseLevel, 10 - spell.BaseLevel).Where(l => l <= spell.BaseLevel + 3 || l == 9))
        {
            var (count, sides, flat) = PlanSpellMath.Dice(spell, part, slot);
            var dice = $"{count}d{sides}" + (flat > 0 ? $"+{flat}" : "");
            foreach (var (dc, bonus) in SaveGrid)
            {
                var build = $$"""
                    { "name": "Caster", "edition": "{{edition}}", "level": 5, "modifiers": [{ "kind": "save_effect", "name": "{{spell.Label}}",
                      "ability": "{{spell.SaveAbility}}", "dc": {{dc}}, "dice": "{{dice}}", "type": "{{part.Type}}", "targets": 1,
                      "on_success": "{{(spell.HalfOnSuccess ? "half" : "none")}}" }] }
                    """;
                var result = DprTestKit.Evaluate(build, $$"""{ "save_bonus": {{bonus}} }""", DprOptions.Round1);
                var effect = Assert.Single(result.SaveEffects);

                var mine = PlanSpellMath.MeanPerTarget(spell, slot, dc, attackBonus: 0, armorClass: 10, saveBonus: bonus);

                Assert.Equal(effect.DamagePerTarget, mine, Exact);
                Assert.Equal(effect.FailChance, PlanSpellMath.FailChance(dc, bonus), Exact);
            }
        }
    }

    [Theory]
    [MemberData(nameof(AttackSpells))]
    public void MeanPerTarget_SpellAttack_AgreesWithDprEngine(string edition, string index)
    {
        var spell = SpellTables.Of(index, edition)!;
        var part = spell.Damage.Single();
        foreach (var slot in new[] { spell.BaseLevel, spell.BaseLevel + 1, spell.BaseLevel + 4 })
        {
            var (count, sides, flat) = PlanSpellMath.Dice(spell, part, slot);
            Assert.Equal(0, flat);
            foreach (var (bonus, ac) in new[] { (7, 15), (5, 25), (12, 8), (0, 20), (10, 40) })
            {
                var build = $$"""
                    { "name": "Caster", "edition": "{{edition}}", "level": 5,
                      "attacks": [{ "name": "{{spell.Label}}", "to_hit": {"total": {{bonus}}}, "damage": "{{count}}d{{sides}}", "damage_type": "{{part.Type}}",
                                    "ability_to_damage": false, "properties": ["ranged", "spell"] }] }
                    """;
                var result = DprTestKit.Evaluate(build, $$"""{ "ac": {{ac}} }""", DprOptions.Round1);
                var attack = Assert.Single(result.Attacks);
                var (hit, crit) = PlanSpellMath.AttackChances(bonus, ac);

                Assert.Equal(1.0, attack.AttacksPerRound, Exact);
                Assert.Equal(attack.HitChance, hit, Exact);
                Assert.Equal(attack.CritChance, crit, Exact);
                Assert.Equal(attack.DamagePerRound, PlanSpellMath.MeanPerTarget(spell, slot, 0, bonus, ac, 0), Exact);
            }
        }
    }

    // ---- P3: the hand formulas ----

    private static double BruteHalf(int count, int sides, int flat)
    {
        // Every outcome of the dice, one by one.
        var total = 0.0;
        var outcomes = 1;
        for (var i = 0; i < count; i++)
        {
            outcomes *= sides;
        }

        for (var n = 0; n < outcomes; n++)
        {
            var rest = n;
            var sum = flat;
            for (var i = 0; i < count; i++)
            {
                sum += (rest % sides) + 1;
                rest /= sides;
            }

            total += sum / 2; // sums are positive, so integer division is floor
        }

        return total / outcomes;
    }

    [Theory]
    [InlineData(1, 4, 0)]
    [InlineData(3, 6, 0)]
    [InlineData(4, 6, 0)]
    [InlineData(2, 8, 0)]
    [InlineData(3, 8, 5)]
    [InlineData(5, 10, 30)]
    public void MeanHalf_IsTheMeanOfEachRollsFloorHalf(int count, int sides, int flat)
    {
        Assert.Equal(BruteHalf(count, sides, flat), PlanSpellMath.MeanHalf(count, sides, flat), Exact);
        // The shortcut "half the mean" is wrong by a quarter when the total is odd half the time (1d4: 1.0, not 1.25).
        Assert.True(PlanSpellMath.MeanHalf(count, sides, flat) <= PlanSpellMath.Mean(count, sides, flat) / 2 + Exact);
    }

    [Fact]
    public void Parse_ReadsDiceFlatAndUpcastTerms()
    {
        Assert.Equal((8, 6, 0), PlanSpellMath.Parse("8d6"));
        Assert.Equal((10, 6, 40), PlanSpellMath.Parse("10d6+40"));
        Assert.Equal((1, 4, 1), PlanSpellMath.Parse("1d4+1"));
        Assert.Throws<FormatException>(() => PlanSpellMath.Parse("40"));
    }

    [Fact]
    public void Dice_UpcastStepsFollowTheSlotLevel()
    {
        var fireball = SpellTables.Of("fireball", "2024")!;
        var part = fireball.Damage.Single();
        Assert.Equal((8, 6, 0), PlanSpellMath.Dice(fireball, part, 3));
        Assert.Equal((8, 6, 0), PlanSpellMath.Dice(fireball, part, 1)); // never below the base
        Assert.Equal((11, 6, 0), PlanSpellMath.Dice(fireball, part, 6));
        Assert.Equal((14, 6, 0), PlanSpellMath.Dice(fireball, part, 9));

        // Cap and step size: a spell that adds dice every second level and stops at 5th.
        var odd = fireball with { UpcastEvery = 2, UpcastCap = 5 };
        Assert.Equal((9, 6, 0), PlanSpellMath.Dice(odd, part, 5));
        Assert.Equal((9, 6, 0), PlanSpellMath.Dice(odd, part, 9));
        Assert.Equal(1, PlanSpellMath.UpcastSteps(odd, 5));
        Assert.Equal(0, PlanSpellMath.UpcastSteps(odd, 4));

        // 2014 Circle of Death adds 2d6 a level; 2024 Ice Storm adds only to the bludgeoning part.
        var circle = SpellTables.Of("circle-of-death", "2014")!;
        Assert.Equal((12, 6, 0), PlanSpellMath.Dice(circle, circle.Damage.Single(), 8));
        var ice = SpellTables.Of("ice-storm", "2024")!;
        Assert.Equal((3, 10, 0), PlanSpellMath.Dice(ice, ice.Damage[0], 5));
        Assert.Equal((4, 6, 0), PlanSpellMath.Dice(ice, ice.Damage[1], 5));
    }

    [Fact]
    public void MagicMissile_IsDartsOfOneD4PlusOne_EveryDartHits()
    {
        foreach (var edition in Editions)
        {
            var mm = SpellTables.Of("magic-missile", edition)!;
            // 3 darts of 3.5 at 1st, one more per level.
            Assert.Equal(10.5, PlanSpellMath.MeanPerTarget(mm, 1, 99, 0, 99, 99), Exact);
            Assert.Equal(17.5, PlanSpellMath.MeanPerTarget(mm, 3, 0, 0, 0, 0), Exact);
            Assert.Equal(3, PlanSpellMath.Count(mm, 1));
            Assert.Equal(11, PlanSpellMath.Count(mm, 9));
            Assert.Equal(4, PlanSpellMath.Targets(mm, 2));
            // A resistance to force halves it; the darts are counted once however many creatures there are.
            Assert.Equal(5.25, PlanSpellMath.MeanPerTarget(mm, 1, 0, 0, 0, 0, t => t == "force" ? 0.5 : 1), Exact);
            Assert.Equal(10.5, PlanSpellMath.MeanCast(mm, 1, enemies: 3, 0, 0, 0, 0), Exact);
            Assert.Equal(10.5, PlanSpellMath.MeanCast(mm, 1, enemies: 1, 0, 0, 0, 0), Exact);
            Assert.Equal(0, PlanSpellMath.MeanCast(mm, 1, enemies: 0, 0, 0, 0, 0));
        }
    }

    [Fact]
    public void MeanPerTarget_TwoTypeSpell_SumsEachPartSeparately()
    {
        // 2014 Flame Strike at 5th: 4d6 fire + 4d6 radiant, Dex half. Each part is halved on its own roll.
        var strike = SpellTables.Of("flame-strike", "2014")!;
        var fail = (15 - 3 - 1) / 20.0;
        var one = (fail * 14) + ((1 - fail) * BruteHalf(4, 6, 0));
        Assert.Equal(2 * one, PlanSpellMath.MeanPerTarget(strike, 5, 15, 0, 10, 3), Exact);
        // A target resistant to fire takes half of the fire part only (factor, applied after the save).
        Assert.Equal(one + (0.5 * one), PlanSpellMath.MeanPerTarget(strike, 5, 15, 0, 10, 3, t => t == "fire" ? 0.5 : 1), Exact);
        // Immune to both: nothing.
        Assert.Equal(0, PlanSpellMath.MeanPerTarget(strike, 5, 15, 0, 10, 3, _ => 0), Exact);
        // 2014 upcast to 7th: the radiant part has 6d6.
        var at7 = (fail * 14) + ((1 - fail) * BruteHalf(4, 6, 0)) + (fail * 21) + ((1 - fail) * BruteHalf(6, 6, 0));
        Assert.Equal(at7, PlanSpellMath.MeanPerTarget(strike, 7, 15, 0, 10, 3), Exact);
    }

    [Fact]
    public void MeanCast_AreaSpell_CountsTheCreaturesItReaches()
    {
        var fireball = SpellTables.Of("fireball", "2014")!;
        var each = PlanSpellMath.MeanPerTarget(fireball, 3, 15, 0, 10, 2);
        Assert.Equal(each, PlanSpellMath.MeanCast(fireball, 3, 1, 15, 0, 10, 2), Exact);
        Assert.Equal(3 * each, PlanSpellMath.MeanCast(fireball, 3, 3, 15, 0, 10, 2), Exact);
        Assert.Equal(4 * each, PlanSpellMath.MeanCast(fireball, 3, 9, 15, 0, 10, 2), Exact); // a 20-foot sphere reaches 4

        var chain = SpellTables.Of("chain-lightning", "2024")!;
        var bolt = PlanSpellMath.MeanPerTarget(chain, 6, 15, 0, 10, 2);
        Assert.Equal(4 * bolt, PlanSpellMath.MeanCast(chain, 6, 9, 15, 0, 10, 2), Exact);
        Assert.Equal(5 * PlanSpellMath.MeanPerTarget(chain, 7, 15, 0, 10, 2), PlanSpellMath.MeanCast(chain, 7, 9, 15, 0, 10, 2), Exact);
    }

    [Fact]
    public void MeanPerTarget_Shield_HasNoDamage()
    {
        var shield = SpellTables.Of("shield", "2024")!;
        Assert.Equal(0, PlanSpellMath.MeanPerTarget(shield, 1, 15, 7, 15, 0), Exact);
        Assert.Equal(0, PlanSpellMath.MeanCast(shield, 1, 3, 15, 7, 15, 0), Exact);
    }

    [Fact]
    public void ChancesAreClamped()
    {
        Assert.Equal(0, PlanSpellMath.FailChance(5, 10));
        Assert.Equal(1, PlanSpellMath.FailChance(40, 0));
        Assert.Equal((0.95, 0.05), PlanSpellMath.AttackChances(30, 10));
        Assert.Equal((0.05, 0.05), PlanSpellMath.AttackChances(0, 40));
        Assert.Equal(0.55, PlanSpellMath.AttackChances(7, 17).Hit, Exact);
        Assert.Equal("0.55", PlanSpellMath.AttackChances(7, 17).Hit.ToString("0.##", CultureInfo.InvariantCulture));
    }
}
