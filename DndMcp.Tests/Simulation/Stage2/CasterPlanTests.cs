using System.Globalization;
using System.Text.Json;
using DndMcp.Domain.Characters;
using DndMcp.Domain.Features;
using DndMcp.Domain.Simulation;
using DndMcp.Domain.Simulation.Archetypes;
using DndMcp.Tests.Simulation.Archetypes;
using DndMcp.Tests.Srd.Combatants;
using Xunit;

namespace DndMcp.Tests.Simulation.Stage2;

/// <summary>
/// Stage 2 lane WIRE (contract X1-X5): the casters' slot plans, on. <see cref="SlotPlans.For"/> gives every caster
/// archetype its class's slot pools and its spells (the spell table plus the marks that bind the definition's own
/// modifiers to the pools), so the fights spend a full day's slots. Why it matters: a pool that is not the class table's,
/// a mark that binds nothing, or a levelled spell cast with no mark would let a caster cast for free or not at all, and
/// the per-turn spell rule (2.5) would miss a cast.
/// </summary>
public sealed class CasterPlanTests
{
    private static readonly string[] Casters = ["wizard", "sorcerer", "cleric", "druid", "bard", "warlock", "paladin", "ranger"];

    public static IEnumerable<object[]> CasterEditions() =>
        from name in Casters from edition in ArchetypeTestKit.Editions select new object[] { name, edition };

    // ------------------------------------------------------------------------------------------------------------------
    // X1: pools, marks, casting times, the reserve.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>The pools are the class's spell slot table row (5e-SRD-Levels.json), a warlock's Pact Magic as "slot:N".</summary>
    [Theory]
    [MemberData(nameof(CasterEditions))]
    public void Pools_AreTheClassSlotTable_AtEveryLevel(string name, string edition)
    {
        var kind = ClassTable.Find(name)!.CasterKind;
        for (var level = 1; level <= 20; level++)
        {
            if (SlotPlans.For(name, level, edition) is not { } plan)
            {
                continue;
            }

            var row = SpellSlotTables.For(kind, level, edition);
            var expected = Enumerable.Range(1, 9).Where(l => row.At(l) > 0).ToDictionary(l => $"slot:{l}", l => row.At(l));
            if (row.Pact is { } pact)
            {
                expected[$"slot:{pact.Level}"] = pact.Count;
            }

            var slots = plan.Pools.Where(p => p.ExpendsSlot).ToList();
            Assert.Equal(expected, slots.ToDictionary(p => p.Name, p => p.Size));
            Assert.All(slots, p => Assert.Equal($"slot:{p.Level}", p.Name));
        }
    }

    /// <summary>A plan exists for every caster from its first slot spell: full casters and the warlock from 1, the paladin from 2.</summary>
    [Theory]
    [InlineData("wizard", 1)]
    [InlineData("cleric", 1)]
    [InlineData("warlock", 1)]
    [InlineData("paladin", 2)]
    public void Plan_FromTheFirstSlotSpell(string name, int first)
    {
        foreach (var edition in ArchetypeTestKit.Editions)
        {
            Assert.NotNull(SlotPlans.For(name, first, edition));
            if (first > 1)
            {
                Assert.Null(SlotPlans.For(name, first - 1, edition));
            }
        }

        Assert.Null(SlotPlans.For("fighter", 20, "2024"));
    }

    private static IEnumerable<string> ModifierNames(ResolvedBuild build) =>
        build.SaveEffects.Select(s => s.Source.Name).Concat(build.SetupCosts.Select(s => s.Source.Name)).Concat(build.Heals.Select(h => h.Source.Name))
            .Concat(build.Riders.Select(r => r.Source.Name)).Concat(build.Attacks.Select(a => a.Name)).OfType<string>();

    /// <summary>Every mark binds a modifier or attack the definition has at that level (CombatantCompiler binds by name).</summary>
    [Theory]
    [MemberData(nameof(CasterEditions))]
    public void Marks_EachResolvesToTheDefinitionsModifierOrAttack(string name, string edition)
    {
        for (var level = 1; level <= 20; level++)
        {
            var plan = SlotPlans.For(name, level, edition);
            var marks = plan?.Spells.Where(s => s.Modifier is not null).ToList() ?? [];
            if (marks.Count == 0)
            {
                continue;
            }

            var names = ModifierNames(ArchetypeTestKit.Resolve(name, edition, level)).ToHashSet(StringComparer.Ordinal);
            Assert.All(marks, m => Assert.True(names.Contains(m.Modifier!), $"{name} {edition} {level}: mark {m.Modifier} binds nothing"));
        }
    }

    private static readonly Dictionary<string, HashSet<string>> LevelledSpells = [];

    /// <summary>The SRD's levelled spell names (5e-SRD-Spells.json, level ≥ 1), plus Divine Smite and Hex, which the 2014 SRD leaves out.</summary>
    private static HashSet<string> Levelled(string edition)
    {
        lock (LevelledSpells)
        {
            if (!LevelledSpells.TryGetValue(edition, out var set))
            {
                var path = Path.Combine(CorrectedSrd.DefaultContentRoot, "5e-database", "v7.0.0", edition, "5e-SRD-Spells.json");
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                set = doc.RootElement.EnumerateArray().Where(s => s.GetProperty("level").GetInt32() >= 1)
                    .Select(s => s.GetProperty("name").GetString()!.Replace('’', '\'')).ToHashSet(StringComparer.OrdinalIgnoreCase);
                set.UnionWith(["Divine Smite", "Hex", "Hunter's Mark"]);
                LevelledSpells[edition] = set;
            }

            return set;
        }
    }

    /// <summary>
    /// SL3: every levelled spell the archetype can cast (its definition's save effects, setups, heals, riders and attacks
    /// named as a levelled SRD spell) has a plan mark, so the pools and the per-turn spell rule see every cast.
    /// </summary>
    [Theory]
    [MemberData(nameof(CasterEditions))]
    public void NoUnmarkedLevelledSpell(string name, string edition)
    {
        var levelled = Levelled(edition);
        for (var level = 1; level <= 20; level++)
        {
            var spells = ModifierNames(ArchetypeTestKit.Resolve(name, edition, level)).Where(levelled.Contains).Distinct(StringComparer.Ordinal).ToList();
            var marked = SlotPlans.For(name, level, edition)?.Spells.Select(s => s.Modifier).OfType<string>().ToHashSet(StringComparer.Ordinal) ?? [];
            Assert.All(spells, s => Assert.True(marked.Contains(s), $"{name} {edition} {level}: {s} is cast with no mark"));
        }
    }

    /// <summary>
    /// SL2: each mark's casting time is the spell's own (5e-SRD-Spells.json casting_time): Healing Word, Spiritual Weapon,
    /// Hex and Hunter's Mark a Bonus Action in both editions; the 2024 Divine Smite a Bonus Action, the 2014 one a feature
    /// (no casting time, not a spell). The 2024 Spiritual Weapon is a Concentration spell ("up to 1 minute"), the 2014 one
    /// is not (lane ALLY's Bless exclusion reads the flag).
    /// </summary>
    [Fact]
    public void Marks_CastingTimesAndConcentration_AreTheSpellsOwn()
    {
        foreach (var edition in ArchetypeTestKit.Editions)
        {
            PlanSpell Mark(string name, int level, string modifier) => SlotPlans.For(name, level, edition)!.Spells.Single(s => s.Modifier == modifier);

            Assert.Equal(CastTime.BonusAction, Mark("cleric", 1, "Healing Word").CastingTime);
            Assert.Equal(CastTime.BonusAction, Mark("bard", 1, "Healing Word").CastingTime);
            Assert.Equal(CastTime.BonusAction, Mark("cleric", 3, "Spiritual Weapon").CastingTime);
            Assert.Equal(CastTime.BonusAction, Mark("warlock", 1, "Hex").CastingTime);
            Assert.Equal(CastTime.BonusAction, Mark("ranger", 2, "Hunter's Mark").CastingTime);
            Assert.Equal(CastTime.Action, Mark("cleric", 5, "Spirit Guardians").CastingTime);
            Assert.Equal(CastTime.Action, Mark("druid", 5, "Call Lightning").CastingTime);
            Assert.Equal(edition == "2024", Mark("cleric", 3, "Spiritual Weapon").Concentration);
            Assert.True(Mark("warlock", 1, "Hex").Concentration && Mark("cleric", 5, "Spirit Guardians").Concentration);
        }

        var smite2014 = SlotPlans.For("paladin", 17, "2014")!.Spells.Single(s => s.Modifier == "Divine Smite");
        var smite2024 = SlotPlans.For("paladin", 17, "2024")!.Spells.Single(s => s.Modifier == "Divine Smite");
        Assert.Equal((CastTime.None, false, 4, 0), (smite2014.CastingTime, smite2014.IsSpell, smite2014.UpcastCap, smite2014.FreeUses));
        Assert.Equal((CastTime.BonusAction, true, 1), (smite2024.CastingTime, smite2024.IsSpell, smite2024.FreeUses));
        Assert.Equal(6, SlotPlans.For("ranger", 17, "2024")!.Spells.Single(s => s.Modifier == "Hunter's Mark").FreeUses);
        Assert.Equal(0, SlotPlans.For("ranger", 17, "2014")!.Spells.Single(s => s.Modifier == "Hunter's Mark").FreeUses);
    }

    /// <summary>The reserve (one lowest slot kept) is on exactly for a plan with Shield or a heal; the casting ability is the class's.</summary>
    [Theory]
    [MemberData(nameof(CasterEditions))]
    public void Reserve_WithShieldOrAHeal_AndTheClassCastingAbility(string name, string edition)
    {
        var ability = name switch { "wizard" => "int", "cleric" or "druid" or "ranger" => "wis", _ => "cha" };
        for (var level = 1; level <= 20; level++)
        {
            if (SlotPlans.For(name, level, edition) is { } plan)
            {
                Assert.Equal(plan.Spells.Any(s => s.Use is SpellUse.Shield or SpellUse.Heal), plan.KeepsReserve);
                Assert.Equal(ability, plan.CastingAbility);
            }
        }

        Assert.True(SlotPlans.For("wizard", 5, edition)!.KeepsReserve);
        Assert.True(SlotPlans.For("cleric", 5, edition)!.KeepsReserve);
        Assert.False(SlotPlans.For("warlock", 5, edition)!.KeepsReserve);
        Assert.False(SlotPlans.For("paladin", 5, edition)!.KeepsReserve);
    }

    /// <summary>Mystic Arcanum: one use a day of each level from 11/13/15/17, a pool only for a level the plan casts from, never a slot.</summary>
    [Fact]
    public void Arcanum_PoolsOnlyWithSpells_OneUse_NotASlot()
    {
        foreach (var edition in ArchetypeTestKit.Editions)
        {
            for (var level = 1; level <= 20; level++)
            {
                var plan = SlotPlans.For("warlock", level, edition)!;
                var arcanum = plan.Pools.Where(p => p.Name.StartsWith("arcanum:", StringComparison.Ordinal)).ToList();
                Assert.Equal(plan.Spells.Select(s => s.Pool).OfType<string>().Distinct().Order(StringComparer.Ordinal), arcanum.Select(p => p.Name));
                Assert.All(arcanum, p => Assert.Equal((1, false), (p.Size, p.ExpendsSlot)));
                Assert.All(arcanum, p => Assert.Equal($"arcanum:{p.Level}", p.Name));
                if (level < 11)
                {
                    Assert.Empty(arcanum);
                }
            }

            Assert.Contains(SlotPlans.For("warlock", 11, edition)!.Pools, p => p.Name == "arcanum:6");
        }

        Assert.All(Casters.Where(c => c != "warlock"), c => Assert.DoesNotContain(SlotPlans.For(c, 20, "2024")!.Pools, p => !p.ExpendsSlot));
    }

    // ------------------------------------------------------------------------------------------------------------------
    // SL2 in a fight: the 2014 one-spell rule with a Bonus Action spell.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// 2014 "casting-time" (a Bonus Action spell leaves the Action only a cantrip): a 2014 level 5 cleric never casts
    /// Spiritual Weapon on a turn it cast a levelled Action spell (Spirit Guardians, a slot spell), or the reverse. Every
    /// cleric turn of 200 fights against two Ogres.
    /// </summary>
    [Fact]
    public void Cleric2014_SpiritualWeaponAndALevelledActionSpell_NeverOnOneTurn()
    {
        var ogres = SimKit.Monster(CorrectedSrd.Shipped.StatBlock("2014", "ogre"), count: 2);
        var turns = 0;
        var weapon = 0;
        var action = 0;
        for (ulong seed = 1; seed <= 200; seed++)
        {
            var fight = new Fight(SimulationPreparation.Prepare(SimKit.Spec([Archetype("cleric", 5, "2014")], [ogres])).Setup);
            var log = new CombatLog(1_000_000);
            fight.Begin(seed, log);
            var cleric = fight.Named("Cleric");
            for (var round = 0; round < 4 && cleric.Hp > 0; round++)
            {
                var before = log.Finish(string.Empty).Length;
                fight.TakeTurn(cleric);
                var turn = log.Finish(string.Empty)[before..];
                var lines = turn.Split('\n');
                var castsWeapon = lines.Any(l => l.Contains("Spiritual Weapon", StringComparison.Ordinal) && l.Contains("-level slot", StringComparison.Ordinal));
                var castsAction = lines.Any(l => (l.Contains("sets up Spirit Guardians (Action)", StringComparison.Ordinal) ||
                    (l.TrimStart().StartsWith("casts ", StringComparison.Ordinal) && l.Contains("-level slot", StringComparison.Ordinal))) &&
                    !l.Contains("Spiritual Weapon", StringComparison.Ordinal) && !l.Contains("Healing Word", StringComparison.Ordinal));
                Assert.False(castsWeapon && castsAction, turn);
                turns++;
                weapon += castsWeapon ? 1 : 0;
                action += castsAction ? 1 : 0;
            }
        }

        // Both happen, on different turns.
        Assert.True(weapon > 0 && action > 0, $"{turns} turns: {weapon} Spiritual Weapon casts, {action} levelled Action casts");
    }

    /// <summary>
    /// ALLY check AL3: under the 2024 one-slot-per-turn rule the Action's slot spell and Spiritual Weapon's first cast
    /// compete for the turn's one slot, and the turn must get one of them. A 2024 level 3 or 4 cleric that could still cast
    /// Spiritual Weapon (a 2nd-level or higher slot left, the weapon not yet cast this fight) never ends a turn having
    /// spent no slot: when the value test gives the Action a cantrip, the Bonus Action casts the weapon. Every cleric turn
    /// of 200 fights against two Ogres.
    /// </summary>
    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void Cleric2024_ATurnThatCouldCastSpiritualWeapon_SpendsItsSlot_OnTheActionOrTheWeapon(int level)
    {
        var ogres = SimKit.Monster(CorrectedSrd.Shipped.StatBlock("2024", "ogre"), count: 2);
        int turns = 0, weapon = 0, action = 0;
        for (ulong seed = 1; seed <= 200; seed++)
        {
            var fight = new Fight(SimulationPreparation.Prepare(SimKit.Spec([Archetype("cleric", level)], [ogres])).Setup);
            var log = new CombatLog(1_000_000);
            fight.Begin(seed, log);
            var cleric = fight.Named("Cleric");
            for (var round = 0; round < 4 && cleric.Hp > 0 && fight.Creatures.Any(c => c.Side != cleric.Side && c.Hp > 0); round++)
            {
                var slots = Enumerable.Range(1, 9).Sum(l => fight.SlotsLeft(cleric, l));
                var weaponCastable = Enumerable.Range(2, 8).Sum(l => fight.SlotsLeft(cleric, l)) > 0 &&
                                     !log.Finish(string.Empty).Contains("casts Spiritual Weapon", StringComparison.Ordinal);
                var before = log.Finish(string.Empty).Length;
                fight.TakeTurn(cleric);
                var turn = log.Finish(string.Empty)[before..];
                if (!weaponCastable)
                {
                    continue;
                }

                turns++;
                var spent = Enumerable.Range(1, 9).Sum(l => fight.SlotsLeft(cleric, l)) < slots;
                Assert.True(spent, $"seed {seed}: Spiritual Weapon castable and no slot spent\n{turn}");
                if (turn.Contains("casts Spiritual Weapon", StringComparison.Ordinal))
                {
                    weapon++;
                }
                else
                {
                    action++;
                }
            }
        }

        Assert.True(turns > 200, $"{turns} turns");
        Assert.True(action > 0, $"{turns} turns: {weapon} Spiritual Weapon casts, {action} slot spells with the Action");
    }

    private static SimulationCombatant Archetype(string name, int level, string edition = "2024", Dictionary<string, int>? usesLeft = null) =>
        new(new CombatantSpec { Archetype = name, Level = level, Edition = edition, UsesLeft = usesLeft });

    // ------------------------------------------------------------------------------------------------------------------
    // X5: resume paths.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>The start line says the slots left by pool, and a warlock's arcanum key is a pool too.</summary>
    [Fact]
    public void StartLine_SaysTheSlotsLeftByPool()
    {
        var report = Simulator.Run(SimKit.Spec([Archetype("warlock", 11, usesLeft: new() { ["slot:5"] = 1, ["arcanum:6"] = 0 })],
            [SimKit.Monster(TestStatBlocks.Ogre)], iterations: 50), 2);
        Assert.Contains("Warlock with uses left arcanum:6 0, slot:5 1.", report.Start, StringComparison.Ordinal);
    }

    /// <summary>FreshUses gives a pool's size by its name: what the tracker caps a sheet's slots left at.</summary>
    [Fact]
    public void FreshUses_ASlotPoolsSize()
    {
        var match = SimulationStartNames.Match(Archetype("wizard", 7), ["slot:1", "slot:4", "slot:5", "Fireball"]);
        Assert.Equal(new Dictionary<string, int> { ["slot:1"] = 4, ["slot:4"] = 1 }, match.FreshUses.OrderBy(p => p.Key).ToDictionary());
        Assert.Equal(["slot:5", "Fireball"], match.Unmatched);
    }

    /// <summary>
    /// A resumed fight with no 3rd-level slot left never casts at 3rd: a level 5 wizard (no 4th or 5th) spends its 1st and
    /// 2nd and never its 3rd, over 400 fights; with the slot, it does.
    /// </summary>
    [Fact]
    public void Resumed_NoThirdLevelSlot_NeverCastsAtThird()
    {
        SimulationReport RunWith(Dictionary<string, int>? uses) =>
            Simulator.Run(SimKit.Spec([Archetype("wizard", 5, usesLeft: uses)], [SimKit.Monster(TestStatBlocks.Ogre, count: 2)], iterations: 400, replay: 3), 9);
        static double Used(SimulationReport r, int level) => r.Combatants[0].Resources.Single(x => x.Name == $"spell slots (slot:{level})").MeanUsed;

        var none = RunWith(new() { ["slot:3"] = 0 });
        var full = RunWith(null);

        Assert.Equal(0, Used(none, 3));
        Assert.DoesNotContain("3rd-level slot", none.ReplayLog, StringComparison.Ordinal);
        Assert.True(Used(none, 1) + Used(none, 2) > 0);
        Assert.True(Used(full, 3) > 0);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // X4: a fire-immune enemy (D04).
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// D04: against a fire-immune enemy the wizard's plan picks a spell that hurts it (never Fire Bolt or Fireball), and
    /// since its slot spells count as options there is no "cannot hurt" or "only Acid Splash" line.
    /// </summary>
    [Theory]
    [InlineData("2024", 5)]
    [InlineData("2014", 5)]
    [InlineData("2024", 9)]
    public void FireImmuneEnemy_TheWizardPicksANonFireOption_AndGetsNoCaveat(string edition, int level)
    {
        var hound = SimKit.Monster(CorrectedSrd.Shipped.StatBlock(edition, "hell-hound"));
        Assert.Contains(CorrectedSrd.Shipped.StatBlock(edition, "hell-hound").Immunities, i => i.DamageType == "fire");
        var fight = new Fight(SimulationPreparation.Prepare(SimKit.Spec([Archetype("wizard", level, edition)], [hound])).Setup);
        var log = new CombatLog(1_000_000);
        fight.Begin(3, log);
        fight.TakeTurn(fight.Named("Wizard"));
        var turn = log.Finish(string.Empty);

        Assert.Contains("casts ", turn, StringComparison.Ordinal);
        Assert.DoesNotContain("Fireball", turn, StringComparison.Ordinal);
        Assert.DoesNotContain("Fire Bolt", turn, StringComparison.Ordinal);
        var report = Simulator.Run(SimKit.Spec([Archetype("wizard", level, edition)], [hound], iterations: 200), 3);
        Assert.DoesNotContain(report.Caveats, c => c.Contains("Wizard", StringComparison.Ordinal));
        Assert.True(report.Combatants[0].DamageDealt.Mean > 5, $"{report.Combatants[0].DamageDealt.Mean}");
    }

    // ------------------------------------------------------------------------------------------------------------------
    // W2 with plans on: Wild Shape against the slot plan.
    // ------------------------------------------------------------------------------------------------------------------

    private static (Fight Fight, Creature Druid, CombatLog Log) Druid(int level, string edition, Dictionary<string, int>? usesLeft = null)
    {
        var ogres = SimKit.Monster(CorrectedSrd.Shipped.StatBlock(edition, "ogre"), count: 2);
        var spec = SimKit.Spec([Archetype("druid", level, edition, usesLeft)], [ogres], edition: edition, policies: new PolicySpec { Party = "focus_fire" });
        var fight = new Fight(SimulationPreparation.Prepare(spec).Setup);
        var log = new CombatLog(1_000_000);
        fight.Begin(7, log);
        return (fight, fight.Named("Druid"), log);
    }

    /// <summary>V_form and V_alt at the start of the druid's turn (<see cref="Fight.ShouldEnterForm"/>'s two sides), for the failure message.</summary>
    private static string Values(Fight fight, Creature druid, bool e2014)
    {
        if (fight.EntryInputs(druid, druid.Pc!, druid.Pc!.Turn, druid.Form!.Template) is not { } i)
        {
            return "no enemy up";
        }

        var aThisFromSlot = i.PSlot > i.D;
        var aThis = Math.Max(i.D, i.PSlot);
        var aNext = aThisFromSlot ? Math.Max(i.D, i.PNoSlot) : Math.Max(i.D, i.PSlot);
        var vForm = e2014 ? i.F + i.Buffer : (2 * i.F) + i.Buffer;
        return string.Create(CultureInfo.InvariantCulture,
            $"V_form {vForm:0.00} (F {i.F:0.00}, Buffer {i.Buffer:0.00}), V_alt {aThis + aNext:0.00} (D {i.D:0.00}, P_slot {i.PSlot:0.00}, P_noslot {i.PNoSlot:0.00})");
    }

    /// <summary>W2's worked case: a 2014 level 4 druid enters in round 1 even with its slots (the Ape's hit points pay).</summary>
    [Fact]
    public void WildShape_2014Level4_EntersInRound1()
    {
        var (fight, druid, log) = Druid(4, "2014");
        var values = Values(fight, druid, e2014: true);
        fight.TakeTurn(druid);
        Assert.True(druid.Form!.InForm, $"{values}\n{log.Finish(string.Empty)}");
        Assert.Equal(1, druid.Form.FirstEntryRound);
    }

    /// <summary>
    /// W2 case 2. A 2024 level 4 druid with full slots does not enter in round 1: at the start of its turn V_alt (a
    /// 2nd-level Thunderwave on both Ogres, then next turn's best) beats V_form (two Ape turns and 4 temporary HP, ≈ 21.0
    /// against ≈ 24.1), so it casts; after the cast its Bonus Action weighs next turn with that turn's slots, not with this
    /// turn's one-slot lock (WI1), and stays out. With no slots (uses_left "slot:1": 0, "slot:2": 0, X5's path) it enters
    /// at once and bites with the Action.
    /// </summary>
    [Fact]
    public void WildShape_2024Level4_WithSlotsStaysOut_WithoutThemEntersAtOnce()
    {
        var (fight, druid, log) = Druid(4, "2024");
        var values = Values(fight, druid, e2014: false);
        fight.TakeTurn(druid);
        var text = log.Finish(string.Empty);
        Assert.False(druid.Form!.InForm, $"{values}\n{text}");
        Assert.Contains("casts Thunderwave (2nd-level slot", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Wild Shape (Bonus Action)", text, StringComparison.Ordinal);

        var (empty, spent, spentLog) = Druid(4, "2024", new() { ["slot:1"] = 0, ["slot:2"] = 0 });
        var emptyValues = Values(empty, spent, e2014: false);
        empty.TakeTurn(spent);
        var emptyText = spentLog.Finish(string.Empty);
        Assert.True(spent.Form!.InForm, $"{emptyValues}\n{emptyText}");
        Assert.Equal(1, spent.Form.FirstEntryRound);
        Assert.DoesNotContain("casts ", emptyText, StringComparison.Ordinal);
        Assert.Contains("(Ape form) vs", emptyText, StringComparison.Ordinal);
    }

    /// <summary>
    /// W2 case 3, as far as it holds. A level 5 druid against two Ogres does not enter in round 1, in either edition. The
    /// contract's "casts Call Lightning" cannot hold (check WI2): the plan weighs Call Lightning one bolt at a time (≈ 14.4
    /// on one Ogre), so Thunderwave at 3rd on both (≈ 27.9) wins round 1. CAL may revisit that valuation; this pins what
    /// the plan does now.
    /// </summary>
    // Call Lightning is valued one bolt at a time (WI2); a fight-length estimate was tried in POLISH and reverted (PO1).
    [Fact]
    public void WildShape_Level5_CastsTheBestSlotSpellFirst_AndStaysOut()
    {
        foreach (var edition in ArchetypeTestKit.Editions)
        {
            var (fight, druid, log) = Druid(5, edition);
            var values = Values(fight, druid, e2014: edition == "2014");
            fight.TakeTurn(druid);
            var text = log.Finish(string.Empty);
            Assert.False(druid.Form!.InForm, $"{edition}: {values}\n{text}");
            Assert.Contains("casts Thunderwave (3rd-level slot", text, StringComparison.Ordinal);
        }
    }

    // ------------------------------------------------------------------------------------------------------------------
    // X2: the 0.7.1 name lists (pinned in ArchetypeCatalogTests.SimProfileSpellNames_AreThe071Lists_Unchanged) still
    // read by sim_profile builds; here, that an archetype's plan casts every one of them it has at some level.
    // ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void TheNameLists_AreSpellsThePlansCast()
    {
        var planned = Casters.SelectMany(c => ArchetypeTestKit.Editions.SelectMany(e => Enumerable.Range(1, 20).SelectMany(l =>
            SlotPlans.For(c, l, e)?.Spells.Select(s => s.Modifier ?? s.Label) ?? []))).ToHashSet(StringComparer.Ordinal);
        Assert.All(ArchetypeCatalog.SlotFundedSpells.Select(u => u.Modifier), n => Assert.Contains(n, planned));
        Assert.All(ArchetypeCatalog.SlotCastSpells("2014").Select(s => s.Name), n => Assert.Contains(n, planned));
    }
}
