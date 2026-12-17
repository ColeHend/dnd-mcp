using DndMcp.Domain.Core;
using DndMcp.Domain.Features;
using DndMcp.Domain.Simulation;
using DndMcp.Domain.Simulation.Archetypes;
using Xunit;

namespace DndMcp.Tests.Simulation.Stage3;

/// <summary>
/// Stage 3, 3.3 (lane ARCH): <c>features</c> on an entry, merged into its build by the merge <c>compare</c> uses, and the
/// collision rules that settle the six ways an archetype's own names get in a feature's way (U-ARCH 2.3: C1-C5, C7', C8).
/// Rules text: 2024 <c>5e-SRD-Features.json</c> "fighter-great-weapon-master" is a feat, not in the SRD, so the feature here
/// is the DSL's own (a bonus damage and a bonus-action extra attack on a crit), the shape U-ARCH 1.4 measured.
/// </summary>
public sealed class EntryFeaturesTests
{
    private const ulong Seed = 11;

    // GWM as the model writes it: Hew names the weapon "Greatsword", which a fighter has from 11 only as "+1 Greatsword".
    private const string Gwm =
        """
        {"name": "Great Weapon Master", "modifiers": [
          {"kind": "bonus_damage", "name": "Great Weapon Master", "amount": "pb", "attack_action_only": true},
          {"kind": "extra_attack", "name": "Hew", "attack": "Greatsword", "action": "bonus_action", "trigger": "crit"}]}
        """;

    private const string ReactionSpear =
        """
        {"name": "Sentinel", "attacks": [{"name": "Spear", "damage": "1d8", "damage_type": "piercing", "to_hit": {"ability": "str"}, "properties": ["melee"]}],
         "modifiers": [{"kind": "extra_attack", "name": "Sentinel strike", "attack": "Spear", "action": "reaction", "trigger_probability": 0.5}]}
        """;

    private static SimulationCombatant Entry(string archetype, int level, string edition, string? feature = null, CombatantSpec? with = null, params string[] more) =>
        new(new CombatantSpec
            {
                Archetype = archetype, Level = level, Edition = edition, Hp = with?.Hp, Ac = with?.Ac, Name = with?.Name, UsesLeft = with?.UsesLeft,
            },
            Features: feature is null ? null : [SimKit.Feature(feature), .. more.Select(SimKit.Feature)]);

    private static SimulationSpec Spec(IReadOnlyList<SimulationCombatant> party, string? magicWeapons = null, CompareSpec? compare = null, int iterations = 60) => new()
    {
        Party = party,
        Enemies = [SimKit.Monster(TestStatBlocks.Ogre, count: 2)],
        Iterations = iterations,
        RoundCap = 20,
        MagicWeapons = magicWeapons,
        Compare = compare,
    };

    private static SimulationReport Run(SimulationCombatant entry, string? magicWeapons = null, CompareSpec? compare = null) =>
        Simulator.Run(Spec([entry], magicWeapons, compare), Seed);

    private static string Refusal(SimulationCombatant entry) => Assert.Throws<DndInputException>(() => Run(entry)).Message;

    // ---- C1: split weapons ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(6, null, null)]
    [InlineData(11, null, "+1 Greatsword")]
    [InlineData(20, null, "+1 Greatsword")]
    [InlineData(6, "+2", "+2 Greatsword")]
    [InlineData(11, "+2", "+2 Greatsword")]
    [InlineData(11, "none", null)]
    [InlineData(6, "none", null)]
    public void C1_AFeatureNamingTheMundaneWeapon_ReadsAsTheActiveHalf(int level, string? plan, string? active)
    {
        // At 11 the archetype's weapon is "+1 Greatsword" and "Greatsword" is inactive: 0.7.2's compare refused Hew there with
        // a message about from_level the model never wrote. The base name now reads as the active weapon, with a line.
        var report = Run(Entry("fighter", level, "2024", Gwm), plan);

        var line = report.InputNotes.SingleOrDefault(n => n.Contains("attack \"Greatsword\" is the fighter's", StringComparison.Ordinal));
        if (active is null)
        {
            Assert.Null(line);
            return;
        }

        Assert.Equal(
            $"Read as: party item 1 (fighter) features item 1 modifiers item 2 (extra_attack \"Hew\") attack \"Greatsword\" is the fighter's \"{active}\" at level {level}.",
            line);
    }

    [Fact]
    public void C1_AFeatureAttackNamedLikeTheInactiveHalf_ReplacesTheActiveOne()
    {
        // A feature attack named "Greatsword" at level 11 replaces the "+1 Greatsword" (FeatureMerge's replace rule), with a line.
        const string upgraded =
            """{"name": "Heavier blade", "attacks": [{"name": "Greatsword", "count": 2, "damage": "3d6", "damage_type": "slashing", "to_hit": {"ability": "str"}, "properties": ["melee", "heavy", "two-handed"]}]}""";

        var report = Run(Entry("fighter", 11, "2024", upgraded));

        Assert.Contains("Read as: party item 1 (fighter) features item 1 attacks item 1 (\"Greatsword\") is the fighter's \"+1 Greatsword\" at level 11.", report.InputNotes);
    }

    // ---- C2: names the archetype's traits look for ---------------------------------------------------------------------

    [Theory]
    [InlineData("warlock", "2024", "Hex", "its slots cast it", 5)]
    [InlineData("barbarian", "2024", "Rage", "a class feature", 5)]
    [InlineData("barbarian", "2014", "Reckless Attack", "a class feature", 5)]
    [InlineData("cleric", "2024", "Bless", "an ally buff", 3)]
    public void C2_AModifierNamedLikeAnArchetypeModifier_IsRefused(string archetype, string edition, string name, string kind, int level)
    {
        var feature = $$"""{"name": "Extra", "modifiers": [{"kind": "bonus_damage", "name": "{{name}}", "amount": 1}]}""";

        Assert.Equal(
            $"party item 1 ({archetype}) features item 1 modifiers item 1 is named \"{name}\", which the {archetype} archetype already has ({kind}); give it another name.",
            Refusal(Entry(archetype, level, edition, feature)).Replace("Invalid simulation: ", string.Empty, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("cleric", "2024", "Spiritual Weapon", "slot plan")]
    [InlineData("monk", "2014", "Ki-Empowered Strike", "Ki-Empowered Strike rule")]
    public void C2_AnAttackThatWouldReplaceATraitsAttack_IsRefused(string archetype, string edition, string name, string trait)
    {
        var feature = $$$"""{"name": "Extra", "attacks": [{"name": "{{{name}}}", "damage": "1d6", "damage_type": "force", "to_hit": {"ability": "wis"}}]}""";

        Assert.Equal(
            $"party item 1 ({archetype}) features item 1 attacks item 1 is named \"{name}\", which the {archetype} archetype's {trait} uses; give it another name.",
            Refusal(Entry(archetype, 3, edition, feature)).Replace("Invalid simulation: ", string.Empty, StringComparison.Ordinal));
    }

    [Fact]
    public void C2_AnOrdinaryNewName_Merges()
    {
        var report = Run(Entry("warlock", 5, "2024", """{"name": "Extra", "modifiers": [{"kind": "bonus_damage", "name": "Hexblade's Curse", "amount": 2}]}"""));

        Assert.Equal("archetype warlock (level 5, 2024) + Extra", report.Combatants[0].Source);
    }

    // ---- C3: concentration -----------------------------------------------------------------------------------------------

    [Fact]
    public void C3_AConcentrationFeatureOnAnArchetypeThatConcentrates_IsRefusedWithTheArchetypesWording()
    {
        const string conjure = """{"name": "Beings", "modifiers": [{"kind": "extra_damage", "name": "Spirit Pack", "dice": "1d6", "type": "force", "concentration": true}]}""";

        var message = Refusal(Entry("ranger", 15, "2024", conjure));

        Assert.Contains("party item 1 (ranger): the ranger archetype concentrates on Hunter's Mark at level 15; a feature that needs Concentration needs a build instead.", message);
    }

    // ---- C4: abilities set a score; HP and AC follow -------------------------------------------------------------------

    [Theory]
    [InlineData("fighter", "2024", 8, "con", 20)] // heavy armour: HP follows Con, AC does not follow Dex
    [InlineData("fighter", "2024", 8, "dex", 8)]
    [InlineData("rogue", "2024", 8, "dex", 10)] // light armour: full Dex
    [InlineData("ranger", "2024", 8, "dex", 10)] // medium armour: Dex capped at +2
    [InlineData("monk", "2024", 8, "dex", 10)] // Unarmored Defense: 10 + Dex + Wis
    [InlineData("monk", "2024", 8, "wis", 10)]
    [InlineData("wizard", "2024", 5, "dex", 10)] // Mage Armor: 13 + Dex
    [InlineData("barbarian", "2024", 5, "con", 10)] // HP only here: armour or Unarmored Defense, whichever the archetype picked
    public void C4_ALowerOrHigherScore_MovesHitPointsAndArmourClassByTheRule(string archetype, string edition, int level, string ability, int score)
    {
        var member = ArchetypeCatalog.Build(archetype, level, edition);
        var feature = $$$"""{"name": "Retuned", "abilities": {"{{{ability}}}": {{{score}}}}}""";

        var report = Run(Entry(archetype, level, edition, feature));

        var was = member.Abilities.Score(ability);
        var conChange = ability == "con" ? DslLimits.AbilityModifier(score) - DslLimits.AbilityModifier(was) : 0;
        Assert.Equal(member.Hp + conChange * level, (int)report.Combatants[0].MaxHp);

        var dexMod = DslLimits.AbilityModifier(member.Abilities.Dex);
        var wisMod = DslLimits.AbilityModifier(member.Abilities.Wis);
        var newMod = DslLimits.AbilityModifier(score);
        var acChange = (archetype, ability) switch
        {
            ("rogue", "dex") or ("wizard", "dex") or ("monk", "dex") => newMod - dexMod,
            ("monk", "wis") => newMod - wisMod,
            ("ranger", "dex") => 14 - member.Ac, // Dex 10: breastplate 14 + 0 beats studded leather 12 + 0 (hand-checked against the DMG's armour table)
            ("fighter", _) => 0,
            _ => (int?)null,
        };
        if (acChange is { } expected)
        {
            Assert.Equal(member.Ac + expected, report.Combatants[0].ArmorClass);
        }

        // The score that changed is said, with what stays on the archetype's old one.
        Assert.Contains(report.InputNotes, n => n.StartsWith(
            $"Read as: party item 1 ({archetype}) features abilities {ability} {score} replaces the {archetype}'s {was} at level {level}", StringComparison.Ordinal) &&
            n.EndsWith($"ally buffs and class features keep {was}.", StringComparison.Ordinal));
    }

    [Fact]
    public void C4_AnEntryThatGivesItsOwnHpAndAc_KeepsThem()
    {
        var entry = Entry("fighter", 8, "2024", """{"name": "Retuned", "abilities": {"con": 20}}""", new CombatantSpec { Hp = 99, Ac = 21 });

        var report = Run(entry);

        Assert.Equal(99, report.Combatants[0].MaxHp);
        Assert.Equal(21, report.Combatants[0].ArmorClass);
        Assert.DoesNotContain(report.InputNotes, n => n.Contains("for HP and AC", StringComparison.Ordinal));
    }

    [Fact]
    public void C4_AChangeToChaOnAPaladin_LeavesTheAuraSavesAndPrintsItsLine()
    {
        // The aura's bonus (and every paladin save, as a fixed override) comes from the archetype's Cha: ally buffs and class
        // features keep the archetype's scores (review B8, option b), and the line says so.
        const string feature = """{"name": "Worn down", "abilities": {"cha": 8}}""";
        var plain = SimulationPreparation.Prepare(Spec([Entry("paladin", 8, "2024")]));
        var featured = SimulationPreparation.Prepare(Spec([Entry("paladin", 8, "2024", feature)]));

        Assert.Equal(plain.Setup.Templates[0].Saves, featured.Setup.Templates[0].Saves);
        Assert.Contains(featured.InputNotes!, n => n.Contains("features abilities cha 8 replaces the paladin's", StringComparison.Ordinal));
    }

    [Fact]
    public void C4_ALowerScore_IsNoLongerSilent()
    {
        // 0.7.2: {"str": 19} on a level 8 fighter's Str 20 lowered it with no line (U-ARCH 1.4).
        var report = Run(Entry("fighter", 8, "2024", """{"name": "Feat", "abilities": {"str": 19}, "modifiers": [{"kind": "bonus_damage", "name": "Feat", "amount": 1}]}"""));

        Assert.Contains(report.InputNotes, n => n.Contains("features abilities str 19 replaces the fighter's 20 at level 8", StringComparison.Ordinal));
    }

    [Fact]
    public void C3_TwoConcentratingFeaturesOnAnArchetypeThatDoesNotConcentrate_DoNotBlameTheArchetype()
    {
        const string one = """{"name": "A", "modifiers": [{"kind": "extra_damage", "name": "Mark A", "dice": "1d6", "type": "force", "concentration": true}]}""";
        const string two = """{"name": "B", "modifiers": [{"kind": "extra_damage", "name": "Mark B", "dice": "1d6", "type": "force", "concentration": true}]}""";

        var message = Refusal(Entry("fighter", 5, "2024", one, null, two));

        Assert.DoesNotContain("archetype concentrates", message, StringComparison.Ordinal);
        Assert.Contains("Concentration", message, StringComparison.Ordinal);
    }

    [Fact]
    public void C4_ThePhraseForHpAndAc_IsOnlyOnTheScoresThatMoveThem()
    {
        var report = Run(Entry("fighter", 8, "2024", """{"name": "Retuned", "abilities": {"con": 20, "str": 19}}"""));

        Assert.Contains(report.InputNotes, n => n.Contains("abilities con 20 replaces", StringComparison.Ordinal) && n.Contains("for HP and AC", StringComparison.Ordinal));
        Assert.Contains(report.InputNotes, n => n.Contains("abilities str 19 replaces", StringComparison.Ordinal) && !n.Contains("for HP and AC", StringComparison.Ordinal));
    }

    [Fact]
    public void C4_CompareOnAFeaturedEntry_DoesNotSayTheEntrysScoreAgain()
    {
        const string str19 = """{"name": "Feat", "abilities": {"str": 19}, "modifiers": [{"kind": "bonus_damage", "name": "Feat", "amount": 1}]}""";
        var report = Run(
            Entry("fighter", 8, "2024", str19),
            compare: new CompareSpec { Member = 1, Feature = SimKit.Feature("""{"name": "Extra", "modifiers": [{"kind": "bonus_damage", "name": "Extra", "amount": 2}]}""") });

        Assert.Single(report.InputNotes, n => n.Contains("abilities str 19", StringComparison.Ordinal));
    }

    [Fact]
    public void C2_CompareFeatureNamedLikeATraitName_IsRefusedWithTheSimulationLead()
    {
        var ex = Assert.Throws<DndInputException>(() => Run(
            Entry("warlock", 5, "2024"),
            compare: new CompareSpec { Member = 1, Feature = SimKit.Feature("""{"name": "Curse", "modifiers": [{"kind": "extra_damage", "name": "Hex", "dice": "1d6", "type": "necrotic"}]}""") }));

        Assert.StartsWith("Invalid simulation: party item 1 (warlock) compare feature modifiers item 1 is named \"Hex\"", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void C5_AtLevelOneTheRangersStyleIsNotYetThere_SoNoLineIsPrinted()
    {
        var report = Run(Entry("ranger", 1, "2024", """{"name": "Another style", "fighting_style": "gwf"}"""));

        Assert.DoesNotContain(report.InputNotes, n => n.Contains("replaces the ranger's Archery", StringComparison.Ordinal));
    }

    [Fact]
    public void A8_ALevelOneDruid_HasNoWildShapeToNote()
    {
        var run = Run(Entry("druid", 1, "2024", """{"name": "Extra", "modifiers": [{"kind": "bonus_damage", "name": "Primal Strike", "amount": 1}]}"""));

        Assert.Contains("Features: Druid: Extra", run.Assumptions);
    }

    // ---- C5: fighting style ----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("paladin", "Dueling", true)]
    [InlineData("ranger", "Archery", true)]
    [InlineData("fighter", "", false)]
    public void C5_AFeatureFightingStyle_ReplacesTheClassStyleModifier(string archetype, string old, bool line)
    {
        var report = Run(Entry(archetype, 5, "2024", """{"name": "Another style", "fighting_style": "gwf"}"""));

        var said = $"Read as: party item 1 ({archetype}) features fighting_style \"gwf\" replaces the {archetype}'s {old}.";
        Assert.Equal(line, report.InputNotes.Contains(said));
    }

    // ---- C7': reactions --------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("wizard", 5, "Shield and Counterspell")]
    [InlineData("wizard", 3, "Shield")]
    [InlineData("rogue", 5, "Uncanny Dodge")]
    [InlineData("monk", 3, "Deflect Attacks")]
    public void C7_AReactionAttack_SaysItTakesTheArchetypesReactionFirst(string archetype, int level, string reactions)
    {
        var report = Run(Entry(archetype, level, "2024", ReactionSpear));

        Assert.Contains($"Read as: party item 1 ({archetype}) features item 1: its reaction attack takes the {archetype}'s reaction before {reactions}.", report.InputNotes);
    }

    [Theory]
    [InlineData("fighter", 5)]
    [InlineData("rogue", 4)]
    [InlineData("monk", 2)]
    public void C7_AnArchetypeWithoutAReactionTrait_SaysNothing(string archetype, int level)
    {
        var report = Run(Entry(archetype, level, "2024", ReactionSpear));

        Assert.DoesNotContain(report.InputNotes, n => n.Contains("reaction attack", StringComparison.Ordinal));
    }

    // ---- A4: refusals ----------------------------------------------------------------------------------------------------

    [Fact]
    public void A4_FeaturesOnAMonster_AreRefused()
    {
        var entry = new SimulationCombatant(new CombatantSpec { Monster = "Ogre" }, TestStatBlocks.Ogre, Features: [SimKit.Feature(Gwm)]);

        var ex = Assert.Throws<DndInputException>(() => Simulator.Run(Spec([Entry("fighter", 6, "2024")]).WithEnemies([entry]), Seed));

        Assert.Contains(
            "enemies item 1 (Ogre): features go on an archetype, build or character; a monster's come from its stat block (for a homebrew one, use custom_monsters).",
            ex.Message);
    }

    [Fact]
    public void A4_FeaturesOnACustomBlock_PointToItsOwnBlock()
    {
        // As the host builds it: the block's name in monster, the custom/ ref on the block.
        var block = TestStatBlocks.Ogre with { Ref = "custom/00000000/ogre" };
        var entry = new SimulationCombatant(new CombatantSpec { Monster = block.Name }, block, Features: [SimKit.Feature(Gwm)]);

        var ex = Assert.Throws<DndInputException>(() => Simulator.Run(Spec([Entry("fighter", 6, "2024")]).WithEnemies([entry]), Seed));

        Assert.Contains("features go on an archetype, build or character; a custom block's features go in its custom_monsters block.", ex.Message);
    }

    [Fact]
    public void A4_MoreThanFiveFeatures_AreRefused()
    {
        var entry = Entry("fighter", 6, "2024", Gwm, null, Enumerable.Range(0, 5).Select(i => $$$"""{"name": "F{{{i}}}", "abilities": {"cha": 9}}""").ToArray());

        Assert.Contains("party item 1 (fighter): features has 6 items; give at most 5.", Refusal(entry));
    }

    // ---- order, equivalence, start ---------------------------------------------------------------------------------------

    [Fact]
    public void Equivalence_AnEntryWithAFeature_GivesTheNumbersOfCompareMemberOneWithIt()
    {
        // The entry's features and compare share one merge: the featured run's headline is compare's "with" column, on the same seed.
        var featured = Run(Entry("fighter", 6, "2024", Gwm));
        var compared = Run(Entry("fighter", 6, "2024"), compare: new CompareSpec { Member = 1, Feature = SimKit.Feature(Gwm) });

        Assert.Equal(featured.PartyWins.Count, compared.Compare!.VariantWins.Count);
        Assert.Equal(featured.Rounds.Mean.Mean, compared.Compare.VariantRounds.Mean, 9);
    }

    [Fact]
    public void Order_FeaturesFirst_ThenCompareOnTop()
    {
        // compare's "without" is the featured entry: its baseline is the featured run's headline.
        const string extra = """{"name": "Extra bite", "modifiers": [{"kind": "bonus_damage", "name": "Extra bite", "amount": 6}]}""";
        var featured = Run(Entry("fighter", 6, "2024", Gwm));
        var both = Run(Entry("fighter", 6, "2024", Gwm), compare: new CompareSpec { Member = 1, Feature = SimKit.Feature(extra) });

        Assert.Equal(featured.PartyWins.Count, both.Compare!.BaselineWins.Count);
        Assert.Equal("Extra bite", both.Compare.Feature);
    }

    [Fact]
    public void Start_AFeaturesLimitedModifier_IsAValidUsesLeftKey()
    {
        const string surge = """{"name": "Surge", "modifiers": [{"kind": "extra_attack", "name": "Battle Surge", "attack": "Greatsword", "action": "action", "resource": {"uses": 1, "per": "short_rest"}}]}""";
        var given = new CombatantSpec { UsesLeft = new Dictionary<string, int> { ["Battle Surge"] = 0 } };

        Assert.NotNull(Run(Entry("fighter", 6, "2024", surge, given)));
        Assert.Throws<DndInputException>(() => Run(Entry("fighter", 6, "2024", null, given)));
    }

    // ---- C8 and A6 -------------------------------------------------------------------------------------------------------

    [Fact]
    public void C8_AFeatureSaveEffect_IsASpellInAFieldUnlessMagicalIsFalse()
    {
        const string spell = """{"name": "Flask", "modifiers": [{"kind": "save_effect", "name": "Alchemist Flask", "ability": "dex", "dc": 14, "dice": "2d6", "type": "fire"}]}""";
        var spec = Spec([Entry("fighter", 6, "2024", spell)]);
        spec = spec.WithAntimagic(new AntimagicSpec { Fields = [new AntimagicFieldSpec { Kind = "check", Dc = 15, Covers = "all" }] });

        var run = SimulationPreparation.Prepare(spec);

        Assert.Contains(run.Setup.Fields!.InputNotes, n => n.Contains("Alchemist Flask", StringComparison.Ordinal) && n.Contains("counts as a spell in fields", StringComparison.Ordinal));
    }

    [Fact]
    public void A6_TheResult_NamesTheFeaturesInFromAndOnOneAssumptionLine()
    {
        var run = Run(new SimulationCombatant(
            new CombatantSpec { Archetype = "fighter", Level = 6, Edition = "2024" },
            Features: [SimKit.Feature(Gwm), SimKit.Feature("""{"name": "Alert", "abilities": {"cha": 9}}""")]));

        Assert.Equal("archetype fighter (level 6, 2024) + Great Weapon Master +1", run.Combatants[0].Source);
        Assert.Contains("Features: Fighter: Great Weapon Master, Alert", run.Assumptions);
    }

    [Fact]
    public void A6_NoFeatures_NoLineAndNoSuffix()
    {
        var run = Run(Entry("fighter", 6, "2024"));

        Assert.Equal("archetype fighter (level 6, 2024)", run.Combatants[0].Source);
        Assert.DoesNotContain(run.Assumptions, a => a.StartsWith("Features:", StringComparison.Ordinal));
    }

    [Fact]
    public void A6_TheLine_NamesAtMostFourEntries()
    {
        var entries = Enumerable.Range(0, 6).Select(i => Entry("fighter", 6, "2024", $$$"""{"name": "F{{{i}}}", "abilities": {"cha": 9}}""", new CombatantSpec { Name = $"Fighter{i}" })).ToList();

        var run = Simulator.Run(Spec(entries), Seed);

        var line = Assert.Single(run.Assumptions, a => a.StartsWith("Features:", StringComparison.Ordinal));
        Assert.EndsWith("; and 2 more", line);
        Assert.DoesNotContain("Fighter4", line, StringComparison.Ordinal);
    }

    [Fact]
    public void A8_ADruidWithFeatures_SaysTheyApplyOutOfBeastForm()
    {
        var run = Run(Entry("druid", 5, "2024", """{"name": "Extra", "modifiers": [{"kind": "bonus_damage", "name": "Primal Strike", "amount": 1}]}"""));

        Assert.Contains(run.Assumptions, a => a.StartsWith("Features: Druid: Extra (features apply out of beast form)", StringComparison.Ordinal));
    }

    [Fact]
    public void A9_TheCounterLine_IsAbsentWithoutAMonsterCounterspell_AndIsTheContractsText()
    {
        var run = Run(Entry("wizard", 5, "2024"));

        Assert.DoesNotContain(SimulationPreparation.CounterspellLine, run.Assumptions);
        Assert.Equal(145, SimulationPreparation.CounterspellLine.Length);
        Assert.StartsWith("Besides Parry and Shield, ", SimulationPreparation.CounterspellLine, StringComparison.Ordinal);
    }

    // ---- the opt-in invariant ---------------------------------------------------------------------------------------------

    [Fact]
    public void NoFeatures_AnEmptyListChangesNothing()
    {
        var plain = Run(Entry("fighter", 6, "2024"));
        var empty = Run(new SimulationCombatant(new CombatantSpec { Archetype = "fighter", Level = 6, Edition = "2024" }, Features: []));

        Assert.Equal(plain.PartyWins.Count, empty.PartyWins.Count);
        Assert.Equal(plain.Combatants[0].Source, empty.Combatants[0].Source);
        Assert.Equal(plain.Assumptions, empty.Assumptions);
    }
}

internal static class EntryFeaturesSpecs
{
    public static SimulationSpec WithEnemies(this SimulationSpec spec, IReadOnlyList<SimulationCombatant> enemies) => new()
    {
        Party = spec.Party,
        Enemies = enemies,
        Iterations = spec.Iterations,
        RoundCap = spec.RoundCap,
        MagicWeapons = spec.MagicWeapons,
        Compare = spec.Compare,
        Antimagic = spec.Antimagic,
    };

    public static SimulationSpec WithAntimagic(this SimulationSpec spec, AntimagicSpec antimagic) => new()
    {
        Party = spec.Party,
        Enemies = spec.Enemies,
        Iterations = spec.Iterations,
        RoundCap = spec.RoundCap,
        MagicWeapons = spec.MagicWeapons,
        Compare = spec.Compare,
        Antimagic = antimagic,
    };
}
