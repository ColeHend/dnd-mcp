using System.Text.RegularExpressions;
using DndMcp.Domain.Features;
using DndMcp.Domain.Simulation;
using DndMcp.Domain.Simulation.Archetypes;
using Xunit;

namespace DndMcp.Tests.Simulation.Stage2;

/// <summary>
/// Stage 2 item 2.3 (contract 4.3, lane ALLY): archetypes buff their allies. Before this, no creature could change
/// another's rolls: nobody blessed or inspired, and a paladin's aura covered only the paladin, so parties with a cleric,
/// bard or paladin fought weaker than real ones.
///
/// <para>
/// The rules followed (the records <see cref="AllyBuffs"/> cites):
/// <list type="bullet">
/// <item>Bless (2014 and 2024 <c>5e-SRD-Spells.json</c> "bless"): Action, Concentration, "up to three creatures", +1d4 to
/// attack rolls and saving throws, one more creature per slot level above 1st. The cleric casts it at 1-4 (S2-D4).</item>
/// <item>Bardic Inspiration (2014 <c>5e-SRD-Features.json</c> "bardic-inspiration-d6".."-d12"; 2024
/// "bard-bardic-inspiration"): a Bonus Action, "one creature other than yourself", one die at a time, rolled when the
/// creature fails (2024; 2014 is modelled the same way).</item>
/// <item>Aura of Protection (2014 "aura-of-protection", "aura-improvements"; 2024 "paladin-aura-of-protection",
/// "paladin-aura-expansion"): + the Charisma modifier (minimum 1) to saves, 10 feet (the paladin's own line), 30 feet at
/// 18 (everyone); "You must be conscious" (2014), inactive while Incapacitated (2024), one aura at a time.</item>
/// </list>
/// Most tests hand the engine hand-built traits through the test seam, so they keep their meaning whatever the catalogue
/// later says; the provider and real-archetype tests read the catalogue.
/// </para>
/// </summary>
public sealed class AllyBuffTests
{
    public static TheoryData<string> Editions => new() { "2014", "2024" };

    private static readonly SimulationCombatant Bag = SimKit.Monster(TestStatBlocks.Sandbag(ac: 10));

    // A level 3 cleric whose only weapon hits on a natural 20, so its Action is worth almost nothing; with the weapon line,
    // Spiritual Weapon too (a Bonus Action melee spell attack whose first use is the cast). Wis 16, PB 2.
    private const string PriestBuild = """
        { "name": "Priest", "edition": "EDITION", "level": 3, "abilities": {"wis": 16},
          "attacks": [{ "name": "Poke", "damage": "1", "damage_type": "piercing", "to_hit": {"total": -10}, "properties": ["melee"] }WEAPON] }
        """;

    private const string WeaponLine =
        """, { "name": "Spiritual Weapon", "action": "bonus_action", "to_hit": {"ability": "wis"}, "damage": "1d8", "damage_type": "force", "properties": ["melee", "spell"] }""";

    // A plain melee ally: one club swing for a flat 1 (+6 to hit at level 5 with Str 16), or the damage given.
    private const string AllyBuild = """
        { "name": "Ally", "edition": "EDITION", "level": 5, "abilities": {"str": 16, "con": 14},
          "attacks": [{ "name": "Club", "damage": "DAMAGE", "damage_type": "bludgeoning", "properties": ["melee"] }] }
        """;

    // An ally worth blessing (lane POLISH P5: Bless now reads the attack-roll damage a creature deals, not Threat): the club
    // deals 10d10 + 3, so 0.85 × 58 ≈ 49.3 a round against the sandbag, and Bless's 20% of it about 9.9.
    private const string Strong = "10d10";

    // A ranged ally (it stands on the back line).
    private const string ArcherBuild = """
        { "name": "Archer", "edition": "EDITION", "level": 5, "abilities": {"dex": 16},
          "attacks": [{ "name": "Shortbow", "damage": "1d6", "damage_type": "piercing", "properties": ["ranged"] }] }
        """;

    // A bard with no Bonus Action option of its own, so Bardic Inspiration takes every free Bonus Action. Cha 16.
    private const string BardBuild = """
        { "name": "Bard", "edition": "EDITION", "level": 5, "abilities": {"cha": 16},
          "attacks": [{ "name": "Dagger", "damage": "1d4", "damage_type": "piercing", "properties": ["ranged"] }] }
        """;

    private static string Json(string template, string edition, bool weapon = false) =>
        template.Replace("EDITION", edition, StringComparison.Ordinal).Replace("WEAPON", weapon ? WeaponLine : "", StringComparison.Ordinal);

    private static SimulationCombatant Priest(string edition, bool weapon = false) => SimKit.Pc(Json(PriestBuild, edition, weapon), hp: 500, ac: 18, name: "Priest");

    private static SimulationCombatant Ally(string name, string edition, string? position = null, string damage = "1") =>
        SimKit.Pc(Json(AllyBuild, edition).Replace("DAMAGE", damage, StringComparison.Ordinal), hp: 500, ac: 16, name: name, position: position);

    private static SimulationCombatant Archer(string name, string edition) => SimKit.Pc(Json(ArcherBuild, edition), hp: 500, ac: 14, name: name);

    // "spiritual-weapon": Casting Time: Bonus Action, 2nd level; 2024 adds "Concentration, up to 1 minute".
    private static PlanSpell SpiritualWeapon(bool concentration) => new()
    {
        Label = "Spiritual Weapon", Use = SpellUse.BonusAttack, BaseLevel = 2, Choice = SlotChoice.Lowest, CastingTime = CastTime.BonusAction,
        Modifier = "Spiritual Weapon", Concentration = concentration,
    };

    private static ArchetypeTraits PriestTraits(string edition, IReadOnlyList<SlotPool> pools, bool reserve = false, params PlanSpell[] spells) => new()
    {
        Slots = new SlotPlan { Pools = pools, Spells = spells, CastingAbility = "wis", KeepsReserve = reserve },
        Buffs = AllyBuffs.For("cleric", 1, edition),
    };

    private static AllyBuff Aura(int amount, bool wholeParty = false, bool endsOnIncapacitated = false) => new()
    {
        Kind = AllyBuffKind.Aura, Label = AllyBuffs.AuraOfProtection, Amount = amount, Saves = true, IncludesSelf = true, Cost = CastTime.None,
        WholeParty = wholeParty, EndsOnIncapacitated = endsOnIncapacitated,
    };

    private static Func<SimulationCombatant, ResolvedBuild, ArchetypeTraits?> ByName(params (string Name, ArchetypeTraits Traits)[] traits) =>
        (combatant, _) => traits.FirstOrDefault(t => t.Name == combatant.Spec.Name).Traits;

    private static (Fight Fight, CombatLog Log) Begin(IReadOnlyList<SimulationCombatant> party, IReadOnlyList<SimulationCombatant> enemies,
                                                      Func<SimulationCombatant, ResolvedBuild, ArchetypeTraits?> traits, string edition, ulong seed = 1)
    {
        var spec = TraitKit.Spec(party, enemies, traits, edition: edition);
        var fight = new Fight(SimulationPreparation.Prepare(spec).Setup);
        var log = new CombatLog();
        fight.Begin(seed, log);
        return (fight, log);
    }

    /// <summary>The log of each of <paramref name="name"/>'s turns so far, in order.</summary>
    private static string[] Turns(CombatLog log, string name) => log.Finish("").Split($"{name}'s turn").Skip(1).ToArray();

    private static int Used(Creature c, string pool) => c.PoolUsed[Array.IndexOf(c.T.PoolNames, pool)];

    private static void Drop(Fight fight, Creature c) => fight.ApplyDamage(null, c, Scripted.Damage(10_000), false, false, false, false, false);

    // ------------------------------------------------------------------------------------------------------------------
    // A1: the provider.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The cleric has Bless at 1-4 and not from 5 (S2-D4): a 1st-level Action spell with Concentration on three creatures,
    /// the caster allowed, +1d4 to attack rolls and saves, paid with the lowest slot, one more creature per level above 1st.
    /// </summary>
    [Theory]
    [MemberData(nameof(Editions))]
    public void Provider_Cleric_BlessAtOneToFourOnly(string edition)
    {
        for (var level = 1; level <= 20; level++)
        {
            var buffs = AllyBuffs.For("cleric", level, edition);
            if (level > 4)
            {
                Assert.Empty(buffs);
                Assert.Empty(ArchetypeCatalog.Traits("cleric", level, edition).Buffs);
                continue;
            }

            var bless = Assert.Single(buffs);
            Assert.Equal(AllyBuffKind.Bless, bless.Kind);
            Assert.Equal("1d4", bless.Dice);
            Assert.True(bless is { Attacks: true, Saves: true, IncludesSelf: true, Concentration: true, Targets: 3, Cost: CastTime.Action, Uses: 0 });
            var spell = bless.Spell!;
            Assert.True(spell is { Use: SpellUse.Buff, BaseLevel: 1, Choice: SlotChoice.Lowest, CastingTime: CastTime.Action, Concentration: true, UpcastTargets: 1, IsSpell: true });
            Assert.Equal(bless, Assert.Single(ArchetypeCatalog.Traits("cleric", level, edition).Buffs));
        }
    }

    /// <summary>The bard's die grows d6, d8 at 5, d10 at 10, d12 at 15; uses = the Charisma modifier (minimum 1); a Bonus Action, never on itself.</summary>
    [Theory]
    [MemberData(nameof(Editions))]
    public void Provider_Bard_DieByLevel_UsesTheCharismaModifier(string edition)
    {
        for (var level = 1; level <= 20; level++)
        {
            var inspiration = Assert.Single(AllyBuffs.For("bard", level, edition));
            var cha = ArchetypeCatalog.Build("bard", level, edition).Abilities.Modifier("cha");
            Assert.Equal(AllyBuffKind.Inspiration, inspiration.Kind);
            Assert.Equal(level < 5 ? "1d6" : level < 10 ? "1d8" : level < 15 ? "1d10" : "1d12", inspiration.Dice);
            Assert.Equal(Math.Max(1, cha), inspiration.Uses);
            Assert.True(inspiration is { IncludesSelf: false, Cost: CastTime.BonusAction, Attacks: true, Saves: true, Targets: 1, Spell: null });
        }
    }

    /// <summary>
    /// The paladin's aura from 6: the bonus the archetype already adds to its own saves (the Charisma modifier, minimum 1),
    /// its own line through 17 and everyone from 18, inactive while incapacitated in 2024 and while unconscious in 2014.
    /// Every other archetype gives no buff.
    /// </summary>
    [Theory]
    [MemberData(nameof(Editions))]
    public void Provider_Paladin_AuraFromSix_WholePartyFromEighteen_NoOtherArchetypeBuffs(string edition)
    {
        for (var level = 1; level <= 20; level++)
        {
            var buffs = AllyBuffs.For("paladin", level, edition);
            if (level < 6)
            {
                Assert.Empty(buffs);
            }
            else
            {
                var aura = Assert.Single(buffs);
                var member = ArchetypeCatalog.Build("paladin", level, edition);
                var cha = Math.Max(1, member.Abilities.Modifier("cha"));
                Assert.Equal(AllyBuffKind.Aura, aura.Kind);
                Assert.Equal(cha, aura.Amount);
                Assert.Equal(level >= 18, aura.WholeParty);
                Assert.Equal(edition == "2024", aura.EndsOnIncapacitated);
                Assert.True(aura is { Saves: true, Attacks: false, IncludesSelf: true, Cost: CastTime.None });
            }

            foreach (var name in ArchetypeCatalog.Names.Except(["cleric", "bard", "paladin"]))
            {
                Assert.Empty(AllyBuffs.For(name, level, edition));
            }
        }
    }

    /// <summary>
    /// The real archetypes compile their buffs: a bard gets its die and a "Bardic Inspiration" resource with its uses; a
    /// paladin 6's aura reaches the fighter beside it on the front line, not the wizard behind, and everyone at 18; a
    /// monster gets no ally template.
    /// </summary>
    [Theory]
    [MemberData(nameof(Editions))]
    public void RealArchetypes_CompileTheirBuffs(string edition)
    {
        SimulationCombatant Archetype(string name, int level) => new(new CombatantSpec { Archetype = name, Level = level, Edition = edition });
        var bards = Scripted.Begin([Archetype("bard", 5), Archetype("fighter", 5)], [Bag], edition: edition);
        var bard = bards.Named("Bard");
        Assert.Equal(8, bard.T.Allies!.InspirationSides);
        var slot = bard.T.Allies.InspirationSlot;
        Assert.Equal(AllyBuffs.BardicInspiration, bard.Pc!.Build.Resources[slot].Label);
        Assert.Equal(AllyBuffs.For("bard", 5, edition)[0].Uses, bard.Pc.UsesLeft[slot]);
        Assert.Null(bards.Named("Sandbag").T.Allies);
        Assert.Null(bards.Named("Fighter").T.Allies);

        foreach (var level in new[] { 6, 18 })
        {
            var fight = Scripted.Begin([Archetype("paladin", level), Archetype("fighter", level), Archetype("wizard", level)], [Bag], edition: edition);
            var amount = AllyBuffs.For("paladin", level, edition)[0].Amount;
            Assert.True(fight.Named("Fighter").Front);
            Assert.False(fight.Named("Wizard").Front);
            Assert.Equal(amount, fight.AllySaveBonus(fight.Named("Fighter")));
            Assert.Equal(level >= 18 ? amount : 0, fight.AllySaveBonus(fight.Named("Wizard")));
            Assert.Equal(0, fight.AllySaveBonus(fight.Named("Paladin"))); // its own aura is in its save bonuses already
            Assert.Equal(0, fight.AllySaveBonus(fight.Named("Sandbag")));
        }
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Bless.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Bless goes on the three up allies with the highest attack-roll damage per round (the caster counts as one; lane POLISH
    /// P5 replaced Threat, which counts save spells Bless cannot help), costs the Action and a 1st-level slot, and holds the
    /// caster's concentration. It adds a d4 to their attack rolls and saves, and nothing (and no die) to
    /// anyone else's. When the caster drops, its concentration ends and so does Bless on every target, with no clean-up code.
    /// </summary>
    [Theory]
    [MemberData(nameof(Editions))]
    public void Bless_ThreeHighestThreatTargets_D4OnAttacksAndSaves_EndsWithConcentration(string edition)
    {
        var (fight, log) = Begin([Priest(edition), Ally("Fighter", edition, damage: "4d10"), Ally("Rogue", edition, damage: "3d10"),
                                  Ally("Monk", edition, damage: "2d10"), Ally("Squire", edition, damage: "1d10")], [Bag],
            ByName(("Priest", PriestTraits(edition, TraitKit.SlotPools((1, 4), (2, 2))))), edition);
        var (priest, fighter, rogue, monk, squire) = (fight.Named("Priest"), fight.Named("Fighter"), fight.Named("Rogue"), fight.Named("Monk"), fight.Named("Squire"));

        fight.TakeTurn(priest);

        Assert.Contains("casts Bless (Action) (1st-level slot) on Fighter, Rogue, Monk", Turns(log, "Priest")[0]);
        Assert.Equal(1, Used(priest, "slot:1"));
        Assert.Equal(AllyBuffs.Bless, priest.ConcentrationLabel);
        Assert.All(new[] { fighter, rogue, monk }, c => Assert.True(c.Allies!.Blessed));
        Assert.All(new[] { priest, squire }, c => Assert.False(c.Allies!.Blessed));
        for (var i = 0; i < 20; i++)
        {
            Assert.InRange(fight.AllyAttackBonus(fighter), 1, 4);
            Assert.InRange(fight.AllySaveBonus(rogue), 1, 4);
        }

        var before = fight.PeekNextDraw();
        Assert.Equal(0, fight.AllyAttackBonus(squire));
        Assert.Equal(0, fight.AllySaveBonus(priest));
        Assert.Equal(before, fight.PeekNextDraw());

        Drop(fight, priest);
        Assert.Equal(0, priest.ConcentrationToken);
        Assert.All(new[] { fighter, rogue, monk }, c => Assert.False(c.Allies!.Blessed));
        before = fight.PeekNextDraw();
        Assert.Equal(0, fight.AllyAttackBonus(fighter));
        Assert.Equal(0, fight.AllySaveBonus(fighter));
        Assert.Equal(before, fight.PeekNextDraw());
    }

    // A save-spell caster: its damage is an 8d6 Dex save (a high Threat) and its only attack hits on a natural 20.
    private const string SaveCasterBuild = """
        { "name": "Caster", "edition": "EDITION", "level": 5, "abilities": {"cha": 18},
          "attacks": [{ "name": "Poke", "damage": "1", "damage_type": "piercing", "to_hit": {"total": -10}, "properties": ["melee"] }],
          "modifiers": [{ "kind": "save_effect", "name": "Blast", "ability": "dex", "dc_ability": "cha", "dice": "8d6", "type": "fire" }] }
        """;

    /// <summary>
    /// Lane POLISH P5 (check AL8): Bless helps attack rolls (and saves), never a save spell's damage, so its targets go by
    /// attack-roll damage per round, as Bardic Inspiration's do, not by <c>Threat</c>. A save caster with the highest Threat
    /// (8d6 × 0.6 ≈ 16.8) makes no attack roll worth counting and is left out for the fighter (≈ 11.9), the rogue (≈ 7.2)
    /// and the priest itself (0.05).
    /// </summary>
    [Theory]
    [MemberData(nameof(Editions))]
    public void Bless_RanksByAttackRollDamage_NotThreat(string edition)
    {
        var (fight, log) = Begin([Priest(edition), Ally("Fighter", edition, damage: "2d10"), Ally("Rogue", edition, damage: "1d10"),
                                  SimKit.Pc(Json(SaveCasterBuild, edition), hp: 500, ac: 14, name: "Sorcerer")], [Bag],
            ByName(("Priest", PriestTraits(edition, TraitKit.SlotPools((1, 4))))), edition);
        var (priest, sorcerer) = (fight.Named("Priest"), fight.Named("Sorcerer"));
        Assert.True(sorcerer.T.Threat > fight.Named("Fighter").T.Threat, "by Threat the save caster would come first");

        fight.TakeTurn(priest);

        Assert.Contains("casts Bless (Action) (1st-level slot) on Fighter, Rogue, Priest", Turns(log, "Priest")[0]);
        Assert.False(sorcerer.Allies!.Blessed);
    }

    /// <summary>
    /// The lowest slot the reserve allows pays (S2-D2): with one 1st-level slot kept for a heal, Bless takes a 2nd-level slot
    /// and so covers four creatures ("one additional creature for each slot level above 1st").
    /// </summary>
    [Fact]
    public void Bless_UpcastByTheReserve_CoversOneMoreCreature()
    {
        // The targets go by attack-roll damage (lane POLISH P5), here the reverse of entry order; the priest, whose poke hits
        // only on a natural 20, comes last and is left out.
        var (fight, log) = Begin([Priest("2024"), Ally("Fighter", "2024", damage: "1d10"), Ally("Rogue", "2024", damage: "2d10"),
                                  Ally("Monk", "2024", damage: "3d10"), Ally("Squire", "2024", damage: "4d10")], [Bag],
            ByName(("Priest", PriestTraits("2024", TraitKit.SlotPools((1, 1), (2, 1)), reserve: true))), "2024");
        var priest = fight.Named("Priest");

        fight.TakeTurn(priest);

        Assert.Contains("casts Bless (Action) (2nd-level slot) on Squire, Monk, Rogue, Fighter", Turns(log, "Priest")[0]);
        Assert.Equal(0, Used(priest, "slot:1"));
        Assert.Equal(1, Used(priest, "slot:2"));
    }

    /// <summary>
    /// Bless is not cast again while it is up, and is cast again once lost: a failed concentration save (60 damage, DC 30,
    /// out of reach) ends it, and the cleric's next turn re-casts it on a fresh slot.
    /// </summary>
    [Theory]
    [MemberData(nameof(Editions))]
    public void Bless_NotRecastWhileUp_RecastWhenLost(string edition)
    {
        var (fight, log) = Begin([Priest(edition), Ally("Fighter", edition, damage: Strong)], [Bag],
            ByName(("Priest", PriestTraits(edition, TraitKit.SlotPools((1, 4))))), edition);
        var priest = fight.Named("Priest");

        fight.TakeTurn(priest);
        fight.TakeTurn(priest);
        fight.ApplyDamage(null, priest, Scripted.Damage(60), false, false, false, false, false);
        Assert.Equal(0, priest.ConcentrationToken);
        fight.TakeTurn(priest);
        var turns = Turns(log, "Priest");

        Assert.Contains("casts Bless", turns[0]);
        Assert.DoesNotContain("casts Bless", turns[1]);
        Assert.Contains("casts Bless", turns[2]);
        Assert.Equal(2, Used(priest, "slot:1"));
    }

    /// <summary>
    /// Bless adds to every save that goes through the one saving throw, concentration saves included: the cleric, blessed by
    /// its own spell, rolls its concentration save with its Con save bonus plus 1-4.
    /// </summary>
    [Fact]
    public void Bless_AddsToTheCastersOwnConcentrationSave()
    {
        var seen = new HashSet<int>();
        for (var seed = 1UL; seed <= 40; seed++)
        {
            var (fight, log) = Begin([Priest("2014"), Ally("Fighter", "2014")], [Bag], ByName(("Priest", PriestTraits("2014", TraitKit.SlotPools((1, 4))))), "2014", seed);
            var priest = fight.Named("Priest");
            fight.TakeTurn(priest);
            Assert.True(priest.Allies!.Blessed);
            fight.ApplyDamage(null, priest, Scripted.Damage(1), false, false, false, false, false);

            var match = Regex.Match(log.Finish(""), @"concentration \(Bless\): con save d20 \d+([+-]\d+) = ");
            Assert.True(match.Success, log.Finish(""));
            var extra = int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) - priest.Saves[CombatantTemplate.AbilityIndex("con")];
            Assert.InRange(extra, 1, 4);
            seen.Add(extra);
        }

        Assert.True(seen.Count >= 3, $"Bless's d4 gave only {string.Join(", ", seen)} in 40 saves.");
    }

    /// <summary>
    /// Bless against Spiritual Weapon, by value, in both editions. Both are slot spells, so the spells-per-turn rule (C01)
    /// allows only one of them in a turn (2024: one slot a turn; 2014: no bonus-action spell after an Action spell). When
    /// Bless is worth more per round (allies who deal a lot), it goes first and the weapon follows next turn; when the weapon
    /// is worth more, it goes first and Bless follows.
    /// </summary>
    [Theory]
    [InlineData("2014", true)]
    [InlineData("2014", false)]
    [InlineData("2024", true)]
    [InlineData("2024", false)]
    public void Bless_AgainstSpiritualWeapon_TheHigherValueFirst(string edition, bool strongAllies)
    {
        // Bless: 0.2 × (49.3 + 0.05) ≈ 9.9 or 0.2 × (0.85 + 0.05) ≈ 0.2 a round (the attack-roll damage, lane POLISH P5); the
        // weapon about 6.
        var (fight, log) = Begin([Priest(edition, weapon: true), Ally("Fighter", edition, damage: strongAllies ? Strong : "1")], [Bag],
            ByName(("Priest", PriestTraits(edition, TraitKit.SlotPools((1, 4), (2, 2)), false, SpiritualWeapon(concentration: false)))), edition);
        var priest = fight.Named("Priest");

        fight.TakeTurn(priest);
        fight.TakeTurn(priest);
        var turns = Turns(log, "Priest");

        var first = strongAllies ? "casts Bless" : "casts Spiritual Weapon";
        var second = strongAllies ? "casts Spiritual Weapon" : "casts Bless";
        Assert.Contains(first, turns[0]);
        Assert.DoesNotContain(second, turns[0]);
        Assert.Contains(second, turns[1]);
        Assert.DoesNotContain(first, turns[1]);
    }

    /// <summary>
    /// 2024 Spiritual Weapon needs Concentration ("Concentration, up to 1 minute"), and a caster concentrates on one spell at
    /// a time. With the weapon held, Bless is never cast; with Bless held, the weapon waits, and when Bless is lost the
    /// weighing starts again (here Bless wins again and is re-cast).
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Bless_And2024SpiritualWeapon_OneConcentrationAtATime(bool strongAllies)
    {
        var (fight, log) = Begin([Priest("2024", weapon: true), Ally("Fighter", "2024", damage: strongAllies ? Strong : "1")], [Bag],
            ByName(("Priest", PriestTraits("2024", TraitKit.SlotPools((1, 4), (2, 2)), false, SpiritualWeapon(concentration: true)))), "2024");
        var priest = fight.Named("Priest");

        fight.TakeTurn(priest);
        fight.TakeTurn(priest);
        if (strongAllies)
        {
            fight.ApplyDamage(null, priest, Scripted.Damage(60), false, false, false, false, false); // DC 30: Bless is lost
        }

        fight.TakeTurn(priest);
        var turns = Turns(log, "Priest");

        if (strongAllies)
        {
            Assert.Contains("casts Bless", turns[0]);
            Assert.DoesNotContain("Spiritual Weapon", turns[1]);
            Assert.DoesNotContain("casts Bless", turns[1]);
            Assert.Contains("casts Bless", turns[2]);
            Assert.DoesNotContain("Spiritual Weapon", string.Concat(turns));
        }
        else
        {
            Assert.Contains("casts Spiritual Weapon", turns[0]);
            Assert.DoesNotContain("casts Bless", string.Concat(turns));
            Assert.Contains("Spiritual Weapon (bonus action attack)", turns[2]);
        }
    }

    /// <summary>
    /// Bless obeys the spells-per-turn rule (C01) through <see cref="Fight.SpellAllowed"/>: in 2024, after another spell that
    /// expended a slot this turn, it is refused and keeps the Action and the slot; in 2014 an Action spell before it does
    /// not block it, but a spell cast with a bonus action does.
    /// </summary>
    [Theory]
    [InlineData("2024", true, false)]
    [InlineData("2024", false, false)]
    [InlineData("2014", true, true)]
    [InlineData("2014", false, false)]
    public void Bless_RefusedByTheSpellsPerTurnRule(string edition, bool bonusActionSpellFirst, bool refused2014)
    {
        var earlier = bonusActionSpellFirst
            ? new PlanSpell { Label = "Healing Word", Use = SpellUse.Heal, BaseLevel = 1, CastingTime = CastTime.BonusAction }
            : SlotsTests.Fireball;
        var (fight, _) = Begin([Priest(edition), Ally("Fighter", edition, damage: Strong)], [Bag], ByName(("Priest", PriestTraits(edition, TraitKit.SlotPools((1, 4), (3, 2))))), edition);
        var (priest, bag) = (fight.Named("Priest"), fight.Named("Sandbag"));

        fight.TakeTurn(bag); // a new turn, which the priest's direct calls below share
        fight.SpellCast(priest, earlier, expendedSlot: true);
        var action = true;
        fight.AllySetups(priest, priest.Pc!, priest.Pc!.Turn, ref action);

        var refused = edition == "2024" || refused2014;
        Assert.Equal(refused, action);
        Assert.Equal(!refused, priest.Allies!.Blessed);
        Assert.Equal(refused ? 0 : 1, Used(priest, "slot:1"));
    }

    /// <summary>No slot left, a Wild Shape form, or another concentration held: no Bless, and the Action stays free.</summary>
    [Fact]
    public void Bless_NeedsASlot_AndNoOtherConcentration()
    {
        var (fight, _) = Begin([Priest("2024"), Ally("Fighter", "2024", damage: Strong)], [Bag], ByName(("Priest", PriestTraits("2024", TraitKit.SlotPools((1, 0))))), "2024");
        var priest = fight.Named("Priest");
        var action = true;
        fight.AllySetups(priest, priest.Pc!, priest.Pc!.Turn, ref action);
        Assert.True(action);

        (fight, _) = Begin([Priest("2024"), Ally("Fighter", "2024", damage: Strong)], [Bag], ByName(("Priest", PriestTraits("2024", TraitKit.SlotPools((1, 4))))), "2024");
        priest = fight.Named("Priest");
        fight.StartConcentration(priest, "Something else", 0, deactivates: false);
        fight.AllySetups(priest, priest.Pc!, priest.Pc!.Turn, ref action);
        Assert.True(action);
        Assert.Equal("Something else", priest.ConcentrationLabel);
    }

    /// <summary>
    /// Bless reaches a druid's Wild Shape attacks (the form's roll calls the attack hook as <c>MakeAttack</c> does): each
    /// bite of the blessed druid in form is rolled with the form's to-hit plus 1-4.
    /// </summary>
    [Fact]
    public void Bless_ReachesTheDruidsFormAttack()
    {
        var druidEntry = new SimulationCombatant(new CombatantSpec { Name = "Druid", Archetype = "druid", Level = 4, Edition = "2014", Hp = 500 });
        var seen = 0;
        for (var seed = 1UL; seed <= 10; seed++)
        {
            var (fight, log) = Begin([Priest("2014"), druidEntry], [Bag],
                ByName(("Priest", PriestTraits("2014", TraitKit.SlotPools((1, 4)))), ("Druid", new ArchetypeTraits { WildShape = WildShapeForms.For(4, "2014") })), "2014", seed);
            var (priest, druid) = (fight.Named("Priest"), fight.Named("Druid"));
            fight.TakeTurn(priest);
            Assert.True(druid.Allies!.Blessed);
            fight.EnterForm(druid, druid.Form!);
            fight.TakeTurn(druid);

            var template = druid.Form!.Template;
            foreach (Match line in Regex.Matches(Turns(log, "Druid")[0], @"  (.+?) \(" + Regex.Escape(template.Name) + @" form\) vs [^:]+: d20 [^=]*?([+-]\d+) = "))
            {
                var toHit = template.Attacks.First(a => a.Name == line.Groups[1].Value).ToHit;
                Assert.InRange(int.Parse(line.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) - toHit, 1, 4);
                seen++;
            }
        }

        Assert.True(seen >= 10, $"only {seen} form attacks were logged");
    }

    /// <summary>
    /// A fight resumed while the cleric concentrates on Bless (the live state names the concentration, not who is blessed):
    /// on the cleric's turn that concentration is bound to the targets Bless would pick, with no slot spent, and its Action
    /// is not spent on a second Bless.
    /// </summary>
    [Fact]
    public void Bless_ResumedConcentration_BindsTargets_NoSlot()
    {
        var (fight, log) = Begin([Priest("2024"), Ally("Fighter", "2024", damage: Strong)], [Bag], ByName(("Priest", PriestTraits("2024", TraitKit.SlotPools((1, 4))))), "2024");
        var (priest, fighter) = (fight.Named("Priest"), fight.Named("Fighter"));
        var token = fight.StartConcentration(priest, AllyBuffs.Bless, 0, deactivates: false);
        Assert.False(fighter.Allies!.Blessed);

        fight.TakeTurn(priest);

        Assert.True(fighter.Allies.Blessed);
        Assert.Equal(token, fighter.Allies.BlessToken);
        Assert.Equal(0, Used(priest, "slot:1"));
        Assert.Contains("keeps Bless from the live fight on ", Turns(log, "Priest")[0]);
        Assert.DoesNotContain("casts Bless", Turns(log, "Priest")[0]);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Bardic Inspiration.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// With its Bonus Action free, the bard gives a die to the up ally that makes attack rolls and holds none, one use each
    /// time: never to itself, never a second die to the same holder (one at a time), and nothing when everyone holds one.
    /// Fighter and Rogue share a build, so their attack-roll damage ties and the lower id goes first; Threat plays no part.
    /// </summary>
    [Theory]
    [MemberData(nameof(Editions))]
    public void Inspiration_ToAnAttackRollerWithoutADie_OneAtATime_NotOnSelf(string edition)
    {
        var traits = new ArchetypeTraits { Buffs = AllyBuffs.For("bard", 5, edition) };
        var (fight, log) = Begin([SimKit.Pc(Json(BardBuild, edition), 500, 14, name: "Bard"), Ally("Fighter", edition), Ally("Rogue", edition)], [Bag],
            ByName(("Bard", traits)), edition);
        var (bard, fighter, rogue) = (fight.Named("Bard"), fight.Named("Fighter"), fight.Named("Rogue"));
        (bard.T.Threat, fighter.T.Threat, rogue.T.Threat) = (90, 30, 20);
        var slot = bard.T.Allies!.InspirationSlot;
        var uses = bard.Pc!.UsesLeft[slot];
        Assert.True(uses >= 3);

        fight.TakeTurn(bard);
        fight.TakeTurn(bard);
        fight.TakeTurn(bard);
        var turns = Turns(log, "Bard");

        Assert.Contains("Bardic Inspiration (Bonus Action) to Fighter (d8)", turns[0]);
        Assert.Contains("Bardic Inspiration (Bonus Action) to Rogue (d8)", turns[1]);
        Assert.DoesNotContain("Bardic Inspiration", turns[2]);
        Assert.Equal((8, 8, 0), (fighter.Allies!.InspirationSides, rogue.Allies!.InspirationSides, bard.Allies!.InspirationSides));
        Assert.Equal(uses - 2, bard.Pc.UsesLeft[slot]);

        var (alone, aloneLog) = Begin([SimKit.Pc(Json(BardBuild, edition), 500, 14, name: "Bard")], [Bag], ByName(("Bard", traits)), edition);
        alone.TakeTurn(alone.Named("Bard"));
        Assert.DoesNotContain("Bardic Inspiration", aloneLog.Finish(""));
    }

    // A caster whose Action is a fire blast (a save, no attack roll); its only weapon hits on a natural 20, so it is never
    // worth its Action. DEX sets its Dex save.
    private const string MageBuild = """
        { "name": "Mage", "edition": "EDITION", "level": 5, "abilities": {"int": 16, "dex": DEX},
          "attacks": [{ "name": "Poke", "damage": "1", "damage_type": "piercing", "to_hit": {"total": -10}, "properties": ["ranged"] }],
          "modifiers": [{ "kind": "save_effect", "name": "Blast", "ability": "dex", "dc_ability": "int", "dice": "8d6", "type": "fire",
                          "on_success": "half", "shape": "sphere", "size": 20 }] }
        """;

    private static SimulationCombatant Mage(string name, int dex) =>
        SimKit.Pc(Json(MageBuild, "2024").Replace("DEX", dex.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal), 500, 12, name: name);

    private static readonly ArchetypeTraits BardTraits = new() { Buffs = AllyBuffs.For("bard", 5, "2024") };

    /// <summary>
    /// Coordinator ruling after the ALLY check: the die goes to an ally whose own turns make attack rolls, whatever another
    /// ally's Threat. A blast caster with the highest Threat gets none while a fighter can take it; once the fighter holds
    /// one, the caster still gets none, because it makes no attack roll and these enemies force no save (a die it would
    /// never roll).
    /// </summary>
    [Fact]
    public void Inspiration_PrefersAnAttackRoller_NeverAnAllyWithNoD20Test()
    {
        var (fight, log) = Begin([SimKit.Pc(Json(BardBuild, "2024"), 500, 14, name: "Bard"), Mage("Wizard", 14), Ally("Fighter", "2024")], [Bag],
            ByName(("Bard", BardTraits)), "2024");
        var (bard, wizard, fighter) = (fight.Named("Bard"), fight.Named("Wizard"), fight.Named("Fighter"));
        (wizard.T.Threat, fighter.T.Threat) = (100, 1);
        var uses = bard.Pc!.UsesLeft[bard.T.Allies!.InspirationSlot];

        fight.TakeTurn(bard);
        fight.TakeTurn(bard);
        var turns = Turns(log, "Bard");

        Assert.Contains("Bardic Inspiration (Bonus Action) to Fighter (d8)", turns[0]);
        Assert.DoesNotContain("Bardic Inspiration", turns[1]);
        Assert.Equal(0, wizard.Allies!.InspirationSides);
        Assert.Equal(uses - 1, bard.Pc.UsesLeft[bard.T.Allies.InspirationSlot]);
    }

    /// <summary>
    /// With no ally that makes attack rolls, the die goes to the ally most likely to fail a save the enemies force (a DC 15
    /// Dex save: Dex 8 fails 75%, Dex 16 fails 55%), then to the next. The choice draws no die.
    /// </summary>
    [Fact]
    public void Inspiration_NoAttackRoller_GoesToTheLikeliestSaveFailure()
    {
        var flame = TestStatBlocks.Create("Caster", 12, 500, "50d8", (10, 10, 10, 10, 10, 10), [TestStatBlocks.SaveAction("Flame Wave", "dex", 15, "20", "fire")]);
        var (fight, log) = Begin([SimKit.Pc(Json(BardBuild, "2024"), 500, 14, name: "Bard"), Mage("Nimble", 16), Mage("Clumsy", 8)], [SimKit.Monster(flame)],
            ByName(("Bard", BardTraits)), "2024");
        var (bard, nimble, clumsy) = (fight.Named("Bard"), fight.Named("Nimble"), fight.Named("Clumsy"));
        (nimble.T.Threat, clumsy.T.Threat) = (100, 1);
        var state = bard.Pc!;

        state.Turn.Begin(reaction: false);
        var before = fight.PeekNextDraw();
        fight.AllyBonusAction(bard, state, state.Turn);
        Assert.Equal(before, fight.PeekNextDraw());
        Assert.Equal((8, 0), (clumsy.Allies!.InspirationSides, nimble.Allies!.InspirationSides));

        state.Turn.Begin(reaction: false);
        fight.AllyBonusAction(bard, state, state.Turn);
        Assert.Equal(8, nimble.Allies.InspirationSides);
        Assert.Contains("Bardic Inspiration (Bonus Action) to Clumsy (d8)", log.Finish(""));
    }

    /// <summary>
    /// No ally makes an attack roll and the enemies force no save: no die is given, the use and the Bonus Action are kept.
    /// </summary>
    [Fact]
    public void Inspiration_NoAllyWithAD20Test_KeepsTheUse()
    {
        var (fight, _) = Begin([SimKit.Pc(Json(BardBuild, "2024"), 500, 14, name: "Bard"), Mage("Wizard", 14)], [Bag], ByName(("Bard", BardTraits)), "2024");
        var bard = fight.Named("Bard");
        var state = bard.Pc!;
        var uses = state.UsesLeft[bard.T.Allies!.InspirationSlot];

        state.Turn.Begin(reaction: false);
        fight.AllyBonusAction(bard, state, state.Turn);

        Assert.True(state.Turn.BonusAction);
        Assert.Equal(uses, state.UsesLeft[bard.T.Allies.InspirationSlot]);
        Assert.Equal(0, fight.Named("Wizard").Allies!.InspirationSides);
    }

    /// <summary>
    /// The holder rolls its die only after a failure the die's maximum could turn into a success, on an attack roll or a save
    /// (2024 "when the creature fails a D20 Test"; 2014 modelled the same way). A failure out of reach keeps the die and draws
    /// nothing; a reachable one rolls it (1-8 here) and spends it.
    /// </summary>
    [Fact]
    public void Inspiration_SpentOnlyWhenItCanTurnTheRoll()
    {
        var (fight, _) = Begin([SimKit.Pc(Json(BardBuild, "2024"), 500, 14, name: "Bard"), Ally("Fighter", "2024")], [Bag],
            ByName(("Bard", new ArchetypeTraits { Buffs = AllyBuffs.For("bard", 5, "2024") })), "2024");
        var fighter = fight.Named("Fighter");
        fighter.Allies!.InspirationSides = 8;

        var before = fight.PeekNextDraw();
        Assert.Equal(0, fight.AllyRescueAttack(fighter, 5, 14)); // 5 + 8 = 13 < 14
        Assert.Equal(0, fight.AllyRescueSave(fighter, 6, 15));
        Assert.Equal(before, fight.PeekNextDraw());
        Assert.Equal(8, fighter.Allies.InspirationSides);

        Assert.InRange(fight.AllyRescueAttack(fighter, 6, 14), 1, 8); // 6 + 8 = 14
        Assert.Equal(0, fighter.Allies.InspirationSides);
        Assert.Equal(0, fight.AllyRescueAttack(fighter, 13, 14)); // spent: nothing left to roll

        fighter.Allies.InspirationSides = 8;
        Assert.InRange(fight.AllyRescueSave(fighter, 7, 15), 1, 8);
        Assert.Equal(0, fighter.Allies.InspirationSides);
    }

    /// <summary>
    /// Death saves are a bare d20 and take no buff: a blessed, inspired fighter at 0 HP keeps its die through its death
    /// saves, and its turns draw exactly the dice an unbuffed fighter's do (no Bless d4).
    /// </summary>
    [Theory]
    [MemberData(nameof(Editions))]
    public void DeathSaves_TakeNoBuff(string edition)
    {
        var draws = new List<ulong>();
        foreach (var buffed in new[] { true, false })
        {
            var (fight, _) = Begin([Priest(edition), Ally("Fighter", edition)], [Bag], ByName(("Priest", PriestTraits(edition, TraitKit.SlotPools((1, 4))))), edition, seed: 7);
            var (priest, fighter) = (fight.Named("Priest"), fight.Named("Fighter"));
            if (buffed)
            {
                var token = fight.StartConcentration(priest, AllyBuffs.Bless, 0, deactivates: false);
                (fighter.Allies!.BlessCaster, fighter.Allies.BlessToken, fighter.Allies.BlessCount, fighter.Allies.BlessSides) = (priest, token, 1, 4);
                fighter.Allies.InspirationSides = 10;
            }

            fight.ApplyDamage(null, fighter, Scripted.Damage(fighter.Hp), false, false, false, false, false); // to 0 HP, not past it (no instant death)
            Assert.True(fighter.Down);
            for (var turn = 0; turn < 3; turn++)
            {
                fight.TakeTurn(fighter);
            }

            if (buffed)
            {
                Assert.Equal(10, fighter.Allies!.InspirationSides);
            }

            draws.Add(fight.PeekNextDraw());
        }

        Assert.Equal(draws[0], draws[1]);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Aura of Protection.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Through level 17 the aura covers the paladin's own line (S2-D4): the front-line ally gets the bonus and the archer
    /// behind does not; from 18 (30 feet) both do. The paladin itself takes nothing here: its own aura is already in its save
    /// bonuses. A creature of the other side never gets it. No die is drawn.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Aura_OwnLineThroughSeventeen_EveryoneFromEighteen(bool wholeParty)
    {
        var (fight, _) = Begin([Ally("Paladin", "2024"), Ally("Fighter", "2024"), Archer("Archer", "2024")], [Bag],
            ByName(("Paladin", new ArchetypeTraits { Buffs = [Aura(3, wholeParty)] })), "2024");
        var (paladin, fighter, archer) = (fight.Named("Paladin"), fight.Named("Fighter"), fight.Named("Archer"));
        Assert.True(paladin.Front && fighter.Front && !archer.Front);

        var before = fight.PeekNextDraw();
        Assert.Equal(3, fight.AllySaveBonus(fighter));
        Assert.Equal(wholeParty ? 3 : 0, fight.AllySaveBonus(archer));
        Assert.Equal(0, fight.AllySaveBonus(paladin));
        Assert.Equal(0, fight.AllySaveBonus(fight.Named("Sandbag")));
        Assert.Equal(before, fight.PeekNextDraw());
    }

    /// <summary>
    /// 2024: the aura is inactive while the paladin is Incapacitated. 2014: "You must be conscious", so an incapacitated but
    /// conscious paladin still grants it, and an unconscious one (or one at 0 HP) does not.
    /// </summary>
    [Theory]
    [InlineData("2024", Cond.Incapacitated, 0)]
    [InlineData("2014", Cond.Incapacitated, 2)]
    [InlineData("2024", Cond.Unconscious, 0)]
    [InlineData("2014", Cond.Unconscious, 0)]
    public void Aura_OffWhileIncapacitated2024_OrUnconscious2014(string edition, int condition, int expected)
    {
        var (fight, _) = Begin([Ally("Paladin", edition), Ally("Fighter", edition)], [Bag],
            ByName(("Paladin", new ArchetypeTraits { Buffs = [Aura(2, endsOnIncapacitated: edition == "2024")] })), edition);
        var (paladin, fighter) = (fight.Named("Paladin"), fight.Named("Fighter"));
        Assert.Equal(2, fight.AllySaveBonus(fighter));

        fight.AddCondition(null, paladin, new ConditionTemplate { Condition = condition, Duration = DurationKind.Fight }, 0);
        Assert.Equal(expected, fight.AllySaveBonus(fighter));

        if (expected > 0)
        {
            Drop(fight, paladin);
            Assert.Equal(0, fight.AllySaveBonus(fighter));
        }
    }

    /// <summary>
    /// Auras do not stack: a creature covered by two takes the best one (2024 "a creature can benefit from only one Aura of
    /// Protection at a time"). A paladin keeps its own aura even beside a stronger one, and takes no other.
    /// </summary>
    [Fact]
    public void Aura_NoStacking_TheBestOne_APaladinKeepsItsOwn()
    {
        var (fight, _) = Begin([Ally("Paladin", "2014"), Ally("Captain", "2014"), Ally("Fighter", "2014")], [Bag],
            ByName(("Paladin", new ArchetypeTraits { Buffs = [Aura(2)] }), ("Captain", new ArchetypeTraits { Buffs = [Aura(4)] })), "2014");

        Assert.Equal(4, fight.AllySaveBonus(fight.Named("Fighter")));
        Assert.Equal(0, fight.AllySaveBonus(fight.Named("Paladin")));
        Assert.Equal(0, fight.AllySaveBonus(fight.Named("Captain")));

        Drop(fight, fight.Named("Captain"));
        Assert.Equal(2, fight.AllySaveBonus(fight.Named("Fighter")));
    }
}
