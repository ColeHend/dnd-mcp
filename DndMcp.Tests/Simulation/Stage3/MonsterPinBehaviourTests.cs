using DndMcp.Domain.Simulation;
using DndMcp.Tests.Simulation.Stage2;
using DndMcp.Tests.Srd.Combatants;
using Xunit;
using K = DndMcp.Domain.Simulation.StatBlockValues;

namespace DndMcp.Tests.Simulation.Stage3;

/// <summary>
/// Stage 3 lane FEAT-PIN, behaviour items Q1-Q4 (added at the wave 1 merge from the checks of FEAT-N and FEAT-S):
/// <list type="bullet">
/// <item>Q1: a save action's hit point maximum drain. 2014 "succubus-incubus" Draining Kiss: "taking 32 (5d10 + 5) psychic damage
/// on a failed save, or half as much damage on a successful one. The target's hit point maximum is reduced by an amount equal to
/// the damage taken"; 2024 "succubus" Draining Kiss: "Success: Half damage. Failure or Success: The target's Hit Point maximum
/// decreases by an amount equal to the damage taken" (so a success drains half); 2024 "wight" Life Drain ("Failure: 6 (1d8 + 2)
/// Necrotic damage, and the target's Hit Point maximum decreases by an amount equal to the damage taken"; a success deals nothing,
/// so drains nothing); 2024 "vampire", "vampire-bat" and "vampire-spawn" Bite (the Necrotic damage taken, and the vampire "regains
/// Hit Points equal to that amount").</item>
/// <item>Q2: a monster that concentrates on a condition spell recasts it once nothing is held (a caster may end concentration at
/// any time).</item>
/// <item>Q3: a turn-costing condition is worth the holder's threat for each turn it is expected to cost.</item>
/// <item>Q4: a Counterspell-only caster in an antimagic field.</item>
/// </list>
/// </summary>
public sealed class MonsterPinBehaviourTests
{
    private static readonly (int, int, int, int, int, int) Plain = (14, 12, 14, 10, 10, 10);

    private static StatBlock Block(string edition, string slug) => CorrectedSrd.Shipped.StatBlock(edition, slug);

    private static SimulationCombatant Monster(string edition, string slug) => SimKit.Monster(Block(edition, slug));

    private static SimulationCombatant Arch(string archetype, int level, string edition, string? name = null) =>
        new(new CombatantSpec { Name = name, Archetype = archetype, Level = level, Edition = edition });

    // ------------------------------------------------------------------------------------------------------------------
    // Q1: the data.
    // ------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("2014", "succubus-incubus", "Draining Kiss", null, false)]
    [InlineData("2024", "succubus", "Draining Kiss", null, false)]
    [InlineData("2024", "wight", "Life Drain", null, false)]
    [InlineData("2024", "vampire-spawn", "Bite", "necrotic", true)]
    [InlineData("2024", "vampire-vampire", "Bite", "necrotic", true)]
    [InlineData("2024", "vampire-bat", "Bite", "necrotic", true)]
    public void TheReading_GivesASaveDrainNoSaveOfItsOwn_AndNoWarning(string edition, string slug, string action, string? type, bool heals)
    {
        var block = Block(edition, slug);
        var kiss = Assert.Single(block.Actions, a => a.Name == action && a.Kind == K.ActionKinds.Save);
        var drain = Assert.Single(kiss.OnHit);
        Assert.Equal((K.EffectKinds.MaxHpReduction, null, type, heals), (drain.Kind, drain.Save, drain.DrainType, drain.HealsSource == true));
        Assert.DoesNotContain(block.Warnings, w => w.Message.Contains("hit point maximum", StringComparison.OrdinalIgnoreCase));
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Q1: the engine. A hand-made save action with a drain (a Con save at DC 99, or -99, so the save is decided).
    // ------------------------------------------------------------------------------------------------------------------

    private static StatBlock Kisser(int dc, string onSuccess, bool withDrain = true, bool heals = false, string? type = null)
    {
        var kiss = TestStatBlocks.SaveAction("Draining Kiss", "con", dc, "5d10", "psychic", onSuccess: onSuccess) with
        {
            OnHit = withDrain ? [new ActionEffect { Kind = K.EffectKinds.MaxHpReduction, DrainType = type, HealsSource = heals ? true : null }] : [],
        };
        return TestStatBlocks.Create("Kisser", 12, 200, "10d10", Plain, [kiss], edition: "2014", initiative: 20);
    }

    private static (Fight Fight, CombatLog Log) Begin(StatBlock block, ulong seed)
    {
        var pc = SimKit.Pc(SimKit.Fighter2024, hp: 400, ac: 5, name: "Fighter");
        var fight = new Fight(SimulationPreparation.Prepare(SimKit.Spec([pc], [SimKit.Monster(block)], edition: block.Edition)).Setup);
        var log = new CombatLog();
        fight.Begin(seed, log);
        return (fight, log);
    }

    [Fact]
    public void ASaveDrain_AFailedSaveLowersTheMaximumByTheDamageTaken()
    {
        var (fight, log) = Begin(Kisser(99, K.OnSuccess.Half), 3);
        var pc = fight.Named("Fighter");
        fight.TakeTurn(fight.Named("Kisser"));
        var taken = 400 - pc.Hp;

        Assert.InRange(taken, 5, 50);
        Assert.Equal(400 - taken, pc.MaxHp);
        Assert.Contains($"hit point maximum drops by {taken} to {400 - taken}", log.Finish(string.Empty), StringComparison.Ordinal);
    }

    /// <summary>The 2014 and 2024 succubus: a success still takes half damage, and the maximum drops by that half ("equal to the damage taken").</summary>
    [Fact]
    public void ASaveDrain_ASuccessThatDealsHalf_DrainsThatHalf()
    {
        var (fight, log) = Begin(Kisser(-99, K.OnSuccess.Half), 3);
        var pc = fight.Named("Fighter");
        fight.TakeTurn(fight.Named("Kisser"));
        var taken = 400 - pc.Hp;

        Assert.InRange(taken, 2, 25);
        Assert.Equal(400 - taken, pc.MaxHp);
        Assert.Contains($"hit point maximum drops by {taken}", log.Finish(string.Empty), StringComparison.Ordinal);
    }

    /// <summary>The 2024 wight and vampires: a success deals nothing, so nothing is drained.</summary>
    [Fact]
    public void ASaveDrain_ASuccessThatDealsNothing_DrainsNothing()
    {
        var (fight, log) = Begin(Kisser(-99, K.OnSuccess.None), 3);
        var pc = fight.Named("Fighter");
        fight.TakeTurn(fight.Named("Kisser"));

        Assert.Equal((400, 400), (pc.Hp, pc.MaxHp));
        Assert.DoesNotContain("hit point maximum", log.Finish(string.Empty), StringComparison.Ordinal);
    }

    [Fact]
    public void ASaveDrain_HealsItsSource_ByTheAmountDrained_WhenTheTextSaysSo()
    {
        var (fight, _) = Begin(Kisser(99, K.OnSuccess.None, heals: true), 3);
        var pc = fight.Named("Fighter");
        var kisser = fight.Named("Kisser");
        kisser.Hp = 50;
        fight.TakeTurn(kisser);
        var taken = 400 - pc.Hp;

        Assert.Equal(50 + taken, kisser.Hp);
        Assert.Equal(400 - taken, pc.MaxHp);
    }

    /// <summary>The drain draws no die: the same seed leaves the random stream in the same place with and without it, and a save action without a drain is the old path.</summary>
    [Fact]
    public void ASaveDrain_DrawsNoDie()
    {
        foreach (ulong seed in new ulong[] { 1, 2, 3 })
        {
            var (withDrain, _) = Begin(Kisser(99, K.OnSuccess.Half), seed);
            var (without, _) = Begin(Kisser(99, K.OnSuccess.Half, withDrain: false), seed);
            withDrain.TakeTurn(withDrain.Named("Kisser"));
            without.TakeTurn(without.Named("Kisser"));

            Assert.Equal(without.PeekNextDraw(), withDrain.PeekNextDraw());
            Assert.Equal(without.Named("Fighter").Hp, withDrain.Named("Fighter").Hp);
            Assert.Equal(400, without.Named("Fighter").MaxHp);
        }
    }

    /// <summary>
    /// FP7 (FEAT-PIN check): a target the save's damage kills outright (damage past its maximum hit points at 0) takes no
    /// drain, as an attack's rider loop breaks on a dead target.
    /// </summary>
    [Fact]
    public void ASaveDrain_ADeadTarget_IsNotDrained()
    {
        var weak = SimKit.Pc(SimKit.Fighter2024, hp: 3, ac: 5, name: "Fighter");
        var fight = new Fight(SimulationPreparation.Prepare(SimKit.Spec([weak], [SimKit.Monster(Kisser(99, K.OnSuccess.None))], edition: "2014")).Setup);
        var log = new CombatLog();
        fight.Begin(3, log);
        fight.TakeTurn(fight.Named("Kisser"));

        Assert.True(fight.Named("Fighter").Dead);
        Assert.DoesNotContain("hit point maximum drops", log.Finish(string.Empty), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Q2: a monster recasts a concentration spell that holds nothing.
    // ------------------------------------------------------------------------------------------------------------------

    private static StatBlock OnlyFear()
    {
        var block = Block("2024", "lich");
        // Its Fear is a legendary-action spell; here it is the lich's one action.
        return block with { Actions = [], Multiattacks = [], Legendary = null, Spells = [.. block.Spells.Where(s => s.Name == "Fear").Select(s => s with { Slot = K.ActionSlots.Action })] };
    }

    private static (Fight Fight, CombatLog Log, Creature Lich, Creature Pc, MonsterAction Fear) FearFight(bool holding)
    {
        var pc = SimKit.Pc(SimKit.Fighter2024, hp: 500, ac: 18, name: "Fighter");
        var fight = new Fight(SimulationPreparation.Prepare(SimKit.Spec([pc], [SimKit.Monster(OnlyFear())])).Setup);
        var log = new CombatLog(1_000_000);
        fight.Begin(1, log);
        var lich = fight.Named("Lich");
        var fear = SpellOf(lich, "Fear");
        var token = fight.StartConcentration(lich, fear.Name, 0, deactivates: false);
        if (holding)
        {
            Assert.True(fight.AddCondition(lich, fight.Named("Fighter"), fear.Condition!, token));
        }

        return (fight, log, lich, fight.Named("Fighter"), fear);
    }

    /// <summary>Review FS2: its Fear holds nothing (every target saved or its rounds ran out), so the lich casts it again.</summary>
    [Fact]
    public void AMonsterWhoseFearHoldsNothing_CastsItAgain()
    {
        var (fight, log, lich, _, fear) = FearFight(holding: false);
        Assert.NotEqual(0, lich.ConcentrationToken);
        var before = lich.ConcentrationToken;

        fight.TakeTurn(lich);

        Assert.Contains($"{fear.Name} (DC", log.Finish(string.Empty), StringComparison.Ordinal);
        Assert.NotEqual(before, lich.ConcentrationToken); // the empty token was replaced by the new cast's
    }

    /// <summary>While its Fear still frightens someone, the lich is concentrating: it does not cast it again.</summary>
    [Fact]
    public void AMonsterWhoseFearStillHoldsAFrightenedCreature_DoesNotCastItAgain()
    {
        var (fight, log, lich, pc, fear) = FearFight(holding: true);
        Assert.True(pc.Has(Cond.Frightened));

        fight.TakeTurn(lich);

        Assert.DoesNotContain($"{fear.Name} (DC", log.Finish(string.Empty), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Q3: the value of a condition that costs turns.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>A spell action of the monster, by name: its lists, and what its routines use (the 2024 lich's Fear sits behind Frightening Gaze).</summary>
    private static MonsterAction SpellOf(Creature m, string name)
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

            if (action.Name == name && action.IsSpell)
            {
                return action;
            }

            foreach (var (used, _) in action.Uses)
            {
                queue.Enqueue(used);
            }
        }

        throw new InvalidOperationException($"{m.Label} has no spell {name}");
    }

    private static (Fight Fight, Creature Pc, double Threat, int RoundsLeft) ValueFight(StatBlock block)
    {
        var setup = SimulationPreparation.Prepare(SimKit.Spec([SimKit.Pc(SimKit.Fighter2024, hp: 120, ac: 18, name: "Fighter")], [SimKit.Monster(block)], edition: block.Edition)).Setup;
        var fight = new Fight(setup);
        fight.Begin(1, null);
        var pc = fight.Named("Fighter");
        return (fight, pc, Math.Max(1, pc.T.Threat), setup.RoundCap);
    }

    /// <summary>Command costs exactly the next turn: its value is one turn of the target's threat, as before.</summary>
    [Fact]
    public void Value_Command_IsOneTurn()
    {
        var (fight, pc, threat, _) = ValueFight(Block("2024", "adult-red-dragon"));
        var command = SpellOf(fight.Named("Adult Red Dragon"), "Command");
        Assert.Equal(threat, fight.ConditionsValue(pc, command.Condition, []));
    }

    /// <summary>
    /// FP2 (FEAT-PIN check): Dominate ("Each time the target takes damage, it makes a new Wisdom saving throw") is worth the
    /// expected length of a save repeated once a round (about one damaging hit a round), at most its 10 rounds: a high-Wisdom
    /// target frees itself fast, a weak-save one is held longer.
    /// </summary>
    [Fact]
    public void Value_Dominate_IsTheExpectedLengthOfASaveOnDamage()
    {
        var dominateBlock = Block("2024", "succubus");
        double Value(SimulationCombatant pcSpec, out double threat)
        {
            var setup = SimulationPreparation.Prepare(SimKit.Spec([pcSpec], [SimKit.Monster(dominateBlock)], edition: "2024")).Setup;
            var fight = new Fight(setup);
            fight.Begin(1, null);
            var pc = fight.Named(pcSpec.Spec.Name ?? "PC");
            threat = Math.Max(1, pc.T.Threat);
            return fight.ConditionsValue(pc, SpellOf(fight.Named("Succubus"), "Dominate Person").Condition, []);
        }

        var fighter = Value(Arch("fighter", 5, "2024", "PC"), out var fighterThreat);
        var cleric = Value(Arch("cleric", 15, "2024", "PC"), out var clericThreat);

        // The cleric's Wisdom save (+9 against DC 15) fails a quarter of the time: about 1.3 turns, not the 10 rounds.
        Assert.InRange(cleric / clericThreat, 1.0, 2.0);
        // The fighter fails most of the time: held longer, still well under the 10 rounds.
        Assert.InRange(fighter / fighterThreat, 2.0, 9.0);
        Assert.True(fighter / fighterThreat > cleric / clericThreat);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // FP1: a carried concentration field is not "nothing".
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// FP1 (FEAT-PIN check): the 2024 lich carries a full antimagic field that it holds by concentration (<c>ignores_fields</c>
    /// keeps its own magic). Q2 must not read that concentration as one that holds nothing: the lich never ends the field to
    /// start another concentration spell, so no fight logs the field ending that way.
    /// </summary>
    [Fact]
    public void ALichCarryingAConcentrationField_NeverEndsItToStartAnotherSpell()
    {
        var spec = SimKit.Spec([Arch("fighter", 15, "2024"), Arch("cleric", 15, "2024"), Arch("wizard", 15, "2024"), Arch("rogue", 15, "2024")], [Monster("2024", "lich")], iterations: 1, edition: "2024");
        typeof(SimulationSpec).GetProperty(nameof(SimulationSpec.Antimagic))!.SetValue(spec, System.Text.Json.JsonSerializer.Deserialize<AntimagicSpec>(
            """{"fields": [{"kind": "full", "carried_by": "Lich", "concentration": true}], "creatures": [{"name": "Lich", "ignores_fields": true}]}""",
            new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.SnakeCaseLower }));
        var setup = SimulationPreparation.Prepare(spec).Setup;
        var fight = new Fight(setup);
        for (ulong seed = 1; seed <= 20; seed++)
        {
            var log = new CombatLog(1_000_000);
            fight.Run(seed, log);
            var text = log.Finish(string.Empty);
            Assert.DoesNotContain("starts concentrating on something else: concentration on Field", text, StringComparison.Ordinal);
        }

    }

    /// <summary>Fear repeats its save at the end of each turn: worth more than one turn, at most its 10 rounds, and nothing against a creature already losing its turns or immune.</summary>
    [Fact]
    public void Value_Fear_IsTheExpectedTurnsOfASaveEndsCondition()
    {
        var (fight, pc, threat, left) = ValueFight(Block("2024", "lich"));
        var lich = fight.Named("Lich");
        var fear = SpellOf(lich, "Fear").Condition;
        var value = fight.ConditionsValue(pc, fear, []);

        Assert.InRange(value, threat * 1.05, threat * Math.Min(10, left));

        // A creature already losing its turns is worth nothing more.
        Assert.True(fight.AddCondition(lich, pc, SpellOf(lich, "Fear").Condition!, 0));
        Assert.Equal(0, fight.ConditionsValue(pc, fear, []));
    }

    /// <summary>
    /// Review FS3: Power Word Stun's stun lasts until the target passes a Con save at the end of its turns, so it is worth
    /// several of its turns, not one. Aimed at a 120 HP fighter it is worth more than its threat, and nothing above 150 HP.
    /// </summary>
    [Fact]
    public void Value_PowerWordStun_IsSeveralTurns_AndNothingAbove150Hp()
    {
        var (fight, pc, threat, _) = ValueFight(Block("2014", "lich"));
        var lich = fight.Named("Lich");
        var stun = SpellOf(lich, "Power Word Stun");

        Assert.True(fight.AutoHitConditionValue(lich, stun, pc) > threat * 1.5, $"{fight.AutoHitConditionValue(lich, stun, pc)} vs threat {threat}");
        pc.Hp = 151;
        Assert.Equal(0, fight.AutoHitConditionValue(lich, stun, pc));
    }

    /// <summary>
    /// With Power Word Stun and a damage spell to choose from, the 2014 lich casts the stun at a fighter it can stun
    /// rather than a Blight (8d8 on a failed Con save, about 29 expected; before Q3 the stun was worth one round of the fighter's threat).
    /// </summary>
    [Fact]
    public void ThePowerWordStun_IsNowChosen_OverABlight()
    {
        var block = Block("2014", "lich");
        var pair = block with
        {
            Actions = [],
            Multiattacks = [],
            Legendary = null,
            Spells = [.. block.Spells.Where(s => s.Name is "Power Word Stun" or "Blight")],
        };
        var stunned = 0;
        for (ulong seed = 1; seed <= 20; seed++)
        {
            var fight = new Fight(SimulationPreparation.Prepare(SimKit.Spec([SimKit.Pc(SimKit.Fighter2024, hp: 120, ac: 18, name: "Fighter")], [SimKit.Monster(pair)])).Setup);
            fight.Begin(seed, null);
            fight.TakeTurn(fight.Named("Lich"));
            if (fight.Named("Fighter").Has(Cond.Stunned))
            {
                stunned++;
            }
        }

        Assert.Equal(20, stunned);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Q4: a Counterspell-only caster in an antimagic field.
    // ------------------------------------------------------------------------------------------------------------------

    private static SpellCastInfo Cast(int level) => new(level, SpellCastKind.Damage, 1_000, false, true, -1, null);

    [Theory]
    [InlineData("2014")]
    [InlineData("2024")]
    public void AMageInAFullField_NeverCounters(string edition)
    {
        var fight = Scripted.Begin(CounterspellTests.Spec([Arch("wizard", 5, edition, "Wizard")], [CounterspellTests.Srd(edition, "mage")], edition,
            """{"fields": [{"kind": "full", "covers": "enemies"}]}"""));

        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(SpellGate.Resolves, fight.GateSpell(fight.Named("Wizard"), [], Cast(3)));
        }

        Assert.Equal(0, fight.CounterspellsCast);
        Assert.True(fight.Named("Mage").ReactionAvailable);
    }

    /// <summary>A check field it cannot pass (DC 30): its Counterspell is cast and fails, so the spell is never stopped.</summary>
    [Theory]
    [InlineData("2014")]
    [InlineData("2024")]
    public void AMageInAnImpassableCheckField_NeverStopsASpell(string edition)
    {
        var fight = Scripted.Begin(CounterspellTests.Spec([Arch("wizard", 5, edition, "Wizard")], [CounterspellTests.Srd(edition, "mage")], edition,
            """{"fields": [{"kind": "check", "dc": 30, "covers": "enemies"}]}"""));

        // One cast per fight object: the mage's reaction is spent by its failed Counterspell.
        Assert.Equal(SpellGate.Resolves, fight.GateSpell(fight.Named("Wizard"), [], Cast(3)));
        Assert.Equal(1, fight.CounterspellsCast);
        Assert.Equal(0, fight.SpellsCountered);
    }

    /// <summary>
    /// A caster with only a Counterspell has no other spell to read its field check from: its modifier is the Counterspell's
    /// (2014: the check bonus, +3 for the mage; 2024: its save DC less 8 and proficiency), not an ability score.
    /// </summary>
    [Theory]
    [InlineData("2014", 3)]
    [InlineData("2024", 3)]
    public void ACounterspellOnlyCaster_UsesItsCounterspellsModifierInAField(string edition, int modifier)
    {
        var mage = Block(edition, "mage");
        var only = mage with
        {
            Actions = [],
            Multiattacks = [],
            BonusActions = [],
            Spells = [.. mage.Spells.Where(s => s.Kind == K.ActionKinds.Counter)],
            Abilities = mage.Abilities with { Int = 10, Wis = 10, Cha = 10 },
        };
        var fight = Scripted.Begin(CounterspellTests.Spec([Arch("fighter", 5, edition, "Fighter")], [new SimulationCombatant(new CombatantSpec { Monster = only.Name }, only)], edition,
            """{"fields": [{"kind": "check", "dc": 30, "covers": "enemies"}]}"""));
        var caster = fight.Creatures.Single(c => c.T.Counters.Length > 0);

        Assert.Equal(modifier, caster.FieldState!.CheckModifier);
        Assert.True(caster.FieldState.Caster);
    }
}
