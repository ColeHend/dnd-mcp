using DndMcp.Domain.Simulation;
using Xunit;
using K = DndMcp.Domain.Simulation.StatBlockValues;

namespace DndMcp.Tests.Simulation.Stage3;

/// <summary>
/// Stage 3 lane VOCAB: the stat block vocabulary, the engine fields and the hook stubs. After this lane nothing reads the
/// new members yet (no normalizer emits them, no template sets them), so every test here either builds a block by hand or
/// checks that an old block compiles and fights exactly as before. Frozen after wave 0: a later lane that needs more
/// writes it in its own test file.
/// </summary>
public sealed class VocabularyTests
{
    private static readonly SimulationCombatant Fighter = SimKit.Pc(SimKit.Fighter2024, hp: 44, ac: 18, name: "Fighter");

    private static StatBlock Monster(string name, IReadOnlyList<StatBlockAction> actions, IReadOnlyList<StatBlockTrait>? traits = null,
                                     IReadOnlyList<StatBlockAction>? reactions = null, int hp = 500) =>
        TestStatBlocks.Create(name, 12, hp, "10d10", (14, 12, 14, 10, 10, 10), actions, traits: traits, reactions: reactions, initiative: -5);

    private static CombatantTemplate Compile(StatBlock block) =>
        CombatantCompiler.FromStatBlock(block, new CombatantSpec { Monster = block.Name }, id: 0, side: 1, label: block.Name, rollHp: false);

    // ------------------------------------------------------------------------------------------------------------------
    // V1: constants.
    // ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void EveryNewConstant_IsInItsAllList()
    {
        Assert.Contains(K.ActionKinds.Counter, K.ActionKinds.All);
        Assert.Contains(K.EffectKinds.MaxHpReduction, K.EffectKinds.All);
        foreach (var kind in new[]
                 {
                     K.TraitKinds.IgnoresFields, K.TraitKinds.HitsEndConcentration, K.TraitKinds.AbsorbsSpells, K.TraitKinds.AbsorbDamage,
                     K.TraitKinds.SpellImmunity, K.TraitKinds.GreaterMagicResistance, K.TraitKinds.Charge,
                })
        {
            Assert.Contains(kind, K.TraitKinds.All);
        }

        Assert.Equal("counter", K.ActionKinds.Counter);
        Assert.Equal("max_hp_reduction", K.EffectKinds.MaxHpReduction);
        Assert.Equal("ignores_fields", K.TraitKinds.IgnoresFields);
        Assert.Equal("hits_end_concentration", K.TraitKinds.HitsEndConcentration);
        Assert.Equal("absorbs_spells", K.TraitKinds.AbsorbsSpells);
        Assert.Equal("absorb_damage", K.TraitKinds.AbsorbDamage);
        Assert.Equal("spell_immunity", K.TraitKinds.SpellImmunity);
        Assert.Equal("greater_magic_resistance", K.TraitKinds.GreaterMagicResistance);
        Assert.Equal("charge", K.TraitKinds.Charge);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // V2: record members are nullable, so a stored tracker snapshot stays byte-identical.
    // ------------------------------------------------------------------------------------------------------------------

    private static readonly string[] NewPropertyNames =
    [
        "based_on", "max_level", "condition_at_or_below_hp", "counter_dc", "counter_check_bonus", "requires_grappled_by", "advantage",
        "charge", "follow_up", "heals_source", "drain_type", "ends_on_damage", "loses_turns", "save_on_damage",
    ];

    private static StatBlock EveryOldFeatureBlock() => Monster("Old Hand",
        [
            TestStatBlocks.Attack("Slam", 8, "2d6+4", "bludgeoning", onHit:
            [
                new ActionEffect
                {
                    Kind = K.EffectKinds.Save,
                    Save = new SaveSpec("con", 13, K.OnSuccess.None),
                    Condition = new ConditionEffect { Condition = "frightened", Duration = K.Durations.SaveEnds },
                },
            ]),
            TestStatBlocks.SaveAction("Breath", "dex", 14, "6d6", "fire", area: new AreaSpec(K.Shapes.Cone, 30)),
        ],
        traits: [TestStatBlocks.Trait("Magic Resistance", K.TraitKinds.MagicResistance)]);

    [Fact]
    public void StatBlock_WithEveryNewMemberNull_SerializesWithNoNewPropertyName()
    {
        foreach (var block in new[] { EveryOldFeatureBlock(), TestStatBlocks.Ogre, TestStatBlocks.AdultRedDragon, TestStatBlocks.Troll })
        {
            var json = StatBlockSnapshotJson.Serialize(block);
            foreach (var name in NewPropertyNames)
            {
                Assert.DoesNotContain($"\"{name}\":", json);
            }
        }
    }

    [Fact]
    public void StatBlock_WithTheNewMembersSet_RoundTripsThroughTheSnapshot()
    {
        var block = Monster("Fancy",
            [
                new StatBlockAction
                {
                    Name = "Stun Word",
                    Kind = K.ActionKinds.AutoHit,
                    Slot = K.ActionSlots.Action,
                    ConditionAtOrBelowHp = 150,
                    RequiresGrappledBy = true,
                    Text = "Stun Word",
                    Condition = new ConditionEffect { Condition = "stunned", Duration = K.Durations.SaveEnds, EndsOnDamage = true, LosesTurns = true, SaveOnDamage = true },
                    Save = new SaveSpec("wis", 15, K.OnSuccess.None) { Advantage = true },
                },
                TestStatBlocks.Attack("Gore", 7, "2d6+4", "piercing", onHit:
                [
                    new ActionEffect { Kind = K.EffectKinds.Damage, Charge = true, FollowUp = "Hooves", Damage = [TestStatBlocks.Roll("2d6", "piercing")] },
                    new ActionEffect { Kind = K.EffectKinds.MaxHpReduction, DrainType = "necrotic", HealsSource = true },
                ]),
            ],
            traits: [new StatBlockTrait { Name = "Wards", Kind = K.TraitKinds.AbsorbsSpells, MaxLevel = 3, Text = "Wards" }],
            reactions: [new StatBlockAction { Name = "Counterspell", Kind = K.ActionKinds.Counter, Slot = K.ActionSlots.Reaction, CounterDc = 15, CounterCheckBonus = 5, Text = "Counterspell" }]);
        var back = StatBlockSnapshotJson.Deserialize(StatBlockSnapshotJson.Serialize(block with { BasedOn = "2014/monster/ogre" }));
        Assert.Equal("2014/monster/ogre", back.BasedOn);
        var stun = back.Actions[0];
        Assert.Equal(150, stun.ConditionAtOrBelowHp);
        Assert.True(stun.RequiresGrappledBy);
        Assert.True(stun.Save!.Advantage);
        Assert.True(stun.Condition!.EndsOnDamage);
        Assert.True(stun.Condition.LosesTurns);
        Assert.True(stun.Condition.SaveOnDamage);
        Assert.True(back.Actions[1].OnHit[0].Charge);
        Assert.Equal("Hooves", back.Actions[1].OnHit[0].FollowUp);
        Assert.Equal("necrotic", back.Actions[1].OnHit[1].DrainType);
        Assert.True(back.Actions[1].OnHit[1].HealsSource);
        Assert.Equal(3, back.Traits[0].MaxLevel);
        Assert.Equal(15, back.Reactions[0].CounterDc);
        Assert.Equal(5, back.Reactions[0].CounterCheckBonus);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // V3, V4: engine fields and compiler plumbing.
    // ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Compiler_MapsTheNewTraitsActionsAndRiders()
    {
        var block = Monster("Warded",
            [
                TestStatBlocks.Attack("Gore", 7, "2d6+4", "piercing", onHit:
                [
                    new ActionEffect { Kind = K.EffectKinds.Damage, Charge = true, FollowUp = "Hooves", Damage = [TestStatBlocks.Roll("2d6", "piercing")] },
                    new ActionEffect { Kind = K.EffectKinds.MaxHpReduction, DrainType = "necrotic", HealsSource = true },
                ]),
                new StatBlockAction { Name = "Stun Word", Kind = K.ActionKinds.AutoHit, Slot = K.ActionSlots.Action, ConditionAtOrBelowHp = 150, RequiresGrappledBy = true, Text = "Stun Word" },
            ],
            traits:
            [
                TestStatBlocks.Trait("Fire Absorption", K.TraitKinds.AbsorbDamage, types: ["fire", "lightning"]),
                TestStatBlocks.Trait("Spell Immunity", K.TraitKinds.SpellImmunity, amount: 6),
                TestStatBlocks.Trait("Greater Magic Resistance", K.TraitKinds.GreaterMagicResistance),
                TestStatBlocks.Trait("Charge", K.TraitKinds.Charge),
                TestStatBlocks.Trait("Wards", K.TraitKinds.IgnoresFields),
            ],
            reactions: [new StatBlockAction { Name = "Counterspell", Kind = K.ActionKinds.Counter, Slot = K.ActionSlots.Reaction, CounterDc = 15, CounterCheckBonus = 5, Text = "Counterspell" }]);

        var template = Compile(block);
        Assert.Equal((1 << DamageTypes.Of("fire")) | (1 << DamageTypes.Of("lightning")), template.AbsorbTypes);
        Assert.Equal(6, template.SpellImmuneUpTo);
        Assert.True(template.GreaterMagicResistance);
        Assert.True(template.HasCharge);
        Assert.Single(template.Counters);
        Assert.Equal(15, template.Counters[0].CounterDc);
        Assert.Equal(5, template.Counters[0].CounterCheckBonus);

        var gore = template.Actions[0];
        Assert.True(gore.OnHit[0].Charge);
        Assert.Equal("Hooves", gore.OnHit[0].FollowUp);
        Assert.Equal("necrotic", gore.OnHit[1].DrainType);
        Assert.True(gore.OnHit[1].HealsSource);
        var stun = template.Actions[1];
        Assert.Equal(150, stun.ConditionAtOrBelowHp);
        Assert.Equal(150, stun.AimAtOrBelowHp);
        Assert.True(stun.RequiresGrappledBy);
        Assert.Empty(template.Parries); // a counter is not a parry
    }

    [Fact]
    public void Compiler_AnUnknownTraitKind_IsIgnoredNeverThrownOn()
    {
        var template = Compile(Monster("Odd", [TestStatBlocks.Attack("Slam", 5, "1d6", "bludgeoning")], traits: [TestStatBlocks.Trait("Strange", "kind_from_a_later_build")]));
        Assert.Equal(-1, template.SpellImmuneUpTo);
    }

    [Fact]
    public void Compiler_AnOldBlock_HasEveryNewFieldNeutral()
    {
        foreach (var block in new[] { EveryOldFeatureBlock(), TestStatBlocks.Ogre, TestStatBlocks.Goblin, TestStatBlocks.AdultRedDragon, TestStatBlocks.Troll, TestStatBlocks.Wolf })
        {
            var template = Compile(block);
            Assert.Equal(0, template.AbsorbTypes);
            Assert.Equal(-1, template.SpellImmuneUpTo);
            Assert.False(template.GreaterMagicResistance);
            Assert.Empty(template.Counters);
            Assert.False(template.HasCharge);
            foreach (var action in template.Actions.Concat(template.LegendaryActions))
            {
                Assert.Null(action.ConditionAtOrBelowHp);
                Assert.Null(action.CounterDc);
                Assert.False(action.RequiresGrappledBy);
                Assert.Equal(action.KillAtOrBelowHp, action.AimAtOrBelowHp);
                foreach (var effect in action.OnHit)
                {
                    Assert.False(effect.Charge);
                    Assert.False(effect.HealsSource);
                    Assert.Null(effect.FollowUp);
                    Assert.Null(effect.DrainType);
                }

                foreach (var condition in new[] { action.Condition }.Concat(action.OnHit.Select(e => e.Condition)).OfType<ConditionTemplate>())
                {
                    Assert.False(condition.EndsOnDamage);
                    Assert.False(condition.LosesTurns);
                    Assert.False(condition.SaveOnDamage);
                }
            }
        }
    }

    [Fact]
    public void ChargeRider_IsNotInTheAttackValue_OnlyTheHookValuesIt()
    {
        // The charge rider is valued by ChargeValue (H6) while the charge is ready, so the sums that rank the attack leave it
        // out; with the hook's neutral 0 the attack is worth exactly what the same attack without the rider is worth.
        var plain = Monster("Plain", [TestStatBlocks.Attack("Gore", 7, "2d6+4", "piercing")]);
        var charger = Monster("Charger", [TestStatBlocks.Attack("Gore", 7, "2d6+4", "piercing", onHit:
            [new ActionEffect { Kind = K.EffectKinds.Damage, Charge = true, Damage = [TestStatBlocks.Roll("4d6", "piercing")] }])]);
        var a = Compile(plain).Actions[0];
        var b = Compile(charger).Actions[0];
        Assert.Equal(a.MeanDamage, b.MeanDamage);
        Assert.Equal(a.MeanCritExtra, b.MeanCritExtra);

        var fightA = Scripted.Begin([Fighter], [SimKit.Monster(plain)]);
        var fightB = Scripted.Begin([Fighter], [SimKit.Monster(charger)]);
        fightB.Named("Charger").ChargeReady = false; // FEAT-E: H6 now values a ready charge; a spent charge is worth nothing
        var valueA = fightA.AttackValue(fightA.Named("Plain"), fightA.Named("Plain").T.Actions[0], fightA.Named("Fighter"), true);
        var valueB = fightB.AttackValue(fightB.Named("Charger"), fightB.Named("Charger").T.Actions[0], fightB.Named("Fighter"), true);
        Assert.Equal(valueA, valueB);
    }

    [Fact]
    public void ChargeReady_FollowsHasCharge_AfterConstructionAndReset()
    {
        var charger = Compile(Monster("Charger", [TestStatBlocks.Attack("Gore", 7, "2d6+4", "piercing", onHit:
            [new ActionEffect { Kind = K.EffectKinds.Damage, Charge = true, Damage = [TestStatBlocks.Roll("2d6", "piercing")] }])]));
        var creature = new Creature(charger);
        Assert.True(creature.ChargeReady);
        creature.ChargeReady = false;
        creature.Reset(100);
        Assert.True(creature.ChargeReady);

        var plain = new Creature(Compile(TestStatBlocks.Ogre));
        Assert.False(plain.ChargeReady);
        plain.Reset(50);
        Assert.False(plain.ChargeReady);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // V6: the per-side flags.
    // ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void SetupFlags_AreFalseForOldBlocks_AndTrueOnTheSideWithTheFeature()
    {
        var old = SimulationPreparation.Prepare(SimKit.Spec([Fighter], [SimKit.Monster(TestStatBlocks.Ogre)])).Setup;
        Assert.False(old.SpellShielded(0));
        Assert.False(old.SpellShielded(1));
        Assert.False(old.CanCounter(0));
        Assert.False(old.CanCounter(1));

        var warded = Monster("Warded", [TestStatBlocks.Attack("Slam", 5, "1d6", "bludgeoning")], traits: [TestStatBlocks.Trait("Spell Immunity", K.TraitKinds.SpellImmunity, amount: 3)]);
        var shielded = SimulationPreparation.Prepare(SimKit.Spec([Fighter], [SimKit.Monster(warded)])).Setup;
        Assert.True(shielded.SpellShielded(1));
        Assert.False(shielded.SpellShielded(0));

        var counterer = Monster("Counterer", [TestStatBlocks.Attack("Slam", 5, "1d6", "bludgeoning")],
            reactions: [new StatBlockAction { Name = "Counterspell", Kind = K.ActionKinds.Counter, Slot = K.ActionSlots.Reaction, CounterDc = 15, Text = "Counterspell" }]);
        var countering = SimulationPreparation.Prepare(SimKit.Spec([Fighter], [SimKit.Monster(counterer)])).Setup;
        Assert.True(countering.CanCounter(1));
        Assert.False(countering.CanCounter(0));
    }

    // ------------------------------------------------------------------------------------------------------------------
    // V8: a condition that makes its holder lose its turns (Fear, Dominate, Command). Not Incapacitated.
    // ------------------------------------------------------------------------------------------------------------------

    private static ConditionTemplate Losing(string condition, string duration, SaveSpec? save = null, int? rounds = null) =>
        ConditionTemplate.From(new ConditionEffect { Condition = condition, Duration = duration, LosesTurns = true, Rounds = rounds, SaveEnds = save }, save, magical: true)!;

    [Fact]
    public void LosesTurns_SkipsTurns_ButKeepsConcentrationAndReaction_AndEndsOnItsSave()
    {
        var caster = Monster("Caster", [TestStatBlocks.Attack("Staff", 5, "1d6", "bludgeoning")]);
        var fight = Scripted.Begin([Fighter], [SimKit.Monster(caster)]);
        var monster = fight.Named("Caster");
        var pc = fight.Named("Fighter");
        fight.StartConcentration(monster, "Held spell", 0, deactivates: false);
        var token = monster.ConcentrationToken;
        Assert.NotEqual(0, token);

        var fear = Losing("frightened", K.Durations.SaveEnds, new SaveSpec("con", 1, K.OnSuccess.None));
        Assert.True(fear.LosesTurns);
        Assert.True(fight.AddCondition(pc, monster, fear, 0));
        Assert.Equal(1, monster.TurnsLost);
        Assert.True(monster.Has(Cond.Frightened));
        Assert.False(monster.Incapacitated); // not Incapacitated
        Assert.Equal(token, monster.ConcentrationToken); // so concentration persists
        Assert.True(monster.ReactionAvailable);

        var before = monster.DealtRaw;
        fight.TakeTurn(monster); // skips its turn; at the end of it the DC 1 save succeeds
        Assert.Equal(before, monster.DealtRaw);
        Assert.Equal(0, monster.TurnsLost);
        Assert.False(monster.Has(Cond.Frightened));
        Assert.Equal(token, monster.ConcentrationToken);
    }

    [Fact]
    public void LosesTurns_ProneUntilTheEndOfItsNextTurn_LastsExactlyThatTurn()
    {
        var sleeper = Monster("Sleeper", [TestStatBlocks.Attack("Staff", 5, "1d6", "bludgeoning")]);
        var fight = Scripted.Begin([Fighter], [SimKit.Monster(sleeper)]);
        var monster = fight.Named("Sleeper");
        var command = Losing("prone", K.Durations.UntilEndOfTargetTurn);
        Assert.Equal(DurationKind.UntilEndOfTargetTurn, command.Duration); // not forced to until-stands
        Assert.True(fight.AddCondition(fight.Named("Fighter"), monster, command, 0));
        Assert.True(monster.Has(Cond.Prone));
        Assert.Equal(1, monster.TurnsLost);

        fight.TakeTurn(monster);
        Assert.Equal(0, monster.DealtRaw);
        Assert.False(monster.Has(Cond.Prone));
        Assert.Equal(0, monster.TurnsLost);

        // A Prone with no LosesTurns still lasts until the creature stands, whatever the data says.
        var plain = ConditionTemplate.From(new ConditionEffect { Condition = "prone", Duration = K.Durations.UntilEndOfTargetTurn }, null, false)!;
        Assert.Equal(DurationKind.UntilStands, plain.Duration);
    }

    [Fact]
    public void LosesTurns_AConditionImmuneTarget_IsImmuneToTheWholeEffect()
    {
        var immune = TestStatBlocks.Create("Fearless", 12, 500, "10d10", (14, 12, 14, 10, 10, 10), [TestStatBlocks.Attack("Slam", 5, "1d6", "bludgeoning")],
            conditionImmunities: ["frightened"]);
        var fight = Scripted.Begin([Fighter], [SimKit.Monster(immune)]);
        var monster = fight.Named("Fearless");
        Assert.False(fight.AddCondition(fight.Named("Fighter"), monster, Losing("frightened", K.Durations.Fight), 0));
        Assert.Equal(0, monster.TurnsLost);
    }

    [Fact]
    public void SaveOnDamage_FillsTheSaveFromTheImposingSave_WhateverTheDuration()
    {
        var save = new SaveSpec("wis", 17, K.OnSuccess.None);
        var template = ConditionTemplate.From(new ConditionEffect { Condition = "charmed", Duration = K.Durations.Fight, SaveOnDamage = true, LosesTurns = true, EndsOnDamage = true }, save, magical: true)!;
        Assert.Equal(DurationKind.Fight, template.Duration);
        Assert.Equal("wis", template.SaveAbility);
        Assert.Equal(17, template.SaveDc);
        Assert.True(template.SaveOnDamage);
        Assert.True(template.EndsOnDamage);
        Assert.True(template.LosesTurns);

        var plain = ConditionTemplate.From(new ConditionEffect { Condition = "charmed", Duration = K.Durations.Fight }, save, magical: true)!;
        Assert.Null(plain.SaveAbility);
        Assert.Equal(0, plain.SaveDc);
    }

    [Fact]
    public void LosesTurns_IsWorthTheThreat_AndZeroWhenItCannotLand()
    {
        // Valued like incapacitated: the holder's whole threat. Zero when the holder already loses its turns.
        var fight = Scripted.Begin([Fighter], [SimKit.Monster(TestStatBlocks.Ogre)]);
        var ogre = fight.Named("Ogre");
        var pc = fight.Named("Fighter");
        fight.ApplyDamage(null, pc, Scripted.Damage(0), false, false, false, false, false);
        Assert.Equal(0, pc.TurnsLost);
        Assert.True(fight.AddCondition(ogre, pc, Losing("frightened", K.Durations.Fight), 0));
        Assert.Equal(1, pc.TurnsLost);
        // A second one is not stacked in value (it is already losing its turns); both still count when held.
        Assert.True(fight.AddCondition(ogre, pc, Losing("charmed", K.Durations.Fight), 0));
        Assert.Equal(2, pc.TurnsLost);
        pc.Reset(40);
        Assert.Equal(0, pc.TurnsLost);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // V9: save Advantage plumbing.
    // ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void SavingThrow_WithAdvantage_RollsTwoDice_AndWithoutRollsOne()
    {
        // The same save at the same DC over many seeds: Advantage passes more often. Without it, the roll is the old one.
        var sleeper = Monster("Target", [TestStatBlocks.Attack("Staff", 5, "1d6", "bludgeoning")]);
        var plainPasses = 0;
        var advantagePasses = 0;
        for (ulong seed = 1; seed <= 400; seed++)
        {
            var fight = Scripted.Begin([Fighter], [SimKit.Monster(sleeper)], seed);
            var monster = fight.Named("Target");
            plainPasses += fight.SavingThrow(monster, "wis", 16, false, out _) ? 1 : 0;
            fight = Scripted.Begin([Fighter], [SimKit.Monster(sleeper)], seed);
            monster = fight.Named("Target");
            advantagePasses += fight.SavingThrow(monster, "wis", 16, false, out _, advantage: true) ? 1 : 0;
        }

        Assert.True(advantagePasses > plainPasses + 20, $"{advantagePasses} with Advantage against {plainPasses} without");
    }

    // ------------------------------------------------------------------------------------------------------------------
    // V5, 6.4: every hook stub is neutral.
    // ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void EveryHookStub_ReturnsItsNeutralValue()
    {
        var fight = Scripted.Begin([Fighter], [SimKit.Monster(TestStatBlocks.Ogre)]);
        var pc = fight.Named("Fighter");
        var ogre = fight.Named("Ogre");
        var action = ogre.T.Actions[0];
        var perType = Scripted.Damage(10, "fire");
        var save = new SaveSpec("dex", 14, K.OnSuccess.Half);
        var cast = new SpellCastInfo(3, SpellCastKind.Damage, 10, true, true, -1, null);

        Assert.Equal(0, fight.AbsorbDamage(ogre, perType, false)); // H1
        fight.HealAbsorbed(ogre, 5);
        fight.EndOnDamage(ogre); // H2
        Assert.False(fight.SkipRider(ogre, new MonsterOnHit { Kind = K.EffectKinds.Damage })); // H3
        Assert.False(fight.MonsterRider(ogre, pc, new MonsterOnHit { Kind = K.EffectKinds.Save }, default)); // H4
        fight.AfterMonsterAttack(ogre, action, pc, true); // H5
        Assert.False(fight.BonusActionTaken(ogre));
        Assert.Equal(0.0, fight.ChargeValue(ogre, action, pc)); // H6
        Assert.False(fight.SpellShieldedOpponents(pc)); // H7
        Assert.False(fight.SpellShieldedOpponents(ogre));
        Assert.False(fight.ShieldTrim(pc, [ogre], cast));
        Assert.False(fight.SpellShielded(ogre, 3, true));
        Assert.Equal(1.0, fight.SpellShieldFactor(ogre, 3, true, false));
        Assert.False(fight.AutoSucceedsMagicalSave(ogre, true)); // H8
        Assert.False(fight.SaveWithAdvantage(ogre, save)); // H9
        Assert.False(fight.AutoHitCondition(ogre, pc, action)); // H10
        Assert.False(fight.MonsterCounters(ogre, pc, cast)); // H11
        var damage = Scripted.Damage(12);
        fight.DeflectHit(pc, ogre, damage, true, true); // H12
        Assert.Equal(12, damage.Sum());
        Assert.Equal(0.0, fight.AutoHitConditionValue(ogre, action, pc)); // H13
    }

    [Fact]
    public void Compiler_ACounterAmongTheSpellsInTheReactionSlot_GetsACounterEntry()
    {
        var counter = new StatBlockAction { Name = "Counterspell", Kind = K.ActionKinds.Counter, Slot = K.ActionSlots.Reaction, IsSpell = true, SpellLevel = 3, CounterDc = 15, Text = "Counterspell" };
        var block = Monster("Caster", [TestStatBlocks.Attack("Staff", 5, "1d6", "bludgeoning")]) with { Spells = [counter] };
        var template = Compile(block);
        Assert.Single(template.Counters);
        Assert.Empty(template.Parries);
        var setup = SimulationPreparation.Prepare(SimKit.Spec([Fighter], [SimKit.Monster(block)])).Setup;
        Assert.True(setup.CanCounter(1));
    }

    [Fact]
    public void LosesTurns_Valuation_IsTheThreat_ZeroWhenImmuneOrAlreadyLosingTurns()
    {
        var fight = Scripted.Begin([Fighter], [SimKit.Monster(TestStatBlocks.Ogre)]);
        var ogre = fight.Named("Ogre");
        var pc = fight.Named("Fighter");
        // Q3: a lost-turn condition is worth the threat for each turn it is expected to cost; one that ends with the holder's
        // next turn (Command) costs exactly one.
        var fear = Losing("frightened", K.Durations.UntilEndOfTargetTurn);
        var plain = ConditionTemplate.From(new ConditionEffect { Condition = "frightened", Duration = K.Durations.Fight }, null, false)!;
        var threat = Math.Max(1, pc.T.Threat);
        Assert.Equal(threat, fight.ConditionsValue(pc, fear, []));
        Assert.Equal(threat / 4, fight.ConditionsValue(pc, plain, []));
        Assert.True(fight.AddCondition(ogre, pc, Losing("charmed", K.Durations.Fight), 0));
        Assert.Equal(0, fight.ConditionsValue(pc, fear, []));

        var fearless = TestStatBlocks.Create("Fearless", 12, 500, "10d10", (14, 12, 14, 10, 10, 10), [TestStatBlocks.Attack("Slam", 5, "1d6", "bludgeoning")],
            conditionImmunities: ["frightened"]);
        var other = Scripted.Begin([Fighter], [SimKit.Monster(fearless)]);
        Assert.Equal(0, other.ConditionsValue(other.Named("Fearless"), fear, []));
    }

    [Fact]
    public void LosesTurns_Log_SaysItLosesItsTurns_NotIncapacitated()
    {
        var sleeper = Monster("Sleeper", [TestStatBlocks.Attack("Staff", 5, "1d6", "bludgeoning")]);
        var fight = new Fight(SimulationPreparation.Prepare(SimKit.Spec([Fighter], [SimKit.Monster(sleeper)])).Setup);
        var log = new CombatLog();
        fight.Begin(1, log);
        var pc = fight.Named("Fighter");
        Assert.True(fight.AddCondition(fight.Named("Sleeper"), pc, Losing("frightened", K.Durations.Fight), 0));
        fight.TakeTurn(pc);
        var text = log.Finish(string.Empty);
        Assert.Contains("    Fighter loses its turns (", text);
        Assert.Contains("  loses its turn: no action", text);
        Assert.DoesNotContain("incapacitated: no action", text);
    }

    [Fact]
    public void RiderShieldedStub_IsNeutral()
    {
        var fight = Scripted.Begin([Fighter], [SimKit.Monster(TestStatBlocks.Ogre)]);
        var pc = fight.Named("Fighter");
        Assert.False(fight.RiderShielded(pc, pc.T.Pc!, 0, fight.Named("Ogre")));
    }

    [Fact]
    public void SpellCastInfo_AttackRoll_DefaultsToFalse()
    {
        Assert.False(new SpellCastInfo(1, SpellCastKind.Damage, 0, false, true, -1, null).AttackRoll);
        Assert.True(new SpellCastInfo(1, SpellCastKind.Damage, 0, false, true, -1, null, AttackRoll: true).AttackRoll);
    }
}
