using System.Text.Json;
using System.Text.RegularExpressions;
using DndMcp.Domain.Encounters;
using DndMcp.Domain.Simulation;
using Xunit;
using K = DndMcp.Domain.Simulation.StatBlockValues;

namespace DndMcp.Tests.Simulation.Stage3;

/// <summary>
/// Stage 3, lane BLOCK-A: <see cref="CustomStatBlocks.Build"/>, the converter from <c>custom_monsters</c> to stat blocks
/// (U-BLOCK 2.2-2.7; contract BA1-BA5). Rules cited by file: 2024 5e-SRD-Monsters.json "ogre" (a custom copy of it is the
/// base for the edit tests), 2014 5e-SRD-Monsters.json "troll" (regeneration text), "mind-flayer" is not in either SRD (P04's
/// blocks are the numbers a model would send, not checked data).
/// </summary>
public class CustomStatBlocksTests
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
    };

    internal static CustomStatBlockSpec Spec(string json) => JsonSerializer.Deserialize<CustomStatBlockSpec>(json, Json)!;

    private sealed record Built(IReadOnlyList<StatBlock> Blocks, List<string> Problems, List<string> Notes)
    {
        public StatBlock Block => Blocks.Single();
    }

    private static Built Build(string json, StatBlock? basis = null, string edition = "2024") => BuildAll([json], [basis], edition);

    private static Built BuildAll(IReadOnlyList<string> json, IReadOnlyList<StatBlock?>? bases = null, string edition = "2024")
    {
        var problems = new List<string>();
        var notes = new List<string>();
        var blocks = CustomStatBlocks.Build(json.Select(Spec).ToList(), bases ?? json.Select(_ => (StatBlock?)null).ToList(), edition, problems, notes);
        return new Built(blocks, problems, notes);
    }

    // P03 (U-BLOCK 3.1): the Ash Revenant, a homebrew boss with exact recharge, three qualified resistances and LR 2.
    private const string AshRevenant = """
        {"name": "Ash Revenant", "ac": 16, "hp": 150, "resistances": ["fire", "nonmagical"],
         "legendary_resistance": 2, "multiattack": [{"Claw": 3}],
         "actions": [
           {"name": "Claw", "to_hit": 8, "damage": "2d8+5", "damage_type": "slashing"},
           {"name": "Cinder Breath", "save": {"ability": "dex", "dc": 16}, "damage": "12d6", "damage_type": "fire",
            "area": {"shape": "cone", "size": 30}, "recharge": "5-6"}]}
        """;

    // P04's two blocks, as the trial would send them.
    private const string MindFlayer = """
        {"name": "Mind Flayer", "cr": 7, "ac": 15, "hp": 71,
         "abilities": {"str": 11, "dex": 12, "con": 12, "int": 19, "wis": 17, "cha": 17}, "saves": {"int": 7, "wis": 6, "cha": 6},
         "traits": ["magic_resistance"],
         "actions": [
          {"name": "Tentacles", "to_hit": 7, "damage": "2d10+4", "damage_type": "psychic",
           "riders": [{"condition": {"name": "grappled", "ends": "escape", "escape_dc": 15}},
                      {"save": {"ability": "int", "dc": 15}, "condition": {"name": "stunned", "ends": "escape", "escape_dc": 15}}]},
          {"name": "Mind Blast", "save": {"ability": "int", "dc": 15}, "damage": "4d8+4", "damage_type": "psychic",
           "area": {"shape": "cone", "size": 60}, "condition": {"name": "stunned", "ends": "save", "rounds": 10}, "recharge": "5-6"}],
         "not_modelled": ["Extract Brain: kills a grappled, incapacitated humanoid", "Innate Spellcasting: Dominate Monster, Plane Shift"]}
        """;

    private const string IntellectDevourer = """
        {"name": "Intellect Devourer", "cr": 2, "size": "Tiny", "ac": 12, "hp": 21,
         "abilities": {"str": 6, "dex": 14, "con": 13, "int": 12, "wis": 11, "cha": 10},
         "traits": ["magic_resistance"], "multiattack": [{"Claws": 1, "Devour Intellect": 1}],
         "actions": [
          {"name": "Claws", "to_hit": 4, "damage": "2d4+2", "damage_type": "slashing"},
          {"name": "Devour Intellect", "save": {"ability": "int", "dc": 12, "on_success": "none"}, "damage": "2d10", "damage_type": "psychic"}],
         "not_modelled": ["Devour Intellect: Intelligence to 0 and stunned when 3d6 beats it", "Body Thief"]}
        """;

    // ---- BA1: the mapping --------------------------------------------------------------------------------------------

    [Fact]
    public void Build_AshRevenant_MapsEveryFieldAndDefaultsTheRest()
    {
        var built = Build(AshRevenant);
        Assert.Empty(built.Problems);
        var b = built.Block;

        Assert.Equal(["Ash Revenant"], [b.Name]);
        Assert.Matches(@"^custom/[0-9a-f]{8}/ash-revenant$", b.Ref);
        Assert.Equal(("2024", "Medium", "creature"), (b.Edition, b.Size, b.CreatureType));
        Assert.Equal((16, 150), (b.ArmorClass, b.HitPoints));
        Assert.False(b.HitDice.HasDice); // a flat formula: "enemy_hp roll" uses the average
        Assert.All(DndMcp.Domain.Features.DslValues.Abilities.All, a => Assert.Equal((10, 0), (b.Abilities.Score(a), b.SaveBonuses[a])));
        Assert.Equal(0, b.InitiativeBonus);
        Assert.Equal(30, Assert.Single(b.Speeds).Value);
        Assert.Equal(ChallengeRatingTables.Xp(b.ChallengeRating), b.Xp);
        Assert.Equal(ChallengeRatingTables.ProficiencyBonus(b.ChallengeRating), b.ProficiencyBonus);

        // Fire, and bludgeoning, piercing and slashing from nonmagical attacks: three qualified entries (the werewolf trap).
        Assert.Contains(b.Resistances, r => r is { DamageType: "fire", Qualifier: null });
        Assert.Equal(["bludgeoning", "piercing", "slashing"], b.Resistances.Where(r => r.Qualifier == K.DamageQualifiers.Nonmagical).Select(r => r.DamageType).Order());

        // Legendary Resistance 2: the count and the trait with its uses.
        Assert.Equal(2, b.LegendaryResistance);
        Assert.Equal(2, b.Trait(K.TraitKinds.LegendaryResistance)!.Uses);

        var claw = b.Actions.Single(a => a.Name == "Claw");
        Assert.Equal((K.ActionKinds.Attack, 8, K.AttackRanges.Melee), (claw.Kind, claw.AttackBonus, claw.Range));
        Assert.Equal(("2d8+5", "slashing"), (claw.Damage.Single().Dice.Text, claw.Damage.Single().DamageType));
        var breath = b.Actions.Single(a => a.Name == "Cinder Breath");
        Assert.Equal((K.ActionKinds.Save, "dex", 16, K.OnSuccess.Half), (breath.Kind, breath.Save!.Ability, breath.Save.Dc, breath.Save.OnSuccess));
        Assert.Equal(new AreaSpec(K.Shapes.Cone, 30), breath.Area);
        Assert.Equal(new UsageSpec(K.UsageKinds.Recharge, RechargeMin: 5), breath.Usage);
        var routine = Assert.Single(b.Multiattacks);
        Assert.Equal([new ActionUse("Claw", 3)], routine.Steps);
        Assert.Null(b.Legendary);
        Assert.Empty(b.Warnings);
    }

    [Fact]
    public void Build_WithoutACr_EstimatesItFromHpAndSaysSo()
    {
        var built = Build(AshRevenant);
        var cr = built.Block.ChallengeRating;
        var expected = $"Ash Revenant (custom_monsters item 1): no cr given, so CR {cr} (the typical HP nearest 150) sets its XP and proficiency bonus.";
        Assert.Contains(expected, built.Notes);
        Assert.Contains(built.Block.Notes, n => n.StartsWith("No cr given: CR " + cr, StringComparison.Ordinal));
        // P03 gives no abilities and no saves: the second note, so every save is +0 is no secret (review S17).
        Assert.Contains("Ash Revenant (custom_monsters item 1): no abilities or saves given, so every save is +0 and initiative +0.", built.Notes);
        Assert.Equal(2, built.Notes.Count);
    }

    [Fact]
    public void Build_WithACrAndAbilities_PrintsNoNoteAndTakesXpAndProficiencyFromTheTables()
    {
        var built = Build("""{"name": "Wight", "cr": "1/2", "ac": 12, "hp": 22, "abilities": {"str": 15, "dex": 14}, "actions": [{"name": "Hit", "to_hit": 4, "damage": "1d8+2", "damage_type": "slashing"}]}""");
        Assert.Empty(built.Problems);
        Assert.Empty(built.Notes);
        var b = built.Block;
        Assert.Equal(("1/2", ChallengeRatingTables.Xp(ChallengeRating.Parse("1/2")), 2), (b.ChallengeRating.ToString(), b.Xp, b.ProficiencyBonus));
        Assert.Equal(2, b.InitiativeBonus); // the Dex modifier
        Assert.Equal(2, b.SaveBonuses["dex"]);
        Assert.Equal(0, b.SaveBonuses["con"]);
    }

    [Theory]
    [InlineData("5", "5")]
    [InlineData("\"1/4\"", "1/4")]
    [InlineData("0.5", "1/2")]
    [InlineData("\"CR 3\"", "3")]
    public void Build_CrAsANumberOrAFraction_Parses(string cr, string expected)
    {
        var built = Build($$"""{"name": "X", "cr": {{cr}}, "ac": 12, "hp": 22, "actions": [{"name": "Hit", "to_hit": 4, "damage": "1d8", "damage_type": "slashing"}]}""");
        Assert.Empty(built.Problems);
        Assert.Equal(expected, built.Block.ChallengeRating.ToString());
    }

    [Fact]
    public void Build_HitDice_GiveTheAverageAndRollWhenHpIsAbsent()
    {
        var built = Build("""{"name": "X", "cr": 2, "ac": 11, "hit_dice": "7d10+21", "actions": [{"name": "Hit", "to_hit": 6, "damage": "2d8+4", "damage_type": "bludgeoning"}]}""");
        Assert.Empty(built.Problems);
        Assert.Equal((59, "7d10+21", true), (built.Block.HitPoints, built.Block.HitDice.Text, built.Block.HitDice.HasDice));

        var both = Build("""{"name": "X", "cr": 2, "ac": 11, "hp": 60, "hit_dice": "7d10+21", "actions": [{"name": "Hit", "to_hit": 6, "damage": "2d8+4", "damage_type": "bludgeoning"}]}""");
        Assert.Equal((60, true), (both.Block.HitPoints, both.Block.HitDice.HasDice));
    }

    [Fact]
    public void Build_P04_BothBlocksBuildWithNoProblem()
    {
        var built = BuildAll([MindFlayer, IntellectDevourer]);
        Assert.Empty(built.Problems);
        Assert.Equal(["Mind Flayer", "Intellect Devourer"], built.Blocks.Select(b => b.Name));
        var flayer = built.Blocks[0];
        Assert.NotNull(flayer.Trait(K.TraitKinds.MagicResistance));
        Assert.Equal(7, flayer.SaveBonuses["int"]);
        Assert.Equal(1, flayer.InitiativeBonus); // Dex 12
        Assert.Equal(ChallengeRating.Parse("7"), flayer.ChallengeRating);
        Assert.Equal("Tiny", built.Blocks[1].Size);

        // Tentacles: a grapple that lasts until it is escaped, then a save that stuns until it is escaped.
        var tentacles = flayer.Actions.Single(a => a.Name == "Tentacles");
        Assert.Equal([K.EffectKinds.Condition, K.EffectKinds.Save], tentacles.OnHit.Select(e => e.Kind));
        Assert.Equal((K.Durations.UntilEscape, 15), (tentacles.OnHit[0].Condition!.Duration, tentacles.OnHit[0].Condition!.EscapeDc));
        Assert.Equal(("int", 15, "stunned"), (tentacles.OnHit[1].Save!.Ability, tentacles.OnHit[1].Save!.Dc, tentacles.OnHit[1].Condition!.Condition));

        // Mind Blast: stunned until a save, capped at ten rounds; the save does not halve (no damage on the condition).
        var blast = flayer.Actions.Single(a => a.Name == "Mind Blast");
        Assert.Equal((K.Durations.SaveEnds, 10), (blast.Condition!.Duration, blast.Condition.Rounds));
        Assert.Equal(("int", 15), (blast.Condition.SaveEnds!.Ability, blast.Condition.SaveEnds.Dc));
        Assert.Equal(K.OnSuccess.None, blast.Condition.SaveEnds.OnSuccess);
        Assert.Equal(new UsageSpec(K.UsageKinds.Recharge, RechargeMin: 5), blast.Usage);

        Assert.Equal(K.OnSuccess.None, built.Blocks[1].Actions.Single(a => a.Name == "Devour Intellect").Save!.OnSuccess);
        Assert.Equal([new ActionUse("Claws", 1), new ActionUse("Devour Intellect", 1)], built.Blocks[1].Multiattacks.Single().Steps);
    }

    // ---- BA2, BA3: not_modelled ------------------------------------------------------------------------------------

    [Fact]
    public void Build_NotModelled_BecomesATraitAndAWarning_ClassifiedAsADeclaredGap()
    {
        var flayer = BuildAll([MindFlayer, IntellectDevourer]).Blocks[0];
        Assert.Equal(["Extract Brain", "Innate Spellcasting"], flayer.Traits.Where(t => t.Kind == K.TraitKinds.NotModelled).Select(t => t.Name));
        Assert.Contains(flayer.Warnings, w => w == new NormalizationWarning(K.WarningCodes.NotModelled, "trait Extract Brain",
            "Given as not modelled in custom_monsters: kills a grappled, incapacitated humanoid."));
        var gaps = SimulationGaps.Classify(flayer);
        Assert.Equal("Extract Brain", Assert.Single(gaps).Feature);

        var devourer = BuildAll([MindFlayer, IntellectDevourer]).Blocks[1];
        Assert.Contains(devourer.Warnings, w => w.Where == "trait Body Thief" && w.Message == "Given as not modelled in custom_monsters: not simulated.");
        Assert.Equal(SimulationGaps.Kinds.Declared, SimulationGaps.Kinds.Order[^1]);
    }

    [Fact]
    public void Build_ADeclaredGap_IsNamedByItsTraitWhateverItsTextSays()
    {
        // The text mentions swallowing and petrification, which other kinds read; a declared gap is its own kind, named by the trait.
        var built = Build("""{"name": "X", "cr": 3, "ac": 12, "hp": 40, "actions": [{"name": "Hit", "to_hit": 4, "damage": "1d8", "damage_type": "slashing"}], "not_modelled": ["Gullet: swallow and petrify"]}""");
        var gap = Assert.Single(SimulationGaps.Classify(built.Block));
        Assert.Equal((SimulationGaps.Kinds.Declared, "Gullet"), (gap.Kind, gap.Feature));
    }

    [Fact]
    public void Build_ADeafeningCondition_GetsAnApproximatedWarning()
    {
        var built = Build("""{"name": "X", "cr": 3, "ac": 12, "hp": 40, "actions": [{"name": "Roar", "save": {"ability": "con", "dc": 13}, "condition": {"name": "deafened", "ends": "rounds", "rounds": 2}}]}""");
        Assert.Empty(built.Problems);
        var warning = Assert.Single(built.Block.Warnings);
        Assert.Equal((K.WarningCodes.Approximated, "Roar"), (warning.Code, warning.Where));
        Assert.Empty(SimulationGaps.Classify(built.Block));
    }

    // ---- traits ------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("magic_resistance", K.TraitKinds.MagicResistance)]
    [InlineData("pack_tactics", K.TraitKinds.PackTactics)]
    [InlineData("evasion", K.TraitKinds.Evasion)]
    [InlineData("magic_weapons", K.TraitKinds.MagicWeapons)]
    [InlineData("reckless", K.TraitKinds.Reckless)]
    [InlineData("blood_frenzy", K.TraitKinds.BloodFrenzy)]
    [InlineData("advantage_while_bloodied", K.TraitKinds.AdvantageWhileBloodied)]
    [InlineData("undead_fortitude", K.TraitKinds.UndeadFortitude)]
    [InlineData("greater_magic_resistance", K.TraitKinds.GreaterMagicResistance)]
    [InlineData("ignores_fields", K.TraitKinds.IgnoresFields)]
    [InlineData("hits_end_concentration", K.TraitKinds.HitsEndConcentration)]
    public void Build_EachTraitWord_MapsToItsKind(string word, string kind)
    {
        var built = Build($$"""{"name": "X", "cr": 3, "ac": 12, "hp": 40, "traits": ["{{word}}"], "actions": [{"name": "Hit", "to_hit": 4, "damage": "1d8", "damage_type": "slashing"}]}""");
        Assert.Empty(built.Problems);
        Assert.Equal(kind, Assert.Single(built.Block.Traits).Kind);
    }

    [Theory]
    [InlineData("Magic Resistance", K.TraitKinds.MagicResistance)]
    [InlineData("Pack Tactics", K.TraitKinds.PackTactics)]
    [InlineData("magic-weapons", K.TraitKinds.MagicWeapons)]
    public void Build_TraitWords_AreMatchedWithCaseSpacesAndHyphensIgnored(string word, string kind)
    {
        // Review S26: DslValueSet matching.
        var built = Build($$"""{"name": "X", "cr": 3, "ac": 12, "hp": 40, "traits": ["{{word}}"], "actions": [{"name": "Hit", "to_hit": 4, "damage": "1d8", "damage_type": "slashing"}]}""");
        Assert.Empty(built.Problems);
        Assert.Equal(kind, Assert.Single(built.Block.Traits).Kind);
        Assert.Single(built.Block.Traits);
    }

    [Fact]
    public void Build_TheAntiMagicCreatureFeaturesAndTheFeatureFields_MapToTheVocabulary()
    {
        var built = Build("""
            {"name": "X", "cr": 6, "ac": 15, "hp": 90, "abilities": {"str": 18, "dex": 12, "con": 16}, "traits": ["ignores_fields", "hits_end_concentration"],
             "absorbs_spells": {"max_level": 3, "temp_hp": 15}, "absorb_damage": ["fire", "lightning"],
             "regeneration": {"hp": 10, "stopped_by": ["acid", "fire"]}, "sneak_attack": "3d6", "martial_advantage": "2d6", "legendary_actions": 3,
             "actions": [
               {"name": "Ram", "to_hit": 7, "damage": "2d8+4", "damage_type": "bludgeoning",
                "charge": {"damage": "2d8", "damage_type": "bludgeoning", "save": {"ability": "str", "dc": 14}, "condition": {"name": "prone", "ends": "fight"}, "follow_up": "Stomp"},
                "drain": {"save": {"ability": "con", "dc": 13}, "damage_type": "necrotic", "heals_self": true}},
               {"name": "Stomp", "to_hit": 7, "damage": "2d6", "damage_type": "bludgeoning", "slot": "bonus_action"},
               {"name": "Sleep", "save": {"ability": "wis", "dc": 14}, "condition": {"name": "unconscious", "ends": "rounds", "rounds": 10, "ends_on_damage": true}, "spell_level": 3, "per_day": 2},
               {"name": "Lash", "use": "Ram", "legendary_cost": 2}]}
            """);
        Assert.Empty(built.Problems);
        var b = built.Block;
        Assert.NotNull(b.Trait(K.TraitKinds.IgnoresFields));
        Assert.NotNull(b.Trait(K.TraitKinds.HitsEndConcentration));
        var absorbs = b.Trait(K.TraitKinds.AbsorbsSpells)!;
        Assert.Equal((3, 15), (absorbs.MaxLevel, absorbs.Amount));
        Assert.Equal(["fire", "lightning"], b.Trait(K.TraitKinds.AbsorbDamage)!.DamageTypes);
        var regeneration = b.Trait(K.TraitKinds.Regeneration)!;
        Assert.Equal(10, regeneration.Amount);
        Assert.Equal(["acid", "fire"], regeneration.DamageTypes);
        // The compiler reads this phrase for the troll's rule; a custom regeneration is the plain one.
        Assert.DoesNotContain("starts its turn with 0 hit points", regeneration.Text);
        Assert.Equal(("3d6", "2d6"), (b.Trait(K.TraitKinds.SneakAttack)!.Dice!.Text, b.Trait(K.TraitKinds.MartialAdvantage)!.Dice!.Text));
        Assert.Equal(3, b.Legendary!.Uses);

        var ram = b.Actions.Single(a => a.Name == "Ram");
        var charge = ram.OnHit.Where(e => e.Charge == true).ToList();
        Assert.Equal([K.EffectKinds.Damage, K.EffectKinds.Save], charge.Select(e => e.Kind));
        Assert.Equal([null, "Stomp"], charge.Select(e => e.FollowUp));
        var drain = ram.OnHit.Single(e => e.Kind == K.EffectKinds.MaxHpReduction);
        Assert.Equal(("necrotic", true, "con"), (drain.DrainType, drain.HealsSource, drain.Save!.Ability));
        Assert.Equal(K.ActionSlots.BonusAction, b.BonusActions.Single().Slot);

        var sleep = b.Actions.Single(a => a.Name == "Sleep");
        Assert.Equal((true, 3, true), (sleep.IsSpell, sleep.SpellLevel, sleep.Magical));
        Assert.Equal((true, K.Durations.Rounds), (sleep.Condition!.EndsOnDamage, sleep.Condition.Duration));
        Assert.Equal(new UsageSpec(K.UsageKinds.PerDay, Uses: 2), sleep.Usage);

        var lash = Assert.Single(b.Legendary.Actions);
        Assert.Equal((K.ActionKinds.UseActions, K.ActionSlots.Legendary, 2, "Ram"), (lash.Kind, lash.Slot, lash.LegendaryCost, lash.Uses.Single().ActionName));
    }

    [Fact]
    public void Build_AbsorbDamage_AlsoMakesItImmuneToThatDamage()
    {
        // Review S16: a caster's healing-by-choice must never steer into feeding it; every SRD absorber is immune too.
        var built = Build("""{"name": "X", "cr": 3, "ac": 12, "hp": 40, "immunities": ["fire"], "absorb_damage": ["fire", "cold"], "actions": [{"name": "Hit", "to_hit": 4, "damage": "1d8", "damage_type": "slashing"}]}""");
        Assert.Equal(["cold", "fire"], built.Block.Immunities.Select(i => i.DamageType).Order());
        Assert.Contains(built.Block.Notes, n => n.Contains("immune", StringComparison.Ordinal));
    }

    [Fact]
    public void Build_AMagicalAndSpellAction_ReadsAsAWeaponAndASpell()
    {
        var built = Build("""{"name": "X", "cr": 3, "ac": 12, "hp": 40, "actions": [{"name": "Blade", "to_hit": 4, "damage": "1d8", "damage_type": "slashing", "magical": true, "range": "both"}, {"name": "Bolt", "to_hit": 5, "damage": "2d8", "damage_type": "fire", "spell_level": 0, "range": "ranged"}]}""");
        var blade = built.Block.Actions[0];
        Assert.Equal((true, false, true, K.AttackRanges.Melee), (blade.Magical, blade.IsSpell, blade.AlsoRanged, blade.Range));
        var bolt = built.Block.Actions[1];
        Assert.Equal((true, true, 0, K.AttackRanges.Ranged), (bolt.Magical, bolt.IsSpell, bolt.SpellLevel, bolt.Range));
    }

    [Fact]
    public void Build_AParry_IsAMeleeOnlyReactionWhoseTextSaysSo()
    {
        var built = Build("""{"name": "X", "cr": 3, "ac": 12, "hp": 40, "actions": [{"name": "Hit", "to_hit": 4, "damage": "1d8", "damage_type": "slashing"}, {"name": "Parry", "parry": 3}]}""");
        var parry = Assert.Single(built.Block.Reactions);
        Assert.Equal((K.ActionKinds.Parry, K.ActionSlots.Reaction, 3), (parry.Kind, parry.Slot, parry.AcBonus));
        Assert.Contains("melee attack", parry.Text, StringComparison.OrdinalIgnoreCase);
    }

    // ---- based_on ----------------------------------------------------------------------------------------------------

    private static StatBlock Ogre => TestStatBlocks.Ogre with
    {
        Warnings =
        [
            new NormalizationWarning(K.WarningCodes.NotModelled, "Greatclub", "A warning about the club."),
            new NormalizationWarning(K.WarningCodes.NotModelled, "Javelin", "A warning about the javelin."),
            new NormalizationWarning(K.WarningCodes.NotModelled, "trait Smell", "A warning about a trait."),
        ],
        Traits = [new StatBlockTrait { Name = "Smell", Kind = K.TraitKinds.NoCombatEffect, Text = "Smell." }],
    };

    [Fact]
    public void Build_BasedOn_StartsFromTheBaseAndNeverChangesIt()
    {
        var basis = Ogre;
        var built = Build("""{"name": "Big Ogre", "based_on": "ogre", "hp": 120, "resistances": ["fire"]}""", basis, "2014");
        Assert.Empty(built.Problems);
        Assert.Empty(built.Notes);
        var b = built.Block;
        Assert.Equal((basis.Ref, "2014", 120), (b.BasedOn, b.Edition, b.HitPoints));
        Assert.False(b.HitDice.HasDice); // a new hp with no hit_dice is flat
        Assert.Equal(basis.ChallengeRating, b.ChallengeRating);
        Assert.Equal(basis.Xp, b.Xp);
        Assert.Equal(basis.Actions.Select(a => a.Name), b.Actions.Select(a => a.Name));
        Assert.Equal($"Built from {basis.Ref} (custom_monsters item 1).", b.Notes[0]);
        Assert.Empty(b.Forms);
        Assert.Equal(59, basis.HitPoints);
        Assert.Empty(basis.Resistances);
    }

    [Fact]
    public void Build_BasedOn_AddsDefencesAsAUnionAndMergesSavesAndSpeeds()
    {
        var basis = Ogre with
        {
            Resistances = [new DamageAdjustment("cold", null, "cold")],
            ConditionImmunities = ["poisoned"],
            Speeds = new Dictionary<string, int> { ["walk"] = 40, ["swim"] = 20 },
        };
        var built = Build("""{"name": "X", "based_on": "ogre", "resistances": ["fire", "cold"], "condition_immunities": ["charmed"], "saves": {"wis": 5}, "speed": {"fly": 30}}""", basis, "2014");
        Assert.Empty(built.Problems);
        var b = built.Block;
        Assert.Equal(["cold", "fire"], b.Resistances.Select(r => r.DamageType).Order());
        Assert.Equal(["poisoned", "charmed"], b.ConditionImmunities);
        Assert.Equal((5, basis.SaveBonuses["str"]), (b.SaveBonuses["wis"], b.SaveBonuses["str"]));
        Assert.Equal([("fly", 30), ("swim", 20), ("walk", 40)], b.Speeds.OrderBy(p => p.Key).Select(p => (p.Key, p.Value)));
    }

    [Fact]
    public void Build_BasedOn_ChangedAbilitiesShiftSavesAndInitiative_AndAddANote()
    {
        var basis = Ogre; // Str 19, Dex 8, initiative -1
        var built = Build("""{"name": "X", "based_on": "ogre", "abilities": {"str": 21, "dex": 14}}""", basis, "2014");
        Assert.Empty(built.Problems);
        var b = built.Block;
        Assert.Equal(basis.SaveBonuses["str"] + 1, b.SaveBonuses["str"]); // +4 to +5 (modifier 4 to 5)
        Assert.Equal(basis.SaveBonuses["dex"] + 3, b.SaveBonuses["dex"]); // -1 to +2
        Assert.Equal(basis.InitiativeBonus + 3, b.InitiativeBonus);
        Assert.Equal(["X: abilities change its saves and initiative; its actions keep their to_hit and damage (give them to change them)."], built.Notes);
        // A save the model gave wins over the shifted one.
        var given = Build("""{"name": "X", "based_on": "ogre", "abilities": {"dex": 14}, "saves": {"dex": 9}}""", basis, "2014");
        Assert.Equal(9, given.Block.SaveBonuses["dex"]);
    }

    [Fact]
    public void Build_BasedOn_ASameNamedActionReplacesTheBasesAndANewNameIsAdded()
    {
        var built = Build("""{"name": "X", "based_on": "ogre", "actions": [{"name": "greatclub", "to_hit": 9, "damage": "4d8", "damage_type": "bludgeoning"}, {"name": "Roar", "save": {"ability": "wis", "dc": 12}, "condition": {"name": "frightened", "ends": "save"}}]}""", Ogre, "2014");
        Assert.Empty(built.Problems);
        Assert.Equal(["greatclub", "Javelin", "Roar"], built.Block.Actions.Select(a => a.Name)); // replaced in place, new one added
        Assert.Equal(9, built.Block.Actions[0].AttackBonus);
        // The replaced action's warning goes; the others stay.
        Assert.Equal(["Javelin", "trait Smell"], built.Block.Warnings.Select(w => w.Where));
    }

    [Fact]
    public void Build_BasedOn_ASameNamedActionWithOnlyDamageKeepsTheBasesToHit()
    {
        // Review S18: {"name": "Greatclub", "damage": "3d8+4"} on an Ogre.
        var built = Build("""{"name": "X", "based_on": "ogre", "actions": [{"name": "Greatclub", "damage": "3d8+4"}]}""", Ogre, "2014");
        Assert.Empty(built.Problems);
        var club = built.Block.Actions.Single(a => a.Name == "Greatclub");
        Assert.Equal((6, "3d8+4", "bludgeoning"), (club.AttackBonus, club.Damage.Single().Dice.Text, club.Damage.Single().DamageType));
        Assert.Contains(built.Block.Warnings, w => w.Where == "Greatclub"); // an edit does not drop its warnings
    }

    [Fact]
    public void Build_BasedOn_RemoveDropsActionsAndTraitsAndTheirWarnings()
    {
        var built = Build("""{"name": "X", "based_on": "ogre", "remove": ["Javelin", "smell"]}""", Ogre, "2014");
        Assert.Empty(built.Problems);
        Assert.Equal(["Greatclub"], built.Block.Actions.Select(a => a.Name));
        Assert.Empty(built.Block.Traits);
        Assert.Equal(["Greatclub"], built.Block.Warnings.Select(w => w.Where));
    }

    [Fact]
    public void Build_BasedOn_MultiattackGivenReplacesTheBasesAndRemoveFiltersTheBasesSteps()
    {
        var basis = Ogre with { Multiattacks = [new MultiattackRoutine { Label = "Multiattack", Steps = [new ActionUse("Greatclub", 1), new ActionUse("Javelin", 1)] }] };
        var kept = Build("""{"name": "X", "based_on": "ogre", "remove": ["Javelin"]}""", basis, "2014");
        Assert.Equal([new ActionUse("Greatclub", 1)], kept.Block.Multiattacks.Single().Steps);
        var replaced = Build("""{"name": "X", "based_on": "ogre", "multiattack": [{"Greatclub": 2}]}""", basis, "2014");
        Assert.Equal([new ActionUse("Greatclub", 2)], replaced.Block.Multiattacks.Single().Steps);
    }

    [Fact]
    public void Build_BasedOn_LegendaryResistanceAndActionsGivenReplaceTheBases()
    {
        var basis = TestStatBlocks.AdultRedDragon;
        var built = Build("""{"name": "X", "based_on": "dragon", "legendary_resistance": 1, "legendary_actions": 2}""", basis, "2014");
        Assert.Empty(built.Problems);
        Assert.Equal((1, 2), (built.Block.LegendaryResistance, built.Block.Legendary!.Uses));
        Assert.Equal(basis.Legendary!.Actions.Select(a => a.Name), built.Block.Legendary.Actions.Select(a => a.Name));
    }

    // ---- the ref -----------------------------------------------------------------------------------------------------

    [Fact]
    public void Build_TheRef_IsStableForTheSameBlockAndChangesWithAnyField()
    {
        var a = Build(AshRevenant).Block.Ref;
        Assert.Equal(a, Build(AshRevenant).Block.Ref);
        Assert.Equal(a, Build(AshRevenant, edition: "2024").Block.Ref);
        Assert.NotEqual(a, Build(AshRevenant, edition: "2014").Block.Ref); // a spec with no edition takes the fight's: the ref follows it
        foreach (var changed in new[] { "\"hp\": 150", "\"ac\": 16", "\"dc\": 16", "\"size\": 30", "\"12d6\"", "\"to_hit\": 8" })
        {
            var other = AshRevenant.Replace(changed, changed.Replace("150", "151").Replace("16", "17").Replace("30", "35").Replace("12d6", "13d6").Replace("8", "9"), StringComparison.Ordinal);
            if (other != AshRevenant)
            {
                Assert.NotEqual(a, Build(other).Block.Ref);
            }
        }

        Assert.NotEqual(a, Build(AshRevenant.Replace("Ash Revenant", "Ash Revenants", StringComparison.Ordinal)).Block.Ref);
        var basisRef = Build("""{"name": "X", "based_on": "ogre"}""", Ogre, "2014").Block.Ref;
        Assert.NotEqual(basisRef, Build("""{"name": "X", "based_on": "ogre"}""", TestStatBlocks.Goblin, "2014").Block.Ref);
        Assert.Matches(@"^custom/[0-9a-f]{8}/x$", basisRef);
    }

    [Fact]
    public void IsCustomRef_ReadsThePrefix()
    {
        Assert.True(CustomStatBlocks.IsCustomRef("custom/ab12cd34/ash-revenant"));
        Assert.False(CustomStatBlocks.IsCustomRef("2024/monster/ogre"));
        Assert.False(CustomStatBlocks.IsCustomRef(null));
        Assert.Equal("custom/", CustomStatBlocks.RefPrefix);
        Assert.Equal((8, 16), (CustomStatBlocks.MaxBlocks, CustomStatBlocks.MaxActions));
    }

    [Fact]
    public void Build_AbilitiesGivenWithBasedOnAndNoCr_KeepsTheBasesCrWithoutANote()
    {
        var built = Build("""{"name": "X", "based_on": "ogre", "ac": 14}""", Ogre, "2014");
        Assert.Empty(built.Notes);
        Assert.Equal(14, built.Block.ArmorClass);
    }

    // ---- BA4: the refusals -------------------------------------------------------------------------------------------

    private const string Hit = """{"name": "Hit", "to_hit": 4, "damage": "1d8", "damage_type": "slashing"}""";

    private static string Block(string fields) => "{\"name\": \"X\", \"cr\": 3, \"ac\": 12, \"hp\": 40, " + fields + "}";

    private static string Acts(string actions) => Block("\"actions\": [" + actions + "]");

    public static TheoryData<string, string> RefusalRows => new()
    {
        { Acts("{\"name\": \"Hit\", \"to_hit\": 4, \"damage\": \"1d8\", \"damage_type\": \"slashing\", \"area\": {\"shape\": \"cone\", \"size\": 30}}"),
          "custom_monsters item 1 (X) actions item 1 (Hit): area only works on an action with save." },
        { "{\"cr\": 3, \"ac\": 12, \"hp\": 40}", "custom_monsters item 1: give the block a name (the name monster entries use)." },
        { "{\"name\": \"A\\nB\", \"ac\": 12}", "custom_monsters item 1: name must be one line of at most 80 characters." },
        { "{\"name\": \"X\", \"ac\": 12}",
          "custom_monsters item 1 (X): without based_on, give hp, ac and at least one action, e.g. {\"name\": \"X\", \"ac\": 15, \"hp\": 60, \"actions\": [{\"name\": \"Strike\", \"to_hit\": 6, \"damage\": \"2d8+3\", \"damage_type\": \"bludgeoning\"}]}" },
        { Acts("{\"name\": \"Hit\", \"damage\": \"1d8\", \"damage_type\": \"slashing\"}"),
          "custom_monsters item 1 (X) actions item 1 (Hit): give exactly one of to_hit, save, heal, parry or use." },
        { Acts("{\"name\": \"Hit\", \"to_hit\": 4, \"parry\": 2}"),
          "custom_monsters item 1 (X) actions item 1 (Hit): give exactly one of to_hit, save, heal, parry or use." },
        { Acts("{\"name\": \"Hit\", \"to_hit\": 4, \"damage\": \"2d6 fire\", \"damage_type\": \"fire\"}"),
          "custom_monsters item 1 (X) actions item 1 (Hit) damage \"2d6 fire\":" },
        { Acts("{\"name\": \"Hit\", \"to_hit\": 4, \"damage\": \"1d8\", \"damage_type\": \"firee\"}"),
          "custom_monsters item 1 (X) actions item 1 (Hit) damage_type \"firee\" is not a damage type (did you mean fire?); give acid, bludgeoning, cold, fire, force, lightning, necrotic, piercing, poison, psychic, radiant, slashing or thunder." },
        { Acts("{\"name\": \"Hit\", \"save\": {\"ability\": \"dx\", \"dc\": 12}}"),
          "custom_monsters item 1 (X) actions item 1 (Hit) save ability \"dx\" is not an ability (did you mean dex?)" },
        { Acts("{\"name\": \"Hit\", \"save\": {\"ability\": \"dex\", \"dc\": 12, \"on_success\": \"hal\"}, \"damage\": \"1d8\", \"damage_type\": \"fire\"}"),
          "custom_monsters item 1 (X) actions item 1 (Hit) save on_success \"hal\" is not an on_success (did you mean half?); give half or none." },
        { Acts("{\"name\": \"Hit\", \"save\": {\"ability\": \"dex\", \"dc\": 12}, \"damage\": \"1d8\", \"damage_type\": \"fire\", \"area\": {\"shape\": \"cone\", \"size\": 30}, \"condition\": {\"name\": \"stunned\", \"ends\": \"until_stands\"}}"),
          "custom_monsters item 1 (X) actions item 1 (Hit) condition ends \"until_stands\" is not an ends value; give save, escape, rounds, start_of_turn, end_of_turn or fight." },
        { Acts("{\"name\": \"Hit\", \"save\": {\"ability\": \"dex\", \"dc\": 12}, \"area\": {\"shape\": \"con\", \"size\": 30}}"),
          "custom_monsters item 1 (X) actions item 1 (Hit) area shape \"con\" is not a shape (did you mean cone?)" },
        { Acts("{\"name\": \"Hit\", \"save\": {\"ability\": \"dex\", \"dc\": 12}, \"condition\": {\"name\": \"stuned\"}}"),
          "custom_monsters item 1 (X) actions item 1 (Hit) condition name \"stuned\" is not a condition (did you mean stunned?)" },
        { Acts(Hit.Replace("\"slashing\"", "\"slashing\", \"range\": \"far\"")),
          "custom_monsters item 1 (X) actions item 1 (Hit) range \"far\" is not a range" },
        { Acts(Hit.Replace("\"slashing\"", "\"slashing\", \"slot\": \"reaction\"")),
          "custom_monsters item 1 (X) actions item 1 (Hit) slot \"reaction\" is not a slot (did you mean action?); give action or bonus_action." },
        { Block("\"size\": \"Enormous\", \"actions\": [" + Hit + "]"), "custom_monsters item 1 (X) size \"Enormous\" is not a size" },
        { Block("\"speed\": {\"flying\": 30}, \"actions\": [" + Hit + "]"), "custom_monsters item 1 (X) speed \"flying\" is not a speed; give walk, fly, swim, climb or burrow." },
        { Block("\"abilities\": {\"strength\": 12, \"luck\": 3}, \"actions\": [" + Hit + "]"), "custom_monsters item 1 (X) abilities \"luck\" is not an ability" },
        { Acts(Hit.Replace("\"slashing\"", "\"slashing\", \"recharge\": \"5 or 6\"")),
          "custom_monsters item 1 (X) actions item 1 (Hit) recharge \"5 or 6\" is not a recharge; give \"5-6\", \"6\" or \"4-6\"." },
        { Acts(Hit.Replace("\"slashing\"", "\"slashing\", \"recharge\": \"5-6\", \"per_day\": 2")),
          "custom_monsters item 1 (X) actions item 1 (Hit): give recharge or per_day, not both." },
        { Acts(Hit.Replace("\"slashing\"", "\"slashing\", \"legendary_cost\": 1")),
          "custom_monsters item 1 (X) actions item 1 (Hit) legendary_cost needs legendary_actions on the block (uses per round, e.g. 3)." },
        { Block("\"legendary_actions\": 3, \"actions\": [" + Hit + "]"),
          "custom_monsters item 1 (X): legendary_actions 3 needs at least one action with legendary_cost." },
        { Block("\"multiattack\": [{\"Hitt\": 2}], \"actions\": [" + Hit + "]"),
          "custom_monsters item 1 (X) multiattack item 1 names \"Hitt\", which is not one of its actions (did you mean \"Hit\"?); its actions are Hit." },
        { Acts("{\"name\": \"Lash\", \"use\": \"Hitt\"}, " + Hit),
          "custom_monsters item 1 (X) actions item 1 (Lash) use names \"Hitt\", which is not one of its actions (did you mean \"Hit\"?); its actions are Hit." },
        { Acts(Hit.Replace("\"slashing\"", "\"slashing\", \"charge\": {\"damage\": \"1d6\", \"damage_type\": \"slashing\", \"follow_up\": \"Bite\"}")),
          "custom_monsters item 1 (X) actions item 1 (Hit) charge follow_up names \"Bite\", which is not one of its actions" },
        { Block("\"cr\": \"hard\", \"actions\": [" + Hit + "]").Replace("\"cr\": 3, ", string.Empty),
          "custom_monsters item 1 (X) cr \"hard\" is not a challenge rating; give 0-30, or 1/8, 1/4, 1/2." },
        { Block("\"traits\": [\"sneak attack\"], \"actions\": [" + Hit + "]"),
          "custom_monsters item 1 (X) traits \"sneak attack\" is a field of its own: give \"sneak_attack\": \"3d6\" on the block." },
        { Block("\"traits\": [\"regeneration\"], \"actions\": [" + Hit + "]"),
          "custom_monsters item 1 (X) traits \"regeneration\" is a field of its own: give \"regeneration\": {\"hp\": 10, \"stopped_by\": [\"fire\"]} on the block." },
        { Block("\"traits\": [\"Legendary Resistance\"], \"actions\": [" + Hit + "]"),
          "custom_monsters item 1 (X) traits \"Legendary Resistance\" is a field of its own: give \"legendary_resistance\": 3 on the block." },
        { Block("\"traits\": [\"martial advantage\"], \"actions\": [" + Hit + "]"),
          "custom_monsters item 1 (X) traits \"martial advantage\" is a field of its own: give \"martial_advantage\": \"2d6\" on the block." },
        { Block("\"traits\": [\"absorbs spells\"], \"actions\": [" + Hit + "]"),
          "custom_monsters item 1 (X) traits \"absorbs spells\" is a field of its own: give \"absorbs_spells\": {\"max_level\": 3, \"temp_hp\": 15} on the block." },
        { Block("\"traits\": [\"absorb damage\"], \"actions\": [" + Hit + "]"),
          "custom_monsters item 1 (X) traits \"absorb damage\" is a field of its own: give \"absorb_damage\": [\"fire\"] on the block." },
        { Block("\"traits\": [\"pack tactic\"], \"actions\": [" + Hit + "]"),
          "custom_monsters item 1 (X) traits \"pack tactic\" is not a trait the simulator reads (did you mean pack_tactics?); give magic_resistance, pack_tactics, evasion, magic_weapons, reckless, blood_frenzy, advantage_while_bloodied, undead_fortitude, greater_magic_resistance, ignores_fields or hits_end_concentration, or list it in not_modelled." },
        { Block("\"ac\": 99, \"actions\": [" + Hit + "]").Replace("\"ac\": 12, ", string.Empty), "custom_monsters item 1 (X) ac 99 is outside 1-40." },
        { Block("\"hp\": 9000, \"actions\": [" + Hit + "]").Replace("\"hp\": 40, ", string.Empty), "custom_monsters item 1 (X) hp 9000 is outside 1-5000." },
        { Block("\"abilities\": {\"str\": 31}, \"actions\": [" + Hit + "]"), "custom_monsters item 1 (X) abilities str 31 is outside 1-30." },
        { Block("\"saves\": {\"dex\": 21}, \"actions\": [" + Hit + "]"), "custom_monsters item 1 (X) saves dex 21 is outside -10 to 20." },
        { Block("\"initiative_bonus\": 30, \"actions\": [" + Hit + "]"), "custom_monsters item 1 (X) initiative_bonus 30 is outside -10 to 20." },
        { Acts(Hit.Replace("\"to_hit\": 4", "\"to_hit\": 21")), "custom_monsters item 1 (X) actions item 1 (Hit) to_hit 21 is outside -5 to 20." },
        { Acts("{\"name\": \"Hit\", \"save\": {\"ability\": \"dex\", \"dc\": 31}}"), "custom_monsters item 1 (X) actions item 1 (Hit) save dc 31 is outside 1-30." },
        { Acts("{\"name\": \"P\", \"parry\": 11}, " + Hit), "custom_monsters item 1 (X) actions item 1 (P) parry 11 is outside 1-10." },
        { Acts(Hit.Replace("\"slashing\"", "\"slashing\", \"per_day\": 11")), "custom_monsters item 1 (X) actions item 1 (Hit) per_day 11 is outside 1-10." },
        { Block("\"legendary_resistance\": 6, \"actions\": [" + Hit + "]"), "custom_monsters item 1 (X) legendary_resistance 6 is outside 1-5." },
        { Block("\"legendary_actions\": 6, \"actions\": [" + Hit + "]"), "custom_monsters item 1 (X) legendary_actions 6 is outside 1-5." },
        { Acts(Hit.Replace("\"slashing\"", "\"slashing\", \"legendary_cost\": 4")), "custom_monsters item 1 (X) actions item 1 (Hit) legendary_cost 4 is outside 1-3." },
        { Acts(Hit.Replace("\"slashing\"", "\"slashing\", \"spell_level\": 10")), "custom_monsters item 1 (X) actions item 1 (Hit) spell_level 10 is outside 0-9." },
        { Acts("{\"name\": \"Hit\", \"save\": {\"ability\": \"dex\", \"dc\": 12}, \"area\": {\"shape\": \"cone\", \"size\": 301}}"), "custom_monsters item 1 (X) actions item 1 (Hit) area size 301 is outside 5-300." },
        { Acts("{\"name\": \"Hit\", \"save\": {\"ability\": \"dex\", \"dc\": 12}, \"targets\": 21}"), "custom_monsters item 1 (X) actions item 1 (Hit) targets 21 is outside 1-20." },
        { Acts("{\"name\": \"Hit\", \"save\": {\"ability\": \"dex\", \"dc\": 12}, \"condition\": {\"name\": \"stunned\", \"ends\": \"rounds\", \"rounds\": 101}}"), "custom_monsters item 1 (X) actions item 1 (Hit) condition rounds 101 is outside 1-100." },
        { Acts("{\"name\": \"Hit\", \"save\": {\"ability\": \"dex\", \"dc\": 12}, \"condition\": {\"name\": \"grappled\", \"ends\": \"escape\", \"escape_dc\": 31}}"), "custom_monsters item 1 (X) actions item 1 (Hit) condition escape_dc 31 is outside 1-30." },
        { Block("\"multiattack\": [{\"Hit\": 11}], \"actions\": [" + Hit + "]"), "custom_monsters item 1 (X) multiattack item 1 Hit count 11 is outside 1-10." },
        { Block("\"speed\": {\"walk\": 201}, \"actions\": [" + Hit + "]"), "custom_monsters item 1 (X) speed walk 201 is outside 0-200." },
        { Block("\"absorbs_spells\": {\"max_level\": 10, \"temp_hp\": 15}, \"actions\": [" + Hit + "]"), "custom_monsters item 1 (X) absorbs_spells max_level 10 is outside 0-9." },
        { Block("\"absorbs_spells\": {\"max_level\": 3, \"temp_hp\": 101}, \"actions\": [" + Hit + "]"), "custom_monsters item 1 (X) absorbs_spells temp_hp 101 is outside 1-100." },
        { Block("\"remove\": [\"Hit\"], \"actions\": [" + Hit + "]"), "custom_monsters item 1 (X): remove needs based_on." },
        { Acts(Hit.Replace("\"slashing\"", "\"slashing\", \"riders\": [{\"damage\": \"1d6\"}]")),
          "custom_monsters item 1 (X) actions item 1 (Hit) riders item 1: damage needs damage_type; give" },
        { Acts(Hit.Replace("\"slashing\"", "\"slashing\", \"riders\": [{}]")),
          "custom_monsters item 1 (X) actions item 1 (Hit) riders item 1: give damage with damage_type, a save, or a condition." },
        { Block("\"not_modelled\": [\" : nothing\"], \"actions\": [" + Hit + "]"),
          "custom_monsters item 1 (X) not_modelled item 1 is empty; give \"Name\" or \"Name: what it does\"." },
        { Acts("{\"name\": \"Hit\", \"to_hit\": 4}, {\"name\": \"hit\", \"to_hit\": 5}"),
          "custom_monsters item 1 (X) actions items 1 and 2 are both named \"Hit\"; give each action its own name." },
        { Acts(Hit.Replace("\"slashing\"", "\"slashing\", \"condition\": {\"name\": \"stunned\", \"ends\": \"save\"}")),
          "custom_monsters item 1 (X) actions item 1 (Hit) condition ends \"save\" needs a save on the same action or rider" },
        { Acts(Hit.Replace("\"slashing\"", "\"slashing\", \"condition\": {\"name\": \"grappled\", \"ends\": \"escape\"}")),
          "custom_monsters item 1 (X) actions item 1 (Hit) condition ends \"escape\" needs escape_dc (1-30)" },
        { Block("\"hit_dice\": \"lots\", \"actions\": [" + Hit + "]"), "custom_monsters item 1 (X) hit_dice \"lots\" is not hit dice; give e.g. \"12d10+36\"." },
        { Block("\"edition\": \"2020\", \"actions\": [" + Hit + "]"), "custom_monsters item 1 (X) edition \"2020\" is not an edition" },
        { Block("\"resistances\": [\"firee\"], \"actions\": [" + Hit + "]"), "custom_monsters item 1 (X) resistances \"firee\" is not a damage type (did you mean fire?)" },
        { Block("\"condition_immunities\": [\"stuned\"], \"actions\": [" + Hit + "]"), "custom_monsters item 1 (X) condition_immunities \"stuned\" is not a condition (did you mean stunned?)" },
    };

    [Theory]
    [MemberData(nameof(RefusalRows))]
    public void Build_RefusesEachBadInput_InTheDomainsStyle(string json, string expectedStart)
    {
        var built = Build(json);
        Assert.Empty(built.Blocks);
        Assert.Contains(built.Problems, p => p.StartsWith(expectedStart, StringComparison.Ordinal));
    }

    [Fact]
    public void Build_NineBlocks_IsRefusedWithoutBuildingAny()
    {
        var blocks = Enumerable.Range(1, 9).Select(i => Acts(Hit).Replace("\"X\"", $"\"B{i}\"", StringComparison.Ordinal)).ToList();
        var built = BuildAll(blocks);
        Assert.Equal(["custom_monsters has 9 blocks; give at most 8."], built.Problems);
        Assert.Empty(built.Blocks);
        Assert.Equal(8, BuildAll(blocks.Take(8).ToList()).Blocks.Count);
    }

    [Fact]
    public void Build_SeventeenActions_IsRefused()
    {
        var actions = string.Join(", ", Enumerable.Range(1, 17).Select(i => Hit.Replace("\"Hit\"", $"\"A{i}\"", StringComparison.Ordinal)));
        Assert.Contains("custom_monsters item 1 (X) has 17 actions; give at most 16.", Build(Acts(actions)).Problems);
        Assert.Empty(Build(Acts(string.Join(", ", Enumerable.Range(1, 16).Select(i => Hit.Replace("\"Hit\"", $"\"A{i}\"", StringComparison.Ordinal)))) ).Problems);
    }

    [Fact]
    public void Build_TwoBlocksWithOneName_IsRefusedByItsItems()
    {
        var built = BuildAll([Acts(Hit), Acts(Hit).Replace("\"X\"", "\"x\"", StringComparison.Ordinal)]);
        Assert.Equal(["custom_monsters items 1 and 2 are both named \"X\"; give each block its own name."], built.Problems);
    }

    [Fact]
    public void Build_AProblemInOneBlock_BuildsNothingAndNamesTheItem()
    {
        var built = BuildAll([Acts(Hit), Acts(Hit.Replace("\"slashing\"", "\"slashin\"")).Replace("\"X\"", "\"Y\"", StringComparison.Ordinal)]);
        Assert.Empty(built.Blocks);
        Assert.StartsWith("custom_monsters item 2 (Y) actions item 1 (Hit) damage_type \"slashin\" is not a damage type", Assert.Single(built.Problems));
    }

    [Fact]
    public void Build_SeveralProblems_AreAllReportedTogether()
    {
        var built = Build(Block("\"ac\": 99, \"size\": \"Huge-ish\", \"traits\": [\"pack tactic\"], \"actions\": [" + Hit + "]").Replace("\"ac\": 12, ", string.Empty));
        Assert.Equal(3, built.Problems.Count);
    }

    [Fact]
    public void Build_BasedOnThatWasNotResolved_IsRefused()
    {
        var built = Build("""{"name": "X", "based_on": "nothing"}""");
        Assert.Equal(["custom_monsters item 1 (X): based_on \"nothing\" was not found."], built.Problems);
    }

    [Fact]
    public void Build_RemoveThatNamesNothing_SuggestsTheNearestName()
    {
        var built = Build("""{"name": "X", "based_on": "ogre", "remove": ["Javlin", "Spear"]}""", Ogre, "2014");
        Assert.Equal(
            [$"custom_monsters item 1 (X) remove \"Javlin\" names no action or trait of Ogre (did you mean \"Javelin\"?).", "custom_monsters item 1 (X) remove \"Spear\" names no action or trait of Ogre; its actions and traits are Greatclub, Javelin, Smell."],
            built.Problems);
    }

    [Fact]
    public void Build_AFieldAnActionKindDoesNotUse_NamesTheKindsThatDo()
    {
        var built = Build(Acts("{\"name\": \"Heal\", \"heal\": \"2d8+4\", \"damage\": \"1d6\"}, {\"name\": \"Mend\", \"heal\": \"1d4\", \"riders\": [{\"damage\": \"1d4\", \"damage_type\": \"fire\"}]}"));
        Assert.Equal(
            ["custom_monsters item 1 (X) actions item 1 (Heal): damage only works on an action with to_hit or save.",
             "custom_monsters item 1 (X) actions item 2 (Mend): riders only works on an action with to_hit or save."],
            built.Problems);
    }

    [Fact]
    public void Build_HealAndUse_BuildTheirKinds()
    {
        var built = Build(Acts("{\"name\": \"Mend\", \"heal\": \"2d8+4\", \"slot\": \"bonus_action\", \"recharge\": \"6\"}, " + Hit + ", {\"name\": \"Double\", \"use\": \"hit\"}"));
        Assert.Empty(built.Problems);
        var mend = built.Block.BonusActions.Single();
        Assert.Equal((K.ActionKinds.Heal, "2d8+4", new UsageSpec(K.UsageKinds.Recharge, RechargeMin: 6)), (mend.Kind, mend.Healing!.Text, mend.Usage));
        Assert.Equal([new ActionUse("Hit", 1)], built.Block.Actions.Single(a => a.Name == "Double").Uses);
    }

    [Theory]
    [InlineData("5-6", 5)]
    [InlineData("6", 6)]
    [InlineData("4-6", 4)]
    [InlineData("5–6", 5)]
    [InlineData(" 5 - 6 ", 5)]
    public void Build_Recharge_ReadsTheDiceNotation(string text, int min)
    {
        var built = Build(Acts(Hit.Replace("\"slashing\"", $"\"slashing\", \"recharge\": \"{text}\"")));
        Assert.Empty(built.Problems);
        Assert.Equal(new UsageSpec(K.UsageKinds.Recharge, RechargeMin: min), built.Block.Actions.Single().Usage);
    }

    [Fact]
    public void Build_APerDayLegendaryAndBonusAction_LandInTheirLists()
    {
        var built = Build(Block("\"legendary_actions\": 3, \"actions\": [" + Hit + ", " + Hit.Replace("Hit", "Tail").Replace("\"slashing\"", "\"slashing\", \"legendary_cost\": 2") + ", " + Hit.Replace("Hit", "Nip").Replace("\"slashing\"", "\"slashing\", \"slot\": \"bonus_action\", \"per_day\": 3") + "]"));
        Assert.Empty(built.Problems);
        Assert.Equal(["Hit"], built.Block.Actions.Select(a => a.Name));
        Assert.Equal(["Nip"], built.Block.BonusActions.Select(a => a.Name));
        var tail = Assert.Single(built.Block.Legendary!.Actions);
        Assert.Equal((2, K.ActionSlots.Legendary), (tail.LegendaryCost, tail.Slot));
        Assert.Equal(new UsageSpec(K.UsageKinds.PerDay, Uses: 3), built.Block.BonusActions[0].Usage);
    }

    [Fact]
    public void Build_AnEnemyHpRollOnAFlatBlock_UsesTheAverage()
    {
        // enemy_hp "roll" rolls only a block with hit dice: a flat formula (hp, no hit_dice) fights at its hp.
        var flat = Build(AshRevenant).Block;
        var rolled = DndMcp.Domain.Simulation.CombatantCompiler.FromStatBlock(flat, new CombatantSpec(), 0, 1, "Ash Revenant", rollHp: true);
        Assert.Null(rolled.RolledHp);
        Assert.Equal(150, rolled.AverageHp);
        var dice = Build("""{"name": "X", "cr": 2, "ac": 11, "hit_dice": "7d10+21", "actions": [{"name": "Hit", "to_hit": 6, "damage": "2d8+4", "damage_type": "bludgeoning"}]}""").Block;
        Assert.NotNull(DndMcp.Domain.Simulation.CombatantCompiler.FromStatBlock(dice, new CombatantSpec(), 0, 1, "X", rollHp: true).RolledHp);
    }

    [Fact]
    public void Build_NeverMutatesItsInputs()
    {
        var basis = Ogre;
        var before = System.Text.Json.JsonSerializer.Serialize(basis);
        Build("""{"name": "X", "based_on": "ogre", "hp": 200, "resistances": ["fire"], "actions": [{"name": "Greatclub", "damage": "9d8"}], "remove": ["Javelin"], "traits": ["pack_tactics"]}""", basis, "2014");
        Assert.Equal(before, System.Text.Json.JsonSerializer.Serialize(basis));
    }

    // ---- after the check (BA2-BA9) ----------------------------------------------------------------------------------

    [Fact]
    public void Build_EscapeDcWithoutEnds_MeansEndsEscape()
    {
        // BA2: a model reading "condition {name, ends, rounds, escape_dc}" often leaves ends out.
        var built = Build(Acts(Hit.Replace("\"slashing\"", "\"slashing\", \"condition\": {\"name\": \"grappled\", \"escape_dc\": 14}")));
        Assert.Empty(built.Problems);
        var condition = built.Block.Actions.Single().OnHit.Single().Condition!;
        Assert.Equal((K.Durations.UntilEscape, 14), (condition.Duration, condition.EscapeDc));
    }

    private const string Charge = "\"charge\": {\"damage\": \"1d6\", \"damage_type\": \"slashing\", {0}\"follow_up\": \"Bite\"}";

    [Fact]
    public void Build_AChargeFollowUp_NeedsAPronecausingChargeAndAnAttackInTheActionOrBonusSlot()
    {
        var prone = "\"condition\": {\"name\": \"prone\"}, \"save\": {\"ability\": \"str\", \"dc\": 13}, ";
        var bite = "{\"name\": \"Bite\", \"to_hit\": 4, \"damage\": \"1d6\", \"damage_type\": \"piercing\", \"slot\": \"bonus_action\"}";
        string Gore(string charge) => Acts(Hit.Replace("Hit", "Gore").Replace("\"slashing\"", "\"slashing\", " + charge) + ", " + bite);

        // Works: prone, and an attack in the bonus slot.
        Assert.Empty(Build(Gore(Charge.Replace("{0}", prone))).Problems);
        // No prone: the follow-up could never run.
        Assert.Contains("custom_monsters item 1 (X) actions item 1 (Gore) charge follow_up needs the charge to knock the target prone; give condition {\"name\": \"prone\"}.",
            Build(Gore(Charge.Replace("{0}", string.Empty))).Problems);
        // A legendary action, a reaction and a heal are not run as a follow-up.
        foreach (var other in new[] { bite.Replace("\"slot\": \"bonus_action\"", "\"legendary_cost\": 1").Replace("{\"name\"", "{\"name\"", StringComparison.Ordinal), "{\"name\": \"Bite\", \"parry\": 2}", "{\"name\": \"Bite\", \"heal\": \"1d4\"}" })
        {
            var json = Block("\"legendary_actions\": 1, \"actions\": [" + Hit.Replace("Hit", "Gore").Replace("\"slashing\"", "\"slashing\", " + Charge.Replace("{0}", prone)) + ", " + other + "]");
            Assert.Contains(Build(json).Problems, p => p.Contains("charge follow_up \"Bite\" must be an attack (to_hit) in the action or bonus_action slot", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Build_ASaveActionWithDamageRiders_HasASecondDamageTypeThatTakesTheSaveOutcome()
    {
        // 2024 5e-SRD-Monsters.json "vampire-spawn" Bite: a Constitution save, piercing plus necrotic; the engine's Damage list holds both.
        var built = Build(Acts("{\"name\": \"Bite\", \"save\": {\"ability\": \"con\", \"dc\": 13}, \"damage\": \"2d6+3\", \"damage_type\": \"piercing\", \"riders\": [{\"damage\": \"2d6\", \"damage_type\": \"necrotic\"}]}"));
        Assert.Empty(built.Problems);
        var bite = built.Block.Actions.Single();
        Assert.Equal([("2d6+3", "piercing"), ("2d6", "necrotic")], bite.Damage.Select(d => (d.Dice.Text, d.DamageType)));
        Assert.Equal(K.OnSuccess.Half, bite.Save!.OnSuccess);

        var refused = Build(Acts("{\"name\": \"Bite\", \"save\": {\"ability\": \"con\", \"dc\": 13}, \"damage\": \"2d6\", \"damage_type\": \"piercing\", \"riders\": [{\"condition\": {\"name\": \"poisoned\", \"ends\": \"fight\"}}]}"));
        Assert.Contains("custom_monsters item 1 (X) actions item 1 (Bite) riders item 1: on a save action a rider adds a second damage type: give damage with damage_type only (put a condition in the action's own condition).", refused.Problems);
    }

    [Fact]
    public void Build_AnEditThatGivesOnlyRidersOrACondition_SaysItNeedsTheWholeAction()
    {
        var built = Build("""{"name": "X", "based_on": "ogre", "actions": [{"name": "Greatclub", "riders": [{"damage": "1d6", "damage_type": "fire"}]}]}""", Ogre, "2014");
        Assert.Contains(built.Problems, p => p.Contains("riders needs the whole action: also give exactly one of to_hit, save, heal, parry or use to replace Greatclub.", StringComparison.Ordinal));
    }

    [Fact]
    public void Build_RemoveThatNamesNothing_ListsTheNamesAndMultiattackClearsTheRoutines()
    {
        var basis = Ogre with { Multiattacks = [new MultiattackRoutine { Label = "Multiattack", Steps = [new ActionUse("Greatclub", 2)] }] };
        var refused = Build("""{"name": "X", "based_on": "ogre", "remove": ["Spellcasting"]}""", basis, "2014");
        Assert.Equal(["custom_monsters item 1 (X) remove \"Spellcasting\" names no action or trait of Ogre; its actions and traits are Greatclub, Javelin, Smell."], refused.Problems);
        var cleared = Build("""{"name": "X", "based_on": "ogre", "remove": ["multiattack"]}""", basis, "2014");
        Assert.Empty(cleared.Problems);
        Assert.Empty(cleared.Block.Multiattacks);
        Assert.Equal(["Greatclub", "Javelin"], cleared.Block.Actions.Select(a => a.Name));
    }

    [Fact]
    public void Build_NotModelledText_DoesNotDoubleItsFinalPeriod()
    {
        var built = Build(Block("\"not_modelled\": [\"Extract Brain: kills a grappled humanoid.\"], \"actions\": [" + Hit + "]"));
        Assert.Contains(built.Block.Warnings, w => w.Message == "Given as not modelled in custom_monsters: kills a grappled humanoid.");
    }

    [Fact]
    public void Build_AMissingDamageType_ListsTheTypesWithOr()
    {
        var built = Build(Acts("{\"name\": \"Hit\", \"to_hit\": 4, \"damage\": \"1d8\"}"));
        Assert.Contains(built.Problems, p => p.EndsWith("radiant, slashing or thunder.", StringComparison.Ordinal));
    }

    [Fact]
    public void Build_Prone_IsStoredAsLastingUntilTheTargetStands()
    {
        // The engine compiles every Prone this way; the stored duration is what a combatant view shows.
        var built = Build(Acts("{\"name\": \"Shove\", \"save\": {\"ability\": \"str\", \"dc\": 12}, \"condition\": {\"name\": \"prone\"}}"));
        Assert.Empty(built.Problems);
        var prone = built.Block.Actions.Single().Condition!;
        Assert.Equal(K.Durations.UntilStands, prone.Duration);
        Assert.Null(prone.SaveEnds);
    }
}
