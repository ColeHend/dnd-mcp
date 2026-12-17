using DndMcp.Domain.Simulation;
using Xunit;
using Xunit.Abstractions;
using static DndMcp.Tests.Simulation.Stage2.CounterspellTests;

namespace DndMcp.Tests.Simulation.Stage2;

/// <summary>
/// Lane ANTI, builder A4: Counterspell's rolls against their exact odds, within 4 standard errors, with the real modifiers
/// from <c>ArchetypeKit</c>'s <c>AbilityTrack</c>. A level 5 wizard has Int 18 (+4: 17 at level 1, +1 at the level 4 ASI),
/// proficiency bonus 3, spell save DC 15.
/// </summary>
public sealed class CounterspellStatisticalTests(ITestOutputHelper output)
{
    private const int N = 20_000;

    /// <summary>
    /// 2014 (<c>5e-SRD-Spells.json</c> "counterspell": against a spell of 4th level or higher, "make an ability check using
    /// your spellcasting ability. The DC equals 10 + the spell's level"): a level 5 wizard, whose highest slot is 3rd, checks
    /// +4 against DC 14 for the 2014 Mage's Ice Storm and succeeds on 10+, 11/20 = 0.55.
    /// </summary>
    [Fact]
    public void Edition2014_Level5WizardsCheck_Plus4VsDc14_SucceedsAt055()
    {
        Assert.Equal(0.55, Fight.CounterCheckChance(4, Fight.CounterCheckDc(4)), 12);
        var fight = Scripted.Begin(Spec([Arch("wizard", 5, "2014", name: "Wizard")], [CounterspellTests.Srd("2014", "mage")], "2014"), seed: 1209);
        var wizard = fight.Named("Wizard");
        var mage = fight.Named("Mage");
        Assert.Equal(4, wizard.SlotState!.Plan.CastingModifier);
        var iceStorm = MonsterCast(Action(mage, "Ice Storm"));
        Assert.Equal(4, iceStorm.Level);

        var stopped = 0;
        for (var i = 0; i < N; i++)
        {
            Ready(wizard);
            if (fight.GateSpell(mage, [wizard], iceStorm) == SpellGate.Fails)
            {
                stopped++;
            }
        }

        Assert.Equal(N, fight.CounterspellsCast);
        Within(0.55, stopped, "success rate");
    }

    /// <summary>
    /// 2024 ("The creature makes a Constitution saving throw. On a failed save, the spell dissipates"): a level 5 wizard
    /// (DC 15) counters a 2024 Mage's Fireball (cast at 4th, 2/day in the data). The Mage's Con save is +0 (Con 11; it saves
    /// only Int and Wis in <c>5e-SRD-Monsters.json</c> 2024, and has no Magic Resistance), so it fails on 14 or lower, 0.70.
    /// </summary>
    [Fact]
    public void Edition2024_AMagesConSave_FailsDc15At070()
    {
        var fight = Scripted.Begin(Spec([Arch("wizard", 5, "2024", name: "Wizard")], [CounterspellTests.Srd("2024", "mage")], "2024"), seed: 1209);
        var wizard = fight.Named("Wizard");
        var mage = fight.Named("Mage");
        Assert.Equal(0, mage.T.Saves[2]);
        Assert.False(mage.T.MagicResistance);
        Assert.Equal(15, wizard.SlotState!.Plan.SpellDc);
        var fireball = MonsterCast(Action(mage, "Fireball"));
        Assert.Equal(4, fireball.Level);

        var stopped = 0;
        for (var i = 0; i < N; i++)
        {
            Ready(wizard);
            if (fight.GateSpell(mage, [wizard], fireball) == SpellGate.Fails)
            {
                stopped++;
            }
        }

        Assert.Equal(N, fight.CounterspellsCast);
        Within(0.70, stopped, "failed-save rate");
    }

    /// <summary>The wizard has its reaction and a full day's 3rd-level slots again before each cast.</summary>
    private static void Ready(Creature wizard)
    {
        wizard.ReactionAvailable = true;
        var pool = wizard.SlotState!.Plan.SlotPool[3];
        wizard.PoolLeft[pool] += wizard.PoolUsed[pool];
        wizard.PoolUsed[pool] = 0;
    }

    private void Within(double p, int hits, string what)
    {
        var se = Math.Sqrt(p * (1 - p) / N);
        var rate = (double)hits / N;
        output.WriteLine($"{what} {rate:0.0000} over {N} casts, expected {p} ± {4 * se:0.0000} (4 SE)");
        Assert.True(Math.Abs(rate - p) <= 4 * se, $"{what} {rate:0.0000}, expected {p} ± {4 * se:0.0000}");
    }
}
