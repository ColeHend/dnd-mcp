using DndMcp.Domain.Features;
using DndMcp.Domain.Simulation;
using DndMcp.Domain.Simulation.Archetypes;
using Xunit;

namespace DndMcp.Tests.Simulation.Stage2;

/// <summary>
/// Stage 2 item 2.1, the engine half (contract 4.2, lane SLOTS, builder S1): archetype casters spend real slot pools.
/// Every test hands the engine a hand-built <see cref="SlotPlan"/> through the test seam, so it keeps meaning the same
/// thing whatever plans the catalogue later gives the archetypes (<c>SlotPlans.For</c> stays a stub until WIRE).
///
/// <para>
/// What these pin, and why it matters: the pools are the monster pool arrays, so a spent slot shows wherever pools are
/// read; a damage spell is cast at the slot level that gives the best value, never spending a big slot where a smaller
/// one or a cantrip kills too (S2-D2 "best value"); upcasting adds the spell's dice, targets and darts; setups, heals,
/// smites and Spiritual Weapon pay from the pools; the reserve keeps one lowest slot for Shield or a heal; and Shield
/// follows the monster rule. No choice draws a die.
/// </para>
/// </summary>
public sealed class SlotsTests
{
    // A level 9 2024 caster: Int 18, PB 4, so spell save DC 16 and spell attack +8. Its only weapon is a Poke that hits only
    // on a natural 20, so a plan spell is worth more whenever one is castable.
    internal const string Mage = """
        { "name": "Mage", "edition": "2024", "level": 9, "abilities": {"int": 18, "dex": 14, "con": 14},
          "attacks": [{ "name": "Poke", "damage": "1", "damage_type": "piercing", "to_hit": {"total": -10}, "properties": ["ranged"] }] }
        """;

    // The Mage with a cantrip that kills a 5-HP creature whenever it hits (+30, 1d4 + 20).
    private const string MageWithBlast = """
        { "name": "Mage", "edition": "2024", "level": 9, "abilities": {"int": 18, "dex": 14, "con": 14},
          "attacks": [{ "name": "Blast", "damage": "1d4+20", "damage_type": "force", "to_hit": {"total": 30}, "ability_to_damage": false, "properties": ["ranged", "spell"] }] }
        """;

    // 2024 "fireball": 8d6 fire, Dex save for half, 20-foot-radius sphere (4 creatures by the DMG table); +1d6 per slot level above 3rd.
    internal static readonly PlanSpell Fireball = new()
    {
        Label = "Fireball", Use = SpellUse.Damage, BaseLevel = 3, Damage = [new SpellDamage("8d6", "fire", "1d6")], SaveAbility = "dex", Targets = 4,
    };

    // 2024 "burning-hands": 3d6 fire, Dex save for half, 15-foot cone (2 creatures); +1d6 per slot level above 1st.
    private static readonly PlanSpell BurningHands = new()
    {
        Label = "Burning Hands", Use = SpellUse.Damage, BaseLevel = 1, Damage = [new SpellDamage("3d6", "fire", "1d6")], SaveAbility = "dex", Targets = 2,
    };

    // 2024 "shatter" with overrides/spells.2024.json: 3d8 thunder, Con save for half, 10-foot-radius sphere (2); +1d8 per level above 2nd.
    private static readonly PlanSpell Shatter = new()
    {
        Label = "Shatter", Use = SpellUse.Damage, BaseLevel = 2, Damage = [new SpellDamage("3d8", "thunder", "1d8")], SaveAbility = "con", Targets = 2,
    };

    // 2024 "magic-missile": three darts of 1d4 + 1 force, each hitting automatically; one more dart per slot level above 1st.
    private static readonly PlanSpell MagicMissile = new()
    {
        Label = "Magic Missile", Use = SpellUse.Damage, BaseLevel = 1, Damage = [new SpellDamage("1d4+1", "force")], Delivery = SpellDelivery.AutoHit,
        Count = 3, UpcastCount = 1,
    };

    // 2024 "shield": Reaction, +5 AC until the start of your next turn, including against the triggering attack.
    private static readonly PlanSpell Shield = new()
    {
        Label = "Shield", Use = SpellUse.Shield, BaseLevel = 1, CastingTime = CastTime.Reaction, AcBonus = 5,
    };

    internal static ArchetypeTraits Traits(IReadOnlyList<SlotPool> pools, IReadOnlyList<PlanSpell> spells, string ability = "int", bool reserve = false) =>
        new() { Slots = new SlotPlan { Pools = pools, Spells = spells, CastingAbility = ability, KeepsReserve = reserve } };

    private static (Fight Fight, CombatLog Log) Begin(IReadOnlyList<SimulationCombatant> party, IReadOnlyList<SimulationCombatant> enemies, ArchetypeTraits traits,
                                                      ulong seed = 1)
    {
        var spec = TraitKit.Spec(party, enemies, TraitKit.ForNamed(party[0].Spec.Name!, traits));
        var fight = new Fight(SimulationPreparation.Prepare(spec).Setup);
        var log = new CombatLog();
        fight.Begin(seed, log);
        return (fight, log);
    }

    private static SimulationCombatant MageMember(string build = Mage) => SimKit.Pc(build, hp: 60, ac: 12, name: "Mage");

    private static int Used(Creature c, string pool) => c.PoolUsed[Array.IndexOf(c.T.PoolNames, pool)];

    private static int Left(Creature c, string pool) => c.PoolLeft[Array.IndexOf(c.T.PoolNames, pool)];

    // ------------------------------------------------------------------------------------------------------------------
    // S1.1 Pools.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The plan's pools become the template's pool arrays in plan order ("slot:N", then an arcanum pool that is not a slot),
    /// so spending one is seen wherever pools are read (resources report, uses_left "slot:N", the tally). TrySpendSlot takes
    /// one from PoolLeft and adds one to PoolUsed; SlotsLeft and LowestSlotLeft count them; arcanum is never a slot.
    /// </summary>
    [Fact]
    public void Pools_FilledInPlanOrder_AndSpent()
    {
        var pools = TraitKit.SlotPools((1, 4), (2, 3), (3, 2)).Append(new SlotPool("arcanum:6", 6, 1, ExpendsSlot: false)).ToList();
        var (fight, _) = Begin([MageMember()], [SimKit.Monster(TestStatBlocks.Sandbag())], Traits(pools, [Fireball]));
        var mage = fight.Named("Mage");

        Assert.Equal(["slot:1", "slot:2", "slot:3", "arcanum:6"], mage.T.PoolNames);
        Assert.Equal([4, 3, 2, 1], mage.T.PoolSizes);
        Assert.Equal([4, 3, 2, 1], mage.PoolLeft);
        Assert.NotNull(mage.T.Pc!.Slots);
        Assert.NotNull(mage.SlotState);
        Assert.Equal(1, fight.LowestSlotLeft(mage));
        Assert.Equal(0, fight.SlotsLeft(mage, 6)); // arcanum is not a slot

        Assert.True(fight.TrySpendSlot(mage, 2, 9, SlotChoice.Highest, SpellUse.Damage, out var high));
        Assert.Equal(3, high);
        Assert.True(fight.TrySpendSlot(mage, 2, 9, SlotChoice.Lowest, SpellUse.Damage, out var low));
        Assert.Equal(2, low);
        Assert.Equal(1, Left(mage, "slot:3"));
        Assert.Equal(1, Used(mage, "slot:3"));
        Assert.Equal(2, fight.SlotsLeft(mage, 2));
        Assert.Equal(1, Used(mage, "slot:2"));
        Assert.False(fight.TrySpendSlot(mage, 4, 9, SlotChoice.Lowest, SpellUse.Damage, out var none));
        Assert.Equal(0, none);

        for (var i = 0; i < 4; i++)
        {
            Assert.True(fight.TrySpendSlot(mage, 1, 1, SlotChoice.Lowest, SpellUse.Damage, out _));
        }

        Assert.Equal(2, fight.LowestSlotLeft(mage));
        Assert.Equal(1, Left(mage, "arcanum:6"));
    }

    /// <summary>
    /// A DSL modifier a mark funds gets no resource of its own: its uses are the pools now. The resources after it move down
    /// and the slot indexes follow them, so an unfunded resource (Action Surge here) still counts its own uses.
    /// </summary>
    [Fact]
    public void FundedModifier_LosesItsOwnResource_OthersRenumbered()
    {
        const string medic = """
            { "name": "Medic", "edition": "2024", "level": 5, "abilities": {"wis": 16, "str": 14},
              "attacks": [{ "name": "Mace", "damage": "1d6", "damage_type": "bludgeoning", "properties": ["melee"] }],
              "modifiers": [{ "kind": "heal", "name": "Cure Wounds", "dice": "1d8", "amount": "wis", "action_cost": "action", "resource": {"uses": 2, "per": "long_rest"} },
                            { "kind": "extra_attack", "name": "Action Surge", "attack": "Mace", "action": "action", "resource": {"uses": 1, "per": "short_rest"} }] }
            """;
        var heal = new PlanSpell { Label = "Cure Wounds", Use = SpellUse.Heal, BaseLevel = 1, Modifier = "Cure Wounds", Damage = [new SpellDamage("1d8", "healing")] };
        var (fight, _) = Begin([SimKit.Pc(medic, 40, 16, name: "Medic")], [SimKit.Monster(TestStatBlocks.Sandbag())],
            Traits(TraitKit.SlotPools((1, 2)), [heal], "wis", reserve: true));
        var pc = fight.Named("Medic").T.Pc!;

        Assert.Equal(["Action Surge"], pc.Resources.Select(r => r.Label));
        Assert.Equal(-1, pc.HealSlot[0]);
        Assert.Equal(0, pc.ExtraSlot[0]);
        Assert.Equal(0, pc.Slots!.HealMark[0]);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // S1.2 Plan damage spells: the greedy choice, ties, the overkill cap, upcasting, Magic Missile.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Greedy by expected value: against a creature with plenty of hit points a bigger slot deals more, so Fireball goes out
    /// at the highest level left (S2-D2).
    /// </summary>
    [Fact]
    public void DamageSpell_NoCapInReach_CastAtTheHighestSlot()
    {
        var (fight, log) = Begin([MageMember()], [SimKit.Monster(TestStatBlocks.Sandbag(ac: 10))], Traits(TraitKit.SlotPools((3, 1), (5, 1)), [Fireball]));
        var mage = fight.Named("Mage");
        fight.TakeTurn(mage);

        Assert.Contains("casts Fireball (5th-level slot, DC 16 dex) on Sandbag", log.Finish(""));
        Assert.Equal(1, Used(mage, "slot:5"));
        Assert.Equal(0, Used(mage, "slot:3"));
    }

    /// <summary>
    /// With the cap, ties are common (S1.2): against two 7-HP goblins Burning Hands at 1st and Shatter at 2nd are both worth
    /// 7 a goblin (each expected share is above 7), so the lower slot wins, and Burning Hands at 2nd loses to it too.
    /// </summary>
    [Fact]
    public void DamageSpell_CappedTie_TheLowerSlotWins()
    {
        var (fight, log) = Begin([MageMember()], [SimKit.Monster(TestStatBlocks.Goblin, count: 2)],
            Traits(TraitKit.SlotPools((1, 2), (2, 2)), [Shatter, BurningHands]));
        var mage = fight.Named("Mage");
        fight.TakeTurn(mage);

        Assert.Contains("casts Burning Hands (1st-level slot", log.Finish(""));
        Assert.Equal(1, Used(mage, "slot:1"));
        Assert.Equal(0, Used(mage, "slot:2"));
    }

    /// <summary>
    /// The overkill cap (S2-D2 "best value"): against one 5-HP creature Magic Missile is worth 5 at every level, so the
    /// lowest castable slot is spent; a cantrip that kills too ties with it and wins, spending nothing.
    /// </summary>
    [Fact]
    public void DamageSpell_OneFiveHpEnemy_LowestSlot_OrACantripThatKillsToo()
    {
        var traits = Traits(TraitKit.SlotPools((1, 1), (2, 1), (3, 1)), [MagicMissile]);
        var (fight, log) = Begin([MageMember()], [SimKit.Monster(TestStatBlocks.Sandbag(hp: 5, ac: 10))], traits);
        var mage = fight.Named("Mage");
        fight.TakeTurn(mage);
        Assert.Contains("casts Magic Missile (1st-level slot, 3 darts) at Sandbag", log.Finish(""));
        Assert.Equal(1, Used(mage, "slot:1"));

        var (blaster, blasterLog) = Begin([MageMember(MageWithBlast)], [SimKit.Monster(TestStatBlocks.Sandbag(hp: 5, ac: 10))], traits);
        var caster = blaster.Named("Mage");
        blaster.TakeTurn(caster);
        Assert.Contains("Blast (", blasterLog.Finish(""));
        Assert.DoesNotContain("casts Magic Missile", blasterLog.Finish(""));
        Assert.Equal(0, caster.PoolUsed.Sum());
    }

    /// <summary>
    /// Upcasting (S1.2): the dice are the base plus ⌊(min(L, UpcastCap) − BaseLevel) / UpcastEvery⌋ upcast steps, the
    /// targets Targets + (L − BaseLevel) × UpcastTargets, the darts Count + (L − BaseLevel) × UpcastCount.
    /// </summary>
    [Fact]
    public void Upcast_DiceTargetsAndDarts_PerLevel()
    {
        var chain = new PlanSpell
        {
            Label = "Chain", Use = SpellUse.Damage, BaseLevel = 6, Damage = [new SpellDamage("10d8", "lightning")], SaveAbility = "dex", Targets = 4,
            UpcastTargets = 1,
        };
        var stepped = new PlanSpell
        {
            Label = "Stepped", Use = SpellUse.Damage, BaseLevel = 2, Damage = [new SpellDamage("1d8+4", "force", "1d8")], Delivery = SpellDelivery.Attack,
            UpcastEvery = 2, UpcastCap = 6,
        };
        var pools = TraitKit.SlotPools((1, 1), (2, 1), (3, 1), (4, 1), (5, 1), (6, 1), (7, 1), (8, 1), (9, 1));
        var (fight, _) = Begin([MageMember()], [SimKit.Monster(TestStatBlocks.Sandbag())], Traits(pools, [Fireball, chain, MagicMissile, stepped]));
        var plan = fight.Named("Mage").T.Pc!.Slots!;

        string Dice(int spell, int level) => string.Join("+", plan.Levels[spell][level]!.Parts.Select(p => DamageFormula.Of(p.Dice, p.Flat).Text));

        Assert.Null(plan.Levels[0][2]);
        Assert.Equal("8d6", Dice(0, 3));
        Assert.Equal("10d6", Dice(0, 5));
        Assert.Equal("14d6", Dice(0, 9));
        Assert.Equal(4, plan.Levels[0][9]!.Targets);
        Assert.Equal(4, plan.Levels[1][6]!.Targets);
        Assert.Equal(6, plan.Levels[1][8]!.Targets);
        Assert.Equal("10d8", Dice(1, 8));
        Assert.Equal(3, plan.Levels[2][1]!.Count);
        Assert.Equal(5, plan.Levels[2][3]!.Count);
        Assert.Equal("1d4+1", Dice(2, 9)); // more darts, not bigger ones
        Assert.Equal("1d8+4", Dice(3, 3)); // one level above 2nd is not a whole step of two
        Assert.Equal("2d8+4", Dice(3, 4));
        Assert.Equal("3d8+4", Dice(3, 6));
        Assert.Equal("3d8+4", Dice(3, 9)); // capped at 6th
    }

    /// <summary>The upcast targets meet the area as PickArea picks it: 4 at 3rd against five goblins, and all three of three.</summary>
    [Theory]
    [InlineData(5, 4)]
    [InlineData(3, 3)]
    public void Upcast_Targets_CappedAtTheEnemiesTheAreaReaches(int goblins, int caught)
    {
        var wave = new PlanSpell
        {
            Label = "Wave", Use = SpellUse.Damage, BaseLevel = 1, Damage = [new SpellDamage("2d6", "cold")], SaveAbility = "con", Targets = 2, UpcastTargets = 1,
        };
        var (fight, log) = Begin([MageMember()], [SimKit.Monster(TestStatBlocks.Goblin, count: goblins)], Traits(TraitKit.SlotPools((3, 1)), [wave]));
        fight.TakeTurn(fight.Named("Mage"));

        var line = log.Finish("").Split('\n').Single(l => l.Contains("casts Wave"));
        Assert.Contains("(3rd-level slot", line);
        Assert.Equal(caught, line.Split(" on ")[1].Split(':')[0].Split(", ").Length);
    }

    /// <summary>Magic Missile (S1.2 AutoHit): every dart at the one target, one more per slot level: five darts of 1d4 + 1 at 3rd.</summary>
    [Fact]
    public void MagicMissile_AtThirdLevel_FiveDartsAtOneTarget()
    {
        for (ulong seed = 1; seed <= 20; seed++)
        {
            var (fight, log) = Begin([MageMember()], [SimKit.Monster(TestStatBlocks.Sandbag(ac: 10))], Traits(TraitKit.SlotPools((3, 1)), [MagicMissile]), seed);
            var bag = fight.Named("Sandbag");
            fight.TakeTurn(fight.Named("Mage"));

            Assert.Contains("casts Magic Missile (3rd-level slot, 5 darts) at Sandbag", log.Finish(""));
            var dealt = bag.MaxHp - bag.Hp;
            Assert.InRange(dealt, 10, 25);
        }
    }

    // ------------------------------------------------------------------------------------------------------------------
    // S1.3 Funded setups, S1.4 heals, S1.7 the reserve.
    // ------------------------------------------------------------------------------------------------------------------

    private const string Priest = """
        { "name": "Priest", "edition": "2024", "level": 9, "abilities": {"wis": 18},
          "attacks": [{ "name": "Poke", "damage": "1", "damage_type": "piercing", "to_hit": {"total": -10}, "properties": ["melee"] }],
          "modifiers": [{ "kind": "save_effect", "name": "Spirit Guardians", "ability": "wis", "dc_ability": "wis", "dice": "3d8", "type": "radiant",
                          "on_success": "half", "shape": "sphere", "size": 15, "action_cost": "none", "concentration": true, "setup": "action" }] }
        """;

    private static readonly PlanSpell SpiritGuardians = new()
    {
        Label = "Spirit Guardians", Use = SpellUse.Setup, BaseLevel = 3, Choice = SlotChoice.Highest, Concentration = true, Modifier = "Spirit Guardians",
        Damage = [new SpellDamage("3d8", "radiant", "1d8")],
    };

    /// <summary>
    /// Spirit Guardians (S1.3, Highest): paid with the highest slot, its level kept, and every round's damage rolls the
    /// upcast dice for it: 3d8 + 2d8 at 5th, so a roll above 24 (3d8's most) shows up.
    /// </summary>
    [Fact]
    public void Setup_Highest_PaysTheTopSlot_AndItsDamageUpcasts()
    {
        var most = 0;
        for (ulong seed = 1; seed <= 40; seed++)
        {
            var (fight, log) = Begin([SimKit.Pc(Priest, 60, 18, name: "Priest")], [SimKit.Monster(TestStatBlocks.Sandbag(ac: 10))],
                Traits(TraitKit.SlotPools((3, 1), (4, 1), (5, 1)), [SpiritGuardians], "wis"), seed);
            var priest = fight.Named("Priest");
            fight.TakeTurn(priest);
            var text = log.Finish("");

            Assert.Contains("sets up Spirit Guardians (Action) (5th-level slot)", text);
            Assert.Equal(1, Used(priest, "slot:5"));
            Assert.Equal(0, Used(priest, "slot:3") + Used(priest, "slot:4"));
            Assert.Equal(5, priest.SlotState!.CastLevel[0]);
            var rolled = int.Parse(text.Split('\n').Single(l => l.Contains("casts Spirit Guardians")).Split("rolls ")[1].Trim());
            Assert.InRange(rolled, 5, 40);
            most = Math.Max(most, rolled);
        }

        Assert.True(most > 24, $"no roll above 3d8's 24 in 40 fights (most {most})");
    }

    private const string Hexer = """
        { "name": "Hexer", "edition": "2024", "level": 5, "abilities": {"cha": 18, "con": 10},
          "attacks": [{ "name": "Eldritch Blast", "to_hit": {"ability": "cha"}, "damage": "1d10", "damage_type": "force", "ability_to_damage": false, "properties": ["ranged", "spell"], "cantrip": "beams" }],
          "modifiers": [{ "kind": "extra_damage", "name": "Hex", "dice": "1d6", "type": "necrotic", "concentration": true, "setup": "bonus_action" }] }
        """;

    private static readonly PlanSpell Hex = new()
    {
        Label = "Hex", Use = SpellUse.Setup, BaseLevel = 1, Choice = SlotChoice.Lowest, Concentration = true, CastingTime = CastTime.BonusAction, Modifier = "Hex",
    };

    /// <summary>
    /// Hex (S1.3, Lowest): the lowest slot the reserve allows. Without the reserve that is 1st; with it, a lone 1st-level
    /// slot is kept and 2nd is spent; and with only that lone slot there is none, so Hex is not set up this turn.
    /// </summary>
    [Theory]
    [InlineData(false, true, "1st")]
    [InlineData(true, true, "2nd")]
    [InlineData(true, false, null)]
    public void Setup_Lowest_UnderTheReserve(bool reserve, bool withSecond, string? expected)
    {
        var pools = withSecond ? TraitKit.SlotPools((1, 1), (2, 1)) : TraitKit.SlotPools((1, 1));
        var (fight, log) = Begin([SimKit.Pc(Hexer, 40, 13, name: "Hexer")], [SimKit.Monster(TestStatBlocks.Sandbag(ac: 10))],
            Traits(pools, [Hex], "cha", reserve));
        var hexer = fight.Named("Hexer");
        fight.TakeTurn(hexer);
        var text = log.Finish("");

        if (expected is null)
        {
            Assert.DoesNotContain("sets up Hex", text);
            Assert.Equal(0, hexer.PoolUsed.Sum());
            Assert.False(hexer.Pc!.Active[hexer.Pc.Build.Setups[0].Source.Number]);
        }
        else
        {
            Assert.Contains($"sets up Hex (Bonus Action) ({expected}-level slot)", text);
            Assert.Equal(1, hexer.PoolUsed.Sum());
        }
    }

    /// <summary>
    /// A funded heal (S1.4) spends the lowest slot left and heals with that slot's dice: Cure Wounds from a 3rd-level slot
    /// is 1d8 + Wis plus two upcast d8s, 6 to 27, so some heal goes above the 1st-level most (11).
    /// </summary>
    [Fact]
    public void Heal_FromAThirdLevelSlot_HealsWithTheUpcastDice()
    {
        const string medic = """
            { "name": "Medic", "edition": "2024", "level": 5, "abilities": {"wis": 16},
              "attacks": [{ "name": "Poke", "damage": "1", "damage_type": "piercing", "to_hit": {"total": -10}, "properties": ["ranged"] }],
              "modifiers": [{ "kind": "heal", "name": "Cure Wounds", "dice": "1d8", "amount": "wis", "action_cost": "action", "resource": {"uses": 2, "per": "long_rest"} }] }
            """;
        var heal = new PlanSpell { Label = "Cure Wounds", Use = SpellUse.Heal, BaseLevel = 1, Modifier = "Cure Wounds", Damage = [new SpellDamage("1d8", "healing")] };
        var most = 0;
        for (ulong seed = 1; seed <= 40; seed++)
        {
            var (fight, log) = Begin([SimKit.Pc(medic, 40, 12, name: "Medic"), SimKit.Pc(SimKit.Fighter2024, 60, 18, name: "Fighter")],
                [SimKit.Monster(TestStatBlocks.Sandbag())], Traits(TraitKit.SlotPools((3, 1)), [heal], "wis", reserve: true), seed);
            var fighter = fight.Named("Fighter");
            fight.ApplyDamage(null, fighter, Scripted.Damage(60), false, false, false, false, false);
            Assert.True(fighter.Down);
            var medicCreature = fight.Named("Medic");
            fight.TakeTurn(medicCreature);

            Assert.Contains("Cure Wounds (Action) (3rd-level slot)", log.Finish(""));
            Assert.Equal(1, Used(medicCreature, "slot:3"));
            Assert.InRange(fighter.Hp, 6, 27);
            most = Math.Max(most, fighter.Hp);
        }

        Assert.True(most > 11, $"no heal above 1d8 + 3's 11 in 40 fights (most {most})");
    }

    /// <summary>
    /// The reserve (S1.7, S2-D2): with KeepsReserve a damage spell never spends the last slot of the lowest level that still
    /// has slots, so a lone 1st-level slot stays for Shield; without it, Magic Missile spends it.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Reserve_KeepsTheLastLowestSlot_FromDamageSpells(bool reserve)
    {
        var (fight, log) = Begin([MageMember()], [SimKit.Monster(TestStatBlocks.Sandbag(ac: 10))], Traits(TraitKit.SlotPools((1, 1)), [MagicMissile, Shield], reserve: reserve));
        var mage = fight.Named("Mage");
        var state = mage.Pc!;
        Assert.Equal(reserve, fight.BestPlanActionValue(mage, state, state.Turn, allowSlot: true) == 0);
        fight.TakeTurn(mage);

        Assert.Equal(!reserve, log.Finish("").Contains("casts Magic Missile"));
        Assert.Equal(reserve ? 0 : 1, Used(mage, "slot:1"));
    }

    /// <summary>The reserve guards only the lowest level that still has slots: with one 1st and two 3rd, Fireball spends a 3rd, and Shield may still spend the 1st.</summary>
    [Fact]
    public void Reserve_GuardsOnlyTheLowestLevelWithSlots_ShieldMaySpendIt()
    {
        var (fight, _) = Begin([MageMember()], [SimKit.Monster(TestStatBlocks.Sandbag(ac: 10))], Traits(TraitKit.SlotPools((1, 1), (3, 2)), [Fireball, Shield], reserve: true));
        var mage = fight.Named("Mage");

        Assert.False(fight.TrySpendSlot(mage, 1, 1, SlotChoice.Lowest, SpellUse.Damage, out _));
        Assert.False(fight.TrySpendSlot(mage, 1, 1, SlotChoice.Lowest, SpellUse.Setup, out _));
        Assert.True(fight.TrySpendSlot(mage, 1, 9, SlotChoice.Lowest, SpellUse.Rider, out var level));
        Assert.Equal(3, level);
        Assert.True(fight.TrySpendSlot(mage, 1, 1, SlotChoice.Lowest, SpellUse.Shield, out var shield));
        Assert.Equal(1, shield);

        // Now the 3rd is the lowest level with slots, and its last slot is the one kept.
        Assert.False(fight.TrySpendSlot(mage, 3, 3, SlotChoice.Lowest, SpellUse.Damage, out _));
        Assert.True(fight.TrySpendSlot(mage, 3, 3, SlotChoice.Lowest, SpellUse.Heal, out _));
    }

    // ------------------------------------------------------------------------------------------------------------------
    // S1.5 Funded riders: Divine Smite.
    // ------------------------------------------------------------------------------------------------------------------

    // A 2014 paladin whose blade always hits (bar a natural 1) for a flat 2, so the smite's slot choice reads only the smite.
    private const string Paladin = """
        { "name": "Paladin", "edition": "2014", "level": 9, "abilities": {"str": 10, "cha": 16},
          "attacks": [{ "name": "Blade", "damage": "2", "damage_type": "slashing", "to_hit": {"total": 30}, "properties": ["melee"] }],
          "modifiers": [{ "kind": "extra_damage", "name": "Divine Smite", "dice": "2d8", "type": "radiant", "policy": "any_hit", "resource": {"uses": 5, "per": "long_rest"} }] }
        """;

    // 2014 "divine-smite" (Features): 2d8 radiant with a 1st-level slot, "plus 1d8 for each spell level higher than 1st, to a
    // maximum of 5d8"; a feature that spends a slot, not a spell.
    private static readonly PlanSpell Smite = new()
    {
        Label = "Divine Smite", Use = SpellUse.Rider, BaseLevel = 1, CastingTime = CastTime.None, IsSpell = false, Modifier = "Divine Smite",
        Damage = [new SpellDamage("2d8", "radiant", "1d8")], UpcastCap = 4,
    };

    private static (Fight Fight, CombatLog Log, Creature Paladin) Smiting(int hp, IReadOnlyList<SlotPool> pools, ulong seed)
    {
        var (fight, log) = Begin([SimKit.Pc(Paladin, 60, 18, name: "Paladin")], [SimKit.Monster(TestStatBlocks.Sandbag(hp: hp, ac: 10))], Traits(pools, [Smite], "cha"), seed);
        var paladin = fight.Named("Paladin");
        fight.TakeTurn(paladin);
        return (fight, log, paladin);
    }

    /// <summary>
    /// Without the cap in reach (a 5,000-HP target) the smite spends the highest slot up to UpcastCap: a 4th-level slot
    /// (5d8, the 2014 maximum), never the 5th while a 4th or lower is left; with only a 5th left, it spends that. The
    /// upcast steps stop at the cap.
    /// </summary>
    [Fact]
    public void Smite_NoCapInReach_HighestUpToTheCap_ThenAbove()
    {
        var all = TraitKit.SlotPools((1, 1), (2, 1), (3, 1), (4, 1), (5, 1));
        var smitten = 0;
        for (ulong seed = 1; seed <= 5; seed++)
        {
            var (_, log, paladin) = Smiting(5000, all, seed);
            if (!log.Finish("").Contains("+ Divine Smite"))
            {
                continue; // a natural 1
            }

            smitten++;
            Assert.Contains("+ Divine Smite (4th-level slot)", log.Finish(""));
            Assert.Equal(1, Used(paladin, "slot:4"));
            Assert.Equal(0, Used(paladin, "slot:5"));
        }

        Assert.True(smitten > 0);
        var (_, onlyFifth, fifth) = Smiting(5000, TraitKit.SlotPools((5, 1)), 2);
        Assert.Contains("+ Divine Smite (5th-level slot)", onlyFifth.Finish(""));
        Assert.Equal(1, Used(fifth, "slot:5"));
        Assert.Equal(3, CombatantCompiler.UpcastSteps(Smite, 5));
        Assert.Equal(3, CombatantCompiler.UpcastSteps(Smite, 4));
        Assert.Equal(1, CombatantCompiler.UpcastSteps(Smite, 2));
    }

    /// <summary>
    /// With the cap (S1.5): the lowest level whose mean smite, added to the hit's damage, reaches the target's HP. A 15-HP
    /// target hit for 2 needs 13: 2d8 (9) falls short and 3d8 (13.5) reaches, so a 2nd-level slot; on a critical hit the
    /// doubled 2d8 (18) already reaches, so a 1st.
    /// </summary>
    [Fact]
    public void Smite_WithTheCap_TheLowestSlotThatReaches()
    {
        var all = TraitKit.SlotPools((1, 1), (2, 1), (3, 1), (4, 1), (5, 1));
        var normal = 0;
        for (ulong seed = 1; seed <= 60; seed++)
        {
            var (_, log, paladin) = Smiting(15, all, seed);
            var text = log.Finish("");
            if (!text.Contains("+ Divine Smite"))
            {
                continue;
            }

            var crit = text.Contains("critical hit");
            Assert.Contains($"+ Divine Smite ({(crit ? "1st" : "2nd")}-level slot)", text);
            Assert.Equal(1, Used(paladin, crit ? "slot:1" : "slot:2"));
            normal += crit ? 0 : 1;
        }

        Assert.True(normal > 0);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // S1.6 Shield.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Shield follows the monster rule (S1.6): reaction free, not incapacitated or surprised, +5 turns the hit into a miss, a
    /// slot left. It spends the lowest slot, even the reserve's, and keeps AC 5 higher until the caster's next turn.
    /// </summary>
    [Fact]
    public void Shield_TurnsAHitIntoAMiss_UnderTheMonsterRule()
    {
        var (fight, _) = Begin([MageMember()], [SimKit.Monster(TestStatBlocks.Sandbag())], Traits(TraitKit.SlotPools((1, 1), (2, 1)), [Shield], reserve: true));
        var mage = fight.Named("Mage");

        Assert.False(fight.Parried(mage, true, 17, 12)); // +5 would not turn it
        Assert.True(fight.Parried(mage, true, 14, 12));
        Assert.Equal(5, mage.ShieldAc);
        Assert.False(mage.ReactionAvailable);
        Assert.Equal(1, Used(mage, "slot:1"));
        Assert.False(fight.Parried(mage, true, 14, 17)); // one reaction a round

        fight.StartOfTurn(mage);
        Assert.Equal(0, mage.ShieldAc);
        mage.Surprised = true;
        Assert.False(fight.Parried(mage, false, 12, 12));
        mage.Surprised = false;
        mage.Down = true; // at 0 HP: incapacitated
        Assert.False(fight.Parried(mage, false, 12, 12));
        mage.Down = false;
        Assert.True(fight.Parried(mage, false, 12, 12)); // the last slot: Shield may spend the reserve
        Assert.Equal(1, Used(mage, "slot:2"));

        fight.StartOfTurn(mage);
        Assert.False(fight.Parried(mage, false, 12, 12)); // no slot left
    }

    /// <summary>A critical hit is never shielded: against a creature that hits only on a natural 20, the mage never casts Shield.</summary>
    [Fact]
    public void Shield_NotUsedOnACriticalHit()
    {
        var crits = 0;
        for (ulong seed = 1; seed <= 200; seed++)
        {
            var (fight, log) = Begin([MageMember()], [SimKit.Monster(TestStatBlocks.Sandbag())], Traits(TraitKit.SlotPools((1, 2)), [Shield]), seed);
            var mage = fight.Named("Mage");
            fight.TakeTurn(fight.Named("Sandbag"));
            var text = log.Finish("");
            crits += text.Contains("critical hit") ? 1 : 0;
            Assert.DoesNotContain("uses Shield", text);
            Assert.Equal(0, mage.PoolUsed.Sum());
        }

        Assert.True(crits > 0);
    }

    /// <summary>After Shield, the creature's later attacks that round meet AC 5 higher (17, not 12): it lasts until the mage's next turn.</summary>
    [Fact]
    public void Shield_LaterAttacksThatRoundMeetTheHigherAc()
    {
        var brute = TestStatBlocks.Create("Brute", 12, 50, "6d10", (16, 10, 14, 6, 10, 6), [TestStatBlocks.Attack("Claw", 6, "1d6", "slashing")],
            multiattacks: [TestStatBlocks.Multiattack(("Claw", 2))]);
        var seen = 0;
        for (ulong seed = 1; seed <= 200 && seen < 3; seed++)
        {
            var (fight, log) = Begin([MageMember()], [SimKit.Monster(brute)], Traits(TraitKit.SlotPools((1, 2)), [Shield]), seed);
            fight.TakeTurn(fight.Named("Brute"));
            var lines = log.Finish("").Split('\n');
            var shield = Array.FindIndex(lines, l => l.Contains("Mage uses Shield (+5 AC until the start of its next turn): the attack misses"));
            if (shield < 0 || shield + 2 >= lines.Length || !lines[shield + 2].Contains("Claw vs Mage"))
            {
                continue;
            }

            seen++;
            Assert.Contains("vs AC 12 → miss", lines[shield + 1]);
            Assert.Contains("vs AC 17", lines[shield + 2]);
        }

        Assert.True(seen > 0);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // S1.9 BestPlanActionValue.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// BestPlanActionValue (S1.9), FORM's entry rule's input: 0 with no plan; against a single enemy, the value of the plan
    /// option the Action then casts (Fireball at 4th, 9d6, Dex save at DC 16 against +0: 0.75 × 31.5 + 0.25 × 15.75);
    /// with allowSlot false only an arcanum counts (none: 0; one: its value); with only the reserve's last slot, 0.
    /// </summary>
    [Fact]
    public void BestPlanActionValue_MatchesTheCastOption_AndHonoursSlotsAndReserve()
    {
        var bag = SimKit.Monster(TestStatBlocks.Sandbag(ac: 10));
        var (noPlan, _) = Begin([MageMember()], [bag], new ArchetypeTraits { Slots = new SlotPlan { Pools = TraitKit.SlotPools((1, 1)), Spells = [], CastingAbility = "int" } });
        var lone = noPlan.Named("Mage");
        Assert.Equal(0, noPlan.BestPlanActionValue(lone, lone.Pc!, lone.Pc!.Turn, allowSlot: true));

        var (fight, log) = Begin([MageMember()], [bag], Traits(TraitKit.SlotPools((3, 1), (4, 1)), [Fireball]));
        var mage = fight.Named("Mage");
        var expected = (0.75 * 31.5) + (0.25 * 15.75);
        Assert.Equal(expected, fight.BestPlanActionValue(mage, mage.Pc!, mage.Pc!.Turn, allowSlot: true), 9);
        Assert.Equal(0, fight.BestPlanActionValue(mage, mage.Pc!, mage.Pc!.Turn, allowSlot: false));
        fight.TakeTurn(mage);
        Assert.Contains("casts Fireball (4th-level slot", log.Finish(""));

        // An arcanum cast expends no slot: it counts with allowSlot false. 2024 "finger-of-death": 7d8 + 30 necrotic, Con half.
        var finger = new PlanSpell
        {
            Label = "Finger of Death", Use = SpellUse.Damage, BaseLevel = 7, MaxLevel = 7, Pool = "arcanum:7", Damage = [new SpellDamage("7d8+30", "necrotic")],
            SaveAbility = "con",
        };
        var pools = new List<SlotPool> { new("slot:5", 5, 2, true), new("arcanum:7", 7, 1, false) };
        var (warlock, warlockLog) = Begin([MageMember()], [bag], Traits(pools, [finger]));
        var caster = warlock.Named("Mage");
        Assert.Equal((0.75 * 61.5) + (0.25 * 30.75), warlock.BestPlanActionValue(caster, caster.Pc!, caster.Pc!.Turn, allowSlot: false), 9);
        warlock.TakeTurn(caster);
        Assert.Contains("casts Finger of Death (Mystic Arcanum, DC 16 con)", warlockLog.Finish(""));
        Assert.Equal(0, Used(caster, "slot:5"));
        Assert.Equal(1, Used(caster, "arcanum:7"));

        var (kept, _) = Begin([MageMember()], [bag], Traits(TraitKit.SlotPools((3, 1)), [Fireball, Shield], reserve: true));
        var keeper = kept.Named("Mage");
        Assert.Equal(0, kept.BestPlanActionValue(keeper, keeper.Pc!, keeper.Pc!.Turn, allowSlot: true));
    }

    /// <summary>
    /// Neutrality: a build whose DSL save effect is named "Fireball" (as a plan spell and a mark are) runs exactly as before,
    /// with the same report die for die, even when another entry's plan names a "Fireball" mark: builds get no traits, and a
    /// mark binds only within its own entry's template.
    /// </summary>
    [Fact]
    public void BuildWithADslFireball_BehavesAsToday()
    {
        const string blaster = """
            { "name": "Blaster", "edition": "2014", "level": 5, "abilities": {"int": 18},
              "attacks": [{ "name": "Fire Bolt", "to_hit": {"ability": "int"}, "damage": "1d10", "damage_type": "fire", "ability_to_damage": false, "properties": ["ranged", "spell"], "cantrip": "dice" }],
              "modifiers": [{ "kind": "save_effect", "name": "Fireball", "ability": "dex", "dc": 15, "dice": "8d6", "type": "fire", "shape": "sphere", "size": 20,
                              "resource": {"uses": 2, "per": "long_rest"} }] }
            """;
        IReadOnlyList<SimulationCombatant> party = [SimKit.Pc(blaster, hp: 32, ac: 12, name: "Blaster", count: 2)];
        IReadOnlyList<SimulationCombatant> enemies = [SimKit.Monster(TestStatBlocks.Goblin, count: 6)];
        var mark = new PlanSpell { Label = "Fireball", Use = SpellUse.Damage, BaseLevel = 3, Modifier = "Fireball", Damage = [new SpellDamage("8d6", "fire", "1d6")] };
        var traits = Traits(TraitKit.SlotPools((3, 2)), [mark, Fireball]);

        var plain = Simulator.Run(SimKit.Spec(party, enemies, iterations: 1_000, replay: 2), 5);
        var seamed = Simulator.Run(TraitKit.Spec(party, enemies, TraitKit.ForNamed("Mage", traits), iterations: 1_000, replay: 2), 5);

        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(plain), System.Text.Json.JsonSerializer.Serialize(seamed));
        Assert.Contains("casts Fireball (DC 15 dex)", plain.ReplayLog);
    }

    /// <summary>No choice draws a die: valuing every option and asking BestPlanActionValue leave the next draw where it was.</summary>
    [Fact]
    public void Choices_DrawNoDie()
    {
        var (fight, _) = Begin([MageMember()], [SimKit.Monster(TestStatBlocks.Goblin, count: 3)],
            Traits(TraitKit.SlotPools((1, 2), (2, 2), (3, 1)), [Fireball, BurningHands, Shatter, MagicMissile, Shield], reserve: true));
        var mage = fight.Named("Mage");
        var before = fight.PeekNextDraw();
        _ = fight.BestPlanActionValue(mage, mage.Pc!, mage.Pc!.Turn, allowSlot: true);
        _ = fight.BestPlanActionValue(mage, mage.Pc!, mage.Pc!.Turn, allowSlot: false);
        _ = fight.SlotsLeft(mage, 3) + fight.LowestSlotLeft(mage);
        Assert.Equal(before, fight.PeekNextDraw());
    }
}
