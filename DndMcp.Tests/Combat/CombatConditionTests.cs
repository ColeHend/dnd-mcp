using System.Text.Json.Nodes;
using DndMcp.Domain.Characters;
using DndMcp.Domain.Combat;
using DndMcp.Domain.Core;
using Xunit;
using static DndMcp.Tests.Combat.CombatKit;
using D = DndMcp.Domain.Combat.CombatValues.Durations;
using K = DndMcp.Domain.Combat.CombatValues.ReminderKinds;
using L = DndMcp.Domain.Campaign.CampaignValues.CombatLogKinds;
using P = DndMcp.Domain.Combat.CombatValues.Purposes;

namespace DndMcp.Tests.Combat;

/// <summary>
/// Invariant: <c>condition</c>, <c>concentration</c> and <c>use</c> (contract §6.5, §6.6) change only what they say: an SRD
/// condition is matched forgivingly and anything else is a named effect; a duplicate from the same source is refused, an
/// immunity is "no effect" for that target; Unconscious brings Prone; an incapacitating condition breaks concentration and
/// ends the grapples its bearer holds; exhaustion is a column changed by levels (the maximum and death follow);
/// <c>resource</c> spends one use while adding. A concentration starts (ending the previous and what it held), drops,
/// or resolves the OLDEST pending save, given or rolled with the Con bonus of the sheet or the stat block.
/// </summary>
public sealed class CombatConditionTests
{
    private static EncounterState Abc(string edition = E2024) => Fight(edition, ("A", 20), ("B", 15), ("C", 10));

    // ------------------------------------------------------------------------------------------------------------------
    // condition

    [Fact]
    public void Add_SrdNameMatchedForgivingly_OtherNamesAreEffects()
    {
        var result = Step(Abc(), new ConditionOp(["C"]) { Add = ["Frightened ", "Hex"], Source = "A" });
        var names = result.Next.Named("C").Conditions.Select(c => c.Name).ToList();
        Assert.Equal(["frightened", "Hex"], names);
        Assert.Contains(result.Notes, n => n == "Hex is not an SRD condition: tracked as an effect.");
        var row = result.Changes.Single(c => c.Kind == L.Condition);
        Assert.Equal(result.Next.Named("A").Id, row.ActorId);
    }

    [Fact]
    public void Add_DuplicateFromTheSameSource_IsRefused_AnotherSourceIsNot()
    {
        var s = Step(Abc(), new ConditionOp(["C"]) { Add = ["frightened"], Source = "A" }).Next;
        var ex = Assert.Throws<DndInputException>(() => Step(s, new ConditionOp(["C"]) { Add = ["frightened"], Source = "A" }));
        Assert.Contains("C already has frightened from A", ex.Message, StringComparison.Ordinal);
        Assert.Equal(2, Step(s, new ConditionOp(["C"]) { Add = ["frightened"], Source = "B" }).Next.Named("C").Conditions.Count);
    }

    [Fact]
    public void Add_ConditionImmunity_NoEffectForThatTargetOnly()
    {
        var s = Add(Encounter(E2014), Monster(Block(E2014, "zombie"), hp: HpChoice.Avg), new AddEntry { Name = "Hero", Hp = HpChoice.Of(20) }).Next;
        var result = Step(s, new ConditionOp(["zombie", "hero"]) { Add = ["poisoned"] });
        Assert.False(result.Next.Named("Zombie").Has("poisoned"));
        Assert.True(result.Next.Named("Hero").Has("poisoned"));
        Assert.Contains("no effect: Zombie is immune to poisoned", result.Notes);
    }

    [Fact]
    public void Add_TheSheetsConditionImmunity_NoEffectForASheetSeededCombatant()
    {
        var sheet = Sheet("e-ward", """{ "classes": [{ "class": "fighter", "level": 5 }], "max_hp": 40, "defenses": { "condition_immune": ["poisoned"] } }""", E2024);
        var s = Add(Encounter(), Pc("e-ward", "Ward", "character:ward", sheet)).Next;
        var result = Step(s, new ConditionOp(["ward"]) { Add = ["poisoned", "frightened"], Source = "a cursed idol" });
        Assert.Equal(["frightened"], result.Next.Named("Ward").Conditions.Select(c => c.Name));
        Assert.Contains("no effect: Ward is immune to poisoned", result.Notes);
    }

    [Fact]
    public void Add_ExhaustionToAMonsterImmuneToIt_NoEffect_TheLevelStays()
    {
        // The 2014 mummy is immune to exhaustion.
        var s = Add(Encounter(E2014), Monster(Block(E2014, "mummy"), hp: HpChoice.Avg)).Next;
        var result = Step(s, new ConditionOp(["mummy"]) { Add = ["exhaustion"], Level = 2 });
        Assert.Equal(0, result.Next.Named("Mummy").Exhaustion);
        Assert.Contains("no effect: Mummy is immune to exhaustion", result.Notes);
        Assert.DoesNotContain(result.Changes, c => c.Kind == L.Condition);
    }

    [Fact]
    public void Add_Hidden_IsRefusedPointingAtSet()
    {
        var ex = Assert.Throws<DndInputException>(() => Step(Abc(), new ConditionOp(["C"]) { Add = ["Hidden"] }));
        Assert.Contains("set {\"hidden\": true}", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Add_Unconscious_BringsProne_AndDefeatsAnEnemy()
    {
        var s = Step(Abc(), new ConditionOp(["C"]) { Add = ["unconscious"] }).Next;
        Assert.True(s.Named("C").Has("prone"));
        Assert.True(s.Named("C").Defeated);
    }

    [Fact]
    public void Add_Incapacitating_BreaksTheBearersConcentration()
    {
        var s = Step(Abc(), new ConcentrationOp(["B"]) { Spell = "Bless" }).Next;
        var result = Step(s, new ConditionOp(["B"]) { Add = ["stunned"] });
        Assert.Null(result.Next.Named("B").Concentration);
        Assert.True(result.Says(K.ConcentrationBroken, "Bless", "stunned"));
        var poisoned = Step(s, new ConditionOp(["B"]) { Add = ["poisoned"] });
        Assert.NotNull(poisoned.Next.Named("B").Concentration);
    }

    [Fact]
    public void Add_RageWhileConcentrating_RemindsToDropIt_NeverEndsItItself()
    {
        var s = Step(Abc(), new ConcentrationOp(["A"]) { Spell = "Bless" }).Next;
        var raging = Step(s, new ConditionOp(["A"]) { Add = ["Rage"] });
        Assert.NotNull(raging.Next.Named("A").Concentration);
        var reminder = Assert.Single(raging.Of(K.ConcentrationBroken));
        Assert.Equal("combat {\"action\": \"concentration\", \"targets\": [\"a\"], \"drop\": true}", reminder.Call);
        Assert.Empty(Step(Abc(), new ConditionOp(["A"]) { Add = ["Rage"] }).Of(K.ConcentrationBroken));
    }

    [Fact]
    public void Add_ExhaustionByLevels_ACall_CarriesTheEffectsLine_SixKills()
    {
        var s = Step(Abc(), new ConditionOp(["C"]) { Add = ["exhaustion"], Level = 2 });
        Assert.Equal(2, s.Next.Named("C").Exhaustion);
        Assert.Empty(s.Next.Named("C").Conditions);
        Assert.True(s.Says(K.ExhaustionEffects, "C", "Exhaustion 2: D20 Tests −4; Speed −10 ft"));
        var removed = Step(s.Next, new ConditionOp(["C"]) { Remove = ["exhaustion"] });
        Assert.Equal(1, removed.Next.Named("C").Exhaustion);
        var dead = Step(s.Next, new ConditionOp(["C"]) { Add = ["exhaustion"], Level = 4 });
        Assert.True(dead.Next.Named("C").Dead);
        Assert.True(dead.Says(K.Died, "exhaustion 6"));
    }

    [Fact]
    public void Add_2014ExhaustionFour_HalvesTheMaximum_HpDropsToIt()
    {
        var s = Step(Abc(E2014), new ConditionOp(["C"]) { Add = ["exhaustion"], Level = 4 });
        Assert.Equal(15, s.Next.Named("C").Hp);
        Assert.Equal(15, s.Next.Named("C").EffectiveMaxHp(E2014));
    }

    [Fact]
    public void Add_WithResource_SpendsOneUseOfEachTarget_RefusedWhenNoneLeft()
    {
        var sheet = Sheet("e-x", """{ "classes": [{ "class": "barbarian", "level": 3 }], "max_hp": 30, "resources": [{ "name": "Rage", "max": 1 }] }""", E2024);
        var s = Add(Encounter(), Pc("e-x", "X", "character:x", sheet)).Next;
        s = Step(s, new ConditionOp(["x"]) { Add = ["Rage"], Resource = "Rage" }).Next;
        Assert.Equal(1, s.Named("X").Resources["rage"].Used);
        s = Step(s, new ConditionOp(["x"]) { Remove = ["Rage"] }).Next;
        var ex = Assert.Throws<DndInputException>(() => Step(s, new ConditionOp(["x"]) { Add = ["Rage"], Resource = "Rage" }));
        Assert.Contains("only 0 of 1 left", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Add_SourceNamingNoCombatant_KeptAsItsNote()
    {
        var s = Step(Abc(), new ConditionOp(["C"]) { Add = ["exhaustion"], Source = "water pressure below the fifth station" });
        Assert.Equal(1, s.Next.Named("C").Exhaustion);
        var curse = Step(Abc(), new ConditionOp(["C"]) { Add = ["cursed"], Source = "the old shrine", Duration = "until removed" }).Next.Named("C").Conditions.Single();
        Assert.Equal((null, "the old shrine"), (curse.Source, curse.SourceNote));
    }

    [Fact]
    public void Add_SourceDefaultsToTheTurnHolder()
    {
        var curse = Step(Abc().Next(), new ConditionOp(["C"]) { Add = ["charmed"] }).Next.Named("C").Conditions.Single();
        Assert.Equal(Abc().Next().Named("B").Id, curse.Source);
    }

    [Fact]
    public void Add_TimedWithDcAndAbility_AddsTheSave_SaveEndsHasIt()
    {
        var timed = Step(Abc(), new ConditionOp(["C"]) { Add = ["frightened"], Duration = "1 minute", Dc = 14, Ability = "Wisdom" }).Next.Named("C").Conditions.Single();
        Assert.Equal(new ConditionSave("wis", 14), timed.Save);
        var plain = Step(Abc(), new ConditionOp(["C"]) { Add = ["frightened"], Duration = "1 minute" }).Next.Named("C").Conditions.Single();
        Assert.Null(plain.Save);
    }

    [Fact]
    public void Add_EffectWithExceptButNoAll_IsRefused()
    {
        var ex = Assert.Throws<DndInputException>(() => Step(Abc(), new ConditionOp(["C"]) { Add = ["Ward"], Effect = new EffectInput(Resist: ["fire"], Except: ["cold"]) }));
        Assert.Contains("narrows an \"all\" entry", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Add_EffectAc_RaisesTheDisplayedAc()
    {
        var s = Step(Abc(), new ConditionOp(["C"]) { Add = ["Shield of Faith"], Effect = new EffectInput(Ac: 2) }).Next;
        Assert.Equal((12, 14), (s.Named("C").Ac!.Value, s.Named("C").DisplayedAc!.Value));
    }

    [Fact]
    public void AddAndRemove_Together_IsRefused()
    {
        Assert.Throws<DndInputException>(() => Step(Abc(), new ConditionOp(["C"]) { Add = ["prone"], Remove = ["prone"] }));
        Assert.Throws<DndInputException>(() => Step(Abc(), new ConditionOp(["C"])));
    }

    [Fact]
    public void Remove_BySource_OnlyThatSourcesEntry_NothingToRemoveIsANote()
    {
        var s = Step(Abc(), new ConditionOp(["C"]) { Add = ["frightened"], Source = "A" }).Next;
        s = Step(s, new ConditionOp(["C"]) { Add = ["frightened"], Source = "B" }).Next;
        var removed = Step(s, new ConditionOp(["C"]) { Remove = ["frightened"], Source = "B" }).Next;
        Assert.Equal(s.Named("A").Id, removed.Named("C").Conditions.Single().Source);
        Assert.Contains("no effect: C has no blinded", Step(s, new ConditionOp(["C"]) { Remove = ["blinded"] }).Notes);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // concentration

    [Fact]
    public void Concentration_StartingAnother_EndsThePreviousAndWhatItHeld()
    {
        var s = Step(Abc(), new ConcentrationOp(["A"]) { Spell = "Hold Person" }).Next;
        s = Step(s, new ConditionOp(["C"]) { Add = ["paralyzed"], Duration = "concentration" }).Next;
        var swapped = Step(s, new ConcentrationOp(["A"]) { Spell = "Bless", Duration = "1 minute" });
        Assert.Equal("Bless", swapped.Next.Named("A").Concentration!.Spell);
        Assert.False(swapped.Next.Named("C").Has("paralyzed"));
        Assert.True(swapped.Says(K.ConcentrationBroken, "Hold Person", "started concentrating on Bless"));
    }

    [Fact]
    public void Concentration_NoDuration_EndsWithTheFight_TheResultSaysGiveDuration()
    {
        var result = Step(Abc(), new ConcentrationOp(["A"]) { Spell = "Bless" });
        Assert.Null(result.Next.Named("A").Concentration!.Expires);
        Assert.Contains(result.Notes, n => n.Contains("give duration", StringComparison.Ordinal));
    }

    [Fact]
    public void Concentration_ATimedDuration_EndsAtTheStartOfItsAnchorsTurn()
    {
        var s = Step(Abc(), new ConcentrationOp(["A"]) { Spell = "Bless", Duration = "1 round" }).Next;
        s = Step(s, new ConditionOp(["C"]) { Add = ["Bless"], Duration = "concentration" }).Next;
        (s, _) = NextUntil(s, "C");
        Assert.NotNull(s.Named("A").Concentration);
        var wrap = Step(s, new NextOp());
        Assert.Null(wrap.Next.Named("A").Concentration);
        Assert.False(wrap.Next.Named("C").Has("Bless"));
    }

    [Fact]
    public void Concentration_NotADuration_IsRefused()
    {
        Assert.Throws<DndInputException>(() => Step(Abc(), new ConcentrationOp(["A"]) { Spell = "Bless", Duration = "until the end of your next turn" }));
    }

    [Fact]
    public void Concentration_SaveResolvesTheOldestPendingFirst()
    {
        var s = Step(Abc(), new ConcentrationOp(["A"]) { Spell = "Bless" }).Next;
        s = Step(s, new DamageOp(["A"]) { Amount = 4 }).Next; // DC 10
        s = Step(s, new DamageOp(["A"]) { Amount = 24, Source = "B" }).Next; // DC 12
        Assert.Equal([10, 12], s.Named("A").Concentration!.Pending);
        var first = Step(s, new ConcentrationOp(["A"]) { Total = 11 });
        Assert.Equal([12], first.Next.Named("A").Concentration!.Pending);
        var second = Step(first.Next, new ConcentrationOp(["A"]) { Total = 11 });
        Assert.Null(second.Next.Named("A").Concentration);
        Assert.True(second.Says(K.ConcentrationBroken, "failed the save (11 against DC 12)"));
    }

    [Fact]
    public void Concentration_NoSaveDue_IsRefused_NotConcentrating_IsRefused()
    {
        var s = Step(Abc(), new ConcentrationOp(["A"]) { Spell = "Bless" }).Next;
        Assert.Throws<DndInputException>(() => Step(s, new ConcentrationOp(["A"]) { Total = 15 }));
        Assert.Throws<DndInputException>(() => Step(Abc(), new ConcentrationOp(["A"]) { Total = 15 }));
        Assert.Throws<DndInputException>(() => Step(Abc(), new ConcentrationOp(["A"]) { Drop = true }));
    }

    [Fact]
    public void Concentration_ServerSave_SheetConBonusAnd2014ExhaustionDisadvantage()
    {
        var a = Encounter(E2014);
        a = Add(a, Pc("e-belmakor", "Belmakor Silverwind", "character:belmakor", Belmakor())).Next;
        a = Step(a, new ConcentrationOp(["belmakor"]) { Spell = "Circle of Power" }).Next;
        a = Step(a, new DamageOp(["belmakor"]) { Amount = 10 }).Next;
        var need = Assert.Single(CombatTracker.Needs(a, new ConcentrationOp(["belmakor"])));
        Assert.Equal(("1d20+7", P.ConcentrationSave), (need.Expression, need.Purpose));
        var kept = Step(a, new ConcentrationOp(["belmakor"]), 3);
        Assert.NotNull(kept.Next.Named("Belmakor Silverwind").Concentration);
        Assert.Equal("concentration:e-belmakor", kept.Changes.Single().RollKey);

        var tired = Step(a, new ConditionOp(["belmakor"]) { Add = ["exhaustion"], Level = 3 }).Next;
        Assert.Equal("2d20kl1+7", Assert.Single(CombatTracker.Needs(tired, new ConcentrationOp(["belmakor"]))).Expression);
    }

    [Fact]
    public void Concentration_MonsterSave_UsesTheStatBlocksConSave()
    {
        var s = Add(Encounter(E2014), Monster(Block(E2014, "lich"), hp: HpChoice.Avg)).Next;
        s = Step(s, new ConcentrationOp(["lich"]) { Spell = "Dominate Monster" }).Next;
        s = Step(s, new DamageOp(["lich"]) { Amount = 10 }).Next;
        Assert.Equal("1d20+10", Assert.Single(CombatTracker.Needs(s, new ConcentrationOp(["lich"]))).Expression);
    }

    [Fact]
    public void Concentration_SlotLevel_SpendsTheSheetsSlot_RefusedWithoutSlots()
    {
        var a = Add(Encounter(E2014), Pc("e-belmakor", "Belmakor Silverwind", "character:belmakor", Belmakor())).Next;
        var started = Step(a, new ConcentrationOp(["belmakor"]) { Spell = "Circle of Power", SlotLevel = 5 }).Next;
        Assert.Equal(1, started.Named("Belmakor Silverwind").Resources["slot:5"].Used);
        Assert.Throws<DndInputException>(() => Step(Abc(), new ConcentrationOp(["A"]) { Spell = "Bless", SlotLevel = 1 }));
    }

    // ------------------------------------------------------------------------------------------------------------------
    // use

    [Fact]
    public void Use_SheetSlotsPactAndResources_NegativeRestores_RefusedBeyond()
    {
        var a = Add(Encounter(E2014), Pc("e-belmakor", "Belmakor Silverwind", "character:belmakor", Belmakor())).Next;
        a = Step(a, new UseOp(["belmakor"]) { SlotLevel = 6 }).Next;
        Assert.Equal(1, a.Named("Belmakor Silverwind").Resources["slot:6"].Used);
        Assert.Throws<DndInputException>(() => Step(a, new UseOp(["belmakor"]) { SlotLevel = 6 }));
        a = Step(a, new UseOp(["belmakor"]) { SlotLevel = 6, Amount = -1 }).Next;
        Assert.Equal(0, a.Named("Belmakor Silverwind").Resources["slot:6"].Used);
        Assert.Throws<DndInputException>(() => Step(a, new UseOp(["belmakor"]) { SlotLevel = 6, Amount = -1 }));
        a = Step(a, new UseOp(["belmakor"]) { Resource = "blade" }).Next;
        Assert.Equal(1, a.Named("Belmakor Silverwind").Resources["bladesong"].Used);
        var tracker = Assert.Throws<DndInputException>(() => Step(a, new UseOp(["belmakor"]) { Resource = "Contingency" }));
        Assert.Contains("tracker", tracker.Message, StringComparison.Ordinal);
        Assert.Throws<DndInputException>(() => Step(a, new UseOp(["belmakor"]) { Pact = true }));
    }

    [Fact]
    public void Use_MonsterPerDayAndPool()
    {
        var s = Add(Encounter(E2014), Monster(Block(E2014, "lich"), hp: HpChoice.Avg)).Next;
        var lich = s.Named("Lich");
        Assert.Contains("pool:slot:9", lich.Resources.Keys);
        s = Step(s, new UseOp(["lich"]) { SlotLevel = 9 }).Next;
        Assert.Equal(1, s.Named("Lich").Resources["pool:slot:9"].Used);
        Assert.Throws<DndInputException>(() => Step(s, new UseOp(["lich"]) { SlotLevel = 9 }));
    }

    [Fact]
    public void Use_ExactlyOneThing_AndOneTarget()
    {
        var s = Abc();
        Assert.Throws<DndInputException>(() => Step(s, new UseOp(["A"])));
        Assert.Throws<DndInputException>(() => Step(s, new UseOp(["A"]) { SlotLevel = 1, Pact = true }));
        var ex = Assert.Throws<DndInputException>(() => Step(s, new UseOp(["A", "B"]) { SlotLevel = 1 }));
        Assert.Contains("exactly one target", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Use_ItemFromItsOwnInventory_SheetSeededOnly_LeftAfterTheFightsUses()
    {
        var s = Add(Encounter(), [.. PartyB()]).Next;
        s = Step(s, new UseOp(["bjorn-mountainfell"]) { Item = "potion", Holdings = HoldingsB() }).Next;
        Assert.Equal(1, s.Named("Björn Mountainfell").Resources["item:h-potion"].Used);
        s = Step(s, new UseOp(["bjorn-mountainfell"]) { Item = "Potion of Healing", Holdings = HoldingsB() }).Next;
        var ex = Assert.Throws<DndInputException>(() => Step(s, new UseOp(["bjorn-mountainfell"]) { Item = "Potion of Healing", Holdings = HoldingsB() }));
        Assert.Contains("has 0 Potion of Healing left", ex.Message, StringComparison.Ordinal);
        var other = Assert.Throws<DndInputException>(() => Step(s, new UseOp(["fishman-monk"]) { Item = "Potion of Healing", Holdings = HoldingsB() }));
        Assert.Contains("not in The fishman monk's inventory", other.Message, StringComparison.Ordinal);
        var row = Step(Add(Encounter(), [.. PartyB()]).Next, new UseOp(["bjorn-mountainfell"]) { Item = "potion", Holdings = HoldingsB() }).Changes.Single();
        Assert.Equal("item:h-potion", JsonNode.Parse(row.Detail!)!["key"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(int.MinValue, "slot")]
    [InlineData(int.MinValue, "resource")]
    [InlineData(int.MinValue, "item")]
    [InlineData(int.MaxValue, "slot")]
    [InlineData(-21, "resource")]
    [InlineData(0, "item")]
    public void Use_AnAmountOutOfRange_IsRefusedWithTheRange_NeverAnOverflow(int amount, string what)
    {
        // C01: int.MinValue has no positive counterpart; |amount| is compared as a long, as campaign_character's use does.
        var s = Add(Encounter(E2014), Pc("e-belmakor", "Belmakor Silverwind", "character:belmakor", Belmakor()), PartyB()[0]).Next;
        UseOp op = what switch
        {
            "slot" => new UseOp(["belmakor"]) { SlotLevel = 1, Amount = amount },
            "resource" => new UseOp(["belmakor"]) { Resource = "Bladesong", Amount = amount },
            _ => new UseOp(["bjorn-mountainfell"]) { Item = "Potion of Healing", Holdings = HoldingsB(), Amount = amount },
        };

        var ex = Assert.Throws<DndInputException>(() => Step(s, op));

        Assert.Equal($"amount is {amount.ToString(System.Globalization.CultureInfo.InvariantCulture)}; give 1 to 20 uses spent, or a negative number to restore.", ex.Message);
    }

    [Theory]
    [InlineData(5, "Belmakor Silverwind: 5th-level slot 1 used, 1/2 left.")]
    [InlineData(1, "Belmakor Silverwind: 1st-level slot 1 used, 2/4 left.")]
    [InlineData(2, "Belmakor Silverwind: 2nd-level slot 1 used, 2/3 left.")]
    [InlineData(3, "Belmakor Silverwind: 3rd-level slot 1 used, 2/3 left.")]
    public void Use_ASheetSlot_TheLineNamesItsLevelAsAnOrdinal_NeverTheKey(int level, string line)
    {
        // U13: "slot:3" is the resources key; the author reads "3rd-level slot".
        var s = Add(Encounter(E2014), Pc("e-belmakor", "Belmakor Silverwind", "character:belmakor", Belmakor())).Next;

        var result = Step(s, new UseOp(["belmakor"]) { SlotLevel = level });

        Assert.Equal([line], result.Notes);
    }

    [Fact]
    public void Use_AMonsterPoolAndPact_TheLinesNameTheSlotsAsTheAuthorReadsThem_TheRefusalListsOrdinals()
    {
        var lich = Add(Encounter(E2014), Monster(Block(E2014, "lich"), hp: HpChoice.Avg)).Next;
        Assert.Equal(["Lich: 9th-level slot 1 used, 0/1 left."], Step(lich, new UseOp(["lich"]) { SlotLevel = 9 }).Notes);
        var warlock = Sheet("e-hex", """{ "classes": [{ "class": "warlock", "level": 5 }], "max_hp": 38, "pact": { "level": 3, "max": 2 } }""", E2024);
        var w = Add(Encounter(), Pc("e-hex", "Hex", "character:hex", warlock)).Next;
        Assert.Equal(["Hex: 3rd-level Pact Magic slot 1 used, 1/2 left."], Step(w, new UseOp(["hex"]) { Pact = true }).Notes);

        var none = Assert.Throws<DndInputException>(() => Step(w, new UseOp(["hex"]) { SlotLevel = 4 })).Message;
        Assert.DoesNotContain("slot:", none, StringComparison.Ordinal);
        var some = Assert.Throws<DndInputException>(() => Step(lich, new UseOp(["lich"]) { SlotLevel = 9, Amount = -1 })).Message;
        Assert.Equal("Lich's 9th-level slot: only 0 used; cannot restore 1.", some);
        var belmakor = Add(Encounter(E2014), Pc("e-belmakor", "Belmakor Silverwind", "character:belmakor", Belmakor())).Next;
        var missing = Assert.Throws<DndInputException>(() => Step(belmakor, new UseOp(["belmakor"]) { SlotLevel = 8 })).Message;
        Assert.Equal(
            "Belmakor Silverwind has no 8th-level slots tracked (its slots: 1st-level, 2nd-level, 3rd-level, 4th-level, 5th-level, 6th-level); give the sheet its slots, or leave slot_level out.",
            missing);
    }

    [Theory]
    [InlineData("!!!", 1)]
    [InlineData("—", 1)]
    [InlineData("…", 2)]
    [InlineData("???", 2)]
    public void Add_AnEffectNameWithNoLetterOrDigit_IsRefused_ItWouldShareItsKeyWithEveryOtherSuchName(string name, int item)
    {
        // C02: every name with no letter or digit has the empty key, so "!!!" and "???" would be one effect to remove.
        string[] add = item == 1 ? [name] : ["poisoned", name];

        var ex = Assert.Throws<DndInputException>(() => Step(Abc(), new ConditionOp(["C"]) { Add = add }));

        Assert.Equal($"add item {item} \"{name}\" has no letter or digit; give add item {item} a name with a letter or digit.", ex.Message);
    }

    [Fact]
    public void Remove_AnEffectNameWithNoLetterOrDigit_RemovesOnlyTheEffectSpelledSo()
    {
        // Such an effect can still come in from a sheet (the sheet keeps names as typed); removing it touches no other.
        var sheet = Sheet("e-odd", """{ "classes": [{ "class": "fighter", "level": 5 }], "max_hp": 40 }""", E2024);
        sheet = sheet with { Conditions = [new SheetCondition("!!!", null, "until_removed", null, null), new SheetCondition("???", null, "until_removed", null, null)] };
        var s = Add(Encounter(), Pc("e-odd", "Odd", "character:odd", sheet)).Next;

        var removed = Step(s, new ConditionOp(["odd"]) { Remove = ["???"] }).Next;

        Assert.Equal(["!!!"], removed.Named("Odd").Conditions.Select(c => c.Name));
    }

    [Theory]
    [InlineData("concentration")]
    [InlineData("Concentration")]
    public void Add_Concentration_IsRefusedPointingAtTheConcentrationAction(string name)
    {
        // C06: an effect named "concentration" persists to the sheet, where remove ["concentration"] means the column.
        var ex = Assert.Throws<DndInputException>(() => Step(Abc(), new ConditionOp(["C"]) { Add = [name] }));

        Assert.Equal(
            "concentration is not a condition: start one with combat {\"action\": \"concentration\", \"targets\": [\"c\"], \"spell\": …} " +
            "and end it with combat {\"action\": \"concentration\", \"targets\": [\"c\"], \"drop\": true}.",
            ex.Message);
    }

    [Theory]
    [InlineData("end of round 2", 5, "duration \"end of round 2\" names round 2, but round is 5; give the round once.")]
    [InlineData("end_of_round", 2147483647, "round is 2147483647; it is 1 to 10000.")]
    [InlineData("end of round 10001", null, "round is 10001; it is 1 to 10000.")]
    [InlineData("end_of_round", 0, "round is 0; it is 1 to 10000.")]
    public void Add_EndOfRound_ARoundThatDisagreesOrIsOutOfRange_IsRefused(string duration, int? round, string message)
    {
        // C16: the phrase's round and round must say the same; the round is capped as rounds_left is.
        var ex = Assert.Throws<DndInputException>(() => Step(Abc(), new ConditionOp(["C"]) { Add = ["deafened"], Duration = duration, Round = round }));

        Assert.Equal(message, ex.Message);
    }

    [Theory]
    [InlineData("end of round 2", null, 2)]
    [InlineData("end of round 2", 2, 2)]
    [InlineData("end_of_round", 10000, 10000)]
    public void Add_EndOfRound_ThePhraseAndRoundAgree_IsAccepted(string duration, int? round, int expires)
    {
        var condition = Step(Abc(), new ConditionOp(["C"]) { Add = ["deafened"], Duration = duration, Round = round }).Next.Named("C").Conditions.Single();

        Assert.Equal(expires, condition.Expires!.Round);
    }

    [Fact]
    public void Heal_Item_FromTheSourcesInventoryElseTheTargets_OneTargetOnly()
    {
        var s = Add(Encounter(), [.. PartyB()]).Next;
        var own = Step(s, new HealOp(["bjorn-mountainfell"]) { Amount = 7, Item = "Potion of Healing", Holdings = HoldingsB() }).Next;
        Assert.Equal(1, own.Named("Björn Mountainfell").Resources["item:h-potion"].Used);
        Assert.Throws<DndInputException>(() => Step(s, new HealOp(["bjorn-mountainfell", "fishman-monk"]) { Amount = 7, Item = "Potion of Healing", Holdings = HoldingsB() }));
        Assert.Throws<DndInputException>(() => Step(s, new HealOp(["fishman-monk"]) { Amount = 7, Item = "Potion of Healing", Holdings = HoldingsB() }));
    }

    // ------------------------------------------------------------------------------------------------------------------
    // K1: a creature that wakes is no longer defeated, whatever ended its Unconscious

    // A (party) acts first; B and C are enemies at 30/30 HP. A homebrew sleep puts both enemies to sleep at full HP.
    private static EncounterState Sleepers() => Fight(E2024, ["A"], ("A", 20), ("B", 15), ("C", 10));

    [Fact]
    public void Sleep_ItsDurationRunsOut_TheSleepersAreNoLongerDefeated_AndTheEndReminderGoes()
    {
        // K1 (the Pokémon test fight): asleep at 22/22 HP the enemies were struck out as defeated, and when the sleep's
        // duration ran out they stood with no condition, still defeated: the board, the "every enemy is defeated"
        // reminder and the end's XP all counted them as beaten.
        var asleep = Step(Sleepers(), new ConditionOp(["B", "C"]) { Add = ["Sleep"], Duration = "1 rounds" });
        asleep = Step(asleep.Next, new ConditionOp(["B", "C"]) { Add = ["unconscious"], Duration = "1 rounds" });
        Assert.True(asleep.Next.Named("B").Defeated);
        Assert.Single(asleep.Of(K.AllEnemiesDown));

        var (awake, steps) = NextUntil(asleep.Next, "A"); // round 2: the sleep ends at the start of A's turn
        Assert.False(awake.Named("B").Has("unconscious"));
        Assert.False(awake.Named("B").Defeated);
        Assert.False(awake.Named("C").Defeated);
        Assert.Contains("B is back in the fight (no longer defeated).", steps[^1].Notes);
        Assert.Empty(steps[^1].Of(K.AllEnemiesDown));
    }

    [Fact]
    public void Sleep_EndOfRoundAndEndOfItsTurn_EachEndsTheDefeat()
    {
        var round = Step(Sleepers(), new ConditionOp(["B"]) { Add = ["unconscious"], Duration = "end of round 1" }).Next;
        Assert.True(round.Named("B").Defeated);
        Assert.False(NextUntil(round, "A").State.Named("B").Defeated);

        // "until the end of its next turn" on C: C's place still ends it (a defeated sleeper takes no turn, D16).
        var own = Step(Sleepers(), new ConditionOp(["C"]) { Add = ["unconscious"], Duration = "until the end of its next turn" }).Next;
        Assert.True(own.Named("C").Defeated);
        Assert.False(NextUntil(own, "A").State.Named("C").Defeated);
    }

    [Fact]
    public void Sleep_HeldByAConcentration_TheConcentrationEnds_TheSleeperIsUp()
    {
        var s = Step(Sleepers(), new ConcentrationOp(["A"]) { Spell = "Hypnotic Pattern" }).Next;
        s = Step(s, new ConditionOp(["B"]) { Add = ["unconscious"], Duration = "concentration" }).Next;
        Assert.True(s.Named("B").Defeated);

        var dropped = Step(s, new ConcentrationOp(["A"]) { Drop = true });
        Assert.False(dropped.Next.Named("B").Has("unconscious"));
        Assert.False(dropped.Next.Named("B").Defeated);
        Assert.Contains("B is back in the fight (no longer defeated).", dropped.Notes);

        // The concentrating creature leaving ends it too.
        var left = Step(s, new LeaveOp(["A"]));
        Assert.False(left.Next.Named("B").Defeated);
    }

    [Fact]
    public void Sleep_Removed_UnknownHitPoints_TheSleeperIsUp()
    {
        // A custom enemy with no hit points (D17) is defeated only by an Unconscious: its removal must clear it too (the
        // check was "HP above 0", which unknown HP never is).
        var s = Add(Sleepers(), new AddEntry { Name = "Shade", Hp = HpChoice.Unknown }).Next;
        s = Step(s, new ConditionOp(["Shade"]) { Add = ["unconscious"] }).Next;
        Assert.True(s.Named("Shade").Defeated);
        Assert.False(Step(s, new ConditionOp(["Shade"]) { Remove = ["unconscious"] }).Next.Named("Shade").Defeated);
    }

    [Fact]
    public void Sleep_StillAsleep_StaysDefeated_ADroppedEnemyStaysDefeated()
    {
        // Only a creature that is up again (alive, above 0 HP, not Unconscious) is cleared: a sleeper whose Prone ends, or
        // an enemy at 0 HP, is still beaten.
        var s = Step(Sleepers(), new ConditionOp(["B"]) { Add = ["unconscious"], Duration = "3 rounds" }).Next;
        s = Step(s, new ConditionOp(["B"]) { Remove = ["prone"] }).Next;
        Assert.True(s.Named("B").Defeated);
        var dropped = Step(Sleepers(), new DamageOp(["C"]) { Amount = 30 }).Next;
        Assert.True(dropped.Named("C").Defeated);
        Assert.True(dropped.Next().Named("C").Defeated);
    }

    [Fact]
    public void Sleep_EndedByANext_PrevPutsTheSleepAndTheDefeatBack()
    {
        // prev undoes a next's automatic changes exactly (FIX A28a): the Unconscious that ran out comes back, and so must
        // the defeat it caused, or the board shows a sleeping enemy that is not defeated.
        var s = Step(Sleepers(), new ConditionOp(["B"]) { Add = ["unconscious"], Duration = "end of round 1" }).Next;
        s = NextUntil(s, "C").State;
        var next = Step(s, new NextOp());
        Assert.False(next.Next.Named("B").Defeated);

        var turnRow = next.Changes.Last(c => c.Kind == L.Turn);
        var back = Step(next.Next, new PrevOp(new CombatLogEntry(L.Turn, turnRow.Detail))).Next;
        Assert.True(back.Named("B").Has("unconscious"));
        Assert.True(back.Named("B").Defeated);
    }

    [Fact]
    public void Sleep_EndingAtTheStartOfTheSleepersOwnTurn_GivesItThatTurn_PrevPutsItBack()
    {
        // Review F-C3 (k1b sB, n1): a sleep "until the start of its next turn" ended at B's place, and B was passed over and
        // lost the turn it had woken for. An effect that ends at the start of a creature's turn leaves it able to act.
        var s = Step(Sleepers(), new ConditionOp(["B"]) { Add = ["unconscious"], Duration = "until the start of its next turn" }).Next;
        Assert.True(s.Named("B").Defeated);
        var next = Step(s, new NextOp());
        Assert.Equal("B", next.Next.TurnHolder?.Name);
        Assert.False(next.Next.Named("B").Defeated);
        Assert.False(next.Next.Named("B").Has("unconscious"));
        Assert.Contains("B is back in the fight (no longer defeated).", next.Notes);
        Assert.Equal("C", Step(next.Next, new NextOp()).Next.TurnHolder?.Name);

        var turnRow = next.Changes.Last(c => c.Kind == L.Turn);
        var back = Step(next.Next, new PrevOp(new CombatLogEntry(L.Turn, turnRow.Detail))).Next;
        Assert.Equal("A", back.TurnHolder?.Name);
        Assert.True(back.Named("B").Has("unconscious"));
        Assert.True(back.Named("B").Defeated);
    }

    [Fact]
    public void Sleep_ASaveEndsSleeperPassedOver_GetsItsSavePrompt_ACreatureAtZeroHpDoesNot()
    {
        // Review F-C4 (k1 sC): a full-HP creature asleep until it saves was passed over with no prompt, so it slept until the
        // model happened to remember. Its place now ends with the save prompt. A creature at 0 HP is unchanged.
        var s = Step(Sleepers(), new ConditionOp(["B"]) { Add = ["unconscious"], Duration = "save ends", Dc = 13, Ability = "wis" }).Next;
        var passed = Step(s, new NextOp());
        Assert.Equal("C", passed.Next.TurnHolder?.Name);
        var prompt = Assert.Single(passed.Of(K.SaveEnds));
        Assert.StartsWith("B: Wis save DC 13 against unconscious", prompt.Text, StringComparison.Ordinal);

        var dropped = Step(Sleepers(), new ConditionOp(["B"]) { Add = ["poisoned"], Duration = "save ends", Dc = 13, Ability = "con", Source = "A" }).Next;
        dropped = Step(dropped, new DamageOp(["B"]) { Amount = 30 }).Next;
        Assert.Empty(Step(dropped, new NextOp()).Of(K.SaveEnds));
    }

    [Fact]
    public void Sleep_ASaveEndsSleeperAheadOfTheFirstTurn_GetsItsSavePromptInRound1()
    {
        // Review F-C4, round 1's places (mutation K24): a creature put to sleep before initiative (a pre-combat Sleep or
        // Eyebite with a save) that ranks above the first creature able to act is passed over when round 1 begins. Without
        // its prompt it slept through round 1 with no save reminder, the failure F-C4 fixed for later rounds. A creature at 0
        // HP in the same place still gets none.
        var s = Add(Encounter(E2024),
            new AddEntry { Name = "A", Hp = HpChoice.Of(30), Ac = 12 },
            new AddEntry { Name = "B", Hp = HpChoice.Of(30), Ac = 12 },
            new AddEntry { Name = "C", Hp = HpChoice.Of(30), Ac = 12 }).Next;
        s = Step(s, new ConditionOp(["B"]) { Add = ["unconscious"], Duration = "save ends", Dc = 13, Ability = "wis" }).Next;
        s = Step(s, new ConditionOp(["C"]) { Add = ["poisoned"], Duration = "save ends", Dc = 13, Ability = "con", Source = "A" }).Next;
        s = Step(s, new DamageOp(["C"]) { Amount = 30 }).Next;

        var started = Step(s, new InitiativeOp { Rolls = [new("B", Total: 20), new("C", Total: 15), new("A", Total: 10)] });

        Assert.Equal("A", started.Next.TurnHolder?.Name);
        var prompt = Assert.Single(started.Of(K.SaveEnds));
        Assert.StartsWith("B: Wis save DC 13 against unconscious", prompt.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Sleep_DamageThatLeavesTheSleeperAboveZero_SaysToRemoveASleepThatEndsOnDamage()
    {
        // Review F-C6 (surge dm1): the tracker cannot know whether a sleep ends on damage (the SRD Sleep spell, Eyebite), so
        // the damage line now says so with the call; before, only the critical-hit line came, then "end the combat?".
        var s = Step(Sleepers(), new ConditionOp(["B"]) { Add = ["unconscious"], Duration = "1 minute" }).Next;
        var hit = Step(s, new DamageOp(["B"]) { Amount = 5, DamageType = "lightning" });
        var line = Assert.Single(hit.Reminders, r => r.Text.StartsWith("B is still unconscious", StringComparison.Ordinal));
        Assert.Equal("B is still unconscious at 25/30 HP: if what put it to sleep ends when it takes damage (Sleep), remove it:", line.Text);
        Assert.Equal("combat {\"action\": \"condition\", \"targets\": [\"b\"], \"remove\": [\"unconscious\"]}", line.Call);

        // Dropped to 0, or a creature that is awake, gets no such line.
        Assert.DoesNotContain(Step(s, new DamageOp(["B"]) { Amount = 30 }).Reminders, r => r.Text.Contains("still unconscious", StringComparison.Ordinal));
        Assert.DoesNotContain(Step(s, new DamageOp(["C"]) { Amount = 5 }).Reminders, r => r.Text.Contains("still unconscious", StringComparison.Ordinal));
    }

    [Fact]
    public void Prev_ATurnRowWrittenBeforeTheDefeatWasRecorded_KeepsTheFlag()
    {
        // A turn row stored by an earlier build has no "defeated" in its restore: prev keeps the flag as it is, so an exact
        // prev over an old row never wakes a sleeper on the board. B sleeps for 3 rounds (defeated) and is deafened to the
        // end of round 1: the next that ends the deafness records B, still asleep and defeated.
        var s = Step(Sleepers(), new ConditionOp(["B"]) { Add = ["unconscious"], Duration = "3 rounds" }).Next;
        s = Step(s, new ConditionOp(["B"]) { Add = ["deafened"], Duration = "end of round 1" }).Next;
        s = NextUntil(s, "C").State;
        var next = Step(s, new NextOp());
        Assert.True(next.Next.Named("B").Defeated);
        Assert.False(next.Next.Named("B").Has("deafened"));

        var row = JsonNode.Parse(next.Changes.Last(c => c.Kind == L.Turn).Detail!)!.AsObject();
        var restore = row["restore"]!.AsArray();
        Assert.Contains(restore, r => (string?)r!["id"] == next.Next.Named("B").Id && r["defeated"] is not null);
        foreach (var item in restore)
        {
            item!.AsObject().Remove("defeated");
        }

        var old = row.ToJsonString();
        Assert.All(CombatJson.ReadTurn(old)!.Restore, r => Assert.Null(r.Defeated));
        var back = Step(next.Next, new PrevOp(new CombatLogEntry(L.Turn, old)));
        Assert.Contains(back.Notes, n => n.StartsWith("Back to C's turn (round 1); its automatic changes were undone", StringComparison.Ordinal));
        Assert.True(back.Next.Named("B").Has("deafened"));
        Assert.True(back.Next.Named("B").Has("unconscious"));
        Assert.True(back.Next.Named("B").Defeated);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // K2: a source is assumed only where one is needed, and said

    [Fact]
    public void NoSource_AnEffectOnAnotherCreature_HasNone_NotTheTurnHolder()
    {
        // K2: on the Raichu's turn the model added Altaria's "Dragon" type (resistances, until removed) with no source, and
        // the tracker credited it to the Raichu: named on the board and the sheet, and anything tied to the source (its
        // turn, its concentration, its leaving) would have acted on the wrong creature.
        var result = Step(Abc(), new ConditionOp(["B"]) { Add = ["Dragon"], Duration = "until removed", Effect = new EffectInput(Resist: ["fire"]) });
        var dragon = Assert.Single(result.Next.Named("B").Conditions);
        Assert.Null(dragon.Source);
        Assert.Contains("B: Dragon, until removed (it stays on the sheet after the fight).", result.Notes);
        Assert.DoesNotContain(result.Notes, n => n.StartsWith("Source assumed", StringComparison.Ordinal));

        // A, whose turn it was, leaving changes nothing on B.
        Assert.Single(Step(result.Next, new LeaveOp(["A"])).Next.Named("B").Conditions);

        // Unconscious, stunned or restrained need no source either: restrained without one lasts the fight, not until an
        // escape from the turn-holder.
        var restrained = Step(Abc(), new ConditionOp(["C"]) { Add = ["restrained", "stunned"] }).Next.Named("C").Conditions;
        Assert.All(restrained, c => Assert.Null(c.Source));
        Assert.Equal(D.Fight, restrained.Single(c => c.Name == "restrained").Duration);
    }

    [Fact]
    public void NoSource_ARestraintWithNoGrappleOrDuration_SaysHowToTieItToAGrappler()
    {
        // A sourceless restraint lasts the fight: the line says so and names the fix, so a model that meant a grappler's
        // restraint is not left with one that outlives the grapple.
        var result = Step(Abc(), new ConditionOp(["C"]) { Add = ["restrained"] });
        Assert.Contains("Restrained has no source, so it lasts the fight; give source (the grappler) to end it when the target escapes.", result.Notes);

        // Given a source, or a duration, it says nothing.
        Assert.DoesNotContain(Step(Abc(), new ConditionOp(["C"]) { Add = ["restrained"], Source = "B" }).Notes, n => n.StartsWith("Restrained has no source", StringComparison.Ordinal));
        Assert.DoesNotContain(Step(Abc(), new ConditionOp(["C"]) { Add = ["restrained"], Duration = "1 rounds" }).Notes, n => n.StartsWith("Restrained has no source", StringComparison.Ordinal));
    }

    [Fact]
    public void NoSource_ARestraintAddedWithAGrapple_TakesTheGrapplesSource_AndBothEndWithTheGrappler()
    {
        // Check K-1 (probes con1 to con3): a Constrict sent on the snake's turn as [grappled, restrained] with no source split
        // into a grapple from the snake and a restraint from nobody that lasted the fight, so removing the grapple, or the
        // snake leaving, left the target restrained. The restraint now takes the grapple's source and until_escape.
        var result = Step(Abc(), new ConditionOp(["C"]) { Add = ["grappled", "restrained"], Dc = 14 });
        var a = result.Next.Named("A").Id;
        var c = result.Next.Named("C").Conditions;
        Assert.All(c, x => Assert.Equal(a, x.Source));
        Assert.All(c, x => Assert.Equal(D.UntilEscape, x.Duration));
        Assert.All(c, x => Assert.Equal(14, x.EscapeDc));
        Assert.Contains("Source assumed: A, whose turn it is, for grappled and restrained (each needs a source); give source to name another.", result.Notes);
        Assert.DoesNotContain(result.Notes, n => n.StartsWith("Restrained has no source", StringComparison.Ordinal));

        // The grappler leaving ends both.
        Assert.Empty(Step(result.Next, new LeaveOp(["A"])).Next.Named("C").Conditions);
    }

    [Fact]
    public void NoSource_AnUntilEscapeDuration_TakesTheTurnHolder_AndSaysSo()
    {
        // Check K-1 (probe con5): an explicit "until escape" restraint with no source never ended with its grappler, since
        // until_escape ends where the source is incapacitated or leaves. It needs a source, so it takes the turn-holder.
        var result = Step(Abc(), new ConditionOp(["C"]) { Add = ["restrained"], Duration = "until escape", Dc = 14 });
        var restrained = result.Next.Named("C").Conditions.Single();
        Assert.Equal(result.Next.Named("A").Id, restrained.Source);
        Assert.Equal(D.UntilEscape, restrained.Duration);
        // Review combat.7: the note says it is the duration that needs the source, not the condition.
        Assert.Contains("Source assumed: A, whose turn it is, for restrained (it lasts until the target escapes the source); give source to name another.", result.Notes);
        Assert.Empty(Step(result.Next, new LeaveOp(["A"])).Next.Named("C").Conditions);
    }

    [Fact]
    public void NoSource_ASourceDependentCondition_TakesTheTurnHolder_AndSaysSo()
    {
        var result = Step(Abc(), new ConditionOp(["C"]) { Add = ["frightened", "grappled", "Hex"] });
        var c = result.Next.Named("C").Conditions;
        var a = result.Next.Named("A").Id;
        Assert.Equal(a, c.Single(x => x.Name == "frightened").Source);
        Assert.Equal(a, c.Single(x => x.Name == "grappled").Source);
        Assert.Equal(D.UntilEscape, c.Single(x => x.Name == "grappled").Duration);
        Assert.Null(c.Single(x => x.Name == "Hex").Source);
        Assert.Contains("Source assumed: A, whose turn it is, for frightened and grappled (each needs a source); give source to name another.", result.Notes);
    }

    [Fact]
    public void NoSource_ADurationOnTheSourcesTurnOrConcentration_TakesTheTurnHolder_AndSaysSo()
    {
        var turn = Step(Abc(), new ConditionOp(["C"]) { Add = ["Vicious Mockery"], Duration = "until the end of your next turn" });
        Assert.Equal(turn.Next.Named("A").Id, turn.Next.Named("C").Conditions.Single().Source);
        Assert.Contains("Source assumed: A, whose turn it is, for Vicious Mockery (its duration ends on the source's turn); give source to name another.", turn.Notes);

        var s = Step(Abc(), new ConcentrationOp(["A"]) { Spell = "Hold Person" }).Next;
        var held = Step(s, new ConditionOp(["C"]) { Add = ["paralyzed"], Duration = "concentration" });
        Assert.Equal(s.Named("A").Id, held.Next.Named("C").Conditions.Single().HeldBy);
        Assert.Contains("Source assumed: A, whose turn it is, for paralyzed (it lasts while the source concentrates); give source to name another.", held.Notes);
    }

    [Fact]
    public void NoSource_TheDurationNeedsTheSource_TheNoteSaysSoNotThatTheConditionDoes()
    {
        // Review combat.7 (k2e): "for stunned (it needs a source)" told a small model that stunned needs a source; it was
        // the duration ending on the source's turn. A source-dependent condition in the same call keeps its own reason.
        var result = Step(Abc(), new ConditionOp(["C"]) { Add = ["stunned", "frightened"], Duration = "until the end of your next turn" });
        Assert.Contains("Source assumed: A, whose turn it is, for stunned (its duration ends on the source's turn) and frightened (it needs a source); give source to name another.",
            result.Notes);
    }

    [Theory]
    [InlineData("grappled", "grappled needs its grappler: give source (who grapples A?).")]
    [InlineData("frightened", "frightened needs the source of its fear: give source (who frightens A?).")]
    [InlineData("charmed", "charmed needs its charmer: give source (who charmed A?).")]
    public void NoSource_ASourceDependentConditionOnTheTurnHolderItself_IsRefusedAskingForTheSource(string condition, string expected)
    {
        // Review F-C5 (k2b g1, g2): on A's own turn, "grappled" on A with no source was credited to A itself with no note, and
        // ended when A was incapacitated, not when its grappler was. A creature cannot grapple, frighten or charm itself.
        var refused = Assert.Throws<DndInputException>(() => Step(Abc(), new ConditionOp(["A"]) { Add = [condition], Dc = 14 })).Message;
        Assert.Equal(expected + " With no source the tracker assumes the creature whose turn it is: A itself.", refused);

        // Among several targets too; with the source given it goes ahead.
        Assert.Throws<DndInputException>(() => Step(Abc(), new ConditionOp(["A", "C"]) { Add = [condition] }));
        Assert.Equal(Abc().Named("B").Id, Step(Abc(), new ConditionOp(["A"]) { Add = [condition], Source = "B" }).Next.Named("A").Conditions.Single().Source);
    }

    [Fact]
    public void NoSource_AnUntilEscapeOnTheTurnHolderItself_IsRefused_ASelfBuffKeepsTheTurnHolder()
    {
        Assert.StartsWith("restrained needs the creature A must escape: give source (who holds A?).",
            Assert.Throws<DndInputException>(() => Step(Abc(), new ConditionOp(["A"]) { Add = ["restrained"], Duration = "until escape", Dc = 12 })).Message,
            StringComparison.Ordinal);

        // Self-applied effects keep the turn-holder (review F-C5's decision): Rage, and Shield until the start of its next turn.
        var shield = Step(Abc(), new ConditionOp(["A"]) { Add = ["Shield"], Effect = new EffectInput(Ac: 5), Duration = "until the start of your next turn" });
        Assert.Equal(shield.Next.Named("A").Id, shield.Next.Named("A").Conditions.Single().Source);
    }

    [Fact]
    public void NoSource_AConcentrationTheTurnHolderDoesNotHold_NamesWhoIsConcentrating()
    {
        // Review F-C2 (k2b g4, g5): B concentrates on Sleep and it is A's turn. A concentration duration with no source
        // assumed A and told the model to start A's concentration: a wrong next call. It now names B.
        var s = Step(Abc(), new ConcentrationOp(["B"]) { Spell = "Sleep" }).Next;
        var refused = Assert.Throws<DndInputException>(() => Step(s, new ConditionOp(["C"]) { Add = ["unconscious"], Duration = "concentration" })).Message;
        Assert.Equal(
            "concentration needs the concentrating creature as source; A (whose turn it is) was assumed and is not concentrating. " +
            "Concentrating now: B (Sleep): give source \"b\".",
            refused);
        Assert.Equal(s.Named("B").Id, Step(s, new ConditionOp(["C"]) { Add = ["unconscious"], Duration = "concentration", Source = "b" }).Next.Named("C").Conditions.First().HeldBy);

        // Nobody concentrating: the start call, as a conditional on the turn-holder being the caster.
        var none = Assert.Throws<DndInputException>(() => Step(Abc(), new ConditionOp(["C"]) { Add = ["unconscious"], Duration = "concentration" })).Message;
        Assert.StartsWith(
            "concentration needs the concentrating creature as source; A (whose turn it is) was assumed and is not concentrating, and nobody is. " +
            "Start the caster's concentration first (if it is A: combat {\"action\": \"concentration\", \"targets\": [\"a\"]",
            none, StringComparison.Ordinal);
        Assert.EndsWith("), then give source.", none, StringComparison.Ordinal);
    }

    [Fact]
    public void NoSource_AnEffectTheTurnHolderPutsOnItself_IsItsOwn_WithoutANote()
    {
        // Rage, Bladesong: the creature acting on itself is the source, which credits nobody else and is named in the line.
        var result = Step(Abc(), new ConditionOp(["A"]) { Add = ["Rage"] });
        Assert.Equal(result.Next.Named("A").Id, result.Next.Named("A").Conditions.Single().Source);
        Assert.Contains("A: Rage (A), for the fight.", result.Notes);
        Assert.DoesNotContain(result.Notes, n => n.StartsWith("Source assumed", StringComparison.Ordinal));
    }

    [Fact]
    public void NoSource_TheSheetsConditionRoutedIn_NeverTakesTheTurnHolder()
    {
        // Review F2R09 stands: NoSource has no source even for a source-dependent condition.
        var result = Step(Abc(), new ConditionOp(["C"]) { Add = ["frightened"], NoSource = true });
        Assert.Null(result.Next.Named("C").Conditions.Single().Source);
        Assert.DoesNotContain(result.Notes, n => n.StartsWith("Source assumed", StringComparison.Ordinal));
    }
}
