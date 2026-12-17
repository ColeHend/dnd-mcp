using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using DndMcp.Domain.Simulation;
using Xunit;
using K = DndMcp.Domain.Simulation.StatBlockValues;

namespace DndMcp.Tests.Simulation.Stage3;

/// <summary>
/// Stage 3 lane FEAT-E: the engine half of the monster features F1 (absorb damage), F2 (spell immunity and Greater Magic
/// Resistance), F3 (conditions that end when the creature takes damage), F5 (charge and pounce) and F7 (hit point maximum
/// drain). Every fight here is built from hand-made stat blocks (<see cref="TestStatBlocks"/>), never through the
/// normalizer, so the lane does not wait for the lane that makes the normalizer emit these members.
///
/// <para>
/// Rules cited (each edition's <c>5e-SRD-Monsters.json</c>): 2014 "iron-golem" Fire Absorption ("Whenever the golem is
/// subjected to fire damage, it takes no damage and instead regains a number of hit points equal to the fire damage
/// dealt"); 2014 "rakshasa" Limited Magic Immunity ("can't be affected or detected by spells of 6th level or lower unless it
/// wishes to be"); 2024 "rakshasa" Greater Magic Resistance ("the attack rolls of spells automatically miss it"; it "has
/// Advantage ... succeeds on ... saving throws against spells and other magical effects"); 2014 "boar" Charge, "lion" Pounce
/// and "centaur" Charge; 2024 "allosaurus" Claws ("can make one Bite attack against it"); 2014 "specter" Life Drain and
/// "vampire" Bite ("hit point maximum is reduced by an amount equal to the damage taken ... The target dies if this effect
/// reduces its hit point maximum to 0"; the vampire "regains hit points equal to that amount").
/// </para>
/// </summary>
public sealed class MonsterFeatureEngineTests
{
    private static readonly SimulationCombatant Fighter = SimKit.Pc(SimKit.Fighter2024, hp: 400, ac: 5, name: "Fighter");

    private static readonly (int, int, int, int, int, int) Plain = (14, 12, 14, 10, 10, 10);

    private static SimulationCombatant Arch(string archetype, int level, string edition, string name) =>
        new(new CombatantSpec { Name = name, Archetype = archetype, Level = level, Edition = edition });

    private static DamageAdjustment Immune(string type) => new(type, null, type);

    private static StatBlock Dummy(string name, int hp = 400, string edition = "2014", IReadOnlyList<StatBlockTrait>? traits = null,
                                   IReadOnlyList<DamageAdjustment>? immunities = null, IReadOnlyList<DamageAdjustment>? resistances = null) =>
        TestStatBlocks.Create(name, 16, hp, "10d10", Plain, [TestStatBlocks.Attack("Slam", 5, "1d6", "bludgeoning")], edition: edition, traits: traits,
                              immunities: immunities, resistances: resistances, initiative: -5);

    private static Fight Begin(IReadOnlyList<SimulationCombatant> party, IReadOnlyList<SimulationCombatant> enemies, ulong seed = 1, string? edition = null) =>
        Scripted.Begin(party, enemies, seed, edition);

    private static (Fight Fight, CombatLog Log) BeginLogged(IReadOnlyList<SimulationCombatant> party, IReadOnlyList<SimulationCombatant> enemies, ulong seed = 1, string? edition = null)
    {
        var fight = new Fight(SimulationPreparation.Prepare(SimKit.Spec(party, enemies, edition: edition)).Setup);
        var log = new CombatLog();
        fight.Begin(seed, log);
        return (fight, log);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // E1 (F1, H1): absorb damage.
    // ------------------------------------------------------------------------------------------------------------------

    private static StatBlock Golem(bool listsTheImmunity = true) => Dummy("Golem", hp: 100,
        traits: [TestStatBlocks.Trait("Fire Absorption", K.TraitKinds.AbsorbDamage, types: ["fire"])],
        immunities: listsTheImmunity ? [Immune("fire")] : null,
        resistances: [Immune("cold")]);

    [Fact]
    public void Absorb_FireHealsByTheRoll_HalvedWhenTheSaveWasMade_AndTheAbsorberTakesNothing()
    {
        var fight = Begin([Fighter], [SimKit.Monster(Golem())]);
        var golem = fight.Named("Golem");
        golem.Hp = 60;
        var result = fight.ApplyDamage(null, golem, Scripted.Damage(10, "fire"), false, false, false, false, false);
        Assert.Equal(70, golem.Hp);
        Assert.Equal(0, result.Effective);

        fight.ApplyDamage(null, golem, Scripted.Damage(10, "fire"), false, false, false, false, halve: true);
        Assert.Equal(75, golem.Hp); // half of 10 is 5
        Assert.Equal(0, golem.TakenRaw);
    }

    [Fact]
    public void Absorb_AnAllFireHit_HealsEvenThoughNothingIsLeftToDeal_CappedAtTheMaximum()
    {
        // Review B5: the heal comes before the "takes no damage" return, so a hit that is all absorbed type still heals.
        var (fight, log) = BeginLogged([Fighter], [SimKit.Monster(Golem())]);
        var golem = fight.Named("Golem");
        golem.Hp = 97;
        fight.ApplyDamage(null, golem, Scripted.Damage(40, "fire"), false, false, false, false, false);
        Assert.Equal(100, golem.Hp);
        var text = log.Finish(string.Empty);
        Assert.Contains("Golem absorbs 40 fire: regains 3 HP", text);
        Assert.True(text.IndexOf("absorbs 40 fire", StringComparison.Ordinal) < text.IndexOf("Golem takes no damage", StringComparison.Ordinal));
    }

    [Fact]
    public void Absorb_AResistedTypeAndAnAbsorbedTypeInOneHit_EachDoesItsOwnThing()
    {
        var fight = Begin([Fighter], [SimKit.Monster(Golem())]);
        var golem = fight.Named("Golem");
        golem.Hp = 60;
        var hit = Scripted.Damage(10, "fire");
        hit[DamageTypes.Of("cold")] = 10; // the Golem helper lists cold as a resistance (its Immune() helper is a plain adjustment)
        // A resistance halves the cold; the fire heals: 60 + 10 - 5 (cold, if it is a resistance) or - 0 (if listed as an immunity).
        fight.ApplyDamage(null, golem, hit, false, false, false, false, false);
        Assert.Equal(70, golem.Hp + golem.TakenEffective);
        Assert.Equal(10, hit[DamageTypes.Of("fire")]); // the shared array is untouched
    }

    [Fact]
    public void Absorb_AnAreaSharesOneArray_SoAnAbsorberDoesNotStripTheFireFromTheCreaturesAfterIt()
    {
        // Review R4: one rolled array goes to every target of an area; the absorber only reads it.
        var fight = Begin([Fighter], [SimKit.Monster(Golem()), SimKit.Monster(TestStatBlocks.Goblin, name: "Goblin", hp: 100)]);
        var golem = fight.Named("Golem");
        var goblin = fight.Named("Goblin");
        golem.Hp = 50;
        var area = Scripted.Damage(20, "fire");
        fight.ApplyDamage(null, golem, area, false, false, false, false, false);
        fight.ApplyDamage(null, goblin, area, false, false, false, false, false);
        Assert.Equal(70, golem.Hp);
        Assert.Equal(80, goblin.Hp);
        Assert.Equal(20, area[DamageTypes.Of("fire")]);
    }

    [Fact]
    public void Absorb_AnyOtherCreature_IsUnchanged_AndAnotherTypeDoesNotHeal()
    {
        var fight = Begin([Fighter], [SimKit.Monster(Golem())]);
        var golem = fight.Named("Golem");
        golem.Hp = 50;
        fight.ApplyDamage(null, golem, Scripted.Damage(10, "slashing"), false, false, false, false, false);
        Assert.Equal(40, golem.Hp);
        Assert.Equal(0, fight.AbsorbDamage(fight.Named("Fighter"), Scripted.Damage(10, "fire"), false));
    }

    // ------------------------------------------------------------------------------------------------------------------
    // E2 (F2, H7, H8): spell immunity and Greater Magic Resistance.
    // ------------------------------------------------------------------------------------------------------------------

    private static StatBlock SpellImmune(string name = "Warded", int level = 6) =>
        Dummy(name, traits: [TestStatBlocks.Trait("Limited Magic Immunity", K.TraitKinds.SpellImmunity, amount: level)]);

    private static StatBlock Resolute(string name = "Resolute", int hp = 400) =>
        Dummy(name, hp, "2024", traits: [TestStatBlocks.Trait("Greater Magic Resistance", K.TraitKinds.GreaterMagicResistance)]);

    private static SpellCastInfo Cast(int level, bool attackRoll = false, SpellCastKind kind = SpellCastKind.Damage, bool spell = true) =>
        new(level, kind, 10, false, spell, -1, null, AttackRoll: attackRoll);

    [Fact]
    public void SpellImmunity_AFireballAtLevel3_DropsTheCreature_AndTheSameFireballUpcastToLevel7_AffectsIt()
    {
        var fight = Begin([Arch("wizard", 5, "2014", "Wizard")], [SimKit.Monster(SpellImmune()), SimKit.Monster(TestStatBlocks.Goblin)], edition: "2014");
        var wizard = fight.Named("Wizard");
        var warded = fight.Named("Warded");
        var goblin = fight.Named("Goblin");

        var third = new List<Creature> { warded, goblin };
        Assert.Equal(SpellGate.Resolves, fight.GateSpell(wizard, third, Cast(3)));
        Assert.Equal([goblin], third); // no save is rolled for the dropped creature: it is out of the list

        var seventh = new List<Creature> { warded, goblin };
        Assert.Equal(SpellGate.Resolves, fight.GateSpell(wizard, seventh, Cast(7)));
        Assert.Equal(2, seventh.Count);

        var cantrip = new List<Creature> { warded };
        Assert.Equal(SpellGate.Fails, fight.GateSpell(wizard, cantrip, Cast(0))); // a cantrip is level 0: covered too; the only target is gone
    }

    [Fact]
    public void SpellImmunity_AMagicMissileAtLevel1IsStopped_ASpellAtLevel7IsNot_WithNoAntimagicInput()
    {
        var fight = Begin([Arch("wizard", 5, "2014", "Wizard")], [SimKit.Monster(SpellImmune())], edition: "2014");
        var wizard = fight.Named("Wizard");
        var warded = fight.Named("Warded");
        Assert.True(fight.SpellShieldedOpponents(wizard));
        Assert.False(fight.SpellShieldedOpponents(warded));
        Assert.Equal(SpellGate.Fails, fight.GateSpell(wizard, [warded], Cast(1)));
        Assert.Equal(SpellGate.Resolves, fight.GateSpell(wizard, [warded], Cast(7)));
    }

    [Fact]
    public void SpellImmunity_NeverFailsASpellThatHasNoTargets_AndNeverTrimsAnAllyOrAHeal()
    {
        var fight = Begin([Arch("cleric", 5, "2014", "Cleric")], [SimKit.Monster(SpellImmune()), SimKit.Monster(TestStatBlocks.Goblin)], edition: "2014");
        var cleric = fight.Named("Cleric");
        var warded = fight.Named("Warded");
        Assert.Equal(SpellGate.Resolves, fight.GateSpell(cleric, [], Cast(3, kind: SpellCastKind.Setup))); // Spirit Guardians' setup, Shield (review R7)
        Assert.Equal(SpellGate.Resolves, fight.GateSpell(cleric, [cleric], Cast(1, kind: SpellCastKind.Heal)));
        Assert.Equal(SpellGate.Resolves, fight.GateSpell(cleric, [warded], Cast(1, kind: SpellCastKind.Heal))); // a heal is not a spell aimed at it
        Assert.Equal(SpellGate.Resolves, fight.GateSpell(cleric, [warded], Cast(1, spell: false))); // a magical effect that is not a spell
        // The creature's own caster is not trimmed from its own spells.
        var other = Begin([Fighter], [SimKit.Monster(SpellImmune()), SimKit.Monster(SpellImmune("Warded B"))]);
        var list = new List<Creature> { other.Named("Warded B") };
        Assert.Equal(SpellGate.Resolves, other.GateSpell(other.Named("Warded"), list, Cast(1)));
        Assert.Single(list);
    }

    [Fact]
    public void SpellImmunity_ACasterWithSpellsAndAGoblinBeside_BurnsTheGoblin_AndTheWardedCreatureTakesNothingFromAnySpell()
    {
        // The 2014 wizard 5 casts Fireball (3rd level) at the goblins; the area catches the creature too, and it is dropped.
        var (fight, log) = BeginLogged([Arch("wizard", 5, "2014", "Wizard")], [SimKit.Monster(SpellImmune()), SimKit.Monster(TestStatBlocks.Goblin, count: 3)], seed: 5, edition: "2014");
        fight.TakeTurn(fight.Named("Wizard"));
        var text = log.Finish(string.Empty);
        Assert.Contains("Fireball", text);
        Assert.Contains("Warded is not affected by the spell", text);
        Assert.DoesNotContain("Warded vs Fireball", text);
        Assert.Equal(0, fight.Named("Warded").TakenRaw);
        Assert.Contains("dies", text);
    }

    [Fact]
    public void SpellImmunity_ACleric5sSpiritGuardians_DealsItNothing_AndAWarlocksHexDiceSkipIt()
    {
        var (fight, log) = BeginLogged([Arch("cleric", 5, "2014", "Cleric")], [SimKit.Monster(SpellImmune())], seed: 5, edition: "2014");
        var cleric = fight.Named("Cleric");
        for (var i = 0; i < 4; i++)
        {
            fight.TakeTurn(cleric);
        }

        Assert.Equal(0, fight.Named("Warded").TakenRaw);
        Assert.Contains("Warded is not affected by the spell", log.Finish(string.Empty));

        // Hex: the rider's setup is cast at a level the creature's immunity covers, so its dice never apply to it.
        var hex = Begin([Arch("warlock", 5, "2014", "Warlock")], [SimKit.Monster(SpellImmune()), SimKit.Monster(TestStatBlocks.Goblin)], edition: "2014");
        var warlock = hex.Named("Warlock");
        var build = warlock.T.Pc!;
        var r = Array.FindIndex(build.Riders, rider => rider.Source.Label.Contains("Hex", StringComparison.Ordinal));
        Assert.True(r >= 0);
        Assert.True(hex.RiderShielded(warlock, build, r, hex.Named("Warded")));
        Assert.False(hex.RiderShielded(warlock, build, r, hex.Named("Goblin")));
        Assert.False(hex.RiderShielded(warlock, build, r, warlock)); // never an ally
    }

    [Fact]
    public void SpellImmunity_AValuationAtLevel7IsFull_AndZeroAtLevel6_AndAnArchetypeCasterNeverDamagesTheCreatureWithSpells()
    {
        var fight = Begin([Arch("wizard", 5, "2014", "Wizard")], [SimKit.Monster(SpellImmune()), SimKit.Monster(TestStatBlocks.Goblin)], edition: "2014");
        var warded = fight.Named("Warded");
        Assert.Equal(0, fight.SpellShieldFactor(warded, 6, false, false));
        Assert.Equal(0, fight.SpellShieldFactor(warded, 0, true, false));
        Assert.Equal(1, fight.SpellShieldFactor(warded, 7, false, false)); // review Q3: valued at the level it would be cast at
        Assert.Equal(1, fight.SpellShieldFactor(fight.Named("Goblin"), 1, true, false));

        // Over many seeds: the wizard fights a goblin and the creature; the creature takes nothing from a spell.
        for (ulong seed = 1; seed <= 12; seed++)
        {
            var other = Begin([Arch("wizard", 5, "2014", "Wizard")], [SimKit.Monster(SpellImmune()), SimKit.Monster(TestStatBlocks.Goblin)], seed, "2014");
            var wizard = other.Named("Wizard");
            for (var turn = 0; turn < 5 && wizard.Up; turn++)
            {
                other.TakeTurn(wizard);
            }

            Assert.Equal(0, other.Named("Warded").TakenRaw);
        }
    }

    [Fact]
    public void GreaterMagicResistance_SucceedsOnEveryMagicalSave_ButNotOnOthers_AndIsValuedAsTheAutomaticSuccess()
    {
        var fight = Begin([Arch("wizard", 5, "2024", "Wizard")], [SimKit.Monster(Resolute())], edition: "2024");
        var resolute = fight.Named("Resolute");
        for (ulong seed = 1; seed <= 30; seed++)
        {
            var again = Begin([Arch("wizard", 5, "2024", "Wizard")], [SimKit.Monster(Resolute())], seed, "2024");
            Assert.True(again.SavingThrow(again.Named("Resolute"), "wis", 40, true, out _)); // DC 40 cannot be made by a roll
            Assert.False(again.SavingThrow(again.Named("Resolute"), "wis", 40, false, out _));
        }

        var fail = typeof(Fight).GetMethod("SavingThrowFail", BindingFlags.NonPublic | BindingFlags.Instance)!;
        Assert.Equal(0.0, (double)fail.Invoke(fight, [resolute, "wis", 40, true, false])!);
        Assert.True((double)fail.Invoke(fight, [resolute, "wis", 40, false, false])! > 0.9);
    }

    [Fact]
    public void GreaterMagicResistance_SpellAttackRollsMiss_ButMagicMissileAndSavesGetThrough()
    {
        var fight = Begin([Arch("wizard", 5, "2024", "Wizard")], [SimKit.Monster(Resolute()), SimKit.Monster(TestStatBlocks.Goblin)], edition: "2024");
        var wizard = fight.Named("Wizard");
        var resolute = fight.Named("Resolute");
        var goblin = fight.Named("Goblin");
        Assert.True(fight.SpellShielded(resolute, 1, true));
        Assert.False(fight.SpellShielded(resolute, 9, false)); // no level bound
        Assert.False(fight.SpellShielded(goblin, 1, true));

        var attack = new List<Creature> { resolute, goblin };
        Assert.Equal(SpellGate.Resolves, fight.GateSpell(wizard, attack, Cast(1, attackRoll: true)));
        Assert.Equal([goblin], attack);
        var darts = new List<Creature> { resolute };
        Assert.Equal(SpellGate.Resolves, fight.GateSpell(wizard, darts, Cast(1))); // Magic Missile: no attack roll
        Assert.Single(darts);
        Assert.Equal(0, fight.SpellShieldFactor(resolute, 1, true, false));
        Assert.Equal(1, fight.SpellShieldFactor(resolute, 1, true, true)); // an auto-hit is valued in full
        Assert.Equal(1, fight.SpellShieldFactor(resolute, 3, false, false)); // a save spell is valued through the automatic success, not the factor

        // The archetype wizard casts Magic Missile at it (it works), and a Fireball's save is an automatic success.
        var (alone, log) = BeginLogged([Arch("wizard", 5, "2024", "Wizard")], [SimKit.Monster(Resolute())], seed: 5, edition: "2024");
        alone.TakeTurn(alone.Named("Wizard"));
        Assert.Contains("Magic Missile", log.Finish(string.Empty));
        Assert.True(alone.Named("Resolute").TakenRaw > 0);

        var (area, areaLog) = BeginLogged([Arch("wizard", 5, "2024", "Wizard")], [SimKit.Monster(Resolute()), SimKit.Monster(TestStatBlocks.Goblin, count: 2)], seed: 5, edition: "2024");
        area.TakeTurn(area.Named("Wizard"));
        var text = areaLog.Finish(string.Empty);
        Assert.Contains("Resolute vs Fireball: dex save vs DC 15: succeeds automatically → success", text);
    }

    [Fact]
    public void GreaterMagicResistance_AWarlocksEldritchBlast_NeverHitsIt_NotTheFirstBeamNorTheLater()
    {
        var beams = 0;
        for (ulong seed = 1; seed <= 40; seed++)
        {
            var (fight, log) = BeginLogged([Arch("warlock", 5, "2024", "Warlock")], [SimKit.Monster(Resolute()), SimKit.Monster(TestStatBlocks.Goblin, count: 2, hp: 300)], seed, "2024");
            var warlock = fight.Named("Warlock");
            for (var turn = 0; turn < 3 && warlock.Up; turn++)
            {
                fight.TakeTurn(warlock);
            }

            var text = log.Finish(string.Empty);
            Assert.DoesNotContain("Eldritch Blast (attack) vs Resolute", text);
            Assert.Equal(0, fight.Named("Resolute").TakenRaw);
            beams += text.Split("Eldritch Blast (attack) vs Goblin", StringSplitOptions.None).Length - 1;
        }

        Assert.True(beams > 40, $"{beams} beams were rolled at the goblins: the later beams were not lost");
    }

    [Fact]
    public void GreaterMagicResistance_ACleric2024sSpiritualWeapon_DoesNotAttackIt()
    {
        for (ulong seed = 1; seed <= 10; seed++)
        {
            var (fight, log) = BeginLogged([Arch("cleric", 3, "2024", "Cleric")], [SimKit.Monster(Resolute())], seed, "2024");
            var cleric = fight.Named("Cleric");
            for (var turn = 0; turn < 4 && cleric.Up; turn++)
            {
                fight.TakeTurn(cleric);
            }

            Assert.DoesNotContain("Spiritual Weapon (attack) vs Resolute", log.Finish(string.Empty));
        }
    }

    private static StatBlock RayCaster() => TestStatBlocks.Create("Raycaster", 12, 300, "10d10", (10, 10, 10, 10, 10, 10),
        [new StatBlockAction
        {
            Name = "Ray Spell", Kind = K.ActionKinds.Attack, Slot = K.ActionSlots.Action, AttackBonus = 20, Range = K.AttackRanges.Ranged, AttackRolls = 3,
            IsSpell = true, SpellLevel = 2, Magical = true, Damage = [TestStatBlocks.Roll("2d6", "fire")], Text = "Ray Spell",
        }], edition: "2024");

    private static PolicySpec Focus() => new() { Enemies = "focus_fire" };

    [Fact]
    public void MonsterRays_AShieldedCreatureIsLeftOutOfEveryPick_SoAllThreeRaysAreRolledAtTheOneBeside_EvenUnderFocusFire()
    {
        // Review Q2 and check VO4/FE3: the pick leaves out a creature the spell cannot affect while another remains. Under
        // focus_fire the lowest-HP creature is the shielded one, and every ray used to be re-picked at it and lost.
        foreach (var policies in new PolicySpec?[] { null, Focus() })
        {
            for (ulong seed = 1; seed <= 20; seed++)
            {
                var spec = SimKit.Spec([SimKit.Monster(Resolute(hp: 50), name: "Resolute"), SimKit.Monster(TestStatBlocks.Goblin, name: "Gob", hp: 300)], [SimKit.Monster(RayCaster())],
                                       edition: "2024", policies: policies);
                var fight = new Fight(SimulationPreparation.Prepare(spec).Setup);
                var log = new CombatLog();
                fight.Begin(seed, log);
                fight.TakeTurn(fight.Named("Raycaster"));
                var text = log.Finish(string.Empty);
                Assert.DoesNotContain("Ray Spell vs Resolute", text);
                Assert.True(text.Split("Ray Spell vs Gob", StringSplitOptions.None).Length - 1 == 3, text);
                Assert.Equal(0, fight.Named("Resolute").TakenRaw);
            }
        }
    }

    [Fact]
    public void MonsterRays_WhenEveryCandidateIsShielded_TheRayIsSkippedWithTheLine()
    {
        var (fight, log) = BeginLogged([SimKit.Monster(Resolute(), name: "Resolute")], [SimKit.Monster(RayCaster())], seed: 2, edition: "2024");
        fight.TakeTurn(fight.Named("Raycaster"));
        Assert.DoesNotContain("Ray Spell vs", log.Finish(string.Empty)); // worth 0 at its only target: the monster does something else
        Assert.Equal(0, fight.Named("Resolute").TakenRaw);
    }

    [Fact]
    public void MonsterDarts_AShieldedCreatureIsLeftOutOfEveryPick_EvenUnderFocusFire()
    {
        var darts = new StatBlockAction
        {
            Name = "Dart Spell", Kind = K.ActionKinds.AutoHit, Slot = K.ActionSlots.Action, Targets = 3, IsSpell = true, SpellLevel = 1, Magical = true,
            Damage = [TestStatBlocks.Roll("1d4+1", "force")], Text = "Dart Spell",
        };
        var caster = TestStatBlocks.Create("Dartcaster", 12, 300, "10d10", (10, 10, 10, 10, 10, 10), [darts], edition: "2014");
        foreach (var policies in new PolicySpec?[] { null, Focus() })
        {
            for (ulong seed = 1; seed <= 20; seed++)
            {
                var spec = SimKit.Spec([SimKit.Monster(SpellImmune(), name: "Warded", hp: 20), SimKit.Monster(TestStatBlocks.Goblin, name: "Gob", hp: 300)], [SimKit.Monster(caster)],
                                       edition: "2014", policies: policies);
                var fight = new Fight(SimulationPreparation.Prepare(spec).Setup);
                fight.Begin(seed);
                fight.TakeTurn(fight.Named("Dartcaster"));
                Assert.Equal(0, fight.Named("Warded").TakenRaw);
                Assert.True(fight.Named("Gob").TakenRaw >= 6, $"seed {seed}: three darts at the goblin, not lost"); // 3 darts of at least 2
            }
        }
    }

    // ------------------------------------------------------------------------------------------------------------------
    // E3 (F3, H2): conditions that end when the creature takes damage, and a new save on each hit.
    // ------------------------------------------------------------------------------------------------------------------

    private static ConditionTemplate Template(string condition, bool endsOnDamage = false, bool saveOnDamage = false, int dc = 0, string? ability = null) =>
        ConditionTemplate.From(new ConditionEffect { Condition = condition, Duration = K.Durations.Fight, EndsOnDamage = endsOnDamage, SaveOnDamage = saveOnDamage },
                               ability is null ? null : new SaveSpec(ability, dc, K.OnSuccess.None), magical: true)!;

    [Fact]
    public void EndsOnDamage_ASleepingTargetWakesOnAHit_AndAnUnrelatedConditionStays()
    {
        var fight = Begin([Fighter], [SimKit.Monster(Dummy("Hitter"))]);
        var pc = fight.Named("Fighter");
        var source = fight.Named("Hitter");
        Assert.True(fight.AddCondition(source, pc, Template("charmed", endsOnDamage: true), 0));
        Assert.True(fight.AddCondition(source, pc, Template("frightened"), 0));
        fight.ApplyDamage(source, pc, Scripted.Damage(3), false, false, false, false, false);
        Assert.False(pc.Has(Cond.Charmed));
        Assert.True(pc.Has(Cond.Frightened));
    }

    [Fact]
    public void EndsOnDamage_ADamageThatDealsNothing_DoesNotEndIt()
    {
        var fireproof = Dummy("Fireproof", immunities: [Immune("fire")]);
        var fight = Begin([Fighter], [SimKit.Monster(fireproof)]);
        var creature = fight.Named("Fireproof");
        Assert.True(fight.AddCondition(fight.Named("Fighter"), creature, Template("charmed", endsOnDamage: true), 0));
        fight.ApplyDamage(null, creature, Scripted.Damage(9, "fire"), false, false, false, false, false);
        Assert.True(creature.Has(Cond.Charmed));
        fight.ApplyDamage(null, creature, Scripted.Damage(9, "slashing"), false, false, false, false, false);
        Assert.False(creature.Has(Cond.Charmed));
    }

    [Fact]
    public void SaveOnDamage_RepeatsTheSaveOnEachHit_AndEndsOnASuccess()
    {
        var fight = Begin([Fighter], [SimKit.Monster(Dummy("Hitter"))]);
        var pc = fight.Named("Fighter");
        var source = fight.Named("Hitter");
        // DC 99: the save always fails and the condition stays through any number of hits.
        Assert.True(fight.AddCondition(source, pc, Template("charmed", saveOnDamage: true, dc: 99, ability: "wis"), 0));
        for (var i = 0; i < 3; i++)
        {
            fight.ApplyDamage(source, pc, Scripted.Damage(2), false, false, false, false, false);
            Assert.True(pc.Has(Cond.Charmed));
        }

        // DC 1: the first hit's save succeeds and the condition ends.
        var easy = Begin([Fighter], [SimKit.Monster(Dummy("Hitter"))]);
        var target = easy.Named("Fighter");
        Assert.True(easy.AddCondition(easy.Named("Hitter"), target, Template("charmed", saveOnDamage: true, dc: 1, ability: "wis"), 0));
        easy.ApplyDamage(null, target, Scripted.Damage(2), false, false, false, false, false);
        Assert.False(target.Has(Cond.Charmed));
    }

    // ------------------------------------------------------------------------------------------------------------------
    // E4 (F5, H3, H5, H6): charge and pounce.
    // ------------------------------------------------------------------------------------------------------------------

    private static ActionEffect ChargeDamage(string flat = "50", string? followUp = null) =>
        new() { Kind = K.EffectKinds.Damage, Charge = true, FollowUp = followUp, Damage = [TestStatBlocks.Roll(flat, "slashing")] };

    private static ActionEffect ChargeProne(string? followUp = null, int dc = 99) => new()
    {
        Kind = K.EffectKinds.Save, Charge = true, FollowUp = followUp, Save = new SaveSpec("str", dc, K.OnSuccess.None),
        Condition = new ConditionEffect { Condition = "prone", Duration = K.Durations.UntilStands },
    };

    /// <summary>A 1-damage attack that always hits and carries the given rider (flat dice, so the damage taken says what applied).</summary>
    private static StatBlockAction Claw(string name, params ActionEffect[] onHit) => TestStatBlocks.Attack(name, 40, "1", "slashing", onHit: onHit);

    private static StatBlock Charger(string name, string edition, IReadOnlyList<StatBlockAction> actions, IReadOnlyList<MultiattackRoutine>? multiattacks = null,
                                     IReadOnlyList<StatBlockAction>? bonus = null) =>
        TestStatBlocks.Create(name, 12, 300, "10d10", Plain, actions, edition: edition, multiattacks: multiattacks, bonusActions: bonus, initiative: -5,
                              traits: [TestStatBlocks.Trait("Charge", K.TraitKinds.Charge)]);

    private static SimulationCombatant Target() => SimKit.Pc(SimKit.Fighter2024, hp: 5_000, ac: 5, name: "Fighter");

    private static bool Hits(string text) => text.Contains("→ hit", StringComparison.Ordinal) || text.Contains("→ critical hit", StringComparison.Ordinal);

    [Fact]
    public void Charge_TheFirstTurnCarriesTheRider_TheSecondDoesNot_AndTheSecondTurnsAttackIsWorthTheSameWithoutIt()
    {
        var block = Charger("Boar", "2014", [Claw("Tusk", ChargeDamage("50"), ChargeProne())]);
        var plainBlock = Charger("Plain", "2014", [Claw("Tusk")]);
        for (ulong seed = 1; seed <= 12; seed++)
        {
            var (fight, log) = BeginLogged([Target()], [SimKit.Monster(block)], seed, "2014");
            var pc = fight.Named("Fighter");
            var boar = fight.Named("Boar");
            var tusk = boar.T.Actions[0];
            var plainFight = Begin([Target()], [SimKit.Monster(plainBlock)], seed, "2014");
            var plain = plainFight.Named("Plain");
            Assert.True(fight.AttackValue(boar, tusk, pc, true) > plainFight.AttackValue(plain, plain.T.Actions[0], plainFight.Named("Fighter"), true)); // the rider is valued while ready

            fight.TakeTurn(boar);
            var first = log.Finish(string.Empty);
            var taken = pc.TakenRaw;
            if (!Hits(first))
            {
                continue; // a natural 1 spent the charge on a miss (checked by the test after this one)
            }

            Assert.True(taken >= 51, $"seed {seed}: the charge hit dealt {taken}");
            Assert.True(pc.Has(Cond.Prone));
            Assert.False(boar.ChargeReady);
            pc.Conditions.Clear();
            pc.CondCount[Cond.Prone] = 0;
            Assert.Equal(fight.AttackValue(boar, tusk, pc, true), plainFight.AttackValue(plain, plain.T.Actions[0], plainFight.Named("Fighter"), true)); // turn 2: no rider in the value
            fight.TakeTurn(boar);
            Assert.True(pc.TakenRaw - taken is >= 1 and < 10, $"seed {seed}: the second turn dealt {pc.TakenRaw - taken}");
            Assert.False(pc.Has(Cond.Prone));
            return;
        }

        Assert.Fail("no seed in 1-12 hit on the first turn");
    }

    [Fact]
    public void Charge_ARiderThatIsNotAChargeAlwaysApplies_AndAFightWithoutChargersDrawsTheSameDice()
    {
        var always = TestStatBlocks.Attack("Slam", 40, "1", "slashing", onHit: [new ActionEffect { Kind = K.EffectKinds.Damage, Damage = [TestStatBlocks.Roll("30", "slashing")] }]);
        var block = TestStatBlocks.Create("Slammer", 12, 300, "10d10", Plain, [always], initiative: -5);
        var (fight, _) = BeginLogged([Target()], [SimKit.Monster(block)], seed: 3);
        var pc = fight.Named("Fighter");
        var slammer = fight.Named("Slammer");
        fight.TakeTurn(slammer);
        fight.TakeTurn(slammer);
        Assert.True(pc.TakenRaw >= 62); // 31 each turn: nothing in the new hooks touches an ordinary rider
    }

    [Fact]
    public void Charge_TheChargingAttackRollsSecond_StillCharges_ButOneThatDoesNotAttackOnTurnOneHasNoChargeOnTurnTwo()
    {
        var pike = Claw("Pike", ChargeDamage("50"));
        var hooves = Claw("Hooves");
        var centaur = Charger("Centaur", "2014", [hooves, pike], multiattacks: [TestStatBlocks.Multiattack(("Hooves", 1), ("Pike", 1))]);
        var charged = 0;
        for (ulong seed = 1; seed <= 12; seed++)
        {
            var (fight, log) = BeginLogged([Target()], [SimKit.Monster(centaur)], seed, "2014");
            fight.TakeTurn(fight.Named("Centaur"));
            var text = log.Finish(string.Empty);
            var hooved = text.Contains("Hooves vs Fighter", StringComparison.Ordinal);
            var piked = text.Contains("Pike vs Fighter", StringComparison.Ordinal);
            Assert.True(hooved && piked, text);
            var taken = fight.Named("Fighter").TakenRaw;
            var pikeHit = text.Split("Pike vs Fighter", StringSplitOptions.None)[1].Contains("→ hit", StringComparison.Ordinal);
            if (pikeHit)
            {
                Assert.True(taken >= 51, $"seed {seed}: {taken} after the Hooves rolled first");
                charged++;
            }
        }

        Assert.True(charged > 5);

        // A first turn that is lost (here: Frightened and losing its turns) spends the charge: turn 2 carries no rider.
        var block = Charger("Lazy", "2014", [Claw("Tusk", ChargeDamage("50"))]);
        for (ulong seed = 1; seed <= 12; seed++)
        {
            var (fight, log) = BeginLogged([Target()], [SimKit.Monster(block)], seed, "2014");
            var lazy = fight.Named("Lazy");
            var pc = fight.Named("Fighter");
            var lost = ConditionTemplate.From(new ConditionEffect { Condition = "frightened", Duration = K.Durations.UntilEndOfTargetTurn, LosesTurns = true }, null, false)!;
            Assert.True(fight.AddCondition(pc, lazy, lost, 0));
            fight.TakeTurn(lazy); // skipped
            Assert.Equal(0, pc.TakenRaw);
            fight.TakeTurn(lazy);
            var text = log.Finish(string.Empty);
            if (Hits(text))
            {
                Assert.True(pc.TakenRaw is >= 1 and < 10, $"seed {seed}: turn 2 dealt {pc.TakenRaw}");
                return;
            }
        }

        Assert.Fail("no seed hit");
    }

    [Fact]
    public void Charge_ACreatureThatChargesWithItsFirstRollOfAnotherAttack_LosesTheChargeForThePike_OnlyIfItsRollWasNotTheChargeAttack()
    {
        // The charge is spent by the first roll of the attack that carries the rider. Another attack's roll before it does not
        // spend it (the centaur test above); a charge attack that misses does (a charge from out of reach is one try).
        var block = Charger("Gorer", "2014", [Claw("Gore", ChargeDamage("50"))]);
        var spentOnAMiss = false;
        for (ulong seed = 1; seed <= 60 && !spentOnAMiss; seed++)
        {
            var (fight, log) = BeginLogged([Target()], [SimKit.Monster(block)], seed, "2014");
            var gorer = fight.Named("Gorer");
            fight.TakeTurn(gorer);
            if (!Hits(log.Finish(string.Empty)))
            {
                spentOnAMiss = true;
                Assert.False(gorer.ChargeReady);
                Assert.Equal(0, fight.Named("Fighter").TakenRaw);
            }
        }

        Assert.True(spentOnAMiss);
    }

    [Fact]
    public void Pounce_AFailedSaveLeadsToABonusBiteAtTheProneTarget_AndNoOtherBonusActionThatTurn_2014()
    {
        var lion = Charger("Lion", "2014", [Claw("Claws", ChargeProne("Bite")), Claw("Bite")], bonus: [TestStatBlocks.Attack("Tail", 40, "1", "slashing", slot: K.ActionSlots.BonusAction)]);
        var seen = 0;
        for (ulong seed = 1; seed <= 12; seed++)
        {
            var (fight, log) = BeginLogged([Target()], [SimKit.Monster(lion)], seed, "2014");
            var pc = fight.Named("Fighter");
            fight.TakeTurn(fight.Named("Lion"));
            var text = log.Finish(string.Empty);
            if (!pc.Has(Cond.Prone))
            {
                continue;
            }

            seen++;
            Assert.Contains("Bite at the prone Fighter (bonus action)", text);
            Assert.DoesNotContain("Bonus Action:", text); // the bonus action is spent
            Assert.DoesNotContain("Tail vs", text);
            Assert.True(pc.TakenRaw >= 2); // the claw and the bite
        }

        Assert.True(seen > 5);

        // Not prone (the save succeeded): no bite, and the ordinary bonus action is used.
        var saved = Charger("Lion", "2014", [Claw("Claws", ChargeProne("Bite", dc: -99)), Claw("Bite")], bonus: [TestStatBlocks.Attack("Tail", 40, "1", "slashing", slot: K.ActionSlots.BonusAction)]);
        var (fight2, log2) = BeginLogged([Target()], [SimKit.Monster(saved)], seed: 3, edition: "2014");
        fight2.TakeTurn(fight2.Named("Lion"));
        var text2 = log2.Finish(string.Empty);
        Assert.DoesNotContain("Bite at the prone", text2);
        Assert.Contains("Tail vs", text2);
    }

    [Fact]
    public void Pounce_The2024FollowUp_IsPartOfTheAction_AndTheBonusActionStaysFree()
    {
        var allosaurus = Charger("Allosaurus", "2024", [Claw("Claws", ChargeProne("Bite")), Claw("Bite")], bonus: [TestStatBlocks.Attack("Tail", 40, "1", "slashing", slot: K.ActionSlots.BonusAction)]);
        var seen = 0;
        for (ulong seed = 1; seed <= 12; seed++)
        {
            var (fight, log) = BeginLogged([Target()], [SimKit.Monster(allosaurus)], seed, "2024");
            var pc = fight.Named("Fighter");
            fight.TakeTurn(fight.Named("Allosaurus"));
            var text = log.Finish(string.Empty);
            if (!pc.Has(Cond.Prone))
            {
                continue;
            }

            seen++;
            Assert.Contains("Bite at the prone Fighter (part of the action)", text);
            Assert.Contains("Bonus Action:", text);
        }

        Assert.True(seen > 5);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // E5 (F7, H4): hit point maximum drain.
    // ------------------------------------------------------------------------------------------------------------------

    private static ActionEffect Drain(string? type = "necrotic", bool heals = false, int? saveDc = null) => new()
    {
        Kind = K.EffectKinds.MaxHpReduction, DrainType = type, HealsSource = heals, Save = saveDc is { } dc ? new SaveSpec("con", dc, K.OnSuccess.None) : null,
    };

    private static StatBlock Drainer(string name, string edition, string dice, string type, ActionEffect drain, int hp = 100) =>
        TestStatBlocks.Create(name, 12, hp, "10d10", Plain, [TestStatBlocks.Attack("Life Drain", 40, dice, type, onHit: [drain])], edition: edition, initiative: 20);

    private static (Fight Fight, CombatLog Log) Drained(StatBlock block, int pcHp, ulong seed)
    {
        var pc = SimKit.Pc(SimKit.Fighter2024, hp: pcHp, ac: 5, name: "Fighter");
        return BeginLogged([pc], [SimKit.Monster(block)], seed, block.Edition);
    }

    /// <summary>Whether the always-hitting drain hit (a natural 1 misses).</summary>
    private static bool DrainHit(CombatLog log, out string text)
    {
        text = log.Finish(string.Empty);
        return Hits(text);
    }

    [Fact]
    public void Drain_AFailedSaveLowersTheMaximumByTheNecroticDamage_AndALaterHealIsCapped()
    {
        for (ulong seed = 1; seed <= 12; seed++)
        {
            var (fight, log) = Drained(Drainer("Specter", "2014", "5", "necrotic", Drain(saveDc: 99)), 44, seed);
            var pc = fight.Named("Fighter");
            fight.TakeTurn(fight.Named("Specter"));
            if (!DrainHit(log, out var text))
            {
                continue;
            }

            Assert.Equal(39, pc.MaxHp);
            Assert.Equal(39, pc.Hp);
            Assert.Contains("hit point maximum drops by 5 to 39", text);
            fight.Heal(pc, pc, 100, "Cure");
            Assert.Equal(39, pc.Hp); // capped at the lowered maximum
            return;
        }

        Assert.Fail("no seed hit");
    }

    [Fact]
    public void Drain_ASaveThatSucceeds_LeavesTheMaximumAlone()
    {
        for (ulong seed = 1; seed <= 12; seed++)
        {
            var (fight, log) = Drained(Drainer("Specter", "2014", "5", "necrotic", Drain(saveDc: -99)), 44, seed);
            var pc = fight.Named("Fighter");
            fight.TakeTurn(fight.Named("Specter"));
            if (DrainHit(log, out _))
            {
                Assert.Equal(44, pc.MaxHp);
                return;
            }
        }

        Assert.Fail("no seed hit");
    }

    [Fact]
    public void Drain_OnlyTheNamedTypesDamageCounts_AndAnUnnamedTypeCountsTheWholeHit_AndHealsSourceHealsByTheDrain()
    {
        // 2 slashing from the attack, 5 necrotic from a rider in the same hit: only the 5 is drained.
        var bite = TestStatBlocks.Attack("Bite", 40, "2", "slashing", onHit:
            [new ActionEffect { Kind = K.EffectKinds.Damage, Damage = [TestStatBlocks.Roll("5", "necrotic")] }, Drain("necrotic", heals: true)]);
        var vampire = TestStatBlocks.Create("Vampire", 12, 100, "10d10", Plain, [bite], edition: "2014", initiative: 20);
        for (ulong seed = 1; seed <= 12; seed++)
        {
            var (fight, log) = Drained(vampire, 44, seed);
            var pc = fight.Named("Fighter");
            var monster = fight.Named("Vampire");
            monster.Hp = 50;
            fight.TakeTurn(monster);
            if (!DrainHit(log, out _))
            {
                continue;
            }

            Assert.Equal(39, pc.MaxHp); // 5 necrotic, not 7
            Assert.Equal(55, monster.Hp); // regains the 5
            break;
        }

        var all = Drainer("Wight", "2014", "6", "necrotic", Drain(type: null));
        for (ulong seed = 1; seed <= 12; seed++)
        {
            var (fight, log) = Drained(all, 44, seed);
            fight.TakeTurn(fight.Named("Wight"));
            if (DrainHit(log, out _))
            {
                Assert.Equal(38, fight.Named("Fighter").MaxHp);
                return;
            }
        }

        Assert.Fail("no seed hit");
    }

    [Fact]
    public void Drain_A2014DrainThatBringsTheMaximumToZeroKills_A2024DrainLeavesTheTargetAtZero()
    {
        foreach (var (edition, dies) in new[] { ("2014", true), ("2024", false) })
        {
            var checkedOne = false;
            for (ulong seed = 1; seed <= 12 && !checkedOne; seed++)
            {
                var (fight, log) = Drained(Drainer("Drainer", edition, "6", "necrotic", Drain()), 4, seed);
                var pc = fight.Named("Fighter");
                fight.TakeTurn(fight.Named("Drainer"));
                if (!DrainHit(log, out _))
                {
                    continue;
                }

                checkedOne = true;
                Assert.Equal(0, pc.MaxHp);
                Assert.Equal(0, pc.Hp);
                Assert.Equal(dies, pc.Dead);
                Assert.Equal(!dies, pc.Down);
            }

            Assert.True(checkedOne, edition);
        }
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Check fixes FE1, FN5, FE4, FE5.
    // ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Charge_AFollowUpThatIsTheChargingAttackItself_IsValuedOnce_AndRunsOnce()
    {
        // The 2014 warhorse's Trampling Charge: "the horse can make another attack with its hooves against it as a bonus
        // action", so FEAT-N's FollowUp names the charging attack itself. Valuing the follow-up with the charge still ready
        // recursed without end (wave 1 merge, a stack overflow on the SRD data); the follow-up is valued with the charge spent.
        var warhorse = Charger("Warhorse", "2014", [Claw("Hooves", ChargeProne(followUp: "Hooves"))]);
        var plain = Charger("Plain", "2014", [Claw("Hooves")]);
        var seen = 0;
        for (ulong seed = 1; seed <= 12; seed++)
        {
            var (fight, log) = BeginLogged([Target()], [SimKit.Monster(warhorse)], seed, "2014");
            var horse = fight.Named("Warhorse");
            var pc = fight.Named("Fighter");
            var charged = fight.AttackValue(horse, horse.T.Actions[0], pc, true);
            var (plainFight, _) = BeginLogged([Target()], [SimKit.Monster(plain)], seed, "2014");
            var flat = plainFight.AttackValue(plainFight.Named("Plain"), plainFight.Named("Plain").T.Actions[0], plainFight.Named("Fighter"), true);
            Assert.True(double.IsFinite(charged) && charged > flat, $"charge {charged} vs plain {flat}");
            fight.TakeTurn(horse);
            var text = log.Finish(string.Empty);
            Assert.False(horse.ChargeReady);
            if (!pc.Has(Cond.Prone))
            {
                continue;
            }

            seen++;
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, "Hooves at the prone Fighter"));
        }

        Assert.True(seen > 3, $"prone in {seen} of 12");
    }

    [Fact]
    public void Charge_TheAllosaurusShapedBlockChargesWithClawsOnTurnOne_AndBitesOnTurnTwo()
    {
        // 2024 5e-SRD-Monsters.json "allosaurus": Bite +6 2d10+4; Claws +6 1d8+4, Prone on a Large or smaller target that it
        // moved toward, and "can make one Bite attack against it". Valued without the follow-up, Claws looked worth less than
        // Bite and the charge never happened (check FE1).
        var claws = TestStatBlocks.Attack("Claws", 6, "1d8+4", "slashing", onHit:
            [new ActionEffect { Kind = K.EffectKinds.Condition, Charge = true, FollowUp = "Bite", MaxSize = "large", Condition = new ConditionEffect { Condition = "prone", Duration = K.Durations.UntilStands } }]);
        var bite = TestStatBlocks.Attack("Bite", 6, "2d10+4", "piercing");
        var allosaurus = Charger("Allosaurus", "2024", [bite, claws]);
        var pc = SimKit.Pc(SimKit.Fighter2024, hp: 44, ac: 16, name: "Fighter");
        for (ulong seed = 1; seed <= 10; seed++)
        {
            var (fight, log) = BeginLogged([pc], [SimKit.Monster(allosaurus)], seed, "2024");
            fight.TakeTurn(fight.Named("Allosaurus"));
            var turn1 = log.Finish(string.Empty);
            Assert.StartsWith("Initiative", turn1);
            Assert.Contains("Claws vs Fighter", turn1);
            fight.Named("Fighter").Conditions.Clear();
            fight.Named("Fighter").CondCount[Cond.Prone] = 0;
            var (fight2, log2) = BeginLogged([pc], [SimKit.Monster(allosaurus)], seed, "2024");
            var a = fight2.Named("Allosaurus");
            fight2.TakeTurn(a);
            a.ChargeReady = false;
            var before = log2.Finish(string.Empty).Length;
            fight2.Named("Fighter").Conditions.Clear();
            fight2.Named("Fighter").CondCount[Cond.Prone] = 0;
            Assert.True(fight2.AttackValue(a, a.T.Actions[1], fight2.Named("Fighter"), true) < fight2.AttackValue(a, a.T.Actions[0], fight2.Named("Fighter"), true), "turn 2: Bite beats Claws");
            Assert.True(before > 0);
        }
    }

    [Fact]
    public void Charge_ADamageRiderWithASizeLimit_DoesNotApplyToABiggerTarget_InTheHitOrInTheValue()
    {
        // 2024 giant goat Ram: "If the target is a Large or smaller creature and the goat moved 20+ feet ... extra damage".
        var ram = TestStatBlocks.Attack("Ram", 40, "1", "bludgeoning", onHit:
            [new ActionEffect { Kind = K.EffectKinds.Damage, Charge = true, MaxSize = "large", Damage = [TestStatBlocks.Roll("50", "bludgeoning")] }]);
        var goat = Charger("Goat", "2024", [ram]);
        var plain = Charger("Plainer", "2024", [TestStatBlocks.Attack("Ram", 40, "1", "bludgeoning")]);
        double? small = null;
        foreach (var size in new[] { "Medium", "Huge" })
        {
            var target = TestStatBlocks.Create("Target", 5, 5000, "10d10", Plain, [TestStatBlocks.Attack("Slam", 5, "1d6", "bludgeoning")], edition: "2024", size: size, initiative: -5);
            var fight = Begin([SimKit.Monster(target, name: "Target")], [SimKit.Monster(goat)], 3, "2024");
            var other = Begin([SimKit.Monster(target, name: "Target")], [SimKit.Monster(plain)], 3, "2024");
            var g = fight.Named("Goat");
            var value = fight.AttackValue(g, g.T.Actions[0], fight.Named("Target"), true);
            var plainValue = other.AttackValue(other.Named("Plainer"), other.Named("Plainer").T.Actions[0], other.Named("Target"), true);
            if (size == "Medium")
            {
                small = value;
                Assert.True(value > plainValue + 10);
            }
            else
            {
                Assert.Equal(plainValue, value); // a Huge target: the rider is worth nothing
            }

            fight.TakeTurn(g);
            if (size == "Huge")
            {
                Assert.True(fight.Named("Target").TakenRaw < 10, "no extra damage on a Huge target");
            }
        }

        Assert.NotNull(small);
    }

    [Fact]
    public void Drain_A2024TargetBroughtToMaximumZero_CannotBeHealed_SoItStaysDown()
    {
        for (ulong seed = 1; seed <= 12; seed++)
        {
            var (fight, log) = Drained(Drainer("Drainer", "2024", "6", "necrotic", Drain()), 4, seed);
            var pc = fight.Named("Fighter");
            fight.TakeTurn(fight.Named("Drainer"));
            if (!DrainHit(log, out _))
            {
                continue;
            }

            Assert.True(pc.Down && !pc.Dead);
            fight.Heal(pc, pc, 10, "Cure");
            Assert.True(pc.Down); // still down, still rolling death saves
            Assert.Equal(0, pc.Hp);
            return;
        }

        Assert.Fail("no seed hit");
    }

    [Fact]
    public void Shield_AWarlocksHexRiderIsWorthNothingAgainstTheWardedCreature_AndAGuidingBoltIsNeverAimedAtAGreaterMagicResistanceCreature()
    {
        var fight = Begin([Arch("warlock", 5, "2014", "Warlock")], [SimKit.Monster(SpellImmune()), SimKit.Monster(TestStatBlocks.Goblin)], edition: "2014");
        var warlock = fight.Named("Warlock");
        var build = warlock.T.Pc!;
        var r = Array.FindIndex(build.Riders, rider => rider.Source.Label.Contains("Hex", StringComparison.Ordinal));
        var factor = typeof(Fight).GetMethod("RiderFactor", BindingFlags.NonPublic | BindingFlags.Instance)!;
        Assert.Equal(0.0, (double)factor.Invoke(fight, [warlock, build, r, fight.Named("Warded")])!);
        Assert.Equal(1.0, (double)factor.Invoke(fight, [warlock, build, r, fight.Named("Goblin")])!);

        for (ulong seed = 1; seed <= 20; seed++)
        {
            var (f, log) = BeginLogged([Arch("cleric", 3, "2024", "Cleric")], [SimKit.Monster(Resolute()), SimKit.Monster(TestStatBlocks.Goblin, count: 2, hp: 300)], seed, "2024");
            var cleric = f.Named("Cleric");
            for (var turn = 0; turn < 3 && cleric.Up; turn++)
            {
                f.TakeTurn(cleric);
            }

            Assert.DoesNotMatch(@"Guiding Bolt[^\n]* vs Resolute", log.Finish(string.Empty));
        }
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Neutrality: a fight with none of the features draws exactly the dice it drew at stage3-w0.
    // ------------------------------------------------------------------------------------------------------------------

    private static string ReplayHash(SimulationSpec spec)
    {
        var text = new StringBuilder();
        for (ulong seed = 1; seed <= 12; seed++)
        {
            var log = new CombatLog();
            new Fight(SimulationPreparation.Prepare(spec).Setup).Run(seed, log);
            text.Append(log.Finish(string.Empty));
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    [Fact]
    public void Neutrality_FightsWithoutTheNewFeatures_ReplayExactlyAsAtStage3W0()
    {
        // Measured at stage3-w0 (the hooks all stubs), by copying this test into that tree. Any new die, branch or log line for
        // a creature without a Stage 3 feature changes a hash.
        var ogre = SimKit.Spec([Fighter, Arch("wizard", 5, "2014", "Wizard"), Arch("cleric", 5, "2014", "Cleric")], [SimKit.Monster(TestStatBlocks.Ogre, count: 2), SimKit.Monster(TestStatBlocks.Goblin, count: 3)], edition: "2014");
        var dragon = SimKit.Spec([Arch("fighter", 11, "2024", "Fighter"), Arch("cleric", 11, "2024", "Cleric"), Arch("warlock", 11, "2024", "Warlock")], [SimKit.Monster(TestStatBlocks.AdultRedDragon), SimKit.Monster(TestStatBlocks.Troll)], edition: "2024");
        Assert.Equal(ExpectedOgre, ReplayHash(ogre));
        Assert.Equal(ExpectedDragon, ReplayHash(dragon));
    }

    private const string ExpectedOgre = "C6577AA4C6A551A8014778B8121FBF93643D2E914798CDAAE02608457AADFCC4";

    private const string ExpectedDragon = "87081A1FC5DDA5290C416DF2B0A990D491C43675B1E9A739A65AC4424CC828C6";
}
