using System.Text.Json;
using System.Text.RegularExpressions;
using DndMcp.Domain.Features;
using DndMcp.Domain.Simulation;
using DndMcp.Domain.Simulation.Archetypes;
using Xunit;

namespace DndMcp.Tests.Simulation.Stage2;

/// <summary>
/// Wild Shape for the druid archetype (Stage 2, 2.4; contract lane FORM). Four level 15 druids won 0% of a Moderate fight
/// in 0.7.1 partly because they never changed shape: a 2014 druid's beast hit points are a second health bar, and both
/// editions' forms bite harder than a low-level cantrip. These tests pin the forms to the SRD stat blocks, the entry rule
/// (two turns in form, counting the hit points the form soaks, against two turns of spells), what changes in form, and
/// how it ends.
///
/// <para>
/// The fights use the real druid archetype through <see cref="TraitKit"/>'s seam, with hand-built traits that carry only
/// <see cref="WildShapeForms.For"/> (no slot plan). They stay true after WIRE turns the plans on, because the seam replaces
/// the archetype's traits; without a plan, <c>BestPlanActionValue</c> is 0, so the alternative is the DSL options alone.
/// The cases that need plans (2014 level 4 enters with its slots, 2024 levels 4 and 5 do not) are WIRE's.
/// </para>
/// </summary>
public sealed class WildShapeTests
{
    private const ulong Seed = 7;

    private static readonly SimulationCombatant Ogres = SimKit.Monster(TestStatBlocks.Ogre, count: 2);

    private static SimulationCombatant Druid(int level, string edition, CombatantStart? start = null) =>
        new(new CombatantSpec { Archetype = "druid", Level = level, Edition = edition }) { Start = start };

    private static ArchetypeTraits Traits(int level, string edition) => new() { WildShape = WildShapeForms.For(level, edition) };

    /// <summary>The druid's form traits through the seam; every other entry gets none.</summary>
    private static Func<SimulationCombatant, ResolvedBuild, ArchetypeTraits?> FormOnly(int level, string edition) =>
        (combatant, _) => combatant.Spec.Archetype == "druid" ? Traits(level, edition) : null;

    private static (Fight Fight, Creature Druid, CombatLog Log) Begin(int level, string edition, IReadOnlyList<SimulationCombatant>? allies = null,
                                                                      IReadOnlyList<SimulationCombatant>? enemies = null, CombatantStart? start = null)
    {
        var spec = SimKit.Spec([Druid(level, edition, start), .. allies ?? []], enemies ?? [Ogres], edition: edition);
        spec.TraitsOverride = FormOnly(level, edition);
        var fight = new Fight(SimulationPreparation.Prepare(spec).Setup);
        var log = new CombatLog(1_000_000);
        fight.Begin(Seed, log);
        return (fight, fight.Creatures.Single(c => c.T.Form is not null), log);
    }

    private static string Text(CombatLog log) => log.Finish(string.Empty);

    private static FormEntryInputs Inputs(Fight fight, Creature druid) =>
        fight.EntryInputs(druid, druid.Pc!, druid.Pc!.Turn, druid.Form!.Template) ?? throw new InvalidOperationException("no enemy up");

    // ------------------------------------------------------------------------------------------------------------------
    // W1: the forms, pinned to content.
    // ------------------------------------------------------------------------------------------------------------------

    private static readonly Dictionary<string, JsonElement[]> Files = [];

    private static JsonElement[] Records(string edition, string file)
    {
        lock (Files)
        {
            var key = $"{edition}/{file}";
            if (!Files.TryGetValue(key, out var records))
            {
                var path = Path.Combine(AppContext.BaseDirectory, "content", "5e-database", "v7.0.0", edition, file);
                records = JsonDocument.Parse(File.ReadAllText(path)).RootElement.EnumerateArray().ToArray();
                Files[key] = records;
            }

            return records;
        }
    }

    private static JsonElement Monster(string edition, string slug) =>
        Records(edition, "5e-SRD-Monsters.json").Single(m => m.GetProperty("index").GetString() == slug);

    private static int Modifier(JsonElement monster, string ability) => (int)Math.Floor((monster.GetProperty(ability).GetInt32() - 10) / 2.0);

    /// <summary>
    /// Each form is the SRD stat block of its edition (<c>5e-SRD-Monsters.json</c>): AC, HP, Str/Dex/Con saves (the beast's
    /// ability modifiers; the druid has no Str/Dex/Con save proficiency), every attack with its bonus, every damage part
    /// and its type, the multiattack count, and the rider. The beast fits the Beast Shapes table at the level: 2014
    /// "wild-shape-cr-1-4-or-below-no-flying-or-swim-speed" (2), "wild-shape-cr-1-2-or-below-no-flying-speed" (4),
    /// "wild-shape-cr-1-or-below" (8); 2024 "druid-wild-shape" ("2 / 4 / 1/4 / No", "4 / 6 / 1/2 / No", "8 / 8 / 1 / Yes").
    /// </summary>
    [Theory]
    [InlineData("2014", 2, "wolf", 0.25)]
    [InlineData("2014", 3, "wolf", 0.25)]
    [InlineData("2014", 4, "ape", 0.5)]
    [InlineData("2014", 7, "ape", 0.5)] // the levels file says max CR 1 at 7; the feature says 8 (see the next test)
    [InlineData("2014", 8, "brown-bear", 1)]
    [InlineData("2014", 20, "brown-bear", 1)]
    [InlineData("2024", 2, "wolf", 0.25)]
    [InlineData("2024", 4, "ape", 0.5)]
    [InlineData("2024", 7, "ape", 0.5)]
    [InlineData("2024", 8, "giant-spider", 1)]
    [InlineData("2024", 20, "giant-spider", 1)]
    public void For_TheFormIsTheStatBlock(string edition, int level, string slug, double maxCr)
    {
        var form = WildShapeForms.For(level, edition)!.Form;
        var monster = Monster(edition, slug);

        Assert.Equal(monster.GetProperty("name").GetString(), form.Name);
        Assert.Equal("beast", monster.GetProperty("type").GetString());
        Assert.True(monster.GetProperty("challenge_rating").GetDouble() <= maxCr);
        var speeds = monster.GetProperty("speed");
        Assert.False(speeds.TryGetProperty("fly", out _));
        Assert.False(level < 4 && speeds.TryGetProperty("swim", out _));
        Assert.Equal(monster.GetProperty("armor_class")[0].GetProperty("value").GetInt32(), form.Ac);
        Assert.Equal(monster.GetProperty("hit_points").GetInt32(), form.Hp);
        Assert.Equal((Modifier(monster, "strength"), Modifier(monster, "dexterity"), Modifier(monster, "constitution")), (form.StrSave, form.DexSave, form.ConSave));
        Assert.DoesNotContain(monster.GetProperty("proficiencies").EnumerateArray(),
            p => p.GetProperty("proficiency").GetProperty("index").GetString()!.StartsWith("saving-throw", StringComparison.Ordinal));

        var actions = monster.GetProperty("actions").EnumerateArray().ToList();
        var multiattack = actions.FirstOrDefault(a => a.GetProperty("name").GetString() == "Multiattack");
        var counts = multiattack.ValueKind == JsonValueKind.Undefined
            ? null
            : multiattack.GetProperty("actions").EnumerateArray().ToDictionary(a => a.GetProperty("action_name").GetString()!, a => int.Parse(a.GetProperty("count").GetString()!, System.Globalization.CultureInfo.InvariantCulture));
        var expected = counts?.Keys.ToList() ?? [actions.Single(a => a.GetProperty("desc").GetString()!.StartsWith("Melee", StringComparison.Ordinal)).GetProperty("name").GetString()!];
        Assert.Equal(expected, form.Attacks.Select(a => a.Name).ToList());
        foreach (var attack in form.Attacks)
        {
            var action = actions.Single(a => a.GetProperty("name").GetString() == attack.Name);
            Assert.StartsWith("Melee", action.GetProperty("desc").GetString(), StringComparison.Ordinal);
            Assert.Equal(action.GetProperty("attack_bonus").GetInt32(), attack.ToHit);
            Assert.Equal(counts?[attack.Name] ?? 1, attack.Count);
            Assert.Equal(
                action.GetProperty("damage").EnumerateArray().Select(d => (d.GetProperty("damage_dice").GetString()!.Replace(" ", ""), d.GetProperty("damage_type").GetProperty("index").GetString()!)).ToList(),
                attack.Damage.Select(d => (d.Dice, d.Type)).ToList());
        }
    }

    /// <summary>
    /// The riders: the 2014 Wolf's Bite, "If the target is a creature, it must succeed on a DC 11 Strength saving throw or
    /// be knocked prone"; the 2024 Wolf's, "If the target is a Medium or smaller creature, it has the Prone condition" (no
    /// save). The 2014 Brown Bear and the 2024 Giant Spider carry none (the 2024 Giant Spider's poison is a plain second
    /// damage part, 1d8 + 3 piercing plus 2d6 poison).
    /// </summary>
    [Fact]
    public void For_TheWolfsBiteKnocksProne_AsEachEditionWritesIt()
    {
        var wolf2014 = WildShapeForms.For(2, "2014")!.Form.Attacks.Single();
        Assert.Contains("must succeed on a DC 11 Strength saving throw or be knocked prone", Monster("2014", "wolf").GetProperty("actions")[0].GetProperty("desc").GetString(), StringComparison.Ordinal);
        Assert.Equal(("prone", "str", 11, (string?)null), (wolf2014.Condition, wolf2014.SaveAbility, wolf2014.SaveDc, wolf2014.MaxSize));

        var wolf2024 = WildShapeForms.For(2, "2024")!.Form.Attacks.Single();
        Assert.Contains("If the target is a Medium or smaller creature, it has the Prone condition", Monster("2024", "wolf").GetProperty("actions")[0].GetProperty("desc").GetString(), StringComparison.Ordinal);
        Assert.Equal(("prone", (string?)null, 0, "Medium"), (wolf2024.Condition, wolf2024.SaveAbility, wolf2024.SaveDc, wolf2024.MaxSize));

        Assert.All(WildShapeForms.For(8, "2014")!.Form.Attacks.Concat(WildShapeForms.For(8, "2024")!.Form.Attacks), a => Assert.Null(a.Condition));
    }

    /// <summary>
    /// Uses and the edition's rule. 2014: "You can use this feature twice" (one fight is one rest period), Archdruid at 20
    /// "an unlimited number of times"; the action; the beast's hit points as temporary hit points. 2024: the levels file's
    /// <c>wild_shape_uses</c>; a Bonus Action; temporary hit points equal to the druid level; the form ends when
    /// Incapacitated. Below 2 there is no Wild Shape. The 2014 levels file gives <c>wild_shape_max_cr</c> 1 from level 7,
    /// a data error against the feature "wild-shape-cr-1-or-below" at level 8 (the Beast Shapes table: 2nd, 4th, 8th);
    /// the forms follow the feature, so level 7 is still the Ape.
    /// </summary>
    [Fact]
    public void For_UsesCostAndHitPoints_ByEdition()
    {
        Assert.Null(WildShapeForms.For(1, "2014"));
        Assert.Null(WildShapeForms.For(1, "2024"));
        for (var level = 2; level <= 20; level++)
        {
            var old = WildShapeForms.For(level, "2014")!;
            Assert.Equal(level == 20 ? WildShapeForms.Unlimited : 2, old.Uses);
            Assert.Equal((CastTime.Action, true, old.Form.Hp, false), (old.Cost, old.HpAsTempHp, old.TempHp, old.EndsOnIncapacitated));

            var now = WildShapeForms.For(level, "2024")!;
            var row = Records("2024", "5e-SRD-Levels.json").Single(l =>
                l.GetProperty("class").GetProperty("index").GetString() == "druid" && !l.TryGetProperty("subclass", out _) && l.GetProperty("level").GetInt32() == level);
            Assert.Equal(row.GetProperty("class_specific").GetProperty("wild_shape_uses").GetInt32(), now.Uses);
            Assert.Equal((CastTime.BonusAction, false, level, true), (now.Cost, now.HpAsTempHp, now.TempHp, now.EndsOnIncapacitated));
        }

        var features = Records("2014", "5e-SRD-Features.json");
        Assert.Equal(8, features.Single(f => f.GetProperty("index").GetString() == "wild-shape-cr-1-or-below").GetProperty("level").GetInt32());
        var level7 = Records("2014", "5e-SRD-Levels.json").Single(l =>
            l.GetProperty("class").GetProperty("index").GetString() == "druid" && !l.TryGetProperty("subclass", out _) && l.GetProperty("level").GetInt32() == 7);
        Assert.Equal(1, level7.GetProperty("class_specific").GetProperty("wild_shape_max_cr").GetDouble());
        Assert.Equal("Ape", WildShapeForms.For(7, "2014")!.Form.Name);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // W2: the entry rule, directly (no fight).
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// <see cref="Fight.ShouldEnterForm"/>: V_form ≥ V_alt over this turn and the next. A_this is 0 when a setup already
    /// spent the Action, else max(D, P(true)); A_next counts no slot after a slot turn (entering keeps that slot for later),
    /// else max(D, P(true)). The rows are the contract's worked cases.
    /// </summary>
    [Theory]
    // 2024 level 5: Call Lightning took the Action; 0 + 14.4 + 5 = 19.4 against 0 + 27.9 (Thunderwave at 3rd next turn).
    [InlineData(false, true, 14.4, 14.4, 27.9, 0, 5, false)]
    // 2024 level 4, round 1: 8.5 + 8.5 + 4 = 21.0 against Thunderwave 20.3 + Produce Flame 3.8 = 24.1.
    [InlineData(false, false, 8.5, 3.8, 20.3, 0, 4, false)]
    // 2014 level 4, round 1: Ape 10.1 + Buffer 19 = 29.1 against 20.3 + 3.8 = 24.1.
    [InlineData(true, false, 10.1, 3.8, 20.3, 0, 19, true)]
    // 2014 entry needs the Action.
    [InlineData(true, true, 10.1, 3.8, 20.3, 0, 19, false)]
    // 2024 with the Action spent and no slot plan: the bolt in form plus the Buffer beats the bolt alone (19.4 > 14.4).
    [InlineData(false, true, 14.4, 14.4, 0, 0, 5, true)]
    public void ShouldEnterForm_TheWorkedCases(bool e2014, bool actionSpent, double f, double d, double pSlot, double pNoSlot, double buffer, bool enters)
    {
        Assert.Equal(enters, Fight.ShouldEnterForm(e2014, actionSpent, f, d, pSlot, pNoSlot, buffer));
    }

    /// <summary>
    /// A_next is max(D, P(true)) when this turn's Action did not go to a slot: a setup that took the Action leaves next
    /// turn's slot in V_alt (the 2024 level 5 case is false, not true as it would be with V_alt 0), and a turn whose best
    /// option was the cantrip counts the slot next turn.
    /// </summary>
    [Fact]
    public void ShouldEnterForm_ANextCountsASlotUnlessThisTurnSpentOne()
    {
        // Action spent: V_alt = max(D, P(true)) = 27.9, so 27.8 + 0.1 loses and 27.9 ties (enters).
        Assert.False(Fight.ShouldEnterForm(false, true, 27.8, 0, 27.9, 0, 0));
        Assert.True(Fight.ShouldEnterForm(false, true, 27.9, 0, 27.9, 0, 0));

        // Unspent, P(true) ≤ D (the cantrip wins this turn): A_next = max(D, P(true)) = 10, V_alt = 20.
        Assert.False(Fight.ShouldEnterForm(true, false, 10, 10, 10, 0, 9.9));
        Assert.True(Fight.ShouldEnterForm(true, false, 10, 10, 10, 0, 10));

        // Unspent, P(true) > D: A_next = max(D, P(false)) = 4, V_alt = 24.
        Assert.True(Fight.ShouldEnterForm(true, false, 12, 3, 20, 4, 12));
        Assert.False(Fight.ShouldEnterForm(true, false, 12, 3, 20, 4, 11.9));
    }

    // ------------------------------------------------------------------------------------------------------------------
    // W2: entering in a fight.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// A level 2 druid alone against two Ogres enters in round 1: 2014 with its Action (Wolf ≈ 5.1 + the Wolf's 11 hit
    /// points ≈ 16.1, against Produce Flame twice ≈ 7.2), 2024 with its Bonus Action, biting with the Action that same
    /// turn (2 × 4.0 + 2 temporary HP ≈ 10.0, against ≈ 7.2). The temporary hit points are each edition's: the beast's 11,
    /// or the druid level.
    /// </summary>
    [Theory]
    [InlineData("2014", 11)]
    [InlineData("2024", 2)]
    public void Level2AloneAgainstTwoOgres_EntersInRound1_WithTheEditionsCostAndTempHp(string edition, int tempHp)
    {
        var (fight, druid, log) = Begin(2, edition);
        Assert.Equal(0, druid.TempHp);

        fight.TakeTurn(druid);

        var text = Text(log);
        Assert.True(druid.Form!.InForm, text);
        Assert.Equal((1, 1, 1), (druid.Form.EntriesThisFight, druid.Form.FirstEntryRound, druid.Form.UsesLeft));
        Assert.Equal(tempHp, druid.TempHp);
        Assert.DoesNotContain("Produce Flame", text, StringComparison.Ordinal);
        if (edition == "2014")
        {
            Assert.Contains("Wild Shape (Action): Wolf form", text, StringComparison.Ordinal);
            Assert.DoesNotContain("(Wolf form)", text, StringComparison.Ordinal); // the Action went to the shape
        }
        else
        {
            Assert.Contains("Wild Shape (Bonus Action): Wolf form", text, StringComparison.Ordinal);
            Assert.Contains("Bite (Wolf form) vs Ogre", text, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// A 2014 level 4 druid alone against two Ogres enters in round 1 (Ape ≈ 10.1 + Buffer 19 ≈ 29.1, against Produce
    /// Flame twice ≈ 7.7). The Buffer is min(the Ape's 19 hit points, 2 × Share), where Share is the Ogres' expected damage
    /// per round from their own <see cref="CombatantTemplate.Threat"/> (2 × 0.65 × 13 = 16.9 against AC 14) over one
    /// front-liner, the druid in form.
    /// </summary>
    [Fact]
    public void Level4In2014_AloneAgainstTwoOgres_EntersInRound1_TheBufferFromTheOgresThreat()
    {
        var (fight, druid, log) = Begin(4, "2014");
        var threat = fight.Creatures.Where(c => c.Side != druid.Side).Sum(c => c.T.Threat);
        Assert.Equal(16.9, threat, 9);

        var inputs = Inputs(fight, druid);
        Assert.Equal(threat, inputs.Share, 9);
        Assert.Equal(Math.Min(19, 2 * threat), inputs.Buffer, 9);
        Assert.Equal(19, inputs.Buffer, 9);
        Assert.Equal(2 * ((0.70 * 6.5) + (0.05 * 10)), inputs.F, 9); // two Fists, +5 against AC 11: 0.70 hit, 0.05 crit
        Assert.True(inputs.D < inputs.F);
        Assert.Equal((0.0, 0.0), (inputs.PSlot, inputs.PNoSlot)); // no slot plan: the DSL options alone

        fight.TakeTurn(druid);

        Assert.True(druid.Form!.InForm, Text(log));
        Assert.Equal(19, druid.TempHp);
        Assert.Contains("Wild Shape (Action): Ape form", Text(log), StringComparison.Ordinal);
    }

    /// <summary>
    /// Share halves with a second front-liner on the druid's side: a fighter beside it draws half of the Ogres' attacks. With
    /// the fighter at the druid's AC 14 the Ogres' Threat is the same 16.9, so Share falls from 16.9 to 8.45 and the Buffer
    /// from min(19, 33.8) = 19 to min(19, 16.9) = 16.9: a druid with a front line to stand behind enters less.
    /// </summary>
    [Fact]
    public void Share_HalvesWithAFighterBesideTheDruid()
    {
        var fighter = SimKit.Pc(SimKit.Fighter2024, hp: 44, ac: 14, name: "Fighter");
        var (alone, druid, _) = Begin(4, "2014");
        var (beside, other, _) = Begin(4, "2014", allies: [fighter]);
        Assert.True(beside.Named("Fighter").Front && !other.Front);
        var threat = beside.Creatures.Where(c => c.Side != other.Side).Sum(c => c.T.Threat);
        Assert.Equal(16.9, threat, 9);

        var lone = Inputs(alone, druid);
        var shared = Inputs(beside, other);

        Assert.Equal(threat / 2, shared.Share, 9);
        Assert.Equal(lone.Share / 2, shared.Share, 9);
        Assert.Equal((19, 16.9), (Math.Round(lone.Buffer, 9), Math.Round(shared.Buffer, 9)));
    }

    /// <summary>
    /// A 2024 level 5 druid alone against two Ogres casts Call Lightning with its round 1 Action (≈ 14.0 a bolt beats the
    /// Ape's two turns plus 5 temporary HP, ≈ 20.9 against ≈ 28). Then, with that Action spent and no plan, the Bonus Action
    /// Wild Shape pays (the bolt in form plus the Buffer, ≈ 19.0, beats the bolt alone, ≈ 14.0), and in form it keeps
    /// calling the bolt: "shapeshifting doesn't break your Concentration or otherwise interfere with a spell you've
    /// already cast".
    /// </summary>
    [Fact]
    public void Level5In2024_AfterCallLightningTookTheAction_EntersWithTheBonusAction_AndKeepsCallingTheBolt()
    {
        var (fight, druid, log) = Begin(5, "2024");

        fight.TakeTurn(druid);

        var round1 = Text(log);
        Assert.Contains("casts Call Lightning", round1, StringComparison.Ordinal);
        Assert.True(druid.Form!.InForm, round1);
        Assert.Contains("Wild Shape (Bonus Action): Ape form", round1, StringComparison.Ordinal);
        Assert.True(round1.IndexOf("casts Call Lightning", StringComparison.Ordinal) < round1.IndexOf("Wild Shape", StringComparison.Ordinal));
        var token = druid.ConcentrationToken;
        Assert.NotEqual(0, token);
        Assert.Equal(5, druid.TempHp);

        fight.TakeTurn(druid);

        var round2 = Text(log)[round1.Length..];
        Assert.Contains("casts Call Lightning", round2, StringComparison.Ordinal);
        Assert.DoesNotContain("(Ape form)", round2, StringComparison.Ordinal);
        Assert.True(druid.Form.InForm);
        Assert.Equal(token, druid.ConcentrationToken);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // W2-W3: in form.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// In form the creature's own AC and Str/Dex/Con saves are the beast's (Int/Wis/Cha stay the druid's), and the engine
    /// reads them: an Ogre's attack meets the Ape's AC 12, and a Strength save adds the Ape's +3, not the druid's −1. The
    /// shared template never changes (it is read by every fight on every thread).
    /// </summary>
    [Fact]
    public void InForm_TheFormsAcAndSavesAreUsed_TheTemplateIsUntouched()
    {
        var shover = TestStatBlocks.Create("Shover", 11, 59, "7d10+21", (19, 8, 16, 5, 7, 7),
            [TestStatBlocks.SaveAction("Shove", "str", 30, "1d4", "bludgeoning")]);
        var (fight, druid, log) = Begin(4, "2014", enemies: [SimKit.Monster(TestStatBlocks.Ogre), SimKit.Monster(shover)]);
        var own = druid.Saves.ToArray();
        Assert.Equal((14, -1), (druid.Ac, druid.Saves[0]));

        fight.EnterForm(druid, druid.Form!);

        Assert.Equal(12, druid.Ac);
        Assert.Equal([3, 2, 2, own[3], own[4], own[5]], druid.Saves);
        Assert.Equal(14, druid.T.ArmorClass);
        Assert.Equal(own, druid.T.Saves);

        var before = Text(log).Length;
        fight.TakeTurn(fight.Named("Ogre"));
        fight.TakeTurn(fight.Named("Shover"));
        var text = Text(log)[before..];
        Assert.Contains("vs AC 12 ", text, StringComparison.Ordinal);
        Assert.Matches(new Regex(@"str save d20 \d+\+3 = "), text);
    }

    /// <summary>
    /// A druid in form is a front-liner for targeting: "A melee attack reaches the front line, or anyone when the front line
    /// is down". Two back-line casters are both in an Ogre's reach until the druid takes a form; then only the druid is.
    /// </summary>
    [Fact]
    public void InForm_TheDruidIsAFrontLiner()
    {
        var caster = SimKit.Pc(
            """{ "name": "Caster", "edition": "2014", "level": 4, "abilities": {"int": 16}, "attacks": [{ "name": "Fire Bolt", "to_hit": {"ability": "int"}, "damage": "1d10", "damage_type": "fire", "ability_to_damage": false, "properties": ["ranged", "spell"] }] }""",
            hp: 30, ac: 12, name: "Caster");
        var (fight, druid, _) = Begin(4, "2014", allies: [caster]);
        var ogre = fight.Creatures.First(c => c.Side != druid.Side);
        var other = fight.Named("Caster");
        Assert.True(!druid.Front && !other.Front && fight.Reachable(ogre, other, melee: true));

        fight.EnterForm(druid, druid.Form!);

        Assert.True(druid.Front);
        Assert.True(fight.Reachable(ogre, druid, melee: true));
        Assert.False(fight.Reachable(ogre, other, melee: true));
    }

    /// <summary>
    /// No casting in form: 2014 "You can't cast spells"; 2024 "You can't cast spells". A druid in form at 1 HP does not cast
    /// Cure Wounds, and with no concentration held it does not cast Call Lightning anew: it attacks with the beast.
    /// </summary>
    [Theory]
    [InlineData("2014")]
    [InlineData("2024")]
    public void InForm_NoCasting(string edition)
    {
        var (fight, druid, log) = Begin(5, edition);
        fight.EnterForm(druid, druid.Form!);
        druid.Hp = 1;
        Assert.True(Fight.FormBlocksCasting(druid));

        fight.TakeTurn(druid);

        var text = Text(log);
        Assert.DoesNotContain("Cure Wounds", text, StringComparison.Ordinal);
        Assert.DoesNotContain("casts ", text, StringComparison.Ordinal);
        Assert.Contains("Fist (Ape form) vs Ogre", text, StringComparison.Ordinal);
        Assert.Equal(0, druid.ConcentrationToken);
    }

    /// <summary>
    /// A held Call Lightning bolt is chosen in form when it beats the beast's routine: "Transforming doesn't break your
    /// concentration … or prevent you from taking actions that are part of a spell, such as call lightning". Against an
    /// Ogre the bolt (≈ 14) beats the Ape (≈ 10.1); against a lightning-immune Ogre the Ape attacks instead.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InForm_AHeldCallLightningBolt_IsChosenWhenItBeatsTheRoutine(bool immune)
    {
        var block = immune
            ? TestStatBlocks.Create("Ogre", 11, 59, "7d10+21", (19, 8, 16, 5, 7, 7), [TestStatBlocks.Attack("Greatclub", 6, "2d8+4", "bludgeoning")],
                size: "Large", immunities: [new DamageAdjustment("lightning", null, "lightning")])
            : TestStatBlocks.Ogre;
        var (fight, druid, log) = Begin(5, "2014", enemies: [SimKit.Monster(block)], start: new CombatantStart { Concentration = "Call Lightning" });
        Assert.NotEqual(0, druid.ConcentrationToken);
        fight.EnterForm(druid, druid.Form!);
        var before = Text(log).Length;

        fight.TakeTurn(druid);

        var text = Text(log)[before..];
        Assert.Equal(!immune, text.Contains("casts Call Lightning", StringComparison.Ordinal));
        Assert.Equal(immune, text.Contains("Fist (Ape form)", StringComparison.Ordinal));
        Assert.True(druid.Form!.InForm && druid.ConcentrationToken != 0);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // W4: ending and re-entry.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// 2014 carry-over: "if you revert as a result of dropping to 0 hit points, any excess damage carries over to your
    /// normal form". 25 damage on the Ape (19 hit points as temporary HP) ends the form and takes 6 from the druid, whose
    /// front line, AC and saves are its own again.
    /// </summary>
    [Fact]
    public void In2014_ZeroBeastHitPoints_EndsTheForm_AndTheExcessCarriesOver()
    {
        var (fight, druid, log) = Begin(4, "2014");
        var own = druid.Saves.ToArray();
        var hp = druid.Hp;
        fight.EnterForm(druid, druid.Form!);

        fight.ApplyDamage(null, druid, Scripted.Damage(18), false, false, false, false, false);
        Assert.True(druid.Form!.InForm);
        Assert.Equal((1, hp), (druid.TempHp, druid.Hp));

        fight.ApplyDamage(null, druid, Scripted.Damage(7), false, false, false, false, false);

        Assert.False(druid.Form.InForm);
        Assert.Equal((0, hp - 6), (druid.TempHp, druid.Hp));
        Assert.Equal((false, 14), (druid.Front, druid.Ac));
        Assert.Equal(own, druid.Saves);
        var text = Text(log);
        Assert.Contains("leaves its Ape form (the beast's hit points are gone)", text, StringComparison.Ordinal);

        // Lane POLISH P12 (check FORM W3): the hit that ends the form is logged first, then the form ending.
        var takes = text.IndexOf(" takes 7 slashing", StringComparison.Ordinal);
        Assert.InRange(takes, 0, text.IndexOf("leaves its Ape form", StringComparison.Ordinal));
    }

    /// <summary>
    /// How each edition's form ends short of its hit points: 2024 "until you … have the Incapacitated condition", so a
    /// Stunned druid reverts (keeping its temporary hit points, which are its own in 2024); 2014 reverts "if you fall
    /// unconscious", so Stunned keeps the beast and Unconscious ends it, taking the beast's hit points with it.
    /// </summary>
    [Fact]
    public void Ending_2024OnIncapacitated_2014OnlyOnUnconscious()
    {
        var stunned = new ConditionTemplate { Condition = Cond.Stunned, Duration = DurationKind.Rounds, Rounds = 1 };
        var asleep = new ConditionTemplate { Condition = Cond.Unconscious, Duration = DurationKind.Rounds, Rounds = 1 };

        var (now, druid2024, _) = Begin(4, "2024");
        now.EnterForm(druid2024, druid2024.Form!);
        now.AddCondition(null, druid2024, stunned, 0);
        Assert.False(druid2024.Form!.InForm);
        Assert.Equal((false, druid2024.T.ArmorClass, 4), (druid2024.Front, druid2024.Ac, druid2024.TempHp));

        var (old, druid2014, _) = Begin(4, "2014");
        old.EnterForm(druid2014, druid2014.Form!);
        old.AddCondition(null, druid2014, stunned, 0);
        Assert.True(druid2014.Form!.InForm);
        old.AddCondition(null, druid2014, asleep, 0);
        Assert.False(druid2014.Form.InForm);
        Assert.Equal((false, druid2014.T.ArmorClass, 0), (druid2014.Front, druid2014.Ac, druid2014.TempHp));
    }

    /// <summary>
    /// 2024: a drop to 0 HP ends the form (unconscious is incapacitated); the druid's own hit points took the damage once
    /// the temporary hit points were gone.
    /// </summary>
    [Fact]
    public void In2024_ADropToZero_EndsTheForm()
    {
        var (fight, druid, _) = Begin(4, "2024");
        fight.EnterForm(druid, druid.Form!);

        fight.ApplyDamage(null, druid, Scripted.Damage(druid.Hp + druid.TempHp), false, false, false, false, false);

        Assert.True(druid.Down);
        Assert.False(druid.Form!.InForm);
        Assert.False(druid.Front);
    }

    /// <summary>
    /// Re-entry: while uses remain, a druid whose form ended takes it again by the same rule; with none left it stays
    /// itself. A 2014 druid has two uses, so it enters twice and not a third time. The counters WIRE reads count it.
    /// </summary>
    [Fact]
    public void ReEntry_WhileUsesRemain()
    {
        var (fight, druid, _) = Begin(4, "2014");
        var hp = druid.Hp;

        fight.TakeTurn(druid);
        Assert.True(druid.Form!.InForm);
        fight.ApplyDamage(null, druid, Scripted.Damage(19), false, false, false, false, false);
        Assert.False(druid.Form.InForm);

        fight.TakeTurn(druid);
        Assert.True(druid.Form.InForm);
        Assert.Equal((2, 0, 1), (druid.Form.EntriesThisFight, druid.Form.UsesLeft, druid.Form.FirstEntryRound));
        fight.ApplyDamage(null, druid, Scripted.Damage(19), false, false, false, false, false);

        fight.TakeTurn(druid);
        Assert.False(druid.Form.InForm);
        Assert.Equal(2, druid.Form.EntriesThisFight);
        Assert.Equal(hp, druid.Hp);
    }

    /// <summary>The counters reset per fight: a fresh fight starts out of form with every use (2014 Archdruid: unlimited).</summary>
    [Fact]
    public void Reset_StartsOutOfFormWithEveryUse()
    {
        var (fight, druid, _) = Begin(20, "2014");
        Assert.Equal(WildShapeForms.Unlimited, druid.Form!.UsesLeft);
        fight.EnterForm(druid, druid.Form);
        Assert.Equal(WildShapeForms.Unlimited, druid.Form.UsesLeft);

        fight.Begin(Seed + 1);

        Assert.Equal((false, WildShapeForms.Unlimited, 0, 0), (druid.Form.InForm, druid.Form.UsesLeft, druid.Form.EntriesThisFight, druid.Form.FirstEntryRound));
        Assert.Equal((false, druid.T.ArmorClass, 0), (druid.Front, druid.Ac, druid.TempHp));
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Statistical (4 SE): the form's damage is the stat block's closed form.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// A 2014 Wolf's Bite (+4, 2d4 + 2) against AC 13: a hit on 9 or more (0.60, a natural 20 a critical hit, 0.05) deals
    /// 0.55 × 7 + 0.05 × 12 = 4.45 a turn. The target is immune to Prone, so the Bite's rider never gives Advantage and the
    /// closed form is the plain one. 40,000 form Actions land within 4 standard errors.
    /// </summary>
    [Fact]
    public void WolfForm2014_DamagePerTurn_IsTheClosedForm()
    {
        var target = TestStatBlocks.Create("Target", 13, 1_000_000, "1d4", (10, 10, 10, 10, 10, 10), [TestStatBlocks.Attack("Poke", -10, "1", "bludgeoning")],
            conditionImmunities: ["prone"]);
        var (fight, druid, _) = Begin(2, "2014", enemies: [SimKit.Monster(target)]);
        var wolf = fight.Named("Target");
        fight.EnterForm(druid, druid.Form!);
        const int n = 40_000;
        var sum = 0.0;
        var squares = 0.0;
        for (var i = 0; i < n; i++)
        {
            var before = druid.DealtRaw;
            Assert.True(fight.FormAction(druid, druid.Pc!, druid.Pc!.Turn));
            var dealt = (double)(druid.DealtRaw - before);
            sum += dealt;
            squares += dealt * dealt;
        }

        var mean = sum / n;
        var se = Math.Sqrt(((squares / n) - (mean * mean)) / n);
        const double exact = (0.55 * 7) + (0.05 * 12);
        Assert.True(Math.Abs(mean - exact) < 4 * se, $"mean {mean:F4}, closed form {exact:F4}, SE {se:F4}");
        Assert.False(wolf.Has(Cond.Prone));
    }
}
