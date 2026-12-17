using DndMcp.Domain.Simulation;
using DndMcp.Tests.Srd.Combatants;
using Xunit;
using Xunit.Abstractions;

namespace DndMcp.Tests.Simulation.Stage2;

/// <summary>
/// Lane ANTI, builder A2: the cast check's rate against its exact odds, within 4 standard errors. The encounter party's
/// 2024 level 8 cleric has Wis 20 (+5: 17 at level 1, +1 at the level 4 ASI, +2 at level 8, <c>ArchetypeKit</c>'s
/// <c>AbilityTrack</c>), so it passes a DC 15 check on 10+ and fails at 9/20 = 0.45.
/// </summary>
public sealed class AntimagicStatisticalTests(ITestOutputHelper output)
{
    [Fact]
    public void CastCheck_A2024Level8Cleric_FailsDc15At045()
    {
        const int n = 20_000;
        var fight = Scripted.Begin(AntimagicFieldTests.Spec([AntimagicFieldTests.Arch("cleric", 8, name: "Cleric")],
            [SimKit.Monster(CorrectedSrd.Shipped.StatBlock("2024", "ogre"))], """{"fields": [{"kind": "check", "dc": 15, "covers": "all"}]}"""), seed: 1209);
        var cleric = fight.Named("Cleric");
        var ogre = fight.Named("Ogre");
        Assert.Equal(5, cleric.FieldState!.CheckModifier);

        var targets = new List<Creature>();
        var info = new SpellCastInfo(3, SpellCastKind.Damage, 0, true, true, -1, null);
        var fails = 0;
        for (var i = 0; i < n; i++)
        {
            targets.Clear();
            targets.Add(ogre);
            if (fight.GateSpell(cleric, targets, info) == SpellGate.Fails)
            {
                fails++;
            }
        }

        const double p = 0.45;
        var se = Math.Sqrt(p * (1 - p) / n);
        var rate = (double)fails / n;
        output.WriteLine($"fail rate {rate:0.0000} over {n} checks, expected {p} ± {4 * se:0.0000} (4 SE)");
        Assert.True(Math.Abs(rate - p) <= 4 * se, $"fail rate {rate:0.0000}, expected {p} ± {4 * se:0.0000}");
        Assert.Equal(fails, fight.Antimagic!.FailedChecks);
    }
}
