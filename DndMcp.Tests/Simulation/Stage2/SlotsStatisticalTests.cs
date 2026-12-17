using DndMcp.Domain.Simulation;
using DndMcp.Domain.Simulation.Archetypes;
using Xunit;

namespace DndMcp.Tests.Simulation.Stage2;

/// <summary>
/// Stage 2 item 2.1 against the closed form (contract 4.2, lane SLOTS, builder S1): a hand-built plan in the agreement
/// harness (<see cref="DummyDpr.RunWithTraits"/>, one infinite-HP dummy) must deal, on average, what the dice and the save
/// or hit odds say, within 4 standard errors. The plan's spell is cast at its best slot first (round 1) and at the next
/// one after (round 2), so both the slot choice and the upcast dice are measured, not just one cast.
/// </summary>
public sealed class SlotsStatisticalTests
{
    // A level 9 2024 caster, Int 18: spell save DC 16, spell attack +8. Its only weapon hits on a natural 20 for 1, and it
    // never swings while a plan spell is castable.
    private const string Caster = """
        { "name": "Caster", "edition": "2024", "level": 9, "abilities": {"int": 18},
          "attacks": [{ "name": "Poke", "damage": "1", "damage_type": "piercing", "to_hit": {"total": -10}, "properties": ["ranged"] }] }
        """;

    private const int Iterations = 40_000;

    private static DummyDprResult Run(PlanSpell spell, string target, ulong seed, params (int Level, int Size)[] pools)
    {
        var (build, resolved) = SimKit.Resolve(Caster, target);
        var traits = SlotsTests.Traits(TraitKit.SlotPools(pools), [spell]);
        return DummyDpr.RunWithTraits(build, resolved, rounds: 2, Iterations, seed, traits);
    }

    private static void Agrees(DummyDprResult sim, double round1, double round2)
    {
        Assert.InRange(sim.Round1Mean, round1 - (4 * sim.Round1StandardError), round1 + (4 * sim.Round1StandardError));
        var perRound = (round1 + round2) / 2;
        Assert.InRange(sim.MeanPerRound, perRound - (4 * sim.StandardError), perRound + (4 * sim.StandardError));
    }

    /// <summary>
    /// 2024 "fireball" (8d6 fire, Dex half, +1d6 per level above 3rd) with a 5th- and a 3rd-level slot against Dex +3:
    /// it fails on 1-12 of the d20 (DC 16), so 0.6. Half damage rounds down, and a sum of d6s is odd half the time, so a
    /// success takes (mean − ½) / 2. Round 1 at 5th (10d6, 35): 0.6 × 35 + 0.4 × 17.25; round 2 at 3rd (8d6, 28):
    /// 0.6 × 28 + 0.4 × 13.75.
    /// </summary>
    [Fact]
    public void SaveSpell_AtTwoSlotLevels_AgreesWithTheClosedForm()
    {
        var sim = Run(SlotsTests.Fireball, """{ "ac": 15, "saves": {"dex": 3} }""", 20261213, (3, 1), (5, 1));
        var fail = (16 - 3 - 1) / 20.0;
        Agrees(sim, (fail * 35) + ((1 - fail) * (35 - 0.5) / 2), (fail * 28) + ((1 - fail) * (28 - 0.5) / 2));
    }

    /// <summary>
    /// 2024 "guiding-bolt" (ranged spell attack, 4d6 radiant, +1d6 per level above 1st) at 2nd then 1st against AC 15: +8
    /// hits on 7-20 (0.7), a 20 is a critical hit (0.05) that doubles the dice. Round 1 (5d6): 0.65 × 17.5 + 0.05 × 35;
    /// round 2 (4d6): 0.65 × 14 + 0.05 × 28.
    /// </summary>
    [Fact]
    public void SpellAttack_AtTwoSlotLevels_AgreesWithTheClosedForm()
    {
        var bolt = new PlanSpell
        {
            Label = "Guiding Bolt", Use = SpellUse.Damage, BaseLevel = 1, Damage = [new SpellDamage("4d6", "radiant", "1d6")], Delivery = SpellDelivery.Attack,
        };
        var sim = Run(bolt, """{ "ac": 15 }""", 7_919, (1, 1), (2, 1));
        Agrees(sim, (0.65 * 17.5) + (0.05 * 35), (0.65 * 14) + (0.05 * 28));
    }

    /// <summary>2024 "magic-missile": darts of 1d4 + 1 that always hit, one more per level: 4 darts at 2nd (14), then 3 at 1st (10.5).</summary>
    [Fact]
    public void MagicMissile_AtTwoSlotLevels_AgreesWithTheClosedForm()
    {
        var missile = new PlanSpell
        {
            Label = "Magic Missile", Use = SpellUse.Damage, BaseLevel = 1, Damage = [new SpellDamage("1d4+1", "force")], Delivery = SpellDelivery.AutoHit,
            Count = 3, UpcastCount = 1,
        };
        var sim = Run(missile, """{ "ac": 15 }""", 31, (1, 1), (2, 1));
        Agrees(sim, 4 * 3.5, 3 * 3.5);
    }
}
