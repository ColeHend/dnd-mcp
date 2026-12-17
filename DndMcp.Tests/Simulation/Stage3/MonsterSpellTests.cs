using DndMcp.Domain.Simulation;
using DndMcp.Tests.Srd.Combatants;
using Xunit;
using K = DndMcp.Domain.Simulation.StatBlockValues;

namespace DndMcp.Tests.Simulation.Stage3;

/// <summary>
/// Stage 3 lane FEAT-S, F4: the small monster spell set (Command, Fear, Charm Person, Dominate, 2024 Sleep, Power Word
/// Stun). Rules, from the SRD records (<c>content/5e-database/v7.0.0/{2014,2024}/5e-SRD-Spells.json</c>) and the overlay
/// <c>content/overrides/spells.{2014,2024}.json</c>:
/// <list type="bullet">
/// <item>Command (2014 and 2024 "command"): Wis save; Grovel "falls prone and then ends its turn". Simulated as Prone that loses its next turn.</item>
/// <item>Fear (both editions): Wis save, 30-foot cone; Frightened, Dash away on each of its turns, saving only out of sight; simulated as Frightened that loses its turns, repeating the save at the end of each, at most 10 rounds.</item>
/// <item>Charm Person: Wis save, "with Advantage if you or your allies are fighting it"; Charmed until you or your allies damage it.</item>
/// <item>Dominate Person and Monster: Charmed, "Each time the target takes damage, it makes a new Wisdom saving throw".</item>
/// <item>Power Word Stun: "If the target has 150 hit points or fewer, it is stunned. Otherwise, the spell has no effect"; Con save at the end of each of its turns.</item>
/// </list>
/// Whatever needs the lane FEAT-E's damage hook (a condition that ends, or saves, when its holder takes damage) is tested for
/// its data here and, end to end, by FEAT-PIN's fights; this lane does not own that hook.
/// </summary>
public sealed class MonsterSpellTests
{
    private static readonly SimulationCombatant Fighter = SimKit.Pc(SimKit.Fighter2024, hp: 500, ac: 18, name: "Fighter");

    private static StatBlock Block(string edition, string slug) => CorrectedSrd.Shipped.StatBlock(edition, slug);

    private static SimulationCombatant Monster(string edition, string slug, int? count = null) => SimKit.Monster(Block(edition, slug), count: count);

    private static SimulationCombatant Arch(string archetype, int level, string edition) =>
        new(new CombatantSpec { Archetype = archetype, Level = level, Edition = edition });

    /// <summary>Every action a creature can reach: its lists, and what its routines use.</summary>
    private static IEnumerable<MonsterAction> Reach(Creature m)
    {
        var seen = new HashSet<MonsterAction>();
        var queue = new Queue<MonsterAction>(m.T.Actions.Concat(m.T.BonusActions).Concat(m.T.Limited).Concat(m.T.LegendaryActions));
        while (queue.Count > 0)
        {
            var action = queue.Dequeue();
            if (!seen.Add(action))
            {
                continue;
            }

            yield return action;
            foreach (var (used, _) in action.Uses)
            {
                queue.Enqueue(used);
            }
        }
    }

    private static MonsterAction Spell(Creature m, string name) => Reach(m).First(a => a.Name == name && a.IsSpell);

    // ------------------------------------------------------------------------------------------------------------------
    // Data: what the overlay gives each action (each number from the SRD record).
    // ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void TheCastActions_CarryTheOverlayNumbers()
    {
        var dragon = Scripted.Begin([Fighter], [Monster("2024", "adult-red-dragon")]).Named("Adult Red Dragon");
        var command = Spell(dragon, "Command");
        Assert.Equal((K.ActionKinds.Save, "wis", K.OnSuccess.None), (command.Source.Kind, command.Save!.Ability, command.Save.OnSuccess));
        Assert.Null(command.Save.Advantage);
        Assert.Equal((K.Conditions.Prone, true), (command.Source.Condition!.Condition, command.Source.Condition.LosesTurns));
        Assert.Equal(K.Durations.UntilEndOfTargetTurn, command.Source.Condition.Duration);

        var lich = Scripted.Begin([Fighter], [Monster("2024", "lich")]).Named("Lich");
        var fear = Spell(lich, "Fear");
        Assert.Equal((K.Shapes.Cone, 30, true, K.Conditions.Frightened), (fear.Source.Area!.Shape, fear.Source.Area.Size, fear.Source.Condition!.LosesTurns == true, fear.Source.Condition.Condition));
        Assert.Equal((K.Durations.SaveEnds, 10, "wis"), (fear.Source.Condition.Duration, fear.Source.Condition.Rounds, fear.Source.Condition.SaveEnds!.Ability));
        Assert.Equal(20, fear.Source.Condition.SaveEnds.Dc); // the lich's spell save DC

        var oni = Scripted.Begin([Fighter], [Monster("2024", "oni")]).Named("Oni");
        var charm = Spell(oni, "Charm Person");
        Assert.True(charm.Save!.Advantage);
        Assert.Equal((K.Conditions.Charmed, true, K.Durations.Fight), (charm.Source.Condition!.Condition, charm.Source.Condition.EndsOnDamage == true, charm.Source.Condition.Duration));
        Assert.Null(charm.Source.Condition.SaveEnds); // the repeat save has no Advantage: it has no save at all
        var sleep = Spell(oni, "Sleep");
        Assert.Equal((K.Conditions.Incapacitated, true, K.Shapes.Sphere, 5), (sleep.Source.Condition!.Condition, sleep.Source.Condition.EndsOnDamage == true, sleep.Source.Area!.Shape, sleep.Source.Area.Size));
        Assert.Equal(K.Durations.UntilEndOfTargetTurn, sleep.Source.Condition.Duration);

        var succubus = Scripted.Begin([Fighter], [Monster("2024", "succubus")]).Named("Succubus");
        var dominate = Spell(succubus, "Dominate Person");
        Assert.True(dominate.Save!.Advantage);
        Assert.Equal((K.Conditions.Charmed, true, true, K.Durations.Rounds, 10), (dominate.Source.Condition!.Condition, dominate.Source.Condition.LosesTurns == true,
            dominate.Source.Condition.SaveOnDamage == true, dominate.Source.Condition.Duration, dominate.Source.Condition.Rounds));
        Assert.Null(dominate.Source.Condition.SaveEnds); // no save at the end of its turns
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Command and Fear: the target loses its turns, and nothing else.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>A 2024 red dragon's Commanding Presence (legendary Command) costs a PC its next turn, and no more.</summary>
    [Fact]
    public void CommandingPresence_CostsAPcItsNextTurn_AndOnlyThat()
    {
        var landed = 0;
        for (ulong seed = 1; seed <= 80; seed++)
        {
            var fight = Scripted.Begin([Fighter], [Monster("2024", "adult-red-dragon")], seed);
            var dragon = fight.Named("Adult Red Dragon");
            var pc = fight.Named("Fighter");
            fight.ExecuteForTest(dragon, Spell(dragon, "Command"));
            if (!pc.Has(Cond.Prone))
            {
                Assert.Equal(0, pc.TurnsLost);
                continue;
            }

            landed++;
            Assert.Equal(1, pc.TurnsLost);
            Assert.False(pc.Incapacitated); // it loses its turn; it is not Incapacitated
            var dealt = pc.DealtRaw;
            fight.TakeTurn(pc);
            Assert.Equal(dealt, pc.DealtRaw);
            Assert.Equal(0, pc.TurnsLost);
            Assert.False(pc.Has(Cond.Prone)); // exactly that turn, not "until it stands"
        }

        Assert.InRange(landed, 1, 79);
    }

    /// <summary>Review S1: a Commanded creature keeps its concentration and its Rage (2024: Stunned would end Rage below level 15).</summary>
    [Fact]
    public void ALosesTurnsCondition_KeepsConcentrationAndRage()
    {
        var fight = Scripted.Begin([Arch("cleric", 5, "2024"), Arch("barbarian", 3, "2024")], [Monster("2024", "adult-red-dragon")], edition: "2024");
        var dragon = fight.Named("Adult Red Dragon");
        var cleric = fight.Named("Cleric");
        var barbarian = fight.Named("Barbarian");
        fight.StartConcentration(cleric, "Spirit Guardians", 0, deactivates: false);
        var token = cleric.ConcentrationToken;
        fight.TakeTurn(barbarian);
        var rage = barbarian.Martial!.Template.RageNumber;
        Assert.True(barbarian.Pc!.Active[rage]);

        var template = Spell(dragon, "Command").Condition!;
        Assert.True(template.LosesTurns);
        Assert.True(fight.AddCondition(dragon, cleric, template, 0));
        Assert.True(fight.AddCondition(dragon, barbarian, template, 0));
        fight.TakeTurn(cleric);
        fight.TakeTurn(barbarian);

        Assert.Equal(token, cleric.ConcentrationToken);
        Assert.True(barbarian.Pc.Active[rage]);
        Assert.True(cleric.ReactionAvailable);
    }

    /// <summary>Review S1 and FS5: a Commanded druid keeps its Wild Shape form (a lost turn is not Incapacitated).</summary>
    [Fact]
    public void ALosesTurnsCondition_KeepsAWildShapeForm()
    {
        var fight = Scripted.Begin([Arch("druid", 5, "2024")], [Monster("2024", "adult-red-dragon")], edition: "2024");
        var dragon = fight.Named("Adult Red Dragon");
        var druid = fight.Named("Druid");
        Assert.NotNull(druid.Form);
        fight.EnterForm(druid, druid.Form);
        Assert.True(druid.Form.InForm);

        var template = Spell(dragon, "Command").Condition!;
        Assert.True(fight.AddCondition(dragon, druid, template, 0));
        fight.TakeTurn(druid);

        Assert.True(druid.Form.InForm);
        Assert.Equal(0, druid.TurnsLost);
    }

    /// <summary>Review S1: a Frightened creature that loses its turns keeps its reaction (Shield), since it is not Incapacitated.</summary>
    [Fact]
    public void AFearedPc_KeepsItsReaction()
    {
        var fight = Scripted.Begin([Arch("wizard", 3, "2024")], [Monster("2024", "lich")], edition: "2024");
        var lich = fight.Named("Lich");
        var wizard = fight.Named("Wizard");
        var fear = Spell(lich, "Fear").Condition!;

        Assert.True(fight.AddCondition(lich, wizard, fear, 0));
        Assert.Equal(1, wizard.TurnsLost);
        Assert.True(wizard.ReactionAvailable);
        Assert.False(wizard.Incapacitated);
    }

    /// <summary>
    /// Fear repeats its save at the end of each of the target's turns (both editions: "the creature makes a Wisdom saving
    /// throw" out of sight), so a held creature is sometimes freed after one turn and sometimes holds on; the round cap is 10.
    /// </summary>
    [Fact]
    public void Fear_RepeatsItsSaveAtTheEndOfEachTurn()
    {
        var (freedFirst, heldAfterFirst) = (0, 0);
        for (ulong seed = 1; seed <= 120; seed++)
        {
            var fight = Scripted.Begin([Fighter], [Monster("2024", "lich")], seed);
            var lich = fight.Named("Lich");
            var pc = fight.Named("Fighter");
            Assert.True(fight.AddCondition(lich, pc, Spell(lich, "Fear").Condition!, 0));
            fight.TakeTurn(pc);
            if (pc.Has(Cond.Frightened))
            {
                heldAfterFirst++;
            }
            else
            {
                freedFirst++;
            }
        }

        Assert.True(freedFirst > 0 && heldAfterFirst > 0, $"freed {freedFirst}, held {heldAfterFirst}");
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Dominate: no save at the end of its turns; it holds for its rounds.
    // ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Dominate_HasNoSaveAtTheEndOfItsTurns()
    {
        var fight = Scripted.Begin([Fighter], [Monster("2024", "succubus")]);
        var succubus = fight.Named("Succubus");
        var pc = fight.Named("Fighter");
        var template = Spell(succubus, "Dominate Person").Condition!;
        Assert.Equal((DurationKind.Rounds, true, true), (template.Duration, template.LosesTurns, template.SaveOnDamage));
        Assert.Equal(("wis", succubus.T.StatBlock!.Actions.Concat(succubus.T.StatBlock.Spells).First(a => a.Name == "Dominate Person").Save!.Dc), (template.SaveAbility, template.SaveDc));

        Assert.True(fight.AddCondition(succubus, pc, template, 0));
        for (var turn = 0; turn < 4; turn++)
        {
            fight.TakeTurn(pc);
            Assert.True(pc.Has(Cond.Charmed)); // four turns with no damage and no end-of-turn save: it holds
        }
    }

    /// <summary>Review S6/R1: the frightened-and-charmed assumption line is idle for a Fear-only monster, and kept for a Charm Person caster.</summary>
    [Fact]
    public void TheFrightenedLine_IsIdleForFearOnly_AndKeptForACharmPersonCaster()
    {
        var fear = Simulator.Run(SimKit.Spec([Fighter], [Monster("2024", "lich"), Monster("2024", "zombie", 2)], iterations: 10), 3);
        Assert.Contains(SimulationPreparation.FrightenedLine, fear.IdleAssumptions);

        var charm = Simulator.Run(SimKit.Spec([Fighter], [Monster("2024", "oni")], iterations: 10), 3);
        Assert.DoesNotContain(SimulationPreparation.FrightenedLine, charm.IdleAssumptions);
    }

    /// <summary>A skipped turn is logged as a lost turn, never as Incapacitated (review R12).</summary>
    [Fact]
    public void ASkippedTurn_IsLoggedAsALostTurn()
    {
        var fight = new Fight(SimulationPreparation.Prepare(SimKit.Spec([Fighter], [Monster("2024", "adult-red-dragon")])).Setup);
        var log = new CombatLog();
        fight.Begin(1, log);
        var dragon = fight.Named("Adult Red Dragon");
        var pc = fight.Named("Fighter");
        Assert.True(fight.AddCondition(dragon, pc, Spell(dragon, "Command").Condition!, 0));
        fight.TakeTurn(pc);

        var text = log.Finish(string.Empty);
        Assert.Contains("  loses its turn: no action", text, StringComparison.Ordinal);
        Assert.DoesNotContain("incapacitated: no action", text, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Charm Person: Advantage on the first save only.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// "It does so with Advantage if you or your allies are fighting it": a Wisdom save against the oni's Charm Person fails with
    /// probability p² (two dice, the worse), where a plain save fails with p. The oni's own DC against a fighter's Wis +0.
    /// </summary>
    [Fact]
    public void CharmPerson_RollsWithAdvantage_OnTheFirstSaveOnly()
    {
        var fight = Scripted.Begin([Fighter], [Monster("2024", "oni")], seed: 1209);
        var oni = fight.Named("Oni");
        var pc = fight.Named("Fighter");
        var charm = Spell(oni, "Charm Person");
        Assert.True(fight.SaveWithAdvantage(pc, charm.Save!));
        Assert.False(fight.SaveWithAdvantage(pc, charm.Save! with { Advantage = null }));

        const int n = 30_000;
        var dc = charm.Save!.Dc;
        var plainFail = 0;
        var advantageFail = 0;
        for (var i = 0; i < n; i++)
        {
            if (!fight.SavingThrow(pc, charm.Save.Ability, dc, true, out _))
            {
                plainFail++;
            }

            if (!fight.SavingThrow(pc, charm.Save.Ability, dc, true, out _, advantage: fight.SaveWithAdvantage(pc, charm.Save)))
            {
                advantageFail++;
            }
        }

        var p = Math.Clamp((dc - pc.T.Saves[4] - 1) / 20.0, 0, 1);
        Assert.InRange(plainFail / (double)n, p - 0.02, p + 0.02);
        Assert.InRange(advantageFail / (double)n, (p * p) - 0.02, (p * p) + 0.02);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Power Word Stun: 150 hit points or fewer.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>The 2014 lich stuns a PC at 150 HP or fewer and the spell does nothing to one above (the SRD 5.1 text).</summary>
    [Theory]
    [InlineData(150, true)]
    [InlineData(40, true)]
    [InlineData(151, false)]
    public void PowerWordStun_StunsAtOrBelow150_NothingAbove(int hp, bool stunned)
    {
        var target = SimKit.Pc(SimKit.Fighter2024, hp: hp, ac: 18, name: "Fighter");
        var fight = new Fight(SimulationPreparation.Prepare(SimKit.Spec([target], [Monster("2014", "lich")])).Setup);
        var log = new CombatLog();
        fight.Begin(1, log);
        var lich = fight.Named("Lich");
        var pc = fight.Named("Fighter");
        var stun = Spell(lich, "Power Word Stun");
        Assert.Equal(150, stun.ConditionAtOrBelowHp);
        Assert.Equal(stun.AimAtOrBelowHp, stun.ConditionAtOrBelowHp);

        var value = fight.AutoHitConditionValue(lich, stun, pc);
        Assert.Equal(stunned, value > 0);

        fight.ExecuteForTest(lich, stun);

        Assert.Equal(stunned, pc.Has(Cond.Stunned));
        Assert.Equal(hp, pc.Hp); // no damage either way
        Assert.Contains("Power Word Stun", log.Finish(string.Empty), StringComparison.Ordinal);
    }

    /// <summary>
    /// The 2014 lich with only Power Word Stun to cast (its other spells out of the way, so the choice is the spell's own value)
    /// aims it at the PC with 150 HP, never at the one with 151: the cast stuns the first and does nothing to the second (the log shows both).
    /// </summary>
    [Fact]
    public void PowerWordStun_ASeededLich_StunsThePcAt150_AndNeverOneAt151()
    {
        var block = Block("2014", "lich");
        var onlyStun = block with
        {
            Actions = [],
            Multiattacks = [],
            Legendary = null,
            Spells = [.. block.Spells.Where(s => s.Name == "Power Word Stun")],
        };
        var party = new[]
        {
            SimKit.Pc(SimKit.Fighter2024, hp: 151, ac: 18, name: "Big"),
            SimKit.Pc(SimKit.Fighter2024, hp: 150, ac: 18, name: "Edge"),
        };
        var stunned = 0;
        for (ulong seed = 1; seed <= 25; seed++)
        {
            var fight = new Fight(SimulationPreparation.Prepare(SimKit.Spec(party, [SimKit.Monster(onlyStun)])).Setup);
            var log = new CombatLog(1_000_000);
            fight.Begin(seed, log);
            fight.TakeTurn(fight.Named("Lich"));
            var text = log.Finish(string.Empty);

            Assert.Contains("Power Word Stun", text, StringComparison.Ordinal); // it is the lich's only option
            Assert.False(fight.Named("Big").Has(Cond.Stunned));
            Assert.Equal(151, fight.Named("Big").Hp);
            Assert.True(fight.Named("Edge").Has(Cond.Stunned));
            stunned++;
        }

        Assert.Equal(25, stunned);
    }
}
