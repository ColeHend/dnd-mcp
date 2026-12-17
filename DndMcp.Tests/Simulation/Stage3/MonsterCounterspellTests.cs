using DndMcp.Domain.Simulation;
using DndMcp.Tests.Simulation.Stage2;
using DndMcp.Tests.Srd.Combatants;
using Xunit;
using K = DndMcp.Domain.Simulation.StatBlockValues;

namespace DndMcp.Tests.Simulation.Stage3;

/// <summary>
/// Stage 3 lane FEAT-S, F6: a stat block's Counterspell (the 2014 mage's, archmage's and lich's, and the 2024 "Protective
/// Magic" of the mage, archmage and lich). Rules, <c>5e-SRD-Spells.json</c> "counterspell": 2014, "If the creature is casting
/// a spell of 3rd level or lower, its spell fails and has no effect. If it is casting a spell of 4th level or higher, make an
/// ability check using your spellcasting ability. The DC equals 10 + the spell's level"; 2024, "The creature makes a
/// Constitution saving throw. On a failed save, the spell dissipates with no effect ... If that spell was cast with a spell
/// slot, the slot isn't expended." The 2024 mage's Protective Magic (<c>5e-SRD-Monsters.json</c>): "casts Counterspell or
/// Shield ... 3/day", one use shared between the two.
/// </summary>
public sealed class MonsterCounterspellTests
{
    private const int N = 20_000;

    private static SimulationCombatant Arch(string archetype, int level, string edition, string? name = null) =>
        new(new CombatantSpec { Name = name, Archetype = archetype, Level = level, Edition = edition });

    private static SimulationCombatant Srd(string edition, string slug, string? name = null) => CounterspellTests.Srd(edition, slug, name);

    private static SpellCastInfo Cast(int level, double value = 1_000) => new(level, SpellCastKind.Damage, value, false, true, -1, null);

    private static MonsterAction CounterOf(Creature m) => Assert.Single(m.T.Counters);

    /// <summary>The mage has its reaction and its day's uses back, as at the start of a fight.</summary>
    private static void Ready(Creature mage)
    {
        mage.ReactionAvailable = true;
        var counter = CounterOf(mage);
        if (counter.PoolSlot >= 0)
        {
            mage.PoolLeft[counter.PoolSlot] = mage.T.PoolSizes[counter.PoolSlot];
            mage.PoolUsed[counter.PoolSlot] = 0;
        }

        foreach (var action in mage.T.Parries.Append(counter).Where(a => a.UsageSlot >= 0))
        {
            mage.UsesLeft[action.UsageSlot] = Math.Max(1, action.Source.Usage.Uses ?? 1);
        }
    }

    private static void Within(double expected, int hits, string what)
    {
        var rate = hits / (double)N;
        var error = Math.Sqrt(expected * (1 - expected) / N);
        Assert.True(Math.Abs(rate - expected) <= 4 * error, $"{what}: {rate:0.0000} vs {expected:0.0000} (4 standard errors {4 * error:0.0000})");
    }

    // ------------------------------------------------------------------------------------------------------------------
    // The data: where the compiler and the reader put it.
    // ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void TheReading_GivesEachCounterspeller_ItsDcAndItsCheckBonus()
    {
        var mage2014 = CorrectedSrd.Shipped.StatBlock("2014", "mage");
        var counter = Assert.Single(mage2014.Reactions, r => r.Kind == K.ActionKinds.Counter);
        // "spell save DC 14, +6 to hit": the check modifier is the to-hit bonus less proficiency (+3), so +3.
        Assert.Equal((K.ActionSlots.Reaction, 3, 14, 3, "slot:3"), (counter.Slot, counter.SpellLevel, counter.CounterDc, counter.CounterCheckBonus, counter.Usage.Pool));

        var mage2024 = CorrectedSrd.Shipped.StatBlock("2024", "mage");
        var protective = Assert.Single(mage2024.Reactions, r => r.Kind == K.ActionKinds.Counter);
        Assert.Equal((14, K.UsageKinds.PerDay, 3), (protective.CounterDc, protective.Usage.Kind, protective.Usage.Uses));
        var shield = Assert.Single(mage2024.Reactions, r => r.Kind == K.ActionKinds.Parry);
        Assert.Equal(protective.Usage, shield.Usage); // one use, shared
        Assert.DoesNotContain(mage2024.Warnings, w => w.Message.Contains("Counterspell", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------------------------------------------------------
    // 2014: outright up to its own level, a check above.
    // ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Edition2014_AMageStopsAFireballOutright_AndChecksAgainstAFourthLevelSpell()
    {
        var fight = Scripted.Begin(CounterspellTests.Spec([Arch("wizard", 5, "2014", "Wizard")], [Srd("2014", "mage")], "2014"), seed: 1209);
        var wizard = fight.Named("Wizard");
        var mage = fight.Named("Mage");
        Assert.Equal(3, CounterOf(mage).CounterCheckBonus);

        var draw = fight.PeekNextDraw();
        Ready(mage);
        Assert.Equal(SpellGate.Fails, fight.GateSpell(wizard, [mage], Cast(3))); // a level 5 wizard's Fireball
        Assert.Equal(draw, fight.PeekNextDraw()); // an outright stop draws no die
        Assert.Equal(1, fight.CounterspellsCast);
        Assert.False(mage.ReactionAvailable);

        var stopped = 0;
        for (var i = 0; i < N; i++)
        {
            Ready(mage);
            if (fight.GateSpell(wizard, [mage], Cast(4)) == SpellGate.Fails)
            {
                stopped++;
            }
        }

        // d20 + 3 against DC 14: 11 or more, 10/20.
        Assert.Equal(0.5, Fight.CounterCheckChance(3, Fight.CounterCheckDc(4)), 12);
        Within(0.5, stopped, "the mage's check against a 4th-level spell");
    }

    // ------------------------------------------------------------------------------------------------------------------
    // 2024: the caster's Constitution save, a refund, and the reserve for Shield.
    // ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Edition2024_AMageMakesTheCasterSave_AgainstItsDc()
    {
        var fight = Scripted.Begin(CounterspellTests.Spec([Arch("wizard", 5, "2024", "Wizard")], [Srd("2024", "mage")], "2024"), seed: 1209);
        var wizard = fight.Named("Wizard");
        var mage = fight.Named("Mage");
        var bonus = wizard.T.Saves[2];
        var stopped = 0;
        for (var i = 0; i < N; i++)
        {
            Ready(mage);
            if (fight.GateSpell(wizard, [mage], Cast(3)) == SpellGate.Fails)
            {
                stopped++;
            }
        }

        // The wizard fails its Con save against DC 14 when d20 + bonus is under 14.
        Within(Math.Clamp((14 - bonus - 1) / 20.0, 0, 1), stopped, "the wizard's failed Constitution saves");
    }

    /// <summary>"If that spell was cast with a spell slot, the slot isn't expended": a countered monster's slot comes back.</summary>
    [Fact]
    public void Edition2024_ACounteredSpellsSlotComesBack()
    {
        var sawCountered = false;
        var sawResolved = false;
        for (ulong seed = 1; seed <= 200 && !(sawCountered && sawResolved); seed++)
        {
            // A 2024 mage (Protective Magic) counters a 2014 mage's Fireball, which spent a 3rd-level slot.
            var fight = Scripted.Begin(CounterspellTests.Spec([Srd("2024", "mage", "Guardian")], [Srd("2014", "mage", "Caster")], "2024"), seed);
            var guardian = fight.Named("Guardian");
            var caster = fight.Named("Caster");
            var fireball = CounterspellTests.Action(caster, "Fireball");
            var pool = fireball.PoolSlot;
            Assert.True(pool >= 0);
            var full = caster.PoolLeft[pool];
            caster.PoolLeft[pool]--;
            caster.PoolUsed[pool]++; // the cast site's Consume

            var gate = fight.GateSpell(caster, [guardian], CounterspellTests.MonsterCast(fireball));

            if (gate == SpellGate.Fails)
            {
                sawCountered = true;
                Assert.Equal(full, caster.PoolLeft[pool]);
                Assert.Equal(0, caster.PoolUsed[pool]);
            }
            else
            {
                sawResolved = true;
                Assert.Equal(full - 1, caster.PoolLeft[pool]);
            }
        }

        Assert.True(sawCountered && sawResolved, $"countered {sawCountered}, resolved {sawResolved}");
    }

    /// <summary>Protective Magic's last use is kept for Shield (S2-D2's reserve): with one use left the mage does not counter; with two it does, and one is left.</summary>
    [Fact]
    public void Edition2024_ProtectiveMagic_KeepsItsLastUseForShield()
    {
        var fight = Scripted.Begin(CounterspellTests.Spec([Arch("wizard", 5, "2024", "Wizard")], [Srd("2024", "mage")], "2024"), seed: 7);
        var wizard = fight.Named("Wizard");
        var mage = fight.Named("Mage");
        var shield = Assert.Single(mage.T.Parries);
        Assert.Equal(3, mage.UsesLeft[shield.UsageSlot]);

        mage.UsesLeft[shield.UsageSlot] = 1;
        Assert.Equal(SpellGate.Resolves, fight.GateSpell(wizard, [mage], Cast(3)));
        Assert.Equal(0, fight.CounterspellsCast);
        Assert.True(mage.ReactionAvailable);
        Assert.Equal(1, mage.UsesLeft[shield.UsageSlot]);

        mage.UsesLeft[shield.UsageSlot] = 2;
        fight.GateSpell(wizard, [mage], Cast(3));
        Assert.Equal(1, fight.CounterspellsCast);
        Assert.False(mage.ReactionAvailable);
        Assert.Equal(1, mage.UsesLeft[shield.UsageSlot]); // the shared count went down by one; Shield still has its use
    }

    // ------------------------------------------------------------------------------------------------------------------
    // The decision rule, the guards, no counter-counter, fields.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>Decision 51: value × P(stop) against the cost of the slot's best damaging spell (2014), which a small value does not pay for.</summary>
    [Fact]
    public void ACheapSpell_IsNotCountered_WhenTheSlotWouldDoMore_ButAFreeUseCountersAnything()
    {
        var fight = Scripted.Begin(CounterspellTests.Spec([Arch("wizard", 5, "2014", "Wizard")], [Srd("2014", "mage")], "2014"), seed: 5);
        var wizard = fight.Named("Wizard");
        var mage = fight.Named("Mage");
        var draw = fight.PeekNextDraw();

        Assert.Equal(SpellGate.Resolves, fight.GateSpell(wizard, [mage], Cast(3, value: 1))); // 1 x 1 < a Fireball at the wizard
        Assert.Equal(0, fight.CounterspellsCast);
        Assert.True(mage.ReactionAvailable);
        Assert.Equal(draw, fight.PeekNextDraw()); // the decision draws no die

        // 2024: a per-day use costs nothing, so any spell worth anything is worth the use (while two are left).
        var fresh = Scripted.Begin(CounterspellTests.Spec([Arch("wizard", 5, "2024", "Wizard")], [Srd("2024", "mage")], "2024"), seed: 5);
        fresh.GateSpell(fresh.Named("Wizard"), [fresh.Named("Mage")], Cast(3, value: 0.001));
        Assert.Equal(1, fresh.CounterspellsCast);
    }

    /// <summary>
    /// The decision's stop chance (review FS4): a 3rd-level spell is stopped outright (P = 1), so a value just above the cost
    /// is countered; a 4th-level one is a d20 + 3 check against DC 14 (P = 0.5), so the same value is not.
    /// </summary>
    [Fact]
    public void Edition2014_TheDecisionUsesTheStopChance_OutrightAtItsLevel_HalfAboveIt()
    {
        var fight = Scripted.Begin(CounterspellTests.Spec([Arch("wizard", 5, "2014", "Wizard")], [Srd("2014", "mage")], "2014"), seed: 7);
        var wizard = fight.Named("Wizard");
        var mage = fight.Named("Mage");

        bool Counters(int level, double value)
        {
            Ready(mage);
            var countered = fight.GateSpell(wizard, [mage], Cast(level, value)) == SpellGate.Fails;
            Ready(mage);
            return countered;
        }

        // The cost, found as the smallest value a level 3 spell (P = 1) is worth countering at.
        double low = 0, high = 100_000;
        for (var i = 0; i < 60; i++)
        {
            var mid = (low + high) / 2;
            if (Counters(3, mid))
            {
                high = mid;
            }
            else
            {
                low = mid;
            }
        }

        var cost = high;
        Assert.InRange(cost, 0.5, 50_000);
        Assert.True(Counters(3, cost * 1.05)); // x 1 clears the cost; a check at 0.55 would not (1.05 x 0.55 < 1)
        Assert.False(Counters(4, cost * 1.5)); // x 0.5 does not
        Assert.True(Counters(4, cost * 2.2)); // x 0.5 does
    }

    [Fact]
    public void NoCounterCountering_AWizardDoesNotCounterAMagesCounterspell()
    {
        var fight = Scripted.Begin(CounterspellTests.Spec([Arch("wizard", 5, "2014", "Wizard")], [Srd("2014", "mage")], "2014"), seed: 3);
        var wizard = fight.Named("Wizard");
        var mage = fight.Named("Mage");
        var slots = Enumerable.Range(1, 9).Sum(l => fight.SlotsLeft(wizard, l));

        fight.GateSpell(wizard, [mage], Cast(3));

        Assert.Equal(1, fight.CounterspellsCast); // the mage's, and only that
        Assert.Equal(1, fight.CounterEvaluations); // the gate ran once: for the wizard's spell
        Assert.True(wizard.ReactionAvailable);
        Assert.Equal(slots, Enumerable.Range(1, 9).Sum(l => fight.SlotsLeft(wizard, l)));
    }

    [Fact]
    public void ANeverCountersCantripsHealsShieldOrACounterspell()
    {
        var fight = Scripted.Begin(CounterspellTests.Spec([Arch("wizard", 5, "2014", "Wizard")], [Srd("2014", "mage")], "2014"));
        var wizard = fight.Named("Wizard");
        var mage = fight.Named("Mage");
        foreach (var (level, kind) in new[] { (0, SpellCastKind.Damage), (3, SpellCastKind.Heal), (1, SpellCastKind.Reaction), (3, SpellCastKind.Counter) })
        {
            Assert.Equal(SpellGate.Resolves, fight.GateSpell(wizard, [mage], new SpellCastInfo(level, kind, 1_000, false, true, -1, null)));
        }

        Assert.Equal(0, fight.CounterspellsCast);
        Assert.True(mage.ReactionAvailable);
    }

    /// <summary>A mage inside a full anti-magic field casts no spell, so it never counters (review S12).</summary>
    [Fact]
    public void AMageInsideAFullField_NeverCounters()
    {
        var fight = Scripted.Begin(CounterspellTests.Spec([Arch("wizard", 5, "2014", "Wizard")], [Srd("2014", "mage")], "2014",
            """{"fields": [{"kind": "full", "covers": "enemies"}]}"""));
        var mage = fight.Named("Mage");

        Assert.Equal(SpellGate.Resolves, fight.GateSpell(fight.Named("Wizard"), [], Cast(3)));
        Assert.Equal(0, fight.CounterspellsCast);
        Assert.True(mage.ReactionAvailable);
    }

    /// <summary>A mage that is surprised, or down, or has used its reaction, does not counter.</summary>
    [Fact]
    public void AMageWithNoReaction_DoesNotCounter()
    {
        var fight = Scripted.Begin(CounterspellTests.Spec([Arch("wizard", 5, "2014", "Wizard")], [Srd("2014", "mage")], "2014"));
        var mage = fight.Named("Mage");
        mage.ReactionAvailable = false;

        Assert.Equal(SpellGate.Resolves, fight.GateSpell(fight.Named("Wizard"), [mage], Cast(3)));
        Assert.Equal(0, fight.CounterspellsCast);
    }

    /// <summary>
    /// Neutrality: a side with no stat block counterspeller never evaluates one. Checked on a fighter party against ogres, and on
    /// the neutrality fights' casters (a 2024 mage with its Counterspell taken out, since the real one counters; review B1).
    /// </summary>
    [Fact]
    public void ASideWithNoMonsterCounterspeller_IsUntouched()
    {
        var ogres = SimulationPreparation.Prepare(SimKit.Spec([SimKit.Pc(SimKit.Fighter2024, hp: 44, ac: 18, name: "Fighter", count: 4)], [SimKit.Monster(TestStatBlocks.Ogre, count: 3)])).Setup;
        Assert.False(ogres.CanCounter(0));
        Assert.False(ogres.CanCounter(1));

        var plainMage = SimulationPreparation.Prepare(CounterspellTests.Spec([Arch("fighter", 5, "2024")], [CounterspellTests.SrdNoCounter("2024", "mage")], "2024")).Setup;
        Assert.False(plainMage.CanCounter(1));
        Assert.True(SimulationPreparation.Prepare(CounterspellTests.Spec([Arch("fighter", 5, "2024")], [Srd("2024", "mage")], "2024")).Setup.CanCounter(1));

        var fight = Scripted.Begin(SimKit.Spec([SimKit.Pc(SimKit.Fighter2024, hp: 44, ac: 18, name: "Fighter", count: 4)], [SimKit.Monster(TestStatBlocks.Ogre, count: 3)]));
        for (ulong seed = 1; seed <= 20; seed++)
        {
            fight.Run(seed);
        }

        Assert.Equal(0, fight.CounterEvaluations);
        Assert.Equal(0, fight.CounterspellsCast);
    }
}
