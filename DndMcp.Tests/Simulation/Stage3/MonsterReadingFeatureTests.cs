using DndMcp.Domain.Features;
using DndMcp.Domain.Simulation;
using DndMcp.Repository.Srd;
using DndMcp.Repository.Srd.Combatants;
using DndMcp.Tests.Srd.Combatants;
using Xunit;
using V = DndMcp.Domain.Simulation.StatBlockValues;

namespace DndMcp.Tests.Simulation.Stage3;

/// <summary>
/// Stage 3, lane FEAT-N: what the monster normalizer now reads for monster features F1 (absorb to heal), F2 (the rakshasa's
/// magic defences), F3 (a condition that ends on damage), F5 (charge and pounce), F7 (hit point maximum drain) and F8
/// (reactions with nothing to do). Each row cites the SRD text it was read off (<c>content/5e-database/v7.0.0</c>), not the
/// normalizer's output. The engine reads what these rows pin: <c>FEAT-E</c> applies the riders, the absorption and the drain.
/// </summary>
public sealed class MonsterReadingFeatureTests
{
    private static StatBlock Block(string edition, string slug) => CorrectedSrd.Shipped.StatBlock(edition, slug);

    private static StatBlockAction Action(StatBlock b, string name) =>
        b.FindAction(name) ?? throw new Xunit.Sdk.XunitException($"{b.Ref} has no action {name}.");

    private static string Dice(IEnumerable<DamageRoll> rolls) => string.Join(" + ", rolls.Select(r => $"{r.Dice} {r.DamageType}"));

    private static IEnumerable<StatBlockAction> AllActions(StatBlock b) =>
        b.Actions.Concat(b.BonusActions).Concat(b.Reactions).Concat(b.Spells).Concat(b.Legendary?.Actions ?? []);

    private static IEnumerable<ActionEffect> ChargeRiders(StatBlock b) => AllActions(b).SelectMany(a => a.OnHit).Where(e => e.Charge == true);

    private static bool Warned(StatBlock b, string code, string where, string fragment) =>
        b.Warnings.Any(w => w.Code == code && w.Where == where && w.Message.Contains(fragment, StringComparison.Ordinal));

    // ---- N1 (F1): absorption -------------------------------------------------------------------------------------

    [Theory]
    // 2014 5e-SRD-Monsters.json "iron-golem" ("Fire Absorption": "it takes no damage and instead regains a number of hit points
    // equal to the fire damage dealt"), "flesh-golem" and "shambling-mound" (Lightning Absorption), "clay-golem" (Acid Absorption).
    [InlineData("2014", "iron-golem", "Fire Absorption", "fire")]
    [InlineData("2014", "flesh-golem", "Lightning Absorption", "lightning")]
    [InlineData("2014", "shambling-mound", "Lightning Absorption", "lightning")]
    [InlineData("2014", "clay-golem", "Acid Absorption", "acid")]
    [InlineData("2024", "iron-golem", "Fire Absorption", "fire")]
    [InlineData("2024", "flesh-golem", "Lightning Absorption", "lightning")]
    [InlineData("2024", "shambling-mound", "Lightning Absorption", "lightning")]
    [InlineData("2024", "clay-golem", "Acid Absorption", "acid")]
    public void Absorption_IsATraitOfItsType_AndNoLongerWarned(string edition, string slug, string trait, string type)
    {
        var block = Block(edition, slug);

        var absorb = block.Traits.Single(t => t.Name == trait);
        Assert.Equal(V.TraitKinds.AbsorbDamage, absorb.Kind);
        Assert.Equal([type], absorb.DamageTypes);
        Assert.DoesNotContain(block.Warnings, w => w.Message.Contains("heals it", StringComparison.Ordinal));
        Assert.Contains(trait, TraitCatalogue.Implemented);
    }

    // ---- N2 (F2): the rakshasa ---------------------------------------------------------------------------------------

    [Fact]
    public void Rakshasa_2014_IgnoresSpellsOf6thLevelOrLower_AndKeepsAdvantageOnOtherSaves()
    {
        // 2014 5e-SRD-Monsters.json "rakshasa": "Limited Magic Immunity. The rakshasa can't be affected or detected by spells of
        // 6th level or lower unless it wishes to be. It has advantage on saving throws against all other spells and magical
        // effects." Both traits are emitted (review S4); the "understates it" approximation is gone.
        var block = Block("2014", "rakshasa");

        Assert.Equal(6, block.Traits.Single(t => t.Kind == V.TraitKinds.SpellImmunity).Amount);
        Assert.Contains(block.Traits, t => t.Kind == V.TraitKinds.MagicResistance && t.Name == "Limited Magic Immunity");
        Assert.DoesNotContain(block.Warnings, w => w.Where.Contains("Magic Immunity", StringComparison.Ordinal));
    }

    [Fact]
    public void Rakshasa_2024_HasGreaterMagicResistance_AndKeepsItsAdvantage()
    {
        // 2024 5e-SRD-Monsters.json "rakshasa": "Greater Magic Resistance. The rakshasa automatically succeeds on saving throws
        // against spells and other magical effects, and the attack rolls of spells automatically miss it."
        var block = Block("2024", "rakshasa");

        Assert.Contains(block.Traits, t => t.Kind == V.TraitKinds.GreaterMagicResistance);
        Assert.Contains(block.Traits, t => t.Kind == V.TraitKinds.MagicResistance);
        Assert.DoesNotContain(block.Warnings, w => w.Where.Contains("Magic Resistance", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("2014")]
    [InlineData("2024")]
    public void Rakshasa_BothEditions_StillHaveTheMagicResistanceTraitBalanceDprReads(string edition)
    {
        // TargetResolver builds balance_dpr's "Magic Resistance" target line from this trait kind (review S4): it must stay.
        Assert.True(Block(edition, "rakshasa").Has(V.TraitKinds.MagicResistance));
    }

    [Fact]
    public void LimitedMagicImmunity_WithNoReadableLevel_FallsBackToMagicResistanceAndSaysSo()
    {
        var log = new NormalizationLog();

        var traits = TraitCatalogue.Classify(new RecordAction { Name = "Limited Magic Immunity", Desc = "It resists some spells.", Damage = [], DamageChoices = [] }, log);

        Assert.Equal([V.TraitKinds.MagicResistance], traits.Select(t => t.Kind));
        Assert.Contains(log.Warnings, w => w.Code == V.WarningCodes.Unparsed);
    }

    // ---- N3 (F3): a condition that ends on damage ----------------------------------------------------------------------

    [Theory]
    // 2014 "adult-brass-dragon", "ancient-brass-dragon", "young-brass-dragon", "brass-dragon-wyrmling": Sleep Breath, "fall unconscious
    // for 10 minutes. This effect ends for a creature if the creature takes damage or someone uses an action to wake it."
    [InlineData("adult-brass-dragon")]
    [InlineData("ancient-brass-dragon")]
    [InlineData("young-brass-dragon")]
    [InlineData("brass-dragon-wyrmling")]
    public void SleepBreath_2014_EndsOnDamage_AndWarnsOnlyAboutWakingByAnAction(string slug)
    {
        var block = Block("2014", slug);

        var sleep = Action(block, "Sleep Breath");
        Assert.True(sleep.Condition!.EndsOnDamage);
        Assert.Equal(V.Conditions.Unconscious, sleep.Condition.Condition);
        var early = block.Warnings.Single(w => w.Where == "Sleep Breath" && w.Code == V.WarningCodes.Approximated);
        Assert.Equal("Waking it with an ally's action is not simulated; damage wakes it.", early.Message);
        Assert.Equal(66, early.Message.Length);
    }

    [Theory]
    // 2014 "drow" Hand Crossbow ("If the saving throw fails by 5 or more, the target is also unconscious while poisoned in this way.
    // The target wakes up if it takes damage"), "pseudodragon" Sting and "sprite" Shortbow: the damage ends an unconsciousness the
    // simulator does not impose, not the Poisoned it does (review S6), so Poisoned has no flag and the warning stays.
    [InlineData("drow", "Hand Crossbow")]
    [InlineData("pseudodragon", "Sting")]
    [InlineData("sprite", "Shortbow")]
    public void Poisons_2014_KeepTheirWarning_AndTheirPoisonedDoesNotEndOnDamage(string slug, string action)
    {
        var block = Block("2014", slug);

        var rider = Action(block, action).OnHit.Single(e => e.Condition is not null);
        Assert.Equal(V.Conditions.Poisoned, rider.Condition!.Condition);
        Assert.Null(rider.Condition.EndsOnDamage);
        Assert.True(Warned(block, V.WarningCodes.Approximated, action, "Its condition ends early in the text"));
    }

    [Fact]
    public void HorrorNimbus_2024_EndsOnDamage_AndWarnsAboutLosingLineOfSight()
    {
        // 2024 5e-SRD-Monsters.json "nalfeshnee": "the target has the Frightened condition for 1 minute, until it takes damage, or
        // until it ends its turn with the nalfeshnee out of line of sight."
        var block = Block("2024", "nalfeshnee");

        var nimbus = Action(block, "Horror Nimbus");
        Assert.True(nimbus.Condition!.EndsOnDamage);
        Assert.Equal(V.Conditions.Frightened, nimbus.Condition.Condition);
        Assert.True(Warned(block, V.WarningCodes.Approximated, "bonus action Horror Nimbus", "Ending it by losing line of sight is not simulated; damage ends it."));
    }

    [Theory]
    // The kept sentences: a web or rope that must be destroyed (2024 "erinyes", "ettercap", "giant-spider"), and the 2024 incubus
    // whose unconsciousness is in a "has 20 Hit Points or fewer" sentence the simulator skips whole.
    [InlineData("erinyes", "Entangling Rope (Requires Magic Rope)", "Entangling Rope")]
    [InlineData("ettercap", "Web Strand", "Web Strand")]
    [InlineData("giant-spider", "Web", "Web")]
    [InlineData("incubus", "Nightmare", "bonus action Nightmare")]
    public void EndsEarly_2024_ForOtherReasons_KeepsItsWarning(string slug, string action, string where)
    {
        var block = Block("2024", slug);

        Assert.True(block.Warnings.Any(w => w.Code == V.WarningCodes.Approximated && w.Where.StartsWith(where, StringComparison.Ordinal) &&
                                            w.Message.StartsWith("Its condition ends early in the text", StringComparison.Ordinal)), $"{slug} {action}");
        Assert.DoesNotContain(AllActions(block).SelectMany(a => a.OnHit.Select(e => e.Condition).Append(a.Condition)), c => c?.EndsOnDamage == true);
    }

    [Fact]
    public void WillOWisp_2024_Vanish_StaysNotSimulated()
    {
        // 2024 "will-o-wisp" Vanish: "…which ends early immediately after the wisp makes an attack roll": not about damage.
        Assert.True(Warned(Block("2024", "will-o-wisp"), V.WarningCodes.NotModelled, "bonus action Vanish", "Not simulated"));
    }

    // ---- N4 (F5): charge and pounce ------------------------------------------------------------------------------------

    [Fact]
    public void ChargeWarning_Is93CharactersAndMatchesNoGapRegex()
    {
        var warning = new NormalizationWarning(V.WarningCodes.Approximated, "Gore", MonsterNormalizerChargeText);

        Assert.Equal(93, MonsterNormalizerChargeText.Length);
        Assert.Empty(SimulationGaps.Classify(Block("2024", "boar") with { Warnings = [warning] }));
    }

    private const string MonsterNormalizerChargeText = "Applied on its first turn only (a charge from out of reach); later charges are not simulated.";

    [Fact]
    public void Boar_2014_ChargeIsAnExtraDamageRider_AndAStrengthSaveForProne()
    {
        // 2014 "boar" Charge: "moves at least 20 ft. straight toward a target and then hits it with a tusk attack on the same turn,
        // the target takes an extra 3 (1d6) slashing damage. If the target is a creature, it must succeed on a DC 11 Strength
        // saving throw or be knocked prone."
        var block = Block("2014", "boar");

        var tusk = Action(block, "Tusk");
        var damage = tusk.OnHit.Single(e => e.Kind == V.EffectKinds.Damage);
        Assert.Equal(("1d6 slashing", true), (Dice(damage.Damage), damage.Charge == true));
        var save = tusk.OnHit.Single(e => e.Kind == V.EffectKinds.Save);
        Assert.Equal((DslValues.Abilities.Str, 11, V.OnSuccess.None, V.Conditions.Prone, true), (save.Save!.Ability, save.Save.Dc, save.Save.OnSuccess, save.Condition!.Condition, save.Charge == true));
        Assert.Null(save.FollowUp);
        Assert.Equal(V.TraitKinds.Charge, block.Traits.Single(t => t.Name == "Charge").Kind);
        Assert.Single(block.Warnings, w => w.Where == "trait Charge");
        Assert.Equal(MonsterNormalizerChargeText, block.Warnings.Single(w => w.Where == "trait Charge").Message);
    }

    [Theory]
    // Pounce and Trampling Charge: "If the target is prone, the lion can make one bite attack against it as a bonus action."
    // 2014 "lion", "tiger", "panther", "saber-toothed-tiger", "weretiger-tiger", "weretiger-hybrid": claw then bite; "mammoth",
    // "triceratops", "elephant": gore (or stomp-fed) then stomp; "gorgon", "warhorse": gore or hooves then hooves.
    [InlineData("lion", "Claw", 13, "Bite")]
    [InlineData("tiger", "Claw", 13, "Bite")]
    [InlineData("panther", "Claw", 12, "Bite")]
    [InlineData("saber-toothed-tiger", "Claw", 14, "Bite")]
    [InlineData("weretiger-tiger", "Claw", 14, "Bite")]
    [InlineData("weretiger-hybrid", "Claw", 14, "Bite")]
    [InlineData("mammoth", "Gore", 18, "Stomp")]
    [InlineData("triceratops", "Gore", 13, "Stomp")]
    [InlineData("elephant", "Gore", 12, "Stomp")]
    [InlineData("gorgon", "Gore", 16, "Hooves")]
    [InlineData("warhorse", "Hooves", 14, "Hooves")]
    public void Pounce_2014_KnocksProneOnAFailedStrengthSave_AndNamesItsFollowUp(string slug, string attack, int dc, string followUp)
    {
        var block = Block("2014", slug);

        var save = Action(block, attack).OnHit.Single(e => e.Charge == true && e.Kind == V.EffectKinds.Save);
        Assert.Equal((DslValues.Abilities.Str, dc, V.Conditions.Prone), (save.Save!.Ability, save.Save.Dc, save.Condition!.Condition));
        Assert.Equal(followUp, save.FollowUp);
        Assert.Contains(AllActions(block), a => a.Name == followUp && a.Kind == V.ActionKinds.Attack);
        Assert.DoesNotContain(block.Warnings, w => w.Code == V.WarningCodes.NotModelled && w.Where.StartsWith("trait ", StringComparison.Ordinal));
    }

    [Theory]
    // Extra damage on a charging hit with no save: the centaur ("extra 10 (3d6) piercing"); an untyped extra takes the attack's type
    // (elk "extra 7 (2d6) damage" on a ram that deals bludgeoning); the minotaur adds a push the simulator has no grid for.
    [InlineData("centaur", "Pike", "3d6 piercing", null, 0)]
    [InlineData("elk", "Ram", "2d6 bludgeoning", DslValues.Abilities.Str, 13)]
    [InlineData("giant-elk", "Ram", "2d6 bludgeoning", DslValues.Abilities.Str, 14)]
    [InlineData("rhinoceros", "Gore", "2d8 bludgeoning", DslValues.Abilities.Str, 15)]
    [InlineData("unicorn", "Horn", "2d8 piercing", DslValues.Abilities.Str, 15)]
    [InlineData("minotaur", "Gore", "2d8 piercing", DslValues.Abilities.Str, 14)]
    [InlineData("wereboar-hybrid", "Tusks", "2d6 slashing", DslValues.Abilities.Str, 13)]
    [InlineData("wereboar-boar", "Tusks", "2d6 slashing", DslValues.Abilities.Str, 13)]
    [InlineData("giant-boar", "Tusk", "2d6 slashing", DslValues.Abilities.Str, 13)]
    [InlineData("giant-goat", "Ram", "2d4 bludgeoning", DslValues.Abilities.Str, 13)]
    [InlineData("giant-sea-horse", "Ram", "2d6 bludgeoning", DslValues.Abilities.Str, 11)]
    [InlineData("goat", "Ram", "1d4 bludgeoning", DslValues.Abilities.Str, 10)]
    [InlineData("minotaur-skeleton", "Gore", "2d8 piercing", DslValues.Abilities.Str, 14)]
    public void Charge_2014_ExtraDamage_TakesTheTextsDiceAndTheAttacksTypeWhenUntyped(string slug, string attack, string damage, string? ability, int dc)
    {
        var block = Block("2014", slug);

        var riders = Action(block, attack).OnHit.Where(e => e.Charge == true).ToList();
        Assert.Equal(damage, Dice(riders.Single(e => e.Kind == V.EffectKinds.Damage).Damage));
        Assert.Equal(ability is null ? null : (ability, dc), riders.SingleOrDefault(e => e.Kind == V.EffectKinds.Save) is { } s ? (s.Save!.Ability, s.Save.Dc) : ((string, int)?)null);
    }

    [Fact]
    public void Charge_2014_EveryChargerHasExactlyOneChargedAttack_AndOneWarning()
    {
        // The 25 2014 monsters with Charge, Pounce or Trampling Charge (2014 data: boar, centaur, elephant, elk, giant boar, giant elk,
        // giant goat, giant sea horse, goat, gorgon, lion, mammoth, minotaur, minotaur skeleton, panther, rhinoceros, saber-toothed
        // tiger, tiger, triceratops, unicorn, warhorse, wereboar boar and hybrid, weretiger hybrid and tiger).
        var chargers = CorrectedSrd.Shipped.StatBlocks("2014").Where(b => b.Traits.Any(t => t.Kind == V.TraitKinds.Charge)).ToList();

        Assert.Equal(25, chargers.Count);
        Assert.All(chargers, b =>
        {
            Assert.Equal(1, AllActions(b).Count(a => a.OnHit.Any(e => e.Charge == true)));
            Assert.Single(b.Warnings, w => w.Message == MonsterNormalizerChargeText);
            Assert.DoesNotContain(b.Traits, t => t.Kind == V.TraitKinds.NotModelled && t.Name.Contains("Charge", StringComparison.Ordinal));
        });
    }

    [Theory]
    // 2024 "boar" Gore: "If the target is a Medium or smaller creature and the boar moved 20+ feet straight toward it immediately
    // before the hit, the target takes an extra 3 (1d6) Piercing damage and has the Prone condition."
    [InlineData("boar", "Gore", "1d6 piercing", "Medium", null)]
    [InlineData("elk", "Ram", "1d6 bludgeoning", "Large", null)]
    [InlineData("giant-boar", "Gore", "2d6 piercing", "Large", null)]
    [InlineData("giant-elk", "Ram", "2d4 bludgeoning", "Huge", null)]
    [InlineData("giant-goat", "Ram", "2d4 bludgeoning", "Large", null)]
    [InlineData("rhinoceros", "Gore", "2d8 piercing", "Large", null)]
    [InlineData("triceratops", "Gore", "2d8 piercing", "Huge", null)]
    [InlineData("warhorse", "Hooves", "2d4 bludgeoning", "Large", null)]
    [InlineData("minotaur-of-baphomet", "Gore", "3d6 piercing", "Large", null)]
    [InlineData("minotaur-skeleton", "Gore", "2d8 piercing", "Large", null)]
    [InlineData("wereboar-boar", "Tusk", "2d6 piercing", "Medium", null)]
    [InlineData("wereboar-hybrid", "Tusk", "2d6 piercing", "Medium", null)]
    // Prone only: the 2024 elephant, gorgon, mammoth and skeleton warhorse; the allosaurus adds its Bite as part of the hit.
    [InlineData("elephant", "Gore", null, "Huge", null)]
    [InlineData("gorgon", "Gore", null, "Large", null)]
    [InlineData("mammoth", "Gore", null, "Huge", null)]
    [InlineData("warhorse-skeleton", "Hooves", null, "Large", null)]
    [InlineData("allosaurus", "Claws", null, "Large", "Bite")]
    public void Charge_2024_ReadsTheSentenceAsRiders(string slug, string attack, string? damage, string size, string? followUp)
    {
        var block = Block("2024", slug);

        var riders = Action(block, attack).OnHit.Where(e => e.Charge == true).ToList();
        var damageRider = riders.SingleOrDefault(e => e.Kind == V.EffectKinds.Damage);
        Assert.Equal(damage, damageRider is { } d ? Dice(d.Damage) : null);
        if (damageRider is not null)
        {
            // The size test applies to the extra damage too ("If the target is a Medium or smaller creature …, the target takes an extra 3 (1d6)").
            Assert.Equal(size, damageRider.MaxSize);
        }

        var prone = riders.Single(e => e.Kind == V.EffectKinds.Condition);
        Assert.Equal((V.Conditions.Prone, size, followUp), (prone.Condition!.Condition, prone.MaxSize, prone.FollowUp));
        Assert.Single(block.Warnings, w => w.Where == attack && w.Message == MonsterNormalizerChargeText);
        Assert.DoesNotContain(block.Warnings, w => w.Message.Contains("moved ", StringComparison.Ordinal) && w.Message.Contains("feet straight", StringComparison.Ordinal));
        if (followUp is not null)
        {
            Assert.Contains(block.Actions, a => a.Name == followUp && a.Kind == V.ActionKinds.Attack);
        }
    }

    [Fact]
    public void Goat_2024_ChargeVariant_IsTheDifferenceBetweenTheTwoDamages()
    {
        // 2024 "goat" Ram: "Hit: 1 Bludgeoning damage, or 2 (1d4) Bludgeoning damage if the goat moved 20+ feet straight toward the
        // target immediately before the hit." The charge rider is 1d4 - 1, so a charging hit deals 1d4 in all.
        var ram = Action(Block("2024", "goat"), "Ram");

        Assert.Equal("1 bludgeoning", Dice(ram.Damage));
        var rider = ram.OnHit.Single(e => e.Charge == true);
        Assert.Equal("1d4-1 bludgeoning", Dice(rider.Damage));
    }

    [Fact]
    public void GiantSeahorse_2024_ChargeVariant_IsTheDifferenceOfTheMeans()
    {
        // 2024 "giant-seahorse" Ram: "9 (2d6 + 2) Bludgeoning damage, or 11 (2d8 + 2) … if the seahorse moved 20+ feet straight toward
        // the target". Dice cannot subtract, so the rider is the difference of the means: 11 - 9 = 2.
        var ram = Action(Block("2024", "giant-seahorse"), "Ram");

        Assert.Equal("2d6+2 bludgeoning", Dice(ram.Damage));
        Assert.Equal("2 bludgeoning", Dice(ram.OnHit.Single(e => e.Charge == true).Damage));
    }

    [Fact]
    public void Charge_BothEditions_LeaveOnlyTheBulettesLeapAsAChargeGap()
    {
        foreach (var edition in SrdEdition.All)
        {
            var left = CorrectedSrd.Shipped.StatBlocks(edition).Where(b => SimulationGaps.Classify(b).Any(g => g.Kind == SimulationGaps.Kinds.Charge)).Select(b => b.Ref).ToList();
            Assert.Equal(edition == "2014" ? ["2014/monster/bulette"] : [], left);
        }
    }

    // ---- N5 (F7): hit point maximum drain --------------------------------------------------------------------------------

    [Theory]
    // 2014 "wight" Life Drain: "The target must succeed on a DC 13 Constitution saving throw or its hit point maximum is reduced by an
    // amount equal to the damage taken." "specter" DC 10 is the same; the clay golem's Slam reduces it by the whole hit.
    [InlineData("wight", "Life Drain", 13)]
    [InlineData("specter", "Life Drain", 10)]
    [InlineData("clay-golem", "Slam", 15)]
    public void Drain_2014_WithASave_IsAMaxHpReductionRiderWithThatSave(string slug, string attack, int dc)
    {
        var block = Block("2014", slug);

        var drain = Action(block, attack).OnHit.Single(e => e.Kind == V.EffectKinds.MaxHpReduction);
        Assert.Equal((DslValues.Abilities.Con, dc, V.OnSuccess.None), (drain.Save!.Ability, drain.Save.Dc, drain.Save.OnSuccess));
        Assert.Null(drain.DrainType);
        Assert.Null(drain.HealsSource);
        Assert.DoesNotContain(block.Warnings, w => w.Message.Contains("hit point maximum", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    // 2014 "vampire-vampire", "vampire-bat" (the vampire's other forms) and "vampire-spawn" Bite: "The target's hit point maximum is
    // reduced by an amount equal to the necrotic damage taken, and the vampire regains hit points equal to that amount." No save.
    [InlineData("vampire-vampire")]
    [InlineData("vampire-bat")]
    [InlineData("vampire-spawn")]
    public void Drain_2014_Vampires_ReduceByTheNecroticPart_AndHealTheBiter(string slug)
    {
        var block = Block("2014", slug);

        var drain = Action(block, "Bite").OnHit.Single(e => e.Kind == V.EffectKinds.MaxHpReduction);
        Assert.Null(drain.Save);
        Assert.Equal(("necrotic", true), (drain.DrainType, drain.HealsSource == true));
        Assert.DoesNotContain(block.Warnings, w => w.Message.Contains("hit point maximum", StringComparison.OrdinalIgnoreCase) || w.Message.Contains("own healing", StringComparison.Ordinal));
    }

    [Theory]
    // 2024 "clay-golem" Slam: "…and the target's Hit Point maximum decreases by an amount equal to the Acid damage taken." "specter"
    // Life Drain: "If the target is a creature, its Hit Point maximum decreases by an amount equal to the damage taken."
    [InlineData("clay-golem", "Slam", "acid")]
    [InlineData("specter", "Life Drain", null)]
    public void Drain_2024_WithNoSave_IsAMaxHpReductionRider(string slug, string attack, string? type)
    {
        var block = Block("2024", slug);

        var drain = Action(block, attack).OnHit.Single(e => e.Kind == V.EffectKinds.MaxHpReduction);
        Assert.Null(drain.Save);
        Assert.Equal(type, drain.DrainType);
        Assert.DoesNotContain(block.Warnings, w => w.Message.Contains("hit point maximum", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    // Not simulated, and still said: a disease that drains every 24 hours (death dog, otyugh, diseased rat) and mummy rot ("can't
    // regain hit points" and a drain every 24 hours). The save-action drains (2024 wight, vampires, succubus) are simulated since
    // FEAT-PIN's Q1 (MonsterPinBehaviourTests) and lost their warning.
    [InlineData("2014", "death-dog")]
    [InlineData("2014", "otyugh")]
    [InlineData("2014", "mummy")]
    [InlineData("2014", "mummy-lord")]
    [InlineData("2024", "death-dog")]
    [InlineData("2024", "otyugh")]
    [InlineData("2024", "mummy")]
    public void Drain_ThatIsNotAnAttackRider_KeepsItsWarning(string edition, string slug)
    {
        var block = Block(edition, slug);

        Assert.Contains(block.Warnings, w => w.Message.Contains("hit point maximum", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(AllActions(block).SelectMany(a => a.OnHit), e => e.Kind == V.EffectKinds.MaxHpReduction);
    }

    // ---- N6 (F8): reactions with nothing to do ----------------------------------------------------------------------------

    [Theory]
    [InlineData("2014", "shrieker", "Reaction Shriek: no effect in a simulated fight (an alarm sound).")]
    [InlineData("2014", "stone-giant", "Reaction Rock Catching: no effect in a simulated fight (nothing hurls rocks at it).")]
    [InlineData("2024", "shrieker-fungus", "Reaction Shriek: no effect in a simulated fight (an alarm sound).")]
    [InlineData("2024", "giant-octopus", "Reaction Ink Cloud: no effect in a simulated fight (obscuring water; there is no light or vision model).")]
    [InlineData("2024", "nalfeshnee", "Reaction Pursuit: no effect in a simulated fight (teleporting; there is no grid).")]
    public void Reactions_WithNoCombatEffect_AreNotesNotWarnings(string edition, string slug, string note)
    {
        var block = Block(edition, slug);

        Assert.Contains(note, block.Notes);
        Assert.DoesNotContain(block.Warnings, w => w.Message.StartsWith("Reactions other than Parry", StringComparison.Ordinal) && w.Where.Contains(note.Split(':')[0][9..], StringComparison.Ordinal));
    }
}
