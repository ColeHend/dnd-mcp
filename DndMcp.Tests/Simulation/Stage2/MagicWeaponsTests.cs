using DndMcp.Domain.Simulation;
using DndMcp.Domain.Simulation.Archetypes;
using DndMcp.Tests.Simulation.Archetypes;
using DndMcp.Tests.Srd.Combatants;
using Xunit;
using Plans = DndMcp.Domain.Simulation.SimulationValues.MagicWeapons;

namespace DndMcp.Tests.Simulation.Stage2;

/// <summary>
/// Stage 2 item 2.6 (D7, S2-D4): <c>magic_weapons</c> sets the party archetypes' weapons. The default ("by_level", the
/// DMG 2014 "Starting at Higher Levels" +1 weapon from level 11) must change nothing at all, since every golden and DPR
/// curve rests on it; "none" and "+1" to "+3" (from level 1) must give each weapon archetype exactly one weapon with that
/// bonus on to-hit and damage (2014 <c>5e-SRD-Magic-Items.json</c> "Weapon, +1, +2, or +3": "a bonus to attack and damage
/// rolls"; 2024 "Weapon +1": "+1 bonus to attack rolls and damage rolls") and the <c>magical</c> property that overcomes
/// a 2014 monster's resistance or immunity to nonmagical attacks. Builds, monsters and enemy archetypes keep their own.
/// </summary>
public sealed class MagicWeaponsTests
{
    private const ulong Seed = 11;

    private static readonly string[] NonDefaultPlans = [Plans.None, Plans.Plus1, Plans.Plus2, Plans.Plus3];

    /// <summary>The five weapon archetypes, their split weapon and its dice.</summary>
    private static readonly (string Archetype, string Weapon, string Dice)[] Weapons =
    [
        ("fighter", "Greatsword", "2d6"),
        ("barbarian", "Greataxe", "1d12"),
        ("paladin", "Longsword", "1d8"),
        ("ranger", "Longbow", "1d8"),
        ("rogue", "Shortsword", "1d6"),
    ];

    public static IEnumerable<object[]> WeaponRows() =>
        from w in Weapons
        from edition in ArchetypeTestKit.Editions
        from plan in NonDefaultPlans
        select new object[] { w.Archetype, w.Weapon, w.Dice, edition, plan };

    public static IEnumerable<object[]> NonWeaponRows() =>
        from name in ArchetypeCatalog.Names.Except(Weapons.Select(w => w.Archetype))
        from edition in ArchetypeTestKit.Editions
        select new object[] { name, edition };

    [Theory]
    [MemberData(nameof(WeaponRows))]
    public void WeaponArchetype_EveryLevel_ResolvesWithOneWeaponOfThePlansBonus(string archetype, string weapon, string dice, string edition, string plan)
    {
        var bonus = Plans.Bonus(plan);
        var name = bonus > 0 ? $"+{bonus} {weapon}" : weapon;
        for (var level = 1; level <= 20; level++)
        {
            var member = ArchetypeCatalog.Build(archetype, level, edition);
            var changed = MagicWeapons.Apply(member, plan);
            var before = ArchetypeTestKit.Resolve(member);
            var after = ArchetypeTestKit.Resolve(changed);
            var was = before.Attacks[0];
            var now = after.Attacks[0];

            // One weapon, named by the plan, with the plan's bonus in place of the default's (+1 from 11).
            var defaultBonus = level >= ArchetypeParts.MagicWeaponLevel ? 1 : 0;
            Assert.Equal(name, now.Name);
            Assert.Equal(bonus > 0 ? $"{dice}+{bonus}" : dice, now.Damage.Text);
            Assert.Equal(bonus > 0, now.IsMagical);
            Assert.Equal(was.AttackBonus - defaultBonus + bonus, now.AttackBonus);
            Assert.Equal(was.Count, now.Count);
            Assert.Equal(was.Mastery, now.Mastery);
            Assert.DoesNotContain(after.Attacks, a => a.Name == ArchetypeParts.PlusOne(weapon) && plan != Plans.Plus1);

            // Everything else as the default member has it: the second weapon, Action Surge, Steady Aim, HP, AC, saves.
            Assert.Equal(before.Attacks.Skip(1).Select(a => (a.Name, a.Damage.Text, a.IsMagical)), after.Attacks.Skip(1).Select(a => (a.Name, a.Damage.Text, a.IsMagical)));
            Assert.Equal(before.ExtraAttacks.Select(e => (e.Count, e.Action)), after.ExtraAttacks.Select(e => (e.Count, e.Action)));
            Assert.All(after.ExtraAttacks, e => Assert.Contains(after.Attacks, a => a.Name == e.Attack));
            Assert.Equal(before.AdvantageSources.Count, after.AdvantageSources.Count);
            Assert.All(after.AdvantageSources.SelectMany(s => s.Attacks), a => Assert.Contains(after.Attacks, x => x.Name == a));
            Assert.Equal((member.Hp, member.Ac, member.Position), (changed.Hp, changed.Ac, changed.Position));
            Assert.Equal(member.Saves, changed.Saves);
        }
    }

    [Theory]
    [MemberData(nameof(NonWeaponRows))]
    public void MonkAndCasters_KeepTheirAttacks_OnlyTheAssumptionChanges(string archetype, string edition)
    {
        // Not pairs: the monk's strikes and the casters' spells stay as they are, so one weapon per character holds.
        foreach (var plan in NonDefaultPlans)
        {
            var member = ArchetypeCatalog.Build(archetype, 7, edition);
            var changed = MagicWeapons.Apply(member, plan);

            Assert.Equal(member.Build.Attacks!, changed.Build.Attacks!);
            Assert.Equal(member.Build.Modifiers!, changed.Build.Modifiers!);
            Assert.DoesNotContain(MagicWeapons.MemberAssumption, changed.Assumptions);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData(Plans.ByLevel)]
    public void TheDefault_IsTheSameMember(string? plan)
    {
        var member = ArchetypeCatalog.Build("fighter", 11, "2024");

        Assert.Same(member, MagicWeapons.Apply(member, plan));
        Assert.Same(ArchetypeCatalog.SharedRules, MagicWeapons.SharedRules(plan));
    }

    [Fact]
    public void ModifiersNamingTheWeapon_FollowItsNewName()
    {
        // Action Surge is written once per half of the split weapon, and 2024's Steady Aim names both halves: each must
        // name the one weapon left, once, or the fighter loses its surge and the rogue its Advantage.
        var fighter = MagicWeapons.Apply(ArchetypeCatalog.Build("fighter", 5, "2024"), Plans.Plus2);
        var rogue = MagicWeapons.Apply(ArchetypeCatalog.Build("rogue", 5, "2024"), Plans.Plus2);

        Assert.All(fighter.Build.Modifiers!.Where(m => m.Name == "Action Surge"), m => Assert.Equal("+2 Greatsword", m.Attack));
        Assert.Equal(["+2 Shortsword"], rogue.Build.Modifiers!.Single(m => m.Name == "Steady Aim").Attacks!);
        Assert.Equal(["+2 Shortsword", "Scimitar"], rogue.Build.Attacks!.Select(a => a.Name!));
    }

    [Fact]
    public void Text_SaysThePlan()
    {
        // The shared rules line and each member's last assumption name the weapon the fight used (R1.3).
        Assert.Contains(MagicWeapons.SharedRulesWeapon, ArchetypeCatalog.SharedRules, StringComparison.Ordinal);
        Assert.Contains("magic items (no magic weapons);", MagicWeapons.SharedRules(Plans.None), StringComparison.Ordinal);
        Assert.Contains("magic items (but a +2 weapon);", MagicWeapons.SharedRules(Plans.Plus2), StringComparison.Ordinal);
        Assert.Contains(MagicWeapons.MemberAssumption, ArchetypeCatalog.Build("wizard", 3, "2014").Assumptions);
        Assert.Equal("No feats, species traits or magic items (magic_weapons none).",
            MagicWeapons.Apply(ArchetypeCatalog.Build("wizard", 3, "2014"), Plans.None).Assumptions[^1]);
        Assert.Equal("No feats, species traits or magic items except a +3 weapon for weapon users (magic_weapons +3).",
            MagicWeapons.Apply(ArchetypeCatalog.Build("fighter", 3, "2014"), Plans.Plus3).Assumptions[^1]);
        Assert.Equal(["fighter", "barbarian", "paladin", "ranger", "rogue"], ArchetypeCatalog.Names.Where(MagicWeapons.UsesWeapon));
    }

    [Theory]
    // Suggest, never alias (Stage 1 decision D2b): a value that is not one is refused, naming the value meant.
    [InlineData("1", " (did you mean \"+1\"?)")]
    [InlineData("+4", " (did you mean \"+3\"?)")]
    [InlineData("0", " (did you mean \"none\"?)")]
    [InlineData("default", " (did you mean \"by_level\"?)")]
    [InlineData("plus 2", " (did you mean \"+2\"?)")]
    [InlineData("nonee", " (did you mean \"none\"?)")]
    [InlineData("-1", "")]
    [InlineData("legendary", "")]
    public void Refusal_ListsTheValuesAndSuggestsTheOneMeant(string given, string suggestion)
    {
        Assert.False(Plans.Set.TryMatch(given, out _));
        Assert.Equal($"magic_weapons \"{given}\" is not a value; give one of \"by_level\", \"none\", \"+1\", \"+2\", \"+3\"{suggestion}.", Plans.Refusal(given));
    }

    [Theory]
    // Case, spaces, hyphens and underscores are ignored, as for every value of this tool (DslValueSet).
    [InlineData("by level", Plans.ByLevel)]
    [InlineData("By-Level", Plans.ByLevel)]
    [InlineData("NONE", Plans.None)]
    [InlineData(" +2 ", Plans.Plus2)]
    public void Matching_IgnoresCaseAndSeparators(string given, string canonical)
    {
        Assert.True(Plans.Set.TryMatch(given, out var matched));
        Assert.Equal(canonical, matched);
    }

    [Fact]
    public void ThePlan_ChangesPartyArchetypesOnly()
    {
        // S2-D4: an enemy archetype keeps the +1 weapon from 11, and a build keeps the attacks it was given.
        var knight = SimKit.Pc("""
            { "name": "Knight", "level": 5, "abilities": {"str": 18},
              "attacks": [{ "name": "Longsword", "damage": "1d8", "damage_type": "slashing", "properties": ["melee"] }] }
            """, hp: 50, ac: 18, name: "Knight");
        var spec = new SimulationSpec
        {
            Party = [Archetype("fighter", 5), knight],
            Enemies = [Archetype("fighter", 5)],
            Iterations = 10,
            MagicWeapons = Plans.Plus2,
        };

        var run = SimulationPreparation.Prepare(spec);
        string[] Attacks(int id) => run.Setup.Templates[id].Pc!.Attacks.Select(a => $"{a.A.Name}{(a.Magical ? " (magical)" : string.Empty)}").ToArray();

        Assert.Equal(["+2 Greatsword (magical)"], Attacks(0));
        Assert.Equal(["Longsword"], Attacks(1));
        Assert.Equal(["Greatsword"], Attacks(2));
        Assert.Equal(Plans.Plus2, run.MagicWeapons);
        Assert.Contains(MagicWeapons.SharedRules(Plans.Plus2), run.Assumptions);
    }

    [Fact]
    public void ThePlanWithNoPartyArchetype_SaysItChangedNothing()
    {
        var spec = SimKit.Spec([SimKit.Pc(SimKit.Fighter2024, hp: 44, ac: 18)], [Archetype("fighter", 5)], iterations: 10);
        var run = SimulationPreparation.Prepare(new SimulationSpec { Party = spec.Party, Enemies = spec.Enemies, Iterations = 10, MagicWeapons = "+1" });

        Assert.Contains(run.InputNotes!, n => n.StartsWith("Read as: magic_weapons \"+1\" changed nothing: it sets only party archetypes' weapons", StringComparison.Ordinal));
        Assert.Contains(ArchetypeCatalog.SharedRules, run.Assumptions);
    }

    [Fact]
    public void IronGolemAtLevel10_WithPlusOneWeapons_LosesTheCaveatAndWinsAboutAsOftenAsLevel11()
    {
        // U-CAL 1.1: the 2014 Iron Golem is immune to nonmagical weapons. A level 10 party won about 8% (the fighter and
        // rogue cannot hurt it); one level later, with +1 weapons, almost always. "+1" at level 10 must close that gap.
        // Since WIRE the wizard's and cleric's slot spells carry the plain level 10 party to about 95% on their own, so the
        // gap "+1" closes is the few percent left.
        var level10 = Simulator.Run(new SimulationSpec { Party = MixedParty(10), Enemies = [IronGolem()], Iterations = 2_000, MagicWeapons = Plans.Plus1 }, Seed);
        var level11 = Simulator.Run(new SimulationSpec { Party = MixedParty(11), Enemies = [IronGolem()], Iterations = 2_000 }, Seed);
        var plain10 = Simulator.Run(new SimulationSpec { Party = MixedParty(10), Enemies = [IronGolem()], Iterations = 2_000 }, Seed);

        Assert.DoesNotContain(level10.Caveats, c => c.Contains("no damage to Iron Golem", StringComparison.Ordinal));
        Assert.Contains(plain10.Caveats, c => c.Contains("no damage to Iron Golem", StringComparison.Ordinal));
        Assert.InRange(level10.PartyWins.Estimate, level11.PartyWins.Estimate - 0.1, 1.0);
        Assert.True(plain10.PartyWins.Estimate <= level10.PartyWins.Estimate, $"{plain10.PartyWins.Estimate} > {level10.PartyWins.Estimate}");
        Assert.Equal(Plans.Plus1, level10.MagicWeapons);
        Assert.Null(level11.MagicWeapons);
    }

    [Fact]
    public void CannotHurt_WithNoMagicWeapons_SaysTheValueToSet()
    {
        var caveats = Caveats(MixedParty(12), [IronGolem()], Plans.None);

        Assert.Contains("Caveat: Fighter, Rogue: no damage to Iron Golem (immune to nonmagical weapons; magic_weapons is \"none\"; set it to \"+1\").", caveats);
    }

    [Fact]
    public void CannotHurt_AMonk_IsNotToldAboutMagicWeapons()
    {
        // The monk's strikes are not the weapon magic_weapons changes (they become magical at 6, Ki-Empowered Strikes).
        Assert.Contains("Caveat: Monk: no damage to Iron Golem (immune to nonmagical weapons).", Caveats([Archetype("monk", 3, "2014")], [IronGolem()]));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(Plans.None)]
    public void Halved_WeaponArchetypes_AreToldToSetMagicWeapons(string? plan)
    {
        // 2014 5e-SRD-Monsters.json "bone-devil": resistance to bludgeoning, piercing and slashing "from nonmagical attacks
        // that aren't silvered". Every option of a level 5 fighter and barbarian is halved, which no line said before.
        var caveats = Caveats([Archetype("fighter", 5, "2014"), Archetype("barbarian", 5, "2014")], [Srd("2014", "bone-devil")], plan);

        Assert.Contains("Caveat: Fighter, Barbarian: half damage to Bone Devil (resists nonmagical weapons; set magic_weapons to \"+1\" for magic weapons).", caveats);
    }

    [Fact]
    public void Halved_ABuild_IsToldToMarkItsWeaponMagical()
    {
        var knight = SimKit.Pc("""
            { "name": "Knight", "edition": "2014", "level": 5, "abilities": {"str": 18},
              "attacks": [{ "name": "Longsword", "damage": "1d8", "damage_type": "slashing", "properties": ["melee"] }] }
            """, hp: 50, ac: 18, name: "Knight");

        Assert.Contains("Caveat: Knight: half damage to Bone Devil (resists nonmagical weapons; give the attack the \"magical\" property if the weapon is magic).",
            Caveats([knight], [Srd("2014", "bone-devil")]));
    }

    [Fact]
    public void Halved_MagicWeaponsOrA2024Monster_NoLine()
    {
        Assert.DoesNotContain(Caveats([Archetype("fighter", 5, "2014")], [Srd("2014", "bone-devil")], Plans.Plus1), c => c.Contains("half damage", StringComparison.Ordinal));
        Assert.DoesNotContain(Caveats([Archetype("fighter", 12, "2014")], [Srd("2014", "bone-devil")]), c => c.Contains("half damage", StringComparison.Ordinal));
        Assert.DoesNotContain(Caveats([Archetype("fighter", 5)], [Srd("2024", "bone-devil")]), c => c.Contains("half damage", StringComparison.Ordinal));
    }

    private static SimulationCombatant Archetype(string name, int level, string edition = "2024") =>
        new(new CombatantSpec { Archetype = name, Level = level, Edition = edition });

    private static SimulationCombatant Srd(string edition, string slug) => SimKit.Monster(CorrectedSrd.Shipped.StatBlock(edition, slug));

    private static SimulationCombatant IronGolem() => Srd("2014", "iron-golem");

    private static IReadOnlyList<SimulationCombatant> MixedParty(int level) =>
        [Archetype("fighter", level, "2014"), Archetype("wizard", level, "2014"), Archetype("cleric", level, "2014"), Archetype("rogue", level, "2014")];

    private static IReadOnlyList<string> Caveats(IReadOnlyList<SimulationCombatant> party, IReadOnlyList<SimulationCombatant> enemies, string? plan = null) =>
        Simulator.Run(new SimulationSpec { Party = party, Enemies = enemies, Iterations = 100, MagicWeapons = plan }, Seed).Caveats;
}
