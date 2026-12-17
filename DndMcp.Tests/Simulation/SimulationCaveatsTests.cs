using DndMcp.Domain.Simulation;
using DndMcp.Tests.Srd.Combatants;
using Xunit;

namespace DndMcp.Tests.Simulation;

/// <summary>
/// Contract Stage 1, 1.3: the report's caveats (<see cref="SimulationReport.Caveats"/>), each from a fixed trigger. Lane D
/// measured where the simulator is off (casters stopped at 3rd-level spells; wizards, sorcerers and druids had only cantrips
/// before 5; hordes come out too deadly; the level 10 party cannot hurt an Iron Golem; the wizard's fire against a red
/// dragon), and those warnings sat in a member's assumptions near the end of the result, where no model read them. The
/// fights inside the range the simulator is believable in (P01: four level 5 characters against two owlbears) must carry
/// none, or the caveats become noise a model learns to skip. Stage 2 (WIRE X4) gave the casters their slot spells: the two
/// caster triggers are gone, and a caster's slot spells count as its options, so a wizard with Magic Missile is no longer
/// "only Acid Splash" against a fire-immune enemy.
/// </summary>
public sealed class SimulationCaveatsTests
{
    private const ulong Seed = 7;

    private static SimulationCombatant Archetype(string name, int level, string edition = "2024", int? count = null) =>
        new(new CombatantSpec { Archetype = name, Level = level, Edition = edition, Count = count });

    private static SimulationCombatant Srd(string edition, string slug, int? count = null) =>
        SimKit.Monster(CorrectedSrd.Shipped.StatBlock(edition, slug), count: count);

    private static IReadOnlyList<SimulationCombatant> MixedParty(int level, string edition = "2024") =>
        [Archetype("fighter", level, edition), Archetype("wizard", level, edition), Archetype("cleric", level, edition), Archetype("rogue", level, edition)];

    private static IReadOnlyList<string> Caveats(IReadOnlyList<SimulationCombatant> party, IReadOnlyList<SimulationCombatant> enemies, int iterations = 200) =>
        Simulator.Run(SimKit.Spec(party, enemies, iterations: iterations), Seed).Caveats;

    [Fact]
    public void IronGolemAtLevel10_NamesWhoCannotHurtIt()
    {
        // main/golem.jsonl: at level 10 the fighter and rogue deal 0 damage (nonmagical weapons). The wizard's Fire Bolt and
        // Fireball do nothing to it either, where the stat block says fire heals it (simulated since Stage 3: the golem's
        // absorption is no longer a skipped feature, so it has no caveat line), but its slot spells (Magic Missile, Cone of
        // Cold) do, so it has more than one option and no line (WIRE X4).
        var caveats = Caveats(MixedParty(10), [Srd("2014", "iron-golem")]);

        Assert.Equal(
            [
                "Caveat: Fighter, Rogue: no damage to Iron Golem (immune to nonmagical weapons; archetypes get a +1 weapon at level 11, or set magic_weapons to \"+1\").",
            ],
            caveats);
    }

    [Fact]
    public void IronGolemAtLevel11_TheMagicWeaponsHurtIt_TheRoguesOffhandStillDoesNot()
    {
        // From 11 an archetype's one weapon is +1: the fighter's greatsword hurts the golem, and of the rogue's two only
        // the +1 shortsword does (its Nick scimitar stays mundane), which the one-option caveat says.
        var caveats = Caveats(MixedParty(11), [Srd("2014", "iron-golem")]);

        Assert.Equal(
            [
                "Caveat: Rogue: only +1 Shortsword hurts Iron Golem (immune to nonmagical weapons).",
            ],
            caveats);
    }

    [Theory]
    [InlineData("2024")]
    [InlineData("2014")]
    public void P01_FourLevelFiveCharactersAgainstTwoOwlbears_CarryNone(string edition)
    {
        Assert.Empty(Caveats([Archetype("fighter", 5, edition), Archetype("cleric", 5, edition), Archetype("wizard", 5, edition), Archetype("rogue", 5, edition)],
            [Srd(edition, "owlbear", count: 2)]));
    }

    [Fact]
    public void LaneD_YoungRedDragonAtLevel8_TheWizardsSlotSpellsHurtIt_SoNoLine()
    {
        // D04: the wizard dealt 11.3 a fight to a Young Red Dragon with Fire Bolt and Fireball alone. With its slot spells
        // (Magic Missile, Ice Storm and the rest) it has several options that hurt it, and its plan picks them (WIRE X4).
        Assert.Empty(
            Caveats([Archetype("fighter", 8), Archetype("cleric", 8), Archetype("rogue", 8), Archetype("wizard", 8)], [Srd("2024", "young-red-dragon")]));
    }

    [Fact]
    public void LaneD_TwelveGoblinWarriorsAtLevel3_NamesTheHorde()
    {
        // L3-Low-swarm: a Low fight that defeats the party 52% of the time (D02, D05). The cantrip-only line is gone: the
        // wizard casts its 1st- and 2nd-level slot spells (WIRE X4).
        Assert.Equal(
            [
                "Caveat: 12 enemies against 4 party members: many-enemy fights come out harsher than the 2024 budget suggests.",
            ],
            Caveats([Archetype("fighter", 3), Archetype("cleric", 3), Archetype("rogue", 3), Archetype("wizard", 3)], [Srd("2024", "goblin-warrior", count: 12)]));
    }

    [Fact]
    public void LaneD_Level15Party_NoLongerSaysCastersStopAtThirdLevelSpells()
    {
        // D01: tiers 3-4 came out far too harsh (L15 Moderate: 20% defeat even for the best mixes) while casters stopped at
        // 3rd-level spells. They now cast up to 8th (WIRE X4), so only the 2024 Frost Giant's slowing Ice Spear, which the
        // simulator skips (Stage 2 item 2.7), is said.
        Assert.Equal(
            [
                "Caveat: Frost Giant (slowing): a feature the simulator skips, so this enemy fights weaker than written.",
            ],
            Caveats(MixedParty(15), [Srd("2024", "frost-giant", count: 2)], iterations: 50));
    }

    [Theory]
    // Stage 2 X4: casters cast their slot spells (upcast when it pays), so the two caster triggers of 0.7.1 ("casters stop
    // at 3rd-level spells", "cantrips only before level 5") are gone, at every level they used to fire at.
    [InlineData("wizard", 9)]
    [InlineData("bard", 9)]
    [InlineData("druid", 9)]
    [InlineData("sorcerer", 9)]
    [InlineData("warlock", 9)]
    [InlineData("paladin", 13)]
    [InlineData("ranger", 13)]
    [InlineData("wizard", 4)]
    [InlineData("sorcerer", 1)]
    [InlineData("druid", 4)]
    public void TheRemovedCasterTriggers_AreNotSaid(string archetype, int level)
    {
        var caveats = Caveats([Archetype(archetype, level)], [Srd("2024", "goblin-warrior")], iterations: 20);

        Assert.DoesNotContain(caveats, c => c.Contains("casters stop at 3rd-level spells", StringComparison.Ordinal)
            || c.Contains("deal damage only with cantrips", StringComparison.Ordinal));
    }

    [Theory]
    // 2 or more enemies per party member, counting copies on both sides (lane CAL C6: every calibration cell with exactly
    // 2 per member came out at least a band harsher than its XP label; it was "more than 2" before).
    [InlineData(7, 4, false)]
    [InlineData(8, 4, true)]
    [InlineData(9, 4, true)]
    [InlineData(1, 1, false)]
    [InlineData(2, 1, true)]
    public void ManyEnemiesPerPartyMember_IsNamed(int enemies, int members, bool caveat)
    {
        var caveats = Caveats([Archetype("fighter", 5, count: members)], [Srd("2024", "goblin-warrior", count: enemies)], iterations: 20);

        Assert.Equal(caveat, caveats.Contains(
            $"Caveat: {enemies} enemies against {members} party member{(members == 1 ? string.Empty : "s")}: many-enemy fights come out harsher than the 2024 budget suggests."));
    }

    [Fact]
    public void ManyEnemiesInA2014Fight_NamesThe2014Thresholds()
    {
        // Check S-C6 (Caveat_2014horde): a 2014 fight has no "2024 budget"; its yardstick is the DMG's XP thresholds.
        var caveats = Caveats([Archetype("fighter", 5, "2014", count: 2)], [Srd("2014", "goblin", count: 5)], iterations: 20);

        Assert.Contains("Caveat: 5 enemies against 2 party members: many-enemy fights come out harsher than the 2014 XP thresholds suggest.", caveats);
    }

    [Fact]
    public void MoreThanThreeTriggers_KeepsTheThreeThatMatterMost()
    {
        // No damage, a Dud who deals about 0 damage, a behir's skipped swallow and a horde all trigger: the member who
        // cannot hurt an enemy changes who can win at all, so it comes first, and the horde (the most general) gives way.
        // (The wizard's Magic Missile hurts the golem, so the one-option line of 0.7.1 is gone; WIRE X4.)
        var dud = SimKit.Pc("""
            { "name": "Dud", "level": 3,
              "attacks": [{ "name": "Poke", "damage": "1", "damage_type": "piercing", "to_hit": {"total": -10}, "properties": ["melee", "magical"] }] }
            """, hp: 400, ac: 25, name: "Dud");
        var caveats = Caveats([Archetype("fighter", 3, "2014"), dud],
            [Srd("2014", "iron-golem"), Srd("2014", "behir"), Srd("2014", "goblin", count: 4)], iterations: 20);

        Assert.Equal(SimulationCaveats.Max, caveats.Count);
        Assert.Equal(
            [
                "Caveat: Fighter: no damage to Iron Golem (immune to nonmagical weapons; archetypes get a +1 weapon at level 11, or set magic_weapons to \"+1\").",
                "Caveat: Dud deals about 0 damage a fight, so the party fights as if without it.",
                "Caveat: Behir (swallow): a feature the simulator skips, so this enemy fights weaker than written.",
            ],
            caveats);
    }

    [Fact]
    public void ABuildWithANonmagicalWeapon_IsToldToMarkAMagicWeapon()
    {
        var sword = SimKit.Pc("""
            { "name": "Knight", "level": 10, "abilities": {"str": 18},
              "attacks": [{ "name": "Longsword", "damage": "1d8", "damage_type": "slashing", "properties": ["melee"] }] }
            """, hp: 80, ac: 18, name: "Knight");

        Assert.Equal(["Caveat: Knight: no damage to Iron Golem (immune to nonmagical weapons; give a magic weapon's attack the \"magical\" property)."],
            Caveats([sword], [Srd("2014", "iron-golem")], iterations: 20));
    }

    [Fact]
    public void AnSrdMonsterInTheParty_IsNotToldToMarkAMagicWeapon()
    {
        // Review sim.5: a monster entry takes no attack properties, so the hint a build gets would send the model nowhere.
        Assert.Equal(["Caveat: Ogre: no damage to Iron Golem (immune to nonmagical weapons)."],
            Caveats([Srd("2014", "ogre", count: 2)], [Srd("2014", "iron-golem")], iterations: 20));
    }

    [Fact]
    public void OneOptionAgainstSeveralEnemies_NamesTheMemberOnce()
    {
        // Review ux.8 (P09): "Wizard: only Acid Splash hurts Ancient Red Dragon (…); Wizard: only Acid Splash hurts Fire Giant
        // (…)" spent the caveat's width on one fact. Since WIRE X4 a wizard's slot spells are options too, so a build with
        // one fire attack and one acid attack stands in for the cantrip-only wizard of 0.7.1.
        // The 2024 Fire Giant's Disadvantage riders are a gap the simulator skips (Stage 2 item 2.7), said once after.
        var pyro = SimKit.Pc("""
            { "name": "Pyro", "level": 8, "abilities": {"int": 18},
              "attacks": [{ "name": "Fire Bolt", "damage": "2d10", "damage_type": "fire", "properties": ["ranged", "magical"] },
                          { "name": "Acid Splash", "damage": "2d6", "damage_type": "acid", "properties": ["ranged", "magical"] }] }
            """, hp: 50, ac: 12, name: "Pyro");
        Assert.Equal(
            [
                "Caveat: Pyro: only Acid Splash hurts Young Red Dragon, Fire Giant (immune to fire).",
                "Caveat: Fire Giant (Disadvantage riders): a feature the simulator skips, so this enemy fights weaker than written.",
            ],
            Caveats([Archetype("fighter", 8), pyro], [Srd("2024", "young-red-dragon"), Srd("2024", "fire-giant")], iterations: 20));
    }

    [Fact]
    public void AMemberWhoDealsAbout0Damage_IsNamedWithWhatThatMeans()
    {
        // Nothing is immune here; the attack just never lands (only a natural 20 hits, for 1). Over fights of several rounds
        // the party fights as if without it, and the headline would not say so.
        var dud = SimKit.Pc("""
            { "name": "Dud", "level": 5,
              "attacks": [{ "name": "Poke", "damage": "1", "damage_type": "piercing", "to_hit": {"total": -10}, "properties": ["melee"] }] }
            """, hp: 40, ac: 15, name: "Dud");

        var caveats = Caveats([Archetype("fighter", 5), dud], [Srd("2024", "ogre", count: 2)], iterations: 300);

        Assert.Equal(["Caveat: Dud deals about 0 damage a fight, so the party fights as if without it."], caveats);
    }

    [Fact]
    public void AMemberIdleInARoutUnderTwoRounds_IsNotFlagged()
    {
        // Review tests.4: a back-line wizard beside four level 11 fighters against one goblin rarely gets a turn before the
        // goblin falls, so it deals about 0 damage for that reason alone. Without it the party would not fight any
        // differently, and a false line there would also take one of the 3 caveat places from a real one.
        var party = new List<SimulationCombatant>(Enumerable.Range(0, 4).Select(_ => Archetype("fighter", 11)))
        {
            // No 1st-level slot left (WIRE X5), so Fire Bolt only, as the 0.7.1 wizard: Magic Missile never misses.
            new(new CombatantSpec { Archetype = "wizard", Level = 1, Edition = "2024", Position = "back", UsesLeft = new Dictionary<string, int> { ["slot:1"] = 0 } }),
        };
        var report = Simulator.Run(SimKit.Spec(party, [Srd("2024", "goblin-warrior")], iterations: 300), Seed);

        // The fixture is the case the guard is for: a short rout with a member dealing about 0 damage.
        Assert.True(report.Rounds.Mean.Mean < 2, $"mean rounds {report.Rounds.Mean.Mean}");
        Assert.True(report.Combatants.Single(c => c.Name == "Wizard").DamageDealt.Mean < 0.5,
            $"wizard damage {report.Combatants.Single(c => c.Name == "Wizard").DamageDealt.Mean}");
        Assert.DoesNotContain(report.Caveats, c => c.Contains("about 0 damage", StringComparison.Ordinal));
    }

    [Fact]
    public void Report_DiesOrIsLeftDying_IsTheUnionOfTheTwo()
    {
        // Stage 1, 1.4: the headline's lead figure counts each fight once, whether it ended with a death, a member dying, or both.
        var report = Simulator.Run(SimKit.Spec([Archetype("fighter", 3), Archetype("wizard", 3)], [Srd("2024", "ogre", count: 2)], iterations: 2_000), Seed);

        Assert.InRange(report.AnyPartyDeadOrDying.Count, Math.Max(report.AnyPartyDeath.Count, report.AnyPartyDying.Count), report.AnyPartyDeath.Count + report.AnyPartyDying.Count);
        Assert.True(report.AnyPartyDeath.Count > 0 && report.AnyPartyDying.Count > 0, "the fixture should have both deaths and members left dying");
        Assert.Equal(report.Iterations, report.AnyPartyDeadOrDying.Total);
    }

    [Fact]
    public void MajorGaps_NameTwoMonstersWithAFeatureEach_ThenHowManyMore()
    {
        // Stage 2 item 2.7: one line for every enemy with a feature the simulator skips, each named with its first gap
        // (SimulationGaps' order), at most two, so the line stays short however many kinds of monster the fight has. (Lane
        // POLISH P7: the 2014 behir's skipped swallow replaces the purple worm's, which is simulated and no longer a gap.)
        // Three fighters, so the four enemies stay under lane CAL's many-enemies threshold (2 per member).
        var caveats = Caveats([Archetype("fighter", 11), Archetype("fighter", 11), Archetype("fighter", 11)],
            [Srd("2014", "behir"), Srd("2014", "iron-golem"), Srd("2014", "medusa"), Srd("2024", "ettin")], iterations: 5);

        Assert.Equal(
            ["Caveat: Behir (swallow), Medusa (petrification) and 1 more: features the simulator skips, so these enemies fight weaker than written."],
            caveats);
    }

    [Fact]
    public void MajorGaps_TwoMonsters_AreBothNamed_AndAMonsterWithoutOneIsNot()
    {
        var caveats = Caveats([Archetype("fighter", 11), Archetype("fighter", 11)],
            [Srd("2024", "ogre"), Srd("2014", "medusa"), Srd("2024", "goblin-boss")], iterations: 5);

        Assert.Equal(
            ["Caveat: Medusa (petrification), Goblin Boss (Redirect Attack reaction): features the simulator skips, so these enemies fight weaker than written."],
            caveats);
    }

    [Fact]
    public void MajorGaps_AreReadFromTheEnemiesOnly()
    {
        // A party-side monster's gap makes it weaker on the party's side; the line is about the enemies the party faces.
        Assert.DoesNotContain(Caveats([Srd("2014", "medusa")], [Srd("2024", "ogre")], iterations: 5), c => c.Contains("Medusa", StringComparison.Ordinal));
    }

    private static SimulationReport Solo(IReadOnlyList<SimulationCombatant> party, SimulationCombatant monster, int iterations = 1_000) =>
        Simulator.Run(SimKit.Spec(party, [monster], iterations: iterations), Seed);

    [Fact]
    public void SoloNote_EttinAgainstALevel3Party_IsOn()
    {
        // Lane D: one CR 4 Ettin is High by the 2024 budget for four level 3 characters (1,100 XP against 600/900/1,600),
        // but the party's four turns a round to its one leave it under 2% defeats here: Low, two bands easier.
        var report = Solo(MixedParty(3), Srd("2024", "ettin"));

        Assert.True(report.PartyDefeated.Estimate < 0.02, $"defeat {report.PartyDefeated.Estimate:P2}");
        Assert.Equal([SimulationCaveats.SoloNote], report.RunNotes);
        Assert.DoesNotContain(report.Caveats, c => c.Contains("XP label", StringComparison.Ordinal));
    }

    [Fact]
    public void SoloNote_YoungRedDragonAgainstALevel8Party_IsOn()
    {
        // Lane D's 61% win: Moderate by the budget (5,900 XP against Moderate 6,800 for four level 8 characters). It was High
        // here (15-40% defeat) before Stage 2's rogue traits, and Moderate (2-15%) with Uncanny Dodge and Evasion (MARTIAL).
        // With the casters' slot spells (WIRE: the cleric's Spirit Guardians, the wizard's 4th-level spells) it comes out Low,
        // under 2% defeats, one band easier than its label, so the note is on.
        var dragon = CorrectedSrd.Shipped.StatBlock("2024", "young-red-dragon");
        var report = Solo([Archetype("fighter", 8), Archetype("cleric", 8), Archetype("rogue", 8), Archetype("wizard", 8)], Srd("2024", "young-red-dragon"));

        Assert.Equal(1, SimulationCaveats.LabelBand(dragon, [8, 8, 8, 8], is2024: true));
        Assert.InRange(report.PartyDefeated.Estimate, 0.0, 0.02);
        Assert.Equal([SimulationCaveats.SoloNote], report.RunNotes);
    }

    /// <summary>
    /// Lane POLISH P6 (check RE2): the Ettin fight that gives the note (above) gives none when the Ettin starts below its
    /// stat block's hit points, by a lower <c>hp</c> or a lower <c>current_hp</c>, or when the fight is resumed from a live
    /// one: such a fight is easier because of the monster's state, not the turn count the note blames.
    /// </summary>
    [Fact]
    public void SoloNote_IsOff_ForAMonsterBelowItsHitPoints_OrAResumedFight()
    {
        var ettin = CorrectedSrd.Shipped.StatBlock("2024", "ettin");
        var lower = Solo(MixedParty(3), SimKit.Monster(ettin, hp: ettin.HitPoints / 2));
        var hurt = Solo(MixedParty(3), new SimulationCombatant(new CombatantSpec { Monster = ettin.Name, CurrentHp = ettin.HitPoints / 2 }, ettin));
        var resumed = Simulator.Run(new SimulationSpec
        {
            Party = MixedParty(3), Enemies = [SimKit.Monster(ettin)], Iterations = 1_000, Resume = new FightResume([0, 1, 2, 3, 4], 0, 2),
        }, Seed);

        Assert.All(new[] { lower, hurt, resumed }, r => Assert.True(r.PartyDefeated.Estimate < 0.02, $"defeat {r.PartyDefeated.Estimate:P2}"));
        Assert.Empty(lower.RunNotes);
        Assert.Empty(hurt.RunNotes);
        Assert.Empty(resumed.RunNotes);
    }

    [Fact]
    public void SoloNote_AMonsterWithLegendaryActions_IsLeftOut()
    {
        // The 2024 Unicorn is High by the budget for four level 4 characters (1,800 XP against 1,000/1,500/2,000) and comes
        // out Moderate here (a few percent of defeats), easier than its label, but it has legendary actions: the SRD's answer
        // to the action economy the note is about.
        var unicorn = CorrectedSrd.Shipped.StatBlock("2024", "unicorn");
        var report = Solo(MixedParty(4), SimKit.Monster(unicorn));

        Assert.Equal(2, SimulationCaveats.LabelBand(unicorn, [4, 4, 4, 4], is2024: true));
        Assert.InRange(report.PartyDefeated.Estimate, 0.0, 0.15);
        Assert.NotNull(unicorn.Legendary);
        Assert.Empty(report.RunNotes);
    }

    [Fact]
    public void SoloNote_In2014_ReadsThe2014Label()
    {
        // One 2014 Owlbear (700 XP) against four 2014 level 3 characters is Medium by the DMG (thresholds 300/600/900/1,600,
        // multiplier × 1), so Moderate, and the note fires only if the run comes out Low (under 2% defeats).
        var owlbear = CorrectedSrd.Shipped.StatBlock("2014", "owlbear");
        Assert.Equal(1, SimulationCaveats.LabelBand(owlbear, [3, 3, 3, 3], is2024: false));

        var report = Solo(MixedParty(3, "2014"), Srd("2014", "owlbear"));

        Assert.Equal("2014", report.Edition);
        Assert.Equal(report.PartyDefeated.Estimate < 0.02, report.RunNotes.Contains(SimulationCaveats.SoloNote));
        Assert.Equal([SimulationCaveats.SoloNote], report.RunNotes);
    }

    [Theory]
    // 2014: the DMG's multiplier moves with party size even for one monster (× 1.5 under three characters, × 0.5 over
    // five), so two level 3 characters face the Owlbear at Deadly (1,050 adjusted) and six at Trivial (350); 2024 has no
    // multiplier (two characters: High).
    [InlineData("2014", new[] { 3, 3, 3, 3 }, false, 1)]
    [InlineData("2014", new[] { 3, 3 }, false, 3)]
    [InlineData("2014", new[] { 3, 3 }, true, 2)]
    [InlineData("2014", new[] { 3, 3, 3, 3, 3, 3 }, false, 0)]
    [InlineData("2024", new[] { 3, 3, 3, 3 }, true, 1)]
    public void SoloNote_LabelBand_IsTheFightsEditionsLabel(string edition, int[] levels, bool is2024, int band)
    {
        Assert.Equal(band, SimulationCaveats.LabelBand(CorrectedSrd.Shipped.StatBlock(edition, "owlbear"), levels, is2024));
    }

    [Fact]
    public void SoloNote_IsOff_WhenTheLabelIsAlreadyLow_TwoMonsters_OneMember_OrALevelOutside3To8()
    {
        // One level 5 fighter against a 2014 Ogre: Moderate by the DMG (× 1.5 for one character) and won easily, but one
        // member against one monster trades turn for turn, so the note's reason would be untrue.
        var alone = Solo([Archetype("fighter", 5, "2014")], Srd("2014", "ogre"), iterations: 200);
        Assert.True(alone.PartyDefeated.Estimate < 0.15, $"defeat {alone.PartyDefeated.Estimate:P2}");
        Assert.Equal(1, SimulationCaveats.LabelBand(CorrectedSrd.Shipped.StatBlock("2014", "ogre"), [5], is2024: false));
        Assert.Empty(alone.RunNotes);

        // An Ogre is Low for four level 3 characters (450 XP within 600): a Low result is not easier than that.
        Assert.Empty(Solo(MixedParty(3), Srd("2024", "ogre"), iterations: 200).RunNotes);

        // Two Ettins are not one monster; a level 9 member is outside the range lane D measured.
        Assert.Empty(Simulator.Run(SimKit.Spec(MixedParty(5), [Srd("2024", "ettin", count: 2)], iterations: 200), Seed).RunNotes);
        Assert.Empty(Solo([Archetype("fighter", 9), Archetype("cleric", 3), Archetype("rogue", 3), Archetype("wizard", 3)], Srd("2024", "ettin"), iterations: 200).RunNotes);
    }
}
