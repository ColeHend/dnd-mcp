using DndMcp.Domain.Simulation;
using DndMcp.Tests.Srd.Combatants;
using Xunit;

namespace DndMcp.Tests.Simulation;

/// <summary>
/// Contract Stage 1, 1.3: the report's caveats (<see cref="SimulationReport.Caveats"/>), each from a fixed trigger. Lane D
/// measured where the simulator is off (casters stop at 3rd-level spells; wizards, sorcerers and druids have only cantrips
/// before 5; hordes come out too deadly; the level 10 party cannot hurt an Iron Golem; the wizard's fire against a red
/// dragon), and those warnings sat in a member's assumptions near the end of the result, where no model read them. The
/// fights inside the range the simulator is believable in (P01: four level 5 characters against two owlbears) must carry
/// none, or the caveats become noise a model learns to skip.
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
    public void IronGolemAtLevel10_NamesWhoCannotHurtIt_TheWizardsOneOption_AndTheCasterGap()
    {
        // main/golem.jsonl: at level 10 the fighter and rogue deal 0 damage (nonmagical weapons) and the party wins 12%;
        // at 11 their +1 weapons arrive and it wins 100%. The wizard's Fire Bolt and Fireball do nothing to it either.
        var caveats = Caveats(MixedParty(10), [Srd("2014", "iron-golem")]);

        Assert.Equal(
            [
                "Caveat: Fighter, Rogue: no damage to Iron Golem (immune to nonmagical weapons; archetypes get a +1 weapon at level 11).",
                "Caveat: Wizard: only Acid Splash hurts Iron Golem (immune to fire).",
                "Caveat: casters stop at 3rd-level spells and never upcast (Wizard, Cleric): treat the win rate as a floor.",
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
                "Caveat: Wizard: only Acid Splash hurts Iron Golem (immune to fire); Rogue: only +1 Shortsword hurts Iron Golem (immune to nonmagical weapons).",
                "Caveat: casters stop at 3rd-level spells and never upcast (Wizard, Cleric): treat the win rate as a floor.",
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
    public void LaneD_YoungRedDragonAtLevel8_NamesTheWizardsFire()
    {
        // D04: the wizard dealt 11.3 a fight to a Young Red Dragon; a sorcerer instead moved the win rate 61.6% → 86.4%.
        Assert.Equal(["Caveat: Wizard: only Acid Splash hurts Young Red Dragon (immune to fire)."],
            Caveats([Archetype("fighter", 8), Archetype("cleric", 8), Archetype("rogue", 8), Archetype("wizard", 8)], [Srd("2024", "young-red-dragon")]));
    }

    [Fact]
    public void LaneD_TwelveGoblinWarriorsAtLevel3_NamesTheCantripCasterAndTheHorde()
    {
        // L3-Low-swarm: a Low fight that defeats the party 52% of the time (D02, D05).
        Assert.Equal(
            [
                "Caveat: wizards, sorcerers and druids deal damage only with cantrips before level 5 (Wizard): treat the win rate as a floor.",
                "Caveat: 12 enemies against 4 party members: many-enemy fights come out harsher than the 2024 budget suggests.",
            ],
            Caveats([Archetype("fighter", 3), Archetype("cleric", 3), Archetype("rogue", 3), Archetype("wizard", 3)], [Srd("2024", "goblin-warrior", count: 12)]));
    }

    [Fact]
    public void LaneD_Level15Party_SaysCastersStopAtThirdLevelSpells()
    {
        // D01: tiers 3-4 come out far too harsh (L15 Moderate: 20% defeat even for the best mixes).
        Assert.Equal(["Caveat: casters stop at 3rd-level spells and never upcast (Wizard, Cleric): treat the win rate as a floor."],
            Caveats(MixedParty(15), [Srd("2024", "frost-giant", count: 2)], iterations: 50));
    }

    [Theory]
    // Full casters and the warlock from 9 (their 5th-level spells; the plan's "above level 8"), half casters from 13
    // (their first 4th-level spells), martial classes never.
    [InlineData("wizard", 8, false)]
    [InlineData("wizard", 9, true)]
    [InlineData("bard", 9, true)]
    [InlineData("druid", 9, true)]
    [InlineData("sorcerer", 9, true)]
    [InlineData("warlock", 8, false)]
    [InlineData("warlock", 9, true)]
    [InlineData("paladin", 12, false)]
    [InlineData("paladin", 13, true)]
    [InlineData("ranger", 13, true)]
    [InlineData("fighter", 20, false)]
    [InlineData("monk", 20, false)]
    public void CasterAboveItsSpellRange_IsNamed(string archetype, int level, bool caveat)
    {
        var caveats = Caveats([Archetype(archetype, level)], [Srd("2024", "ogre")], iterations: 20);

        Assert.Equal(caveat, caveats.Any(c => c.StartsWith("Caveat: casters stop at 3rd-level spells", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("wizard", 4, true)]
    [InlineData("sorcerer", 1, true)]
    [InlineData("druid", 4, true)]
    [InlineData("wizard", 5, false)]
    [InlineData("cleric", 3, false)] // Spiritual Weapon from 3
    [InlineData("bard", 3, false)] // Shatter from 3
    public void CantripOnlyCasterBelowLevel5_IsNamed(string archetype, int level, bool caveat)
    {
        var caveats = Caveats([Archetype(archetype, level)], [Srd("2024", "goblin-warrior")], iterations: 20);

        Assert.Equal(caveat, caveats.Any(c => c.StartsWith("Caveat: wizards, sorcerers and druids deal damage only with cantrips", StringComparison.Ordinal)));
    }

    [Theory]
    // More than 2 enemies per party member, counting copies on both sides.
    [InlineData(8, 4, false)]
    [InlineData(9, 4, true)]
    [InlineData(3, 1, true)]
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
        // No damage, one option, cantrip-only and a horde all trigger: the member who cannot hurt an enemy changes who can
        // win at all, so it comes first, and the horde (the most general) gives way.
        var caveats = Caveats([Archetype("fighter", 3, "2014"), Archetype("wizard", 3, "2014")],
            [Srd("2014", "iron-golem"), Srd("2014", "goblin", count: 4)], iterations: 20);

        Assert.Equal(SimulationCaveats.Max, caveats.Count);
        Assert.Equal(
            [
                "Caveat: Fighter: no damage to Iron Golem (immune to nonmagical weapons; archetypes get a +1 weapon at level 11).",
                "Caveat: Wizard: only Acid Splash hurts Iron Golem (immune to fire).",
                "Caveat: wizards, sorcerers and druids deal damage only with cantrips before level 5 (Wizard): treat the win rate as a floor.",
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
        // (…)" spent the caveat's width on one fact.
        Assert.Equal(["Caveat: Wizard: only Acid Splash hurts Young Red Dragon, Fire Giant (immune to fire)."],
            Caveats([Archetype("fighter", 8), Archetype("wizard", 8)], [Srd("2024", "young-red-dragon"), Srd("2024", "fire-giant")], iterations: 20));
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
            new(new CombatantSpec { Archetype = "wizard", Level = 1, Edition = "2024", Position = "back" }),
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
}
