using DndMcp.Domain.Simulation;
using DndMcp.Domain.Simulation.Archetypes;
using Xunit;

namespace DndMcp.Tests.Simulation.Stage2;

/// <summary>
/// Stage 2 item 2.5, C01 (contract 4.2, lane SLOTS, builder S2): an archetype caster casts no more spells in a turn than
/// its edition allows. Before this, a 2014 cleric cast Spirit Guardians and Spiritual Weapon in round 1, and a bard cast
/// Shatter and Healing Word in one turn, so casters dealt more than any real character could.
///
/// <para>
/// The rules followed:
/// <list type="bullet">
/// <item>2024: SRD 5.2.1, Spells › Casting Spells › "One Spell with a Spell Slot per Turn": "On a turn, you can expend only
/// one spell slot to cast a spell." (CC-BY-4.0; this chapter is not in this server's <c>content/</c>.) Cantrips, Mystic
/// Arcanum and free uses expend no slot.</item>
/// <item>2014: <c>2014 5e-SRD-Rules.json</c> "casting-time", Bonus Action: "A spell cast with a bonus action is especially
/// swift. You must use a bonus action on your turn to cast the spell, provided that you haven't already taken a bonus
/// action this turn. You can't cast another spell during the same turn, except for a cantrip with a casting time of 1
/// action."</item>
/// </list>
/// Every test hands the engine a hand-built <see cref="SlotPlan"/> through the test seam and a DSL build written here, so
/// it keeps its meaning whatever the archetype catalogue later says.
/// </para>
/// </summary>
public sealed class SpellTurnRuleTests
{
    public static TheoryData<string> Editions => new() { "2014", "2024" };

    private static (Fight Fight, CombatLog Log) Begin(IReadOnlyList<SimulationCombatant> party, IReadOnlyList<SimulationCombatant> enemies, ArchetypeTraits traits,
                                                      string edition, ulong seed = 1)
    {
        var spec = TraitKit.Spec(party, enemies, TraitKit.ForNamed(party[0].Spec.Name!, traits), edition: edition);
        var fight = new Fight(SimulationPreparation.Prepare(spec).Setup);
        var log = new CombatLog();
        fight.Begin(seed, log);
        return (fight, log);
    }

    private static ArchetypeTraits Traits(IReadOnlyList<SlotPool> pools, IReadOnlyList<PlanSpell> spells, string ability) =>
        SlotsTests.Traits(pools, spells, ability);

    /// <summary>The log of each of <paramref name="name"/>'s turns so far, in order.</summary>
    private static string[] Turns(CombatLog log, string name) => log.Finish("").Split($"{name}'s turn").Skip(1).ToArray();

    private static string Json(string template, string edition) => template.Replace("EDITION", edition, StringComparison.Ordinal);

    private static readonly SimulationCombatant Bag = SimKit.Monster(TestStatBlocks.Sandbag(ac: 10));

    // A level 9 caster (Int 18: DC 16) whose only weapon hits on a natural 20, as SlotsTests' Mage, in either edition.
    private const string MageBuild = """
        { "name": "Mage", "edition": "EDITION", "level": 9, "abilities": {"int": 18, "dex": 14, "con": 14},
          "attacks": [{ "name": "Poke", "damage": "1", "damage_type": "piercing", "to_hit": {"total": -10}, "properties": ["ranged"] }] }
        """;

    // A plain fighter to fall and be healed, in either edition.
    private const string Ally = """
        { "name": "Fighter", "edition": "EDITION", "level": 5, "abilities": {"str": 18, "dex": 12, "con": 16},
          "attacks": [{ "name": "Greatsword", "count": 2, "damage": "2d6", "damage_type": "slashing", "properties": ["melee", "heavy", "two-handed"] }] }
        """;

    // ------------------------------------------------------------------------------------------------------------------
    // The predicate (SpellAllowed, SpellCast).
    // ------------------------------------------------------------------------------------------------------------------

    private static readonly PlanSpell ActionSpell = SlotsTests.Fireball;

    // A spell cast with a bonus action (2014 and 2024 "healing-word": "Casting Time: Bonus Action").
    private static readonly PlanSpell BonusSpell = new()
    {
        Label = "Healing Word", Use = SpellUse.Heal, BaseLevel = 1, CastingTime = CastTime.BonusAction, Damage = [new SpellDamage("1d4", "healing")],
    };

    // "shield": Casting Time: Reaction.
    private static readonly PlanSpell ShieldSpell = new()
    {
        Label = "Shield", Use = SpellUse.Shield, BaseLevel = 1, CastingTime = CastTime.Reaction, AcBonus = 5,
    };

    // 2014 "divine-smite" (Features): a class feature that expends a slot, not a spell.
    private static readonly PlanSpell Smite2014 = new()
    {
        Label = "Divine Smite", Use = SpellUse.Rider, BaseLevel = 1, CastingTime = CastTime.None, IsSpell = false, Damage = [new SpellDamage("2d8", "radiant", "1d8")],
        UpcastCap = 4,
    };

    private static (Fight Fight, Creature Mage, Creature Bag) Mage(string edition)
    {
        var (fight, _) = Begin([SimKit.Pc(Json(MageBuild, edition), hp: 60, ac: 12, name: "Mage")], [Bag],
            Traits(TraitKit.SlotPools((1, 4), (3, 3)), [ActionSpell, BonusSpell, ShieldSpell], "int"), edition);
        return (fight, fight.Named("Mage"), fight.Named("Sandbag"));
    }

    /// <summary>
    /// 2024: one spell slot a turn. After a slot spell, no cast that expends a slot is allowed that turn, whatever its casting
    /// time; a cast that expends none (a free use, an arcanum) still is. The next turn starts clear, and a spell cast without
    /// a slot leaves the turn's slot free.
    /// </summary>
    [Fact]
    public void Rule2024_OneSlotPerTurn_NoSlotCastsStayLegal()
    {
        var (fight, mage, bag) = Mage("2024");
        Assert.True(fight.SpellAllowed(mage, ActionSpell, expendsSlot: true));
        fight.SpellCast(mage, BonusSpell, expendedSlot: false); // a free use
        Assert.True(fight.SpellAllowed(mage, ActionSpell, expendsSlot: true));
        fight.SpellCast(mage, ActionSpell, expendedSlot: true);

        Assert.False(fight.SpellAllowed(mage, ActionSpell, expendsSlot: true));
        Assert.False(fight.SpellAllowed(mage, BonusSpell, expendsSlot: true));
        Assert.True(fight.SpellAllowed(mage, BonusSpell, expendsSlot: false));
        Assert.True(fight.SpellAllowed(mage, ActionSpell, expendsSlot: false));

        fight.TakeTurn(bag); // a new turn
        Assert.True(fight.SpellAllowed(mage, BonusSpell, expendsSlot: true));
    }

    /// <summary>
    /// 2014: after a bonus-action spell only an Action cantrip may follow, so every plan spell is refused, slot or not; a
    /// bonus-action spell is refused after any other spell; two Action spells in one turn are allowed (2014 has no rule
    /// against them: Action Surge may cast two). The next turn starts clear.
    /// </summary>
    [Fact]
    public void Rule2014_BonusActionSpell_OnlyAnActionCantripAfter_AndNoneBefore()
    {
        var (fight, mage, bag) = Mage("2014");
        fight.SpellCast(mage, BonusSpell, expendedSlot: true);
        Assert.False(fight.SpellAllowed(mage, ActionSpell, expendsSlot: true));
        Assert.False(fight.SpellAllowed(mage, ActionSpell, expendsSlot: false)); // an arcanum is no cantrip either
        Assert.False(fight.SpellAllowed(mage, BonusSpell, expendsSlot: false));

        fight.TakeTurn(bag);
        Assert.True(fight.SpellAllowed(mage, BonusSpell, expendsSlot: true));
        fight.SpellCast(mage, ActionSpell, expendedSlot: true);
        Assert.False(fight.SpellAllowed(mage, BonusSpell, expendsSlot: true));
        Assert.False(fight.SpellAllowed(mage, BonusSpell, expendsSlot: false));
        Assert.True(fight.SpellAllowed(mage, ActionSpell, expendsSlot: true));
    }

    /// <summary>
    /// Shield is cast with a reaction, on another creature's turn, so neither edition counts it against the caster's own
    /// turn (contract S2.2): after it, the caster may still cast, and its own next turn casts a slot spell; and it is never
    /// refused, even after a slot spell or a bonus-action spell. The 2014 smite is a feature, not a spell: always allowed,
    /// and it blocks nothing.
    /// </summary>
    [Theory]
    [MemberData(nameof(Editions))]
    public void ShieldOnAnotherTurn_AndThe2014Smite_DoNotCount(string edition)
    {
        var (fight, log) = Begin([SimKit.Pc(Json(MageBuild, edition), hp: 60, ac: 12, name: "Mage")], [Bag],
            Traits(TraitKit.SlotPools((1, 4), (3, 3)), [ActionSpell, ShieldSpell], "int"), edition);
        var mage = fight.Named("Mage");
        var bag = fight.Named("Sandbag");
        fight.TakeTurn(bag);
        Assert.True(fight.Parried(mage, true, 14, 12));
        Assert.Equal(1, mage.PoolUsed[Array.IndexOf(mage.T.PoolNames, "slot:1")]);
        Assert.True(fight.SpellAllowed(mage, ActionSpell, expendsSlot: true));
        Assert.True(fight.SpellAllowed(mage, BonusSpell, expendsSlot: true));

        fight.TakeTurn(mage);
        Assert.Contains("casts Fireball (3rd-level slot", Turns(log, "Mage")[0]);

        fight.TakeTurn(bag);
        fight.SpellCast(mage, BonusSpell, expendedSlot: true);
        Assert.True(fight.SpellAllowed(mage, Smite2014, expendsSlot: true));
        fight.SpellCast(mage, Smite2014, expendedSlot: true);
        Assert.True(fight.SpellAllowed(mage, ShieldSpell, expendsSlot: true));

        fight.TakeTurn(bag);
        fight.SpellCast(mage, Smite2014, expendedSlot: true);
        Assert.True(fight.SpellAllowed(mage, ActionSpell, expendsSlot: true));
        Assert.True(fight.SpellAllowed(mage, BonusSpell, expendsSlot: true));
    }

    /// <summary>
    /// Builds and monsters carry no marks and are never checked: with no slot state the check allows every cast and the
    /// record does nothing. No check draws a die.
    /// </summary>
    [Theory]
    [MemberData(nameof(Editions))]
    public void NoSlotState_AlwaysAllowed_AndNoCheckDrawsADie(string edition)
    {
        var (fight, mage, bag) = Mage(edition);
        Assert.Null(bag.SlotState);
        fight.SpellCast(bag, ActionSpell, expendedSlot: true);
        Assert.True(fight.SpellAllowed(bag, ActionSpell, expendsSlot: true));
        Assert.True(fight.SpellAllowed(bag, BonusSpell, expendsSlot: true));

        var before = fight.PeekNextDraw();
        fight.SpellCast(mage, ActionSpell, expendedSlot: true);
        _ = fight.SpellAllowed(mage, ActionSpell, expendsSlot: true);
        _ = fight.SpellAllowed(mage, BonusSpell, expendsSlot: false);
        _ = fight.BestPlanActionValue(mage, mage.Pc!, mage.Pc!.Turn, allowSlot: true);
        Assert.Equal(before, fight.PeekNextDraw());
    }

    /// <summary>
    /// BestPlanActionValue (FORM's input) applies the rule too: after a slot spell this turn, 2024 values no slot option (an
    /// arcanum cast still counts) and 2014, after a bonus-action spell, values none at all. A spell whose own pool expends a
    /// slot (a pact slot named as its pool) counts as a slot cast, not as an arcanum.
    /// </summary>
    [Fact]
    public void BestPlanActionValue_HonoursTheRule()
    {
        var finger = new PlanSpell
        {
            Label = "Finger of Death", Use = SpellUse.Damage, BaseLevel = 7, MaxLevel = 7, Pool = "arcanum:7", Damage = [new SpellDamage("7d8+30", "necrotic")],
            SaveAbility = "con",
        };
        var pools = new List<SlotPool> { new("slot:5", 5, 2, true), new("arcanum:7", 7, 1, false) };
        foreach (var edition in new[] { "2024", "2014" })
        {
            var (fight, _) = Begin([SimKit.Pc(Json(MageBuild, edition), hp: 60, ac: 12, name: "Mage")], [Bag],
                Traits(pools, [SlotsTests.Fireball, finger, BonusSpell], "int"), edition);
            var mage = fight.Named("Mage");
            var arcanum = fight.BestPlanActionValue(mage, mage.Pc!, mage.Pc!.Turn, allowSlot: false);
            Assert.True(arcanum > 0);

            fight.SpellCast(mage, edition == "2024" ? SlotsTests.Fireball : BonusSpell, expendedSlot: true);
            Assert.Equal(edition == "2024" ? arcanum : 0, fight.BestPlanActionValue(mage, mage.Pc!, mage.Pc!.Turn, allowSlot: true));
        }

        var pact = SlotsTests.Fireball with { Pool = "slot:5" };
        var (warlock, _) = Begin([SimKit.Pc(Json(MageBuild, "2024"), hp: 60, ac: 12, name: "Mage")], [Bag], Traits([new SlotPool("slot:5", 5, 2, true)], [pact], "int"), "2024");
        var caster = warlock.Named("Mage");
        Assert.True(caster.T.Pc!.Slots!.SpellPoolExpends[0]);
        Assert.Equal(0, warlock.BestPlanActionValue(caster, caster.Pc!, caster.Pc!.Turn, allowSlot: false));
        Assert.True(warlock.BestPlanActionValue(caster, caster.Pc!, caster.Pc!.Turn, allowSlot: true) > 0);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Whole turns.
    // ------------------------------------------------------------------------------------------------------------------

    // A level 5 cleric as the archetype builds one: Sacred Flame (an Action cantrip), Spiritual Weapon (a Bonus Action spell
    // attack whose first use is the cast), Spirit Guardians (set up with the Action, then damage every turn). Wis 18: DC 15.
    // The Poke hits only on a natural 20, so the Action goes to the cantrip.
    private const string Priest = """
        { "name": "Priest", "edition": "EDITION", "level": 5, "abilities": {"wis": 18},
          "attacks": [{ "name": "Poke", "damage": "1", "damage_type": "piercing", "to_hit": {"total": -10}, "properties": ["melee"] },
                      { "name": "Spiritual Weapon", "action": "bonus_action", "to_hit": {"ability": "wis"}, "damage": "1d8", "damage_type": "force", "properties": ["melee", "spell"] }],
          "modifiers": [{ "kind": "save_effect", "name": "Sacred Flame", "ability": "dex", "dc_ability": "wis", "dice": "1d8", "type": "radiant", "on_success": "none", "cantrip": true },
                        { "kind": "save_effect", "name": "Spirit Guardians", "ability": "wis", "dc_ability": "wis", "dice": "3d8", "type": "radiant",
                          "on_success": "half", "shape": "sphere", "size": 15, "action_cost": "none", "concentration": true, "setup": "action" }] }
        """;

    // "spirit-guardians": Casting Time: Action, 3rd level, Concentration; +1d8 per slot level above 3rd.
    private static readonly PlanSpell SpiritGuardians = new()
    {
        Label = "Spirit Guardians", Use = SpellUse.Setup, BaseLevel = 3, Choice = SlotChoice.Highest, Concentration = true, Modifier = "Spirit Guardians",
        Damage = [new SpellDamage("3d8", "radiant", "1d8")],
    };

    // "spiritual-weapon": Casting Time: Bonus Action, 2nd level (2024 adds Concentration; not needed here).
    private static readonly PlanSpell SpiritualWeapon = new()
    {
        Label = "Spiritual Weapon", Use = SpellUse.BonusAttack, BaseLevel = 2, Choice = SlotChoice.Lowest, CastingTime = CastTime.BonusAction,
        Modifier = "Spiritual Weapon",
    };

    /// <summary>
    /// The 2014 cleric 5 (S2.4): round 1 is Spirit Guardians alone, since a bonus-action spell may not follow a spell cast with
    /// the Action; round 2's Spiritual Weapon (cast with a bonus action) plus Sacred Flame (an Action cantrip) is legal.
    /// 2024 gives the same turns for its own reason: both spells expend a slot, and the cantrip expends none.
    /// </summary>
    [Theory]
    [MemberData(nameof(Editions))]
    public void Cleric5_RoundOneIsSpiritGuardiansAlone_RoundTwoAddsSpiritualWeaponAndTheCantrip(string edition)
    {
        var (fight, log) = Begin([SimKit.Pc(Json(Priest, edition), 60, 18, name: "Priest")], [Bag],
            Traits(TraitKit.SlotPools((1, 4), (2, 3), (3, 2)), [SpiritGuardians, SpiritualWeapon], "wis"), edition);
        var priest = fight.Named("Priest");
        fight.TakeTurn(priest);
        fight.TakeTurn(priest);
        var turns = Turns(log, "Priest");

        Assert.Contains("sets up Spirit Guardians (Action) (3rd-level slot)", turns[0]);
        Assert.DoesNotContain("casts Spiritual Weapon", turns[0]);
        Assert.DoesNotContain("Spiritual Weapon (bonus action attack)", turns[0]);
        Assert.Contains("casts Sacred Flame", turns[1]);
        Assert.Contains("casts Spiritual Weapon (2nd-level slot)", turns[1]);
        Assert.Contains("Spiritual Weapon (bonus action attack)", turns[1]);
        Assert.Equal(1, priest.PoolUsed[Array.IndexOf(priest.T.PoolNames, "slot:2")]);
    }

    /// <summary>
    /// Only marked casts count: with Spirit Guardians left unfunded (no plan spell names it), the setup is not a spell to the
    /// rule, and Spiritual Weapon is cast in round 1 beside it, as every 0.7.1 cleric did.
    /// </summary>
    [Theory]
    [MemberData(nameof(Editions))]
    public void UnmarkedSetup_IsNotCounted(string edition)
    {
        var (fight, log) = Begin([SimKit.Pc(Json(Priest, edition), 60, 18, name: "Priest")], [Bag],
            Traits(TraitKit.SlotPools((1, 4), (2, 3), (3, 2)), [SpiritualWeapon], "wis"), edition);
        fight.TakeTurn(fight.Named("Priest"));
        var turn = Turns(log, "Priest")[0];

        Assert.Contains("sets up Spirit Guardians (Action)", turn);
        Assert.Contains("casts Spiritual Weapon (2nd-level slot)", turn);
    }

    // The priest with a second funded setup, a Bonus Action one (a 1st-level spell like Divine Favor), and no Spiritual Weapon.
    private const string TwoSetups = """
        { "name": "Priest", "edition": "EDITION", "level": 5, "abilities": {"wis": 18},
          "attacks": [{ "name": "Poke", "damage": "1", "damage_type": "piercing", "to_hit": {"total": -10}, "properties": ["melee"] }],
          "modifiers": [{ "kind": "save_effect", "name": "Sacred Flame", "ability": "dex", "dc_ability": "wis", "dice": "1d8", "type": "radiant", "on_success": "none", "cantrip": true },
                        { "kind": "save_effect", "name": "Spirit Guardians", "ability": "wis", "dc_ability": "wis", "dice": "3d8", "type": "radiant",
                          "on_success": "half", "shape": "sphere", "size": 15, "action_cost": "none", "concentration": true, "setup": "action" },
                        { "kind": "extra_damage", "name": "Favor", "dice": "1d4", "type": "radiant", "setup": "bonus_action" }] }
        """;

    private static readonly PlanSpell Favor = new()
    {
        Label = "Favor", Use = SpellUse.Setup, BaseLevel = 1, Choice = SlotChoice.Lowest, CastingTime = CastTime.BonusAction, Modifier = "Favor",
    };

    /// <summary>
    /// A setup the rule refuses is tried again next turn (S2.3): round 1 sets up Spirit Guardians and not the Bonus Action
    /// setup (2024: a slot was already expended; 2014: a bonus-action spell may not follow it); round 2 sets it up.
    /// </summary>
    [Theory]
    [MemberData(nameof(Editions))]
    public void RefusedSetup_IsPaidOnTheNextTurn(string edition)
    {
        var (fight, log) = Begin([SimKit.Pc(Json(TwoSetups, edition), 60, 18, name: "Priest")], [Bag],
            Traits(TraitKit.SlotPools((1, 4), (2, 3), (3, 2)), [SpiritGuardians, Favor], "wis"), edition);
        var priest = fight.Named("Priest");
        fight.TakeTurn(priest);
        fight.TakeTurn(priest);
        var turns = Turns(log, "Priest");

        Assert.Contains("sets up Spirit Guardians (Action)", turns[0]);
        Assert.DoesNotContain("sets up Favor", turns[0]);
        Assert.Contains("sets up Favor (Bonus Action) (1st-level slot)", turns[1]);
        Assert.Equal(2, priest.PoolUsed.Sum());
    }

    // A level 5 bard: Healing Word (Bonus Action, funded) and Shatter (an Action plan spell); Cha 18. Its weapon barely hits.
    private const string Bard = """
        { "name": "Bard", "edition": "EDITION", "level": 5, "abilities": {"cha": 18},
          "attacks": [{ "name": "Poke", "damage": "1", "damage_type": "piercing", "to_hit": {"total": -10}, "properties": ["ranged"] }],
          "modifiers": [{ "kind": "heal", "name": "Healing Word", "dice": "1d4", "amount": "cha", "action_cost": "bonus_action", "resource": {"uses": 4, "per": "long_rest"} }] }
        """;

    // "shatter": 3d8 thunder, Con save for half, 10-foot-radius sphere (2 creatures); +1d8 per slot level above 2nd.
    private static readonly PlanSpell Shatter = new()
    {
        Label = "Shatter", Use = SpellUse.Damage, BaseLevel = 2, Damage = [new SpellDamage("3d8", "thunder", "1d8")], SaveAbility = "con", Targets = 2,
    };

    private static readonly PlanSpell HealingWord = new()
    {
        Label = "Healing Word", Use = SpellUse.Heal, BaseLevel = 1, CastingTime = CastTime.BonusAction, Modifier = "Healing Word",
        Damage = [new SpellDamage("1d4", "healing")],
    };

    /// <summary>
    /// The bard never casts Shatter and Healing Word in one turn (S2.4). Heals come before the Action, so a heal the policy
    /// chooses blocks the later slot spell that turn: with a fallen ally, Healing Word goes out and the Action is the weapon;
    /// with nobody down, Shatter is cast.
    /// </summary>
    [Theory]
    [MemberData(nameof(Editions))]
    public void Bard_NeverShatterAndHealingWordInOneTurn(string edition)
    {
        foreach (var down in new[] { true, false })
        {
            var (fight, log) = Begin([SimKit.Pc(Json(Bard, edition), 40, 13, name: "Bard"), SimKit.Pc(Json(Ally, edition), 60, 18, name: "Fighter")],
                [SimKit.Monster(TestStatBlocks.Goblin, count: 2)], Traits(TraitKit.SlotPools((1, 4), (2, 2)), [HealingWord, Shatter], "cha"), edition);
            if (down)
            {
                var fighter = fight.Named("Fighter");
                fight.ApplyDamage(null, fighter, Scripted.Damage(60), false, false, false, false, false);
                Assert.True(fighter.Down);
            }

            fight.TakeTurn(fight.Named("Bard"));
            var turn = Turns(log, "Bard")[0];
            Assert.Equal(down, turn.Contains("Healing Word (Bonus Action) (1st-level slot)"));
            Assert.Equal(!down, turn.Contains("casts Shatter"));
        }
    }

    // A 2024 paladin whose blade always hits (bar a natural 1). Divine Smite is written here with no Bonus Action cost, so
    // the only thing that can stop it is the one-slot rule (the real 2024 smite also needs the Bonus Action).
    private const string Paladin = """
        { "name": "Paladin", "edition": "2024", "level": 9, "abilities": {"str": 10, "cha": 16},
          "attacks": [{ "name": "Blade", "damage": "2", "damage_type": "slashing", "to_hit": {"total": 30}, "properties": ["melee"] },
                      { "name": "Spectral Blade", "action": "bonus_action", "damage": "1d8", "damage_type": "force", "to_hit": {"total": 30}, "properties": ["melee", "spell"] }],
          "modifiers": [{ "kind": "extra_damage", "name": "Divine Smite", "dice": "2d8", "type": "radiant", "policy": "any_hit", "resource": {"uses": 5, "per": "long_rest"} }EXTRA] }
        """;

    private const string FavorModifier = """, { "kind": "extra_damage", "name": "Favor", "dice": "1d4", "type": "radiant", "setup": "bonus_action" }""";

    // 2024 "divine-smite": a spell, "Bonus Action, which you take immediately after hitting", 2d8 radiant, +1d8 per level above 1st.
    private static PlanSpell Smite2024(int free) => new()
    {
        Label = "Divine Smite", Use = SpellUse.Rider, BaseLevel = 1, CastingTime = CastTime.BonusAction, Modifier = "Divine Smite",
        Damage = [new SpellDamage("2d8", "radiant", "1d8")], FreeUses = free,
    };

    private static readonly PlanSpell SpectralBlade = new()
    {
        Label = "Spectral Blade", Use = SpellUse.BonusAttack, BaseLevel = 1, Choice = SlotChoice.Lowest, CastingTime = CastTime.BonusAction, Modifier = "Spectral Blade",
    };

    /// <summary>
    /// 2024: a smite and another slot spell never fall in the same turn (S2.4). After a funded setup spends this turn's slot,
    /// a hit is not smitten unless a free use is left; next turn it is. And after a smite has spent the slot, a Bonus Action
    /// spell's first cast is refused; with a free smite it is not.
    /// </summary>
    [Fact]
    public void Smite2024_AndASlotSpell_NeverInOneTurn()
    {
        var pools = TraitKit.SlotPools((1, 4), (2, 3));
        var checkedTurns = 0;
        for (ulong seed = 1; seed <= 20; seed++)
        {
            foreach (var free in new[] { 0, 1 })
            {
                var (fight, log) = Begin([SimKit.Pc(Paladin.Replace("EXTRA", FavorModifier, StringComparison.Ordinal), 60, 18, name: "Paladin")], [Bag], Traits(pools, [Smite2024(free), Favor], "cha"), "2024", seed);
                var paladin = fight.Named("Paladin");
                fight.TakeTurn(paladin);
                fight.TakeTurn(paladin);
                var turns = Turns(log, "Paladin");
                Assert.Contains("sets up Favor (Bonus Action) (1st-level slot)", turns[0]);
                if (turns[0].Contains("Blade (attack) vs Sandbag") && !turns[0].Contains("→ miss"))
                {
                    checkedTurns++;
                    Assert.Equal(free == 1, turns[0].Contains("+ Divine Smite (free)"));
                    Assert.DoesNotContain("+ Divine Smite (1st-level slot)", turns[0]);
                    Assert.DoesNotContain("+ Divine Smite (2nd-level slot)", turns[0]);
                }

                if (!turns[1].Contains("→ miss"))
                {
                    Assert.Contains("+ Divine Smite (", turns[1]);
                }

                var (after, afterLog) = Begin([SimKit.Pc(Paladin.Replace("EXTRA", "", StringComparison.Ordinal), 60, 18, name: "Paladin")], [Bag], Traits(pools, [Smite2024(free), SpectralBlade], "cha"), "2024", seed);
                after.TakeTurn(after.Named("Paladin"));
                var turn = Turns(afterLog, "Paladin")[0];
                if (turn.Split('\n').First(l => l.Contains("Blade (attack)")).Contains("→ miss"))
                {
                    continue;
                }

                Assert.Contains("+ Divine Smite (", turn);
                Assert.Equal(free == 1, turn.Contains("casts Spectral Blade"));
            }
        }

        Assert.True(checkedTurns > 10);
    }

    // A ranger with Hunter's Mark (Bonus Action setup) and a longbow that always hits bar a natural 1.
    private const string Ranger = """
        { "name": "Ranger", "edition": "EDITION", "level": 5, "abilities": {"dex": 18, "wis": 14},
          "attacks": [{ "name": "Longbow", "damage": "1d8", "damage_type": "piercing", "to_hit": {"total": 30}, "properties": ["ranged"] }],
          "modifiers": [{ "kind": "extra_damage", "name": "Hunter's Mark", "dice": "1d6", "type": "force", "concentration": true, "setup": "bonus_action" }] }
        """;

    private static readonly PlanSpell HuntersMark = new()
    {
        Label = "Hunter's Mark", Use = SpellUse.Setup, BaseLevel = 1, Choice = SlotChoice.Lowest, Concentration = true, CastingTime = CastTime.BonusAction,
        Modifier = "Hunter's Mark",
    };

    private const string Hexer = """
        { "name": "Hexer", "edition": "EDITION", "level": 5, "abilities": {"cha": 18, "con": 10},
          "attacks": [{ "name": "Eldritch Blast", "to_hit": {"ability": "cha"}, "damage": "1d10", "damage_type": "force", "ability_to_damage": false, "properties": ["ranged", "spell"], "cantrip": "beams" }],
          "modifiers": [{ "kind": "extra_damage", "name": "Hex", "dice": "1d6", "type": "necrotic", "concentration": true, "setup": "bonus_action" }] }
        """;

    private static readonly PlanSpell Hex = new()
    {
        Label = "Hex", Use = SpellUse.Setup, BaseLevel = 1, Choice = SlotChoice.Lowest, Concentration = true, CastingTime = CastTime.BonusAction, Modifier = "Hex",
    };

    /// <summary>
    /// What stays legal (S2.4): Hunter's Mark with weapon attacks, and Hex with Eldritch Blast (an Action cantrip), both in
    /// round 1 in both editions. A weapon attack is no spell, and a cantrip expends no slot and may follow a bonus-action spell.
    /// </summary>
    [Theory]
    [MemberData(nameof(Editions))]
    public void HuntersMarkWithWeapons_AndHexWithEldritchBlast_Unaffected(string edition)
    {
        var marked = 0;
        for (ulong seed = 1; seed <= 10; seed++)
        {
            var (ranger, rangerLog) = Begin([SimKit.Pc(Json(Ranger, edition), 50, 15, name: "Ranger")], [Bag],
                Traits(TraitKit.SlotPools((1, 4), (2, 2)), [HuntersMark], "wis"), edition, seed);
            ranger.TakeTurn(ranger.Named("Ranger"));
            var turn = Turns(rangerLog, "Ranger")[0];
            Assert.Contains("sets up Hunter's Mark (Bonus Action) (1st-level slot)", turn);
            Assert.Contains("Longbow (attack) vs Sandbag", turn);
            if (!turn.Contains("→ miss"))
            {
                Assert.Contains("+ Hunter's Mark", turn);
                marked++;
            }
        }

        Assert.True(marked > 5);

        var (hexer, hexLog) = Begin([SimKit.Pc(Json(Hexer, edition), 40, 13, name: "Hexer")], [Bag],
            Traits(TraitKit.SlotPools((1, 2)), [Hex], "cha"), edition);
        hexer.TakeTurn(hexer.Named("Hexer"));
        var hexTurn = Turns(hexLog, "Hexer")[0];
        Assert.Contains("sets up Hex (Bonus Action) (1st-level slot)", hexTurn);
        Assert.Contains("Eldritch Blast (attack) vs Sandbag", hexTurn);
    }
}
