using DndMcp.Domain.Simulation;
using DndMcp.Domain.Simulation.Archetypes;
using DndMcp.Tests.Srd.Combatants;
using Xunit;
using static DndMcp.Tests.Simulation.Stage2.AntimagicFieldTests;

namespace DndMcp.Tests.Simulation.Stage2;

/// <summary>
/// Lane ANTI, builder A3 (contract 4.3b A3.1-A3.4): the creature features and the stone rule. <c>hits_end_concentration</c>
/// ends a concentration with no save and aims at a concentrating enemy; <c>absorbs_spells</c> takes in an enemy's spell of
/// its level or lower (the spell fails when it was the only target, its slot spent), never a build's save effect, and
/// casters upcast past it; <c>ignores_fields</c> keeps the owner's magic while spells aimed at it are still checked; the
/// stone rule sends weapon attacks at a reachable enemy object whose field covers a caster of the attacker's side; and
/// what fields never touch (Rage, Reckless Attack, monk strikes, Bardic Inspiration, Aura of Protection, a build's
/// non-magical powers) works unchanged in a full field.
/// </summary>
public sealed class AntimagicFeatureTests
{
    private const string FighterBuild =
        """
        { "name": "Guard", "edition": "2024", "level": 5, "abilities": {"str": 18, "dex": 12, "con": 16},
          "attacks": [{ "name": "Greatsword", "count": 2, "damage": "2d6", "damage_type": "slashing", "properties": ["melee", "heavy", "two-handed"] }] }
        """;

    /// <summary>A heavy hitter whose three attacks land on anything but a natural 1, for a little damage each.</summary>
    private const string BearerBuild =
        """
        { "name": "Bearer", "edition": "2024", "level": 8,
          "attacks": [{ "name": "Blade", "count": 3, "to_hit": {"total": 20}, "damage": "1d4", "damage_type": "slashing", "ability_to_damage": false, "properties": ["melee"] }] }
        """;

    private static SimulationCombatant Guard(string name, string? position = null) => SimKit.Pc(FighterBuild, hp: 60, ac: 18, name: name, position: position);

    private static SimulationCombatant Bearer(string name = "Bearer") => SimKit.Pc(BearerBuild, hp: 500, ac: 10, name: name);

    private static SimulationCombatant Ogre(string? name = null, string? position = null, int? hp = null) =>
        new(new CombatantSpec { Name = name, Monster = CorrectedSrd.Shipped.StatBlock("2024", "ogre").Name, Position = position, Hp = hp },
            CorrectedSrd.Shipped.StatBlock("2024", "ogre"));

    private const string Sponge = """{"creatures": [{"name": "Sponge", "absorbs_spells": {"max_level": 3, "temp_hp": 15}}]}""";

    private static List<string> Turn(Fight fight, Creature c, ulong? seed = null)
    {
        var log = new CombatLog(1_000_000);
        fight.Begin(seed ?? fight.PeekNextDraw(), log);
        fight.TakeTurn(c);
        return [.. log.Finish(string.Empty).Split('\n')];
    }

    private static int SlotsLeft(Fight fight, Creature c) => Enumerable.Range(1, 9).Sum(l => fight.SlotsLeft(c, l));

    // ------------------------------------------------------------------------------------------------------------------
    // A3.2 hits_end_concentration.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// A hit by a creature with <c>hits_end_concentration</c> ends the target's concentration with no save, and Bless (held
    /// on that concentration) ends with it; the hit is counted once. It needs no field: the trait alone is an input.
    /// </summary>
    [Fact]
    public void HitEndsConcentration_WithNoSave_AndBlessEndsWithIt()
    {
        var fight = Scripted.Begin(Spec([Arch("cleric", 8, name: "Cleric"), Guard("Guard")], [Bearer()],
            """{"creatures": [{"name": "Bearer", "hits_end_concentration": true}]}"""));
        var log = new CombatLog(1_000_000);
        fight.Begin(5, log);
        var cleric = fight.Named("Cleric");
        var guard = fight.Named("Guard");
        var token = fight.StartConcentration(cleric, "Bless", 0, deactivates: false);
        guard.Allies!.BlessCaster = cleric;
        guard.Allies.BlessToken = token;
        guard.Allies.BlessCount = 1;
        guard.Allies.BlessSides = 4;
        Assert.True(guard.Allies.Blessed);

        fight.TakeTurn(fight.Named("Bearer"));
        var text = log.Finish(string.Empty);

        Assert.Equal(0, cleric.ConcentrationToken);
        Assert.False(guard.Allies.Blessed);
        Assert.Contains("Cleric is hit by Bearer, whose hits end concentration: concentration on Bless ends", text, StringComparison.Ordinal);
        Assert.DoesNotContain("concentration (Bless)", text, StringComparison.Ordinal);
        Assert.Equal(1, fight.Antimagic!.ConcentrationEnded);
    }

    /// <summary>Without the trait the same hits roll concentration saves, and nothing is counted.</summary>
    [Fact]
    public void WithoutTheTrait_AHitRollsTheConcentrationSave()
    {
        var fight = Scripted.Begin(Spec([Arch("cleric", 8, name: "Cleric")], [Bearer()], """{"creatures": [{"name": "Bearer", "ignores_fields": true}]}"""));
        var log = new CombatLog(1_000_000);
        fight.Begin(5, log);
        fight.StartConcentration(fight.Named("Cleric"), "Bless", 0, deactivates: false);

        fight.TakeTurn(fight.Named("Bearer"));

        Assert.Contains("concentration (Bless)", log.Finish(string.Empty), StringComparison.Ordinal);
        Assert.Equal(0, fight.Antimagic!.ConcentrationEnded);
    }

    /// <summary>
    /// The creature aims at a reachable concentrating enemy, whatever its side's policy (the enemies spread at random), and
    /// draws exactly what the policy draws without the trait.
    /// </summary>
    [Fact]
    public void HitsEndConcentration_AimsAtAConcentratingEnemy_WithNoExtraDraw()
    {
        for (ulong seed = 1; seed <= 20; seed++)
        {
            var with = Scripted.Begin(Spec([Guard("Guard"), Arch("cleric", 8, name: "Cleric"), Guard("Warden")], [Bearer()],
                """{"creatures": [{"name": "Bearer", "hits_end_concentration": true}]}"""), seed);
            var without = Scripted.Begin(Spec([Guard("Guard"), Arch("cleric", 8, name: "Cleric"), Guard("Warden")], [Bearer()],
                """{"creatures": [{"name": "Bearer", "ignores_fields": true}]}"""), seed);
            with.StartConcentration(with.Named("Cleric"), "Bless", 0, deactivates: false);
            without.StartConcentration(without.Named("Cleric"), "Bless", 0, deactivates: false);
            Assert.Equal(with.PeekNextDraw(), without.PeekNextDraw());

            Assert.Same(with.Named("Cleric"), with.PickTarget(with.Named("Bearer"), melee: true));
            without.PickTarget(without.Named("Bearer"), melee: true);
            Assert.Equal(without.PeekNextDraw(), with.PeekNextDraw());
        }
    }

    // ------------------------------------------------------------------------------------------------------------------
    // A3.3 absorbs_spells.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The gate's absorb step: an enemy's spell of level 3 or lower at the creature has no effect on it, it gains 15
    /// temporary HP and spends its reaction, and a single-target spell fails; with its reaction spent the next one
    /// resolves. No die is drawn.
    /// </summary>
    [Fact]
    public void Absorb_ALevel3SpellAtItAlone_Fails_AndGivesTemporaryHp()
    {
        var fight = Scripted.Begin(Spec([Arch("wizard", 5, name: "Wizard", position: "back")], [Ogre("Sponge", hp: 500), Ogre("Other")], Sponge));
        var wizard = fight.Named("Wizard");
        var sponge = fight.Named("Sponge");
        var draw = fight.PeekNextDraw();

        var single = new List<Creature> { sponge };
        Assert.Equal(SpellGate.Fails, fight.GateSpell(wizard, single, new SpellCastInfo(3, SpellCastKind.Damage, 0, true, true, -1, null)));
        Assert.Equal(15, sponge.TempHp);
        Assert.False(sponge.ReactionAvailable);
        Assert.Equal(1, fight.Antimagic!.Absorbed);
        Assert.Equal(15, fight.Antimagic.AbsorbedTempHp);
        Assert.Equal(draw, fight.PeekNextDraw());

        var again = new List<Creature> { sponge };
        Assert.Equal(SpellGate.Resolves, fight.GateSpell(wizard, again, new SpellCastInfo(1, SpellCastKind.Damage, 0, true, true, -1, null)));
        Assert.Equal([sponge], again);
        Assert.Equal(1, fight.Antimagic.Absorbed);
    }

    /// <summary>A 4th-level spell is not absorbed; a cantrip is (level 0).</summary>
    [Theory]
    [InlineData(4, false)]
    [InlineData(0, true)]
    [InlineData(3, true)]
    public void Absorb_OnlyUpToItsMaxLevel(int level, bool absorbed)
    {
        var fight = Scripted.Begin(Spec([Arch("wizard", 5, name: "Wizard", position: "back")], [Ogre("Sponge", hp: 500)], Sponge));
        var sponge = fight.Named("Sponge");

        var gate = fight.GateSpell(fight.Named("Wizard"), [sponge], new SpellCastInfo(level, SpellCastKind.Damage, 0, level > 0, true, -1, null));

        Assert.Equal(absorbed ? SpellGate.Fails : SpellGate.Resolves, gate);
        Assert.Equal(absorbed ? 15 : 0, sponge.TempHp);
    }

    /// <summary>An area spell catching it and another creature still resolves on the other; only the absorber drops out.</summary>
    [Fact]
    public void Absorb_AnArea_LeavesTheOtherTargetsHit()
    {
        var fight = Scripted.Begin(Spec([Arch("wizard", 5, name: "Wizard", position: "back")], [Ogre("Sponge", hp: 500), Ogre("Other")], Sponge));
        var targets = new List<Creature> { fight.Named("Sponge"), fight.Named("Other") };

        Assert.Equal(SpellGate.Resolves, fight.GateSpell(fight.Named("Wizard"), targets, new SpellCastInfo(3, SpellCastKind.Damage, 0, true, true, -1, null)));

        Assert.Equal([fight.Named("Other")], targets);
        Assert.Equal(15, fight.Named("Sponge").TempHp);
    }

    /// <summary>
    /// Never a build's save effect, whatever its <c>magical</c> (it is not a spell for <c>absorbs_spells</c>, S41), and never
    /// an ally's spell (a heal from its own side is not taken in).
    /// </summary>
    [Fact]
    public void Absorb_NeverABuildsSaveEffect_NorAnAllysSpell()
    {
        var fight = Scripted.Begin(Spec([Arch("wizard", 5, name: "Wizard", position: "back")], [Ogre("Sponge", hp: 500), Ogre("Friend")], Sponge));
        var sponge = fight.Named("Sponge");

        var effect = new List<Creature> { sponge };
        Assert.Equal(SpellGate.Resolves, fight.GateSpell(fight.Named("Wizard"), effect, new SpellCastInfo(1, SpellCastKind.Damage, 0, false, false, -1, null)));
        Assert.Equal([sponge], effect);

        var heal = new List<Creature> { sponge };
        Assert.Equal(SpellGate.Resolves, fight.GateSpell(fight.Named("Friend"), heal, new SpellCastInfo(1, SpellCastKind.Heal, 0, false, true, -1, null)));
        Assert.Equal(0, sponge.TempHp);
        Assert.Equal(0, fight.Antimagic!.Absorbed);
    }

    /// <summary>
    /// A build's save effect in a real fight (left at the default <c>magical</c>, or set false) hits the absorbing creature:
    /// nothing is absorbed.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData(", \"magical\": false")]
    public void Absorb_ABuildsSaveEffect_InAFight_IsNeverAbsorbed(string magical)
    {
        var pyromancer =
            $$"""
            { "name": "Pyromancer", "edition": "2024", "level": 5, "abilities": {"str": 16},
              "attacks": [{ "name": "Claw", "damage": "1d8", "damage_type": "slashing", "properties": ["melee"] }],
              "modifiers": [{ "kind": "save_effect", "name": "Fire Burst", "ability": "dex", "dc": 15, "dice": "6d6", "type": "fire"{{magical}} }] }
            """;
        var fight = Scripted.Begin(Spec([SimKit.Pc(pyromancer, hp: 60, ac: 15, name: "Pyromancer")], [Ogre("Sponge", hp: 500)], Sponge));

        var lines = Turn(fight, fight.Named("Pyromancer"));

        Assert.Contains(lines, l => l.Contains("casts Fire Burst", StringComparison.Ordinal));
        Assert.True(fight.Named("Sponge").Hp < 500);
        Assert.Equal(0, fight.Antimagic!.Absorbed);
    }

    /// <summary>
    /// A spell cast at it alone fails with its slot spent (the seam values the target as if nothing absorbed, so the wizard
    /// casts a levelled spell at it): no damage, 15 temporary HP, the slot gone.
    /// </summary>
    [Fact]
    public void Absorb_ASingleTargetCast_FailsWithItsSlotSpent()
    {
        var fight = Scripted.Begin(Spec([Arch("wizard", 5, name: "Wizard", position: "back")], [Ogre("Sponge", hp: 500)], Sponge));
        fight.SpellFactorOverride = (_, _) => 1;
        var wizard = fight.Named("Wizard");
        var sponge = fight.Named("Sponge");
        var slots = SlotsLeft(fight, wizard);

        var lines = Turn(fight, wizard);

        Assert.Contains(lines, l => l.Contains("Sponge absorbs the spell", StringComparison.Ordinal));
        Assert.Equal(slots - 1, SlotsLeft(fight, wizard));
        Assert.Equal(500, sponge.Hp);
        Assert.Equal(15, sponge.TempHp);
    }

    /// <summary>
    /// Casters value the creature at 0 for a spell at or under its level while its reaction is up, so they upcast past it:
    /// a 2024 level 8 bard alone against it casts at 4th, and nothing is absorbed.
    /// </summary>
    [Fact]
    public void Absorb_CastersUpcastPastIt()
    {
        var fight = Scripted.Begin(Spec([Arch("bard", 8, name: "Bard", position: "back")], [Ogre("Sponge", hp: 500)], Sponge));
        var bard = fight.Named("Bard");
        var sponge = fight.Named("Sponge");

        var lines = Turn(fight, bard);

        Assert.Contains(lines, l => l.Contains("casts", StringComparison.Ordinal) && l.Contains("(4th-level slot", StringComparison.Ordinal));
        Assert.Equal(0, fight.Antimagic!.Absorbed);
        Assert.True(sponge.Hp < 500);
    }

    /// <summary>
    /// An ongoing spell (Spirit Guardians' aura) is absorbed at its first contact while the reaction is up, and then never
    /// affects the creature for the rest of that instance, even with the reaction back; another instance is not.
    /// </summary>
    [Fact]
    public void Absorb_AnOngoingInstance_IsTakenInOnce_ForTheRestOfIt()
    {
        var fight = Scripted.Begin(Spec([Arch("cleric", 8, name: "Cleric")], [Ogre("Sponge", hp: 500)], Sponge));
        var cleric = fight.Named("Cleric");
        var sponge = fight.Named("Sponge");

        Assert.False(fight.OngoingWorks(cleric, 7, sponge, "Spirit Guardians", fromCaster: true, level: 3));
        Assert.Equal(15, sponge.TempHp);
        Assert.Equal(1, fight.Antimagic!.Absorbed);

        sponge.ReactionAvailable = true;
        Assert.False(fight.OngoingWorks(cleric, 7, sponge, "Spirit Guardians", fromCaster: true, level: 3));
        Assert.Equal(1, fight.Antimagic.Absorbed);

        sponge.ReactionAvailable = false;
        Assert.True(fight.OngoingWorks(cleric, 8, sponge, "Spirit Guardians", fromCaster: true, level: 3));
        Assert.True(fight.OngoingWorks(cleric, 9, sponge, "Spirit Guardians", fromCaster: true, level: 4));
    }

    // ------------------------------------------------------------------------------------------------------------------
    // A3.1 ignores_fields.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The owner's own magic ignores every field: its magic weapon keeps its magic in a full field (it is lost without the
    /// trait), and its spells need no check (no die) in a check field.
    /// </summary>
    [Fact]
    public void IgnoresFields_KeepsTheOwnersMagic()
    {
        const string blade =
            """
            { "name": "Knight", "edition": "2024", "level": 5, "abilities": {"str": 18},
              "attacks": [{ "name": "Rune Blade", "count": 2, "damage": "1d8", "damage_type": "slashing", "properties": ["melee", "magical"] }] }
            """;
        var party = new[] { SimKit.Pc(blade, hp: 60, ac: 18, name: "Knight") };
        var ignoring = Scripted.Begin(Spec(party, [Ogre()], """{"fields": [{"kind": "full", "covers": "all"}], "creatures": [{"name": "Knight", "ignores_fields": true}]}"""));
        var plain = Scripted.Begin(Spec(party, [Ogre()], """{"fields": [{"kind": "full", "covers": "all"}]}"""));

        var knight = ignoring.Named("Knight");
        Assert.False(ignoring.AttackLosesMagic(knight, knight.Pc!.Build.Attacks[0], ignoring.Named("Ogre")));
        var other = plain.Named("Knight");
        Assert.True(plain.AttackLosesMagic(other, other.Pc!.Build.Attacks[0], plain.Named("Ogre")));

        var caster = Scripted.Begin(Spec([Arch("wizard", 5, name: "Wizard")], [Ogre()],
            """{"fields": [{"kind": "check", "dc": 30, "covers": "all"}], "creatures": [{"name": "Wizard", "ignores_fields": true}]}"""));
        var wizard = caster.Named("Wizard");
        var targets = new List<Creature> { caster.Named("Ogre") };
        var draw = caster.PeekNextDraw();
        Assert.Equal(1, caster.SpellFactor(wizard, caster.Named("Ogre")));
        Assert.Equal(SpellGate.Resolves, caster.GateSpell(wizard, targets, new SpellCastInfo(3, SpellCastKind.Damage, 0, true, true, -1, null)));
        Assert.Equal(draw, caster.PeekNextDraw());
    }

    /// <summary>Spells aimed at a creature that ignores fields are still gated by the field it stands in: valued at P(pass), checked at its DC.</summary>
    [Fact]
    public void IgnoresFields_SpellsAimedAtIt_AreStillChecked()
    {
        var fight = Scripted.Begin(Spec([Arch("wizard", 5, name: "Wizard", position: "back")], [Ogre("Warden", hp: 500)],
            """{"fields": [{"kind": "check", "dc": 30, "carried_by": "Warden"}], "creatures": [{"name": "Warden", "ignores_fields": true}]}"""));
        var wizard = fight.Named("Wizard");
        var warden = fight.Named("Warden");

        Assert.Equal(0, fight.SpellFactor(wizard, warden)); // Int +4 never reaches DC 30
        Assert.Equal(SpellGate.Fails, fight.GateSpell(wizard, [warden], new SpellCastInfo(1, SpellCastKind.Damage, 0, true, true, -1, null)));
        Assert.Equal(1, fight.Antimagic!.FailedChecks);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // A3.4 the stone rule.
    // ------------------------------------------------------------------------------------------------------------------

    private const string FrontStone =
        """{"fields": [{"name": "Set Stone", "kind": "check", "dc": 15, "object": {"side": "enemies", "position": "front", "ac": 5, "hp": 300}}]}""";

    /// <summary>
    /// A martial's weapon attacks go to a reachable enemy stone whose field covers a caster of its side (the front-line
    /// cleric); with the cleric in the back line (outside that field) they go to the creature.
    /// </summary>
    [Theory]
    [InlineData(null, "Set Stone")]
    [InlineData("back", "Ogre")]
    public void StoneRule_AMartialHitsTheStone_WhileItCoversACaster(string? clericPosition, string target)
    {
        var fight = Scripted.Begin(Spec([Guard("Guard"), Arch("cleric", 8, name: "Cleric", position: clericPosition)], [Ogre(hp: 500)], FrontStone));

        var lines = Turn(fight, fight.Named("Guard"));

        var attacks = lines.Where(l => l.TrimStart().StartsWith("Greatsword (", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, attacks.Count);
        Assert.All(attacks, l => Assert.Contains($" vs {target}:", l, StringComparison.Ordinal));
    }

    /// <summary>A fully covered cleric's fallback Mace goes to the stone too (a caster with no better spell).</summary>
    [Fact]
    public void StoneRule_AFullyCoveredClericsMace_HitsTheStone()
    {
        var fight = Scripted.Begin(Spec([Arch("cleric", 8, name: "Cleric")], [Ogre(hp: 500)],
            """{"fields": [{"name": "Set Stone", "kind": "full", "object": {"side": "enemies", "position": "front", "ac": 5, "hp": 300}}]}"""));

        var lines = Turn(fight, fight.Named("Cleric"));

        Assert.Contains(lines, l => l.TrimStart().StartsWith("Mace (attack) vs Set Stone:", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("vs Ogre:", StringComparison.Ordinal));
    }

    /// <summary>
    /// A caster whose best option is a spell keeps casting: the back-line wizard (outside the field) casts at the Ogre, never
    /// at the stone, while the Guard beside the covered cleric hits the stone.
    /// </summary>
    [Fact]
    public void StoneRule_ACasterWhoseBestOptionIsASpell_KeepsCasting()
    {
        var fight = TraitKit.Begin(Spec([Guard("Guard"), Arch("cleric", 8, name: "Cleric"), Arch("wizard", 5, name: "Wizard", position: "back")], [Ogre(hp: 500)],
                """{"fields": [{"name": "Set Stone", "kind": "check", "dc": 2, "object": {"side": "enemies", "position": "front", "ac": 5, "hp": 300}}]}"""),
            TraitKit.ForAll(ArchetypeTraits.None));

        var lines = Turn(fight, fight.Named("Wizard"));

        Assert.Contains(lines, l => l.Contains("Fire Bolt (", StringComparison.Ordinal) && l.Contains("vs Ogre:", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("Set Stone", StringComparison.Ordinal));
    }

    /// <summary>A carried object is never a target; once its carrier drops it lies in its line and the rule sends attacks at it.</summary>
    [Fact]
    public void StoneRule_ACarriedObject_IsATargetOnlyOnceDropped()
    {
        var fight = Scripted.Begin(Spec([Guard("Guard"), Arch("cleric", 8, name: "Cleric")], [Ogre("Carrier"), Ogre("Brute")],
            """{"fields": [{"name": "Worn Stone", "kind": "check", "dc": 15, "carried_by": "Carrier", "object": {"ac": 17, "hp": 45}}]}"""));
        var guard = fight.Named("Guard");
        Assert.Null(fight.StoneTarget(guard, melee: true));

        fight.ApplyDamage(guard, fight.Named("Carrier"), Scripted.Damage(500), magical: false, silvered: false, adamantine: false, crit: false, halve: false);

        var stone = fight.StoneTarget(guard, melee: true);
        Assert.NotNull(stone);
        Assert.Equal("Worn Stone", stone!.Label);
        Assert.True(stone.Front);
    }

    /// <summary>Among stones covering as many casters, the one with the lowest HP, then entry order; a destroyed one is never picked.</summary>
    [Fact]
    public void StoneRule_TheLowestHp_ThenEntryOrder()
    {
        var fight = Scripted.Begin(Spec([Guard("Guard"), Arch("cleric", 8, name: "Cleric")], [Ogre(hp: 500)],
            """
            {"fields": [{"name": "First Stone", "kind": "check", "dc": 15, "object": {"side": "enemies", "ac": 5, "hp": 40}},
                        {"name": "Second Stone", "kind": "check", "dc": 15, "object": {"side": "enemies", "ac": 5, "hp": 40}}]}
            """));
        var guard = fight.Named("Guard");
        var objects = fight.Antimagic!.Objects;

        Assert.Same(objects[0], fight.StoneTarget(guard, melee: true));

        fight.ApplyDamage(guard, objects[1], Scripted.Damage(10), magical: false, silvered: false, adamantine: false, crit: false, halve: false);
        Assert.Same(objects[1], fight.StoneTarget(guard, melee: true));

        fight.ApplyDamage(guard, objects[1], Scripted.Damage(100), magical: false, silvered: false, adamantine: false, crit: false, halve: false);
        Assert.Same(objects[0], fight.StoneTarget(guard, melee: true));
    }

    /// <summary>
    /// AN3: Hunter's Mark's dice (a spell) add nothing to an object immune to "spells", while the bow's dice still hurt it;
    /// the same object without that immunity takes both.
    /// </summary>
    [Theory]
    [InlineData("""["spells", "poison"]""", false)]
    [InlineData("""["poison"]""", true)]
    public void SpellRider_OnAStoneImmuneToSpells_SparesOnlyTheSpellPart(string immune, bool markAdds)
    {
        var fight = Scripted.Begin(Spec([Arch("ranger", 5, name: "Ranger", position: "back"), Arch("cleric", 8, name: "Cleric")], [Ogre(hp: 500)],
            $$$"""{"fields": [{"name": "Set Stone", "kind": "check", "dc": 1, "object": {"side": "enemies", "position": "front", "ac": 1, "hp": 900, "immune": {{{immune}}}}}]}"""));

        var lines = Turn(fight, fight.Named("Ranger"));

        Assert.Contains(lines, l => l.Contains(" vs Set Stone:", StringComparison.Ordinal) && l.Contains("hit", StringComparison.Ordinal));
        Assert.True(fight.Antimagic!.Objects[0].Hp < 900);
        Assert.Equal(markAdds, lines.Any(l => l.Contains("+ Hunter's Mark", StringComparison.Ordinal)));
        Assert.Equal(!markAdds, lines.Any(l => l.Contains("Hunter's Mark: no damage to Set Stone (immune to spells)", StringComparison.Ordinal)));
    }

    // ------------------------------------------------------------------------------------------------------------------
    // What fields never touch (4.3b scope item 5), and a build's non-spell powers (S44).
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Rage, Reckless Attack, Brutal Strike and the 2024 monk's strikes are not magic: a barbarian, a monk and a fighter
    /// against two Ogres fight the same fights, draw for draw, inside a full field covering everyone as with no field.
    /// </summary>
    [Fact]
    public void Full_RageRecklessAndMonkStrikes_AreUnchanged()
    {
        var party = new[] { Arch("barbarian", 9, name: "Barbarian"), Arch("monk", 8, name: "Monk"), Arch("fighter", 8, name: "Fighter") };
        var enemies = new[] { Ogre("Ogre"), Ogre("Brute") };
        for (ulong seed = 1; seed <= 20; seed++)
        {
            var plain = new Fight(SimulationPreparation.Prepare(Spec(party, enemies, null)).Setup);
            var full = new Fight(SimulationPreparation.Prepare(Spec(party, enemies, """{"fields": [{"kind": "full", "covers": "all"}]}""")).Setup);

            Assert.Equal(plain.Run(seed), full.Run(seed));
            Assert.Equal(plain.Creatures.Select(c => (c.DealtRaw, c.TakenRaw, c.Hp)), full.Creatures.Select(c => (c.DealtRaw, c.TakenRaw, c.Hp)));
        }
    }

    /// <summary>A fully covered bard still gives Bardic Inspiration (not a spell).</summary>
    [Fact]
    public void Full_BardicInspiration_IsStillGiven()
    {
        var fight = Scripted.Begin(Spec([Arch("bard", 8, name: "Bard"), Guard("Guard")], [Ogre(hp: 500)], """{"fields": [{"kind": "full", "covers": "all"}]}"""));

        var lines = Turn(fight, fight.Named("Bard"));

        Assert.Contains(lines, l => l.Contains("Bardic Inspiration (Bonus Action) to Guard", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("casts", StringComparison.Ordinal));
    }

    /// <summary>Aura of Protection (not a spell) adds the paladin's Charisma modifier to a covered ally's saves in a full field, as with no field.</summary>
    [Fact]
    public void Full_AuraOfProtection_IsUnchanged()
    {
        var party = new[] { Arch("paladin", 8, name: "Paladin"), Guard("Guard") };
        var plain = Scripted.Begin(Spec(party, [Ogre()], null));
        var full = Scripted.Begin(Spec(party, [Ogre()], """{"fields": [{"kind": "full", "covers": "all"}]}"""));

        var bonus = plain.AllySaveBonus(plain.Named("Guard"));
        Assert.True(bonus > 0);
        Assert.Equal(bonus, full.AllySaveBonus(full.Named("Guard")));
    }

    private static string Pyromancer(string magical) =>
        $$"""
        { "name": "Pyromancer", "edition": "2024", "level": 5, "abilities": {"str": 16},
          "attacks": [{ "name": "Claw", "count": 2, "damage": "1d8", "damage_type": "slashing", "properties": ["melee"] }],
          "modifiers": [{ "kind": "save_effect", "name": "Fire Burst", "ability": "dex", "dc": 15, "dice": "6d6", "type": "fire", "resource": {"uses": 1, "per": "long_rest"}{{magical}} }] }
        """;

    /// <summary>
    /// S44: a fully covered build with a save effect set to <c>"magical": false</c> and an attack without <c>spell</c> uses
    /// both, with the same numbers as with no field, fight for fight.
    /// </summary>
    [Fact]
    public void Full_ABuildsNonMagicalSaveEffectAndAttack_WorkAsWithNoField()
    {
        var party = new[] { SimKit.Pc(Pyromancer(", \"magical\": false"), hp: 60, ac: 15, name: "Pyromancer") };
        var enemies = new[] { Ogre("Ogre"), Ogre("Brute") };
        var used = 0;
        for (ulong seed = 1; seed <= 20; seed++)
        {
            var plain = new Fight(SimulationPreparation.Prepare(Spec(party, enemies, null)).Setup);
            var full = new Fight(SimulationPreparation.Prepare(Spec(party, enemies, """{"fields": [{"kind": "full", "covers": "all"}]}""")).Setup);
            var log = new CombatLog(1_000_000);

            Assert.Equal(plain.Run(seed), full.Run(seed, log));
            Assert.Equal(plain.Creatures.Select(c => (c.DealtRaw, c.TakenRaw, c.Hp)), full.Creatures.Select(c => (c.DealtRaw, c.TakenRaw, c.Hp)));
            var text = log.Finish(string.Empty);
            used += text.Contains("casts Fire Burst", StringComparison.Ordinal) && text.Contains("Claw (", StringComparison.Ordinal) ? 1 : 0;
        }

        Assert.True(used > 0);
    }

    /// <summary>
    /// S44: the same entry with the save effect left at the default <c>magical</c> does not use it inside the full field (its
    /// attack goes on), and the A1.7 note prints once.
    /// </summary>
    [Fact]
    public void Full_ABuildsDefaultMagicalSaveEffect_IsNotUsed_AndTheNotePrintsOnce()
    {
        var party = new[] { SimKit.Pc(Pyromancer(string.Empty), hp: 60, ac: 15, name: "Pyromancer") };
        var enemies = new[] { Ogre("Ogre"), Ogre("Brute") };
        const string full = """{"fields": [{"kind": "full", "covers": "all"}]}""";
        for (ulong seed = 1; seed <= 10; seed++)
        {
            var fight = new Fight(SimulationPreparation.Prepare(Spec(party, enemies, full)).Setup);
            var log = new CombatLog(1_000_000);
            fight.Run(seed, log);
            var text = log.Finish(string.Empty);

            Assert.DoesNotContain("Fire Burst", text, StringComparison.Ordinal);
            Assert.Contains("Claw (", text, StringComparison.Ordinal);
        }

        var report = Simulator.Run(Spec(party, enemies, full, iterations: 50), 1);
        Assert.Single(report.RunNotes, n => n == "Pyromancer's \"Fire Burst\" counts as a spell in fields; give it \"magical\": false if it is not a spell.");
    }
}
