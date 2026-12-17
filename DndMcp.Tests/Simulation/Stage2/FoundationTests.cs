using System.Collections;
using System.Reflection;
using System.Text.Json;
using DndMcp.Domain.Features;
using DndMcp.Domain.Probability;
using DndMcp.Domain.Simulation;
using DndMcp.Domain.Simulation.Archetypes;
using Xunit;

namespace DndMcp.Tests.Simulation.Stage2;

/// <summary>
/// Stage 2's trait channel (contract 4.1, lane FOUND): archetype-only mechanics enter the engine through internal traits
/// passed to <see cref="CombatantCompiler.FromBuild"/>, never through the DSL (S2-D3). What these tests pin stays true
/// after every later wave: a build or a monster never gets traits and so runs exactly as it did in 0.7.1; the test seam
/// delivers the traits a test chooses, once per build entry; the per-fight copies Wild Shape writes are the creature's
/// own; every hook is neutral for a creature without traits; and the catalogue's traits are empty exactly when its four
/// providers are. 0.7.1 parity itself is guarded by the five fixed goldens (<see cref="SimulationGoldenTests"/>), not here.
/// Frozen after wave 0.
/// </summary>
public sealed class FoundationTests
{
    // DSL builds taken from existing fixtures (SimKit, SimulationGoldenTests, SimulationRulesTests): no archetype
    // expansions, so no later lane's archetype definitions reach them.
    private const string Warden = """
        { "name": "Warden", "edition": "2014", "level": 6, "abilities": {"str": 16, "con": 16},
          "attacks": [{ "name": "Longsword", "count": 2, "damage": "1d8", "damage_type": "slashing", "properties": ["melee"] }],
          "modifiers": [{ "kind": "temp_hp", "name": "Armor of Agathys", "amount": 10 }] }
        """;

    private const string Warlock = """
        { "name": "Warlock", "edition": "2024", "level": 5, "abilities": {"cha": 18, "con": 10},
          "attacks": [{ "name": "Eldritch Blast", "to_hit": {"ability": "cha"}, "damage": "1d10", "damage_type": "force", "ability_to_damage": false, "properties": ["ranged", "spell"], "cantrip": "beams" }],
          "modifiers": [{ "kind": "extra_damage", "name": "Hex", "dice": "1d6", "type": "necrotic", "concentration": true, "setup": "bonus_action" }] }
        """;

    private const string Cleric = """
        { "name": "Cleric", "edition": "2024", "level": 9, "abilities": {"wis": 18},
          "attacks": [{ "name": "Mace", "damage": "1d6", "damage_type": "bludgeoning", "properties": ["melee"] }],
          "modifiers": [{ "kind": "heal", "name": "Healing Word", "dice": "2d4", "amount": "wis", "action_cost": "bonus_action", "resource": {"uses": 3, "per": "long_rest"} },
                        { "kind": "save_effect", "name": "Hold Monster", "ability": "wis", "dc": 16, "condition": "paralyzed", "concentration": true, "resource": {"uses": 1, "per": "long_rest"} }] }
        """;

    public static IEnumerable<object[]> Builds() =>
        new[] { SimKit.Fighter2024, SimKit.Commoner, Warden, Warlock, Cleric }.Select(b => new object[] { b });

    private static ResolvedBuild Resolve(string json)
    {
        var spec = SimKit.Build(json);
        return BuildResolver.Resolve(spec, spec.Level ?? 1, use: BuildUse.Simulation);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Trait-free neutrality.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// A build compiles the same whether it is given no traits argument, null or the empty set: the Attach methods run only
    /// for non-empty traits, so builds, monsters and trait-free archetypes keep 0.7.1's templates. Each call builds new
    /// instances, so the compare descends into every Domain-typed property (a one-level compare would fail on correct code).
    /// </summary>
    [Theory]
    [MemberData(nameof(Builds))]
    public void FromBuild_NoTraitsNullOrNone_GiveStructurallyEqualTemplates(string json)
    {
        var build = Resolve(json);
        var spec = new CombatantSpec { Hp = 60, Ac = 16, SaveProficiencies = ["wis", "con"], Position = SimulationValues.Positions.Front };
        var plain = CombatantCompiler.FromBuild(build, spec, 3, 0, "Member", pcLike: true);
        var withNull = CombatantCompiler.FromBuild(build, spec, 3, 0, "Member", pcLike: true, traits: null);
        var withNone = CombatantCompiler.FromBuild(build, spec, 3, 0, "Member", pcLike: true, ArchetypeTraits.None);

        Assert.True(ArchetypeTraits.None.IsEmpty);
        Assert.Equal(0, plain.Threat); // SetThreat runs later, in the preparation
        new StructuralCompare().Equal(plain, withNull, "template");
        new StructuralCompare().Equal(plain, withNone, "template");
    }

    /// <summary>The agreement harness with the empty set is the public harness, die for die.</summary>
    [Fact]
    public void DummyDpr_RunWithTraitsNone_EqualsRun()
    {
        var build = Resolve(SimKit.Fighter2024);
        var target = TargetResolver.Resolve(SimKit.Target("""{ "ac": 16 }"""), build.Level);
        var plain = DummyDpr.Run(build, target, rounds: 3, iterations: 2_000, seed: 7);
        var none = DummyDpr.RunWithTraits(build, target, rounds: 3, iterations: 2_000, seed: 7, ArchetypeTraits.None);

        Assert.Equal((plain.MeanPerRound, plain.Round1Mean), (none.MeanPerRound, none.Round1Mean));
        Assert.Equal(plain.Round1Histogram.OrderBy(p => p.Key), none.Round1Histogram.OrderBy(p => p.Key));
    }

    // ------------------------------------------------------------------------------------------------------------------
    // The seam.
    // ------------------------------------------------------------------------------------------------------------------

    private static ArchetypeTraits HandBuilt() => new()
    {
        Slots = new SlotPlan
        {
            Pools = TraitKit.SlotPools((1, 4), (2, 3), (3, 2)),
            Spells = [new PlanSpell { Label = "Fireball", Use = SpellUse.Damage, BaseLevel = 3 }],
            CastingAbility = "int",
        },
    };

    /// <summary>The seam's function decides an entry's traits: the helper hands back its very instance.</summary>
    [Fact]
    public void TraitsFor_WithTheSeam_ReturnsTheSeamsInstance()
    {
        var traits = HandBuilt();
        var fighter = SimKit.Pc(SimKit.Fighter2024, hp: 60, ac: 18, name: "Fighter");
        var spec = TraitKit.Spec([fighter], [SimKit.Monster(TestStatBlocks.Ogre)], TraitKit.ForAll(traits));

        Assert.Same(traits, SimulationPreparation.TraitsFor(spec, fighter, Resolve(SimKit.Fighter2024)));
    }

    /// <summary>
    /// The traits are found once per build entry, right after its build is resolved, and shared by every copy and by the
    /// compare variant: a seam that counts its calls sees one per entry, with that entry, whatever the count and whether
    /// or not compare is on. Monsters have no build and are never asked.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Prepare_SeamCalledOncePerBuildEntry_WithThatEntry(bool compare)
    {
        var fighters = SimKit.Pc(SimKit.Fighter2024, hp: 60, ac: 18, name: "Fighter", count: 2);
        var commoner = SimKit.Pc(SimKit.Commoner, hp: 10, ac: 10, name: "Commoner");
        var calls = new List<SimulationCombatant>();
        var spec = TraitKit.Spec([fighters, commoner], [SimKit.Monster(TestStatBlocks.Ogre)], (combatant, _) =>
        {
            calls.Add(combatant);
            return null;
        }, compare: compare
            ? new CompareSpec { Member = 1, Feature = SimKit.Feature("""{ "name": "Nothing", "modifiers": [{ "kind": "to_hit", "name": "Zero", "amount": 0 }] }""") }
            : null);

        SimulationPreparation.Prepare(spec);

        Assert.Collection(calls, c => Assert.Same(fighters, c), c => Assert.Same(commoner, c));
    }

    /// <summary>A seam that gives the empty set changes nothing: same seed, same report.</summary>
    [Fact]
    public void Run_SeamGivingNone_SameReportAsNoSeam()
    {
        IReadOnlyList<SimulationCombatant> party =
        [
            SimKit.Pc(SimKit.Fighter2024, hp: 60, ac: 18, name: "Fighter", count: 2),
            SimKit.Pc(Warlock, hp: 38, ac: 13, name: "Warlock"),
            SimKit.Pc(Cleric, hp: 60, ac: 18, name: "Cleric"),
        ];
        IReadOnlyList<SimulationCombatant> enemies = [SimKit.Monster(TestStatBlocks.Ogre, count: 3)];

        var plain = Simulator.Run(SimKit.Spec(party, enemies, iterations: 1_000, replay: 3), 11);
        var none = Simulator.Run(TraitKit.Spec(party, enemies, TraitKit.ForAll(ArchetypeTraits.None), iterations: 1_000, replay: 3), 11);

        Assert.Equal(JsonSerializer.Serialize(plain), JsonSerializer.Serialize(none));
    }

    // ------------------------------------------------------------------------------------------------------------------
    // The creature's own copies.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Front, AC and saves are per-fight copies that Wild Shape may change. Templates are shared by the fights on every
    /// thread, so the saves must be the creature's own array, refilled by copy at each reset, never the template's.
    /// </summary>
    [Fact]
    public void Creature_FrontAcSaves_AreItsOwnCopies_RestoredByReset()
    {
        var template = CombatantCompiler.FromBuild(Resolve(Cleric), new CombatantSpec { Hp = 60, Ac = 18, SaveProficiencies = ["wis", "cha"] }, 0, 0, "Cleric",
            pcLike: true);
        var templateSaves = template.Saves.ToArray();
        var creature = new Creature(template);

        void AssertCopies()
        {
            Assert.Equal(template.Front, creature.Front);
            Assert.Equal(template.ArmorClass, creature.Ac);
            Assert.Equal(template.Saves, creature.Saves);
            Assert.NotSame(template.Saves, creature.Saves);
        }

        AssertCopies();
        creature.Front = !template.Front;
        creature.Ac = template.ArmorClass + 5;
        creature.Saves[0] = 99;
        creature.Saves[2] = -7;
        creature.Reset(60);
        AssertCopies();
        Assert.Equal(templateSaves, template.Saves); // the writes never reached the template
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Hooks.
    // ------------------------------------------------------------------------------------------------------------------

    private static (Fight Fight, CombatLog Log) Logged()
    {
        var spec = SimKit.Spec([SimKit.Pc(SimKit.Fighter2024, hp: 60, ac: 18, name: "Fighter")], [SimKit.Monster(TestStatBlocks.Ogre)]);
        var fight = new Fight(SimulationPreparation.Prepare(spec).Setup);
        var log = new CombatLog();
        fight.Begin(5, log);
        return (fight, log);
    }

    /// <summary>
    /// For a creature without traits every hook gives its neutral result and changes nothing, and none draws a die: a fight
    /// whose hooks were all called first rolls the same turn, die for die, as one where they were not.
    /// </summary>
    [Fact]
    public void Hooks_TraitFreeCreature_NeutralAndDrawNoDie()
    {
        var (fight, log) = Logged();
        var (control, controlLog) = Logged();
        var pc = fight.Named("Fighter");
        var ogre = fight.Named("Ogre");
        var state = pc.Pc!;
        var ctx = state.Turn;
        var attack = state.Build.Attacks[0];

        Assert.Null(pc.SlotState);
        Assert.Null(pc.Martial);
        Assert.Null(pc.Form);
        Assert.NotNull(pc.Allies); // every creature has one
        Assert.NotNull(ogre.Allies);

        ctx.Begin(reaction: false);
        ctx.Present = 0b101;
        var action = true;
        var damage = Scripted.Damage(9);
        var before = Snapshot(pc) + Snapshot(ogre);

        fight.AllySetups(pc, state, ctx, ref action);
        fight.TryEnterForm(pc, state, ctx, ref action);
        fight.MartialTurnStart(pc, state, ctx);
        foreach (var mode in new[] { D20Mode.Normal, D20Mode.Advantage, D20Mode.Disadvantage })
        {
            Assert.Equal(mode, fight.MartialModeOverride(pc, state, ctx, attack, ogre, true, false, mode));
        }

        Assert.Equal(0, fight.MartialAttackBonus(pc, ogre));
        Assert.Equal(0, fight.MartialAttackBonus(ogre, pc));
        fight.MartialHitDamage(pc, state, ctx, attack, ogre, crit: true, damage);
        Assert.False(fight.UncannyDodge(pc, ogre));
        Assert.False(fight.UncannyDodge(ogre, pc));
        Assert.False(fight.IndomitableReroll(pc, "wis", 30, false, true, damage, false, -1, "a test"));
        Assert.False(fight.IndomitableReroll(pc, "wis", 30, false, false, null, false, Cond.Stunned, "stunned"));
        Assert.False(fight.MartialSaveDisadvantage(pc));
        for (var type = 0; type < DamageTypes.Count; type++)
        {
            Assert.Equal(pc.T.Resist[type], Fight.ResistOf(pc, type));
            Assert.Equal(ogre.T.Resist[type], Fight.ResistOf(ogre, type));
        }

        fight.MartialIncapacitated(pc);
        Assert.False(fight.FormAction(pc, state, ctx));
        Assert.False(fight.FormBonusAction(pc, state, ctx));
        Assert.False(Fight.FormBlocksCasting(pc));
        Assert.False(Fight.FormBlocksCasting(ogre));
        fight.FormAfterAbsorb(pc);
        fight.FormIncapacitated(pc);
        Assert.Equal(0, fight.AllyAttackBonus(pc));
        Assert.Equal(0, fight.AllyAttackBonus(ogre));
        Assert.Equal(0, fight.AllyRescueAttack(pc, 12, 13));
        Assert.Equal(0, fight.AllySaveBonus(pc));
        Assert.Equal(0, fight.AllyRescueSave(pc, 12, 13));
        fight.AllyBonusAction(pc, state, ctx);
        Assert.False(fight.TrySpendSlot(pc, 1, 9, SlotChoice.Best, SpellUse.Damage, out var level));
        Assert.Equal(0, level);
        for (var l = 1; l <= 9; l++)
        {
            Assert.Equal(0, fight.SlotsLeft(pc, l));
        }

        Assert.Equal(0, fight.LowestSlotLeft(pc));
        Assert.Equal(0, fight.BestPlanActionValue(pc, state, ctx, allowSlot: true));
        Assert.Equal(0, fight.BestPlanActionValue(pc, state, ctx, allowSlot: false));
        var spell = new PlanSpell { Label = "Fireball", Use = SpellUse.Damage, BaseLevel = 3 };
        Assert.True(fight.SpellAllowed(pc, spell, expendsSlot: true));
        fight.SpellCast(pc, spell, expendedSlot: true);

        Assert.True(action);
        Assert.True(ctx.BonusAction);
        Assert.Equal(0b101UL, ctx.Present);
        Assert.Equal(Scripted.Damage(9), damage);
        Assert.Equal(before, Snapshot(pc) + Snapshot(ogre));

        // The same turn on both fights: any die a hook drew would shift every roll after it.
        fight.TakeTurn(pc);
        control.TakeTurn(control.Named("Fighter"));
        Assert.Equal(controlLog.Finish(""), log.Finish(""));
        Assert.Equal(control.Named("Ogre").Hp, ogre.Hp);
    }

    private static string Snapshot(Creature c) =>
        $"{c.Label}: hp {c.Hp}+{c.TempHp} front {c.Front} ac {c.Ac} saves {string.Join(",", c.Saves)} conc {c.ConcentrationToken} " +
        $"reaction {c.ReactionAvailable} reckless {c.RecklessActive} conds {c.Conditions.Count};";

    // ------------------------------------------------------------------------------------------------------------------
    // Providers.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>No magic weapons plan, or the default "by_level", keeps the member exactly as the catalogue built it.</summary>
    [Fact]
    public void MagicWeapons_NullOrByLevel_ReturnTheMember()
    {
        var member = ArchetypeCatalog.Build("fighter", 11, "2024");
        Assert.Same(member, MagicWeapons.Apply(member, null));
        Assert.Same(member, MagicWeapons.Apply(member, "by_level"));
    }

    /// <summary>
    /// The catalogue's traits are the empty set exactly when its four providers give nothing, so a trait-free archetype
    /// compiles as a build does; Wild Shape is asked for the druid only.
    /// </summary>
    [Fact]
    public void Traits_EmptyExactlyWhenAllFourProvidersAre_AllArchetypesLevelsEditions()
    {
        var checkedRows = 0;
        foreach (var name in ArchetypeCatalog.Names)
        {
            foreach (var edition in new[] { "2014", "2024" })
            {
                for (var level = 1; level <= 20; level++)
                {
                    var empty = SlotPlans.For(name, level, edition) is null && MartialTraits.For(name, level, edition) is null &&
                                AllyBuffs.For(name, level, edition).Count == 0 && (name != "druid" || WildShapeForms.For(level, edition) is null);
                    var traits = ArchetypeCatalog.Traits(name, level, edition);
                    Assert.True(empty == traits.IsEmpty, $"{name} {edition} level {level}: providers empty {empty}, traits empty {traits.IsEmpty}");
                    if (name != "druid")
                    {
                        Assert.Null(traits.WildShape);
                    }

                    checkedRows++;
                }
            }
        }

        Assert.Equal(12 * 2 * 20, checkedRows);
    }

    /// <summary>
    /// A recursive structural compare for templates: Domain-typed objects, structs and tuples are descended property by
    /// property (with a visited set, since actions point at each other), sequences element by element, and strings,
    /// primitives, enums and anything else by <see cref="object.Equals(object?)"/>. A record that is Equals is equal; one
    /// that is not (it holds fresh arrays) is descended like any Domain object.
    /// </summary>
    private sealed class StructuralCompare
    {
        private readonly HashSet<(object, object)> _visited = new(new PairComparer());

        public void Equal(object? a, object? b, string path)
        {
            if (a is null || b is null)
            {
                Assert.True(a is null && b is null, $"{path}: {a ?? "null"} vs {b ?? "null"}");
                return;
            }

            if (ReferenceEquals(a, b))
            {
                return;
            }

            var type = a.GetType();
            Assert.True(type == b.GetType(), $"{path}: {type} vs {b.GetType()}");
            if (type.IsPrimitive || type.IsEnum || a is string or decimal)
            {
                Assert.True(a.Equals(b), $"{path}: {a} vs {b}");
                return;
            }

            if (!type.IsValueType && !_visited.Add((a, b)))
            {
                return;
            }

            if (a is IEnumerable sequence)
            {
                var left = sequence.Cast<object?>().ToList();
                var right = ((IEnumerable)b).Cast<object?>().ToList();
                Assert.True(left.Count == right.Count, $"{path}: {left.Count} items vs {right.Count}");
                for (var i = 0; i < left.Count; i++)
                {
                    Equal(left[i], right[i], $"{path}[{i}]");
                }

                return;
            }

            if (a.Equals(b))
            {
                return;
            }

            if (type.IsValueType || type.Namespace?.StartsWith("DndMcp.Domain", StringComparison.Ordinal) == true)
            {
                foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetIndexParameters().Length == 0))
                {
                    Equal(property.GetValue(a), property.GetValue(b), $"{path}.{property.Name}");
                }

                foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
                {
                    Equal(field.GetValue(a), field.GetValue(b), $"{path}.{field.Name}");
                }

                return;
            }

            Assert.Fail($"{path}: {type} values differ ({a} vs {b})");
        }

        private sealed class PairComparer : IEqualityComparer<(object, object)>
        {
            public bool Equals((object, object) x, (object, object) y) => ReferenceEquals(x.Item1, y.Item1) && ReferenceEquals(x.Item2, y.Item2);

            public int GetHashCode((object, object) obj) => HashCode.Combine(
                System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj.Item1), System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj.Item2));
        }
    }
}
