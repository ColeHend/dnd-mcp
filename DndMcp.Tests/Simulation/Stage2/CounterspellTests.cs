using System.Text.Json;
using DndMcp.Domain.Simulation;
using DndMcp.Domain.Simulation.Archetypes;
using DndMcp.Tests.Srd.Combatants;
using Xunit;

namespace DndMcp.Tests.Simulation.Stage2;

/// <summary>
/// Lane ANTI, builder A4 (contract 4.3b A4): archetype Counterspell. The wizard, sorcerer and warlock archetypes counter an
/// opposing levelled spell from level 5 as a reaction, when the spell's value times the chance to stop it is worth their own
/// best damage option at the slot they would spend (decision 51). It needs no <c>antimagic</c> input: its guard is that the
/// caster's opponents have a creature that can counter (<see cref="FightSetup.CanCounter"/>).
///
/// <para>
/// The rules are each edition's <c>5e-SRD-Spells.json</c> "counterspell". 2014: "If the creature is casting a spell of 3rd
/// level or lower, its spell fails and has no effect. If it is casting a spell of 4th level or higher, make an ability check
/// using your spellcasting ability. The DC equals 10 + the spell's level", and with a higher slot "the interrupted spell has no
/// effect if its level is less than or equal to the level of the spell slot you used". 2024: "The creature makes a
/// Constitution saving throw. On a failed save, the spell dissipates with no effect, and the action, Bonus Action, or Reaction
/// used to cast it is wasted. If that spell was cast with a spell slot, the slot isn't expended."
/// </para>
/// </summary>
public sealed class CounterspellTests
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    private const string GuardBuild =
        """
        { "name": "Guard", "edition": "2024", "level": 5, "abilities": {"str": 18, "dex": 12, "con": 16},
          "attacks": [{ "name": "Greatsword", "count": 2, "damage": "2d6", "damage_type": "slashing", "properties": ["melee", "heavy", "two-handed"] }] }
        """;

    internal static SimulationSpec Spec(IReadOnlyList<SimulationCombatant> party, IReadOnlyList<SimulationCombatant> enemies, string edition,
                                        string? antimagic = null, PolicySpec? policies = null, int iterations = 200) => new()
    {
        Party = party,
        Enemies = enemies,
        Iterations = iterations,
        Edition = edition,
        Policies = policies,
        Antimagic = antimagic is null ? null : JsonSerializer.Deserialize<AntimagicSpec>(antimagic, Json),
    };

    internal static SimulationCombatant Arch(string archetype, int level, string edition, string? name = null, string? position = null) =>
        new(new CombatantSpec { Name = name, Archetype = archetype, Level = level, Edition = edition, Position = position });

    internal static SimulationCombatant Srd(string edition, string slug, string? name = null, int? hp = null) =>
        new(new CombatantSpec { Name = name, Monster = CorrectedSrd.Shipped.StatBlock(edition, slug).Name, Hp = hp },
            CorrectedSrd.Shipped.StatBlock(edition, slug));

    /// <summary>
    /// An SRD monster with its Counterspell taken out (Stage 3 gave the 2014 mage and the 2024 mage's "Protective Magic" a
    /// working one, F6). A4's tests about a side with no counterspeller need an enemy caster that truly has none; every
    /// other fact of the block (its spells, Shield) is kept.
    /// </summary>
    internal static SimulationCombatant SrdNoCounter(string edition, string slug, string? name = null)
    {
        var block = CorrectedSrd.Shipped.StatBlock(edition, slug);
        var plain = block with
        {
            Reactions = [.. block.Reactions.Where(r => r.Kind != StatBlockValues.ActionKinds.Counter)],
            Spells = [.. block.Spells.Where(r => r.Kind != StatBlockValues.ActionKinds.Counter)],
        };
        return new(new CombatantSpec { Name = name, Monster = block.Name }, plain);
    }

    private static SimulationCombatant Guard(string name) => SimKit.Pc(GuardBuild, hp: 60, ac: 18, name: name);

    internal static MonsterAction Action(Creature m, string name) =>
        m.T.Actions.Concat(m.T.BonusActions).Concat(m.T.Limited).Concat(m.T.LegendaryActions).First(a => a.Name == name);

    /// <summary>A monster's spell as its cast site gives it to the gate: its level and value (a large one, so the value test passes).</summary>
    internal static SpellCastInfo MonsterCast(MonsterAction action, double value = 1_000) =>
        new(action.Source.SpellLevel ?? 1, SpellCastKind.Damage, value, false, true, -1, action);

    private static SpellCastInfo Cast(int level, double value = 1_000, SpellCastKind kind = SpellCastKind.Damage) =>
        new(level, kind, value, false, true, -1, null);

    private static int Slots(Fight fight, Creature c) => Enumerable.Range(1, 9).Sum(l => fight.SlotsLeft(c, l));

    private static void SetSlots(Creature c, int level, int left)
    {
        var pool = c.SlotState!.Plan.SlotPool[level];
        c.PoolUsed[pool] += c.PoolLeft[pool] - left;
        c.PoolLeft[pool] = left;
    }

    // ------------------------------------------------------------------------------------------------------------------
    // The mark, the guard and the text.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// A4.1: the wizard, sorcerer and warlock plans hold Counterspell from level 5 in both editions (the SRD lists those three
    /// classes for it), last, as a 3rd-level reaction spell; no other class and no lower level has it.
    /// </summary>
    [Theory]
    [InlineData("2014")]
    [InlineData("2024")]
    public void TheMark_WizardSorcererWarlock_FromLevel5_Last(string edition)
    {
        foreach (var name in new[] { "wizard", "sorcerer", "warlock", "cleric", "druid", "bard", "paladin", "ranger" })
        {
            for (var level = 1; level <= 20; level++)
            {
                var spells = SlotPlans.For(name, level, edition)?.Spells ?? [];
                var counters = spells.Where(s => s.Use == SpellUse.Counter).ToList();
                var expected = level >= 5 && name is "wizard" or "sorcerer" or "warlock";
                Assert.Equal(expected ? 1 : 0, counters.Count);
                if (expected)
                {
                    var mark = counters[0];
                    Assert.Same(mark, spells[^1]);
                    Assert.Equal("Counterspell", mark.Label);
                    Assert.Equal(3, mark.BaseLevel);
                    Assert.Equal(CastTime.Reaction, mark.CastingTime);
                    Assert.True(mark.IsSpell);
                    Assert.Null(mark.Modifier);
                }
            }
        }
    }

    /// <summary>B46: CanCounter is read from the templates, per side: a level 5 wizard counters, a level 4 one does not.</summary>
    [Fact]
    public void CanCounter_ComesFromTheTemplates()
    {
        var at5 = SimulationPreparation.Prepare(Spec([Arch("wizard", 5, "2024")], [SrdNoCounter("2024", "mage")], "2024")).Setup;
        var at4 = SimulationPreparation.Prepare(Spec([Arch("wizard", 4, "2024")], [SrdNoCounter("2024", "mage")], "2024")).Setup;
        var enemy = SimulationPreparation.Prepare(Spec([Arch("cleric", 9, "2024")], [Arch("warlock", 5, "2014")], "2024")).Setup;

        Assert.True(at5.CanCounter(0));
        Assert.False(at5.CanCounter(1));
        Assert.False(at4.CanCounter(0));
        Assert.False(enemy.CanCounter(0));
        Assert.True(enemy.CanCounter(1));
        Assert.Equal(-1, new Fight(at4).Creatures[0].SlotState!.Plan.Counter);
    }

    /// <summary>
    /// The A4 guard: where no opponent has a Counterspell, the gate with no field returns at its first line, so no
    /// Counterspell evaluation is made (the test seam counts none), no die is drawn, and a whole fight makes none either.
    /// With a counterspeller on the other side the same cast is evaluated.
    /// </summary>
    [Fact]
    public void TheGuard_NoCounterspellerAgainstTheCaster_NoEvaluation()
    {
        var fight = Scripted.Begin(Spec([Arch("cleric", 5, "2024", name: "Cleric"), Arch("wizard", 4, "2024", name: "Wizard")], [SrdNoCounter("2024", "mage")], "2024"));
        var mage = fight.Named("Mage");
        var draw = fight.PeekNextDraw();

        Assert.Equal(SpellGate.Resolves, fight.GateSpell(mage, [fight.Named("Cleric")], MonsterCast(Action(mage, "Fireball"))));
        Assert.Equal(0, fight.CounterEvaluations);
        Assert.Equal(draw, fight.PeekNextDraw());

        for (ulong seed = 1; seed <= 20; seed++)
        {
            fight.Run(seed);
        }

        Assert.Equal(0, fight.CounterEvaluations);

        var against = Scripted.Begin(Spec([Arch("wizard", 5, "2024", name: "Wizard")], [SrdNoCounter("2024", "mage")], "2024"));
        against.GateSpell(against.Named("Mage"), [against.Named("Wizard")], Cast(3, value: 0));
        Assert.Equal(1, against.CounterEvaluations);
    }

    /// <summary>A4.4: the routine names Counterspell, and the "Not modelled" line no longer does; other casters are unchanged.</summary>
    [Theory]
    [InlineData("2014")]
    [InlineData("2024")]
    public void Text_RoutineGainsCounterspell_NotModelledDropsIt(string edition)
    {
        foreach (var name in new[] { "wizard", "sorcerer", "warlock" })
        {
            var member = ArchetypeCatalog.Build(name, 9, edition);
            Assert.Contains(", Counterspell from 5 (a levelled spell when it pays). Not modelled: ", member.Summary, StringComparison.Ordinal);
            Assert.Equal(1, member.Summary.Split("Counterspell").Length - 1);
            Assert.InRange(member.Summary.Length, 100, 400);
        }

        foreach (var name in new[] { "cleric", "druid", "bard", "paladin", "ranger" })
        {
            Assert.DoesNotContain("Counterspell", ArchetypeCatalog.Build(name, 9, edition).Summary, StringComparison.Ordinal);
        }
    }

    // ------------------------------------------------------------------------------------------------------------------
    // 2014.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// 2014: a level 5 wizard (highest slot 3rd) stops a 3rd-level spell outright with a 3rd-level slot and its reaction, with no
    /// die; a 4th-level spell takes the same slot and an ability check at DC 14 (+4, its Int modifier).
    /// </summary>
    [Fact]
    public void Edition2014_Level5Wizard_StopsA3rdOutright_TriesA4thWithACheckAtDc14()
    {
        var fight = Scripted.Begin(Spec([Arch("wizard", 5, "2014", name: "Wizard")], [Srd("2014", "mage")], "2014"));
        var wizard = fight.Named("Wizard");
        var mage = fight.Named("Mage");
        var third = fight.SlotsLeft(wizard, 3);
        var draw = fight.PeekNextDraw();

        Assert.Equal(SpellGate.Fails, fight.GateSpell(mage, [wizard], MonsterCast(Action(mage, "Fireball"))));
        Assert.Equal(draw, fight.PeekNextDraw());
        Assert.Equal(third - 1, fight.SlotsLeft(wizard, 3));
        Assert.False(wizard.ReactionAvailable);
        Assert.Equal(1, fight.SpellsCountered);

        var log = new CombatLog(1_000_000);
        fight.Begin(7, log);
        var gate = fight.GateSpell(mage, [wizard], MonsterCast(Action(mage, "Ice Storm")));
        var text = log.Finish(string.Empty);

        Assert.Contains("Wizard casts Counterspell (3rd-level slot, reaction) at Mage's level 4 spell", text, StringComparison.Ordinal);
        Assert.Contains("Wizard's check: d20 ", text, StringComparison.Ordinal);
        Assert.Contains("+4 = ", text, StringComparison.Ordinal);
        Assert.Contains(" vs DC 14 → ", text, StringComparison.Ordinal);
        Assert.Equal(text.Contains("→ success", StringComparison.Ordinal) ? SpellGate.Fails : SpellGate.Resolves, gate);
        Assert.Equal(fight.SlotsLeft(wizard, 3), third - 1);
        Assert.Equal(4, fight.SlotsLeft(wizard, 1));
    }

    /// <summary>
    /// S46: a level 7 wizard stops a 4th-level spell outright with a 4th-level slot when the value pays (no die); when the
    /// spell is worth less than its own best 4th-level option against the caster, it keeps the slot and its reaction.
    /// </summary>
    [Fact]
    public void Edition2014_Level7Wizard_StopsA4thOutrightWithA4thLevelSlot_WhenTheValuePays()
    {
        var fight = Scripted.Begin(Spec([Arch("wizard", 7, "2014", name: "Wizard")], [Srd("2014", "mage")], "2014"));
        var wizard = fight.Named("Wizard");
        var mage = fight.Named("Mage");
        var iceStorm = Action(mage, "Ice Storm");

        Assert.Equal(SpellGate.Resolves, fight.GateSpell(mage, [wizard], MonsterCast(iceStorm, value: 1)));
        Assert.True(wizard.ReactionAvailable);
        Assert.Equal(1, fight.SlotsLeft(wizard, 4));

        var draw = fight.PeekNextDraw();
        Assert.Equal(SpellGate.Fails, fight.GateSpell(mage, [wizard], MonsterCast(iceStorm)));
        Assert.Equal(draw, fight.PeekNextDraw());
        Assert.Equal(0, fight.SlotsLeft(wizard, 4));
        Assert.Equal(3, fight.SlotsLeft(wizard, 3));
    }

    /// <summary>The 2014 text gives nothing back: the countered monster's slot stays spent.</summary>
    [Fact]
    public void Edition2014_NoRefund()
    {
        var fight = Scripted.Begin(Spec([Arch("wizard", 5, "2014", name: "Wizard")], [Srd("2014", "mage")], "2014"));
        var mage = fight.Named("Mage");
        var fireball = Action(mage, "Fireball");
        mage.PoolLeft[fireball.PoolSlot]--;
        mage.PoolUsed[fireball.PoolSlot]++;

        Assert.Equal(SpellGate.Fails, fight.GateSpell(mage, [fight.Named("Wizard")], MonsterCast(fireball)));
        Assert.Equal(1, mage.PoolUsed[fireball.PoolSlot]);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // 2024.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// 2024, the whole path: a 2024 Mage casts Fireball (2/day in the data, not a slot) at a party with a level 5 wizard, which
    /// counters it with its lowest 3rd-level slot; the Mage makes a Constitution save against DC 15, and on a failure the
    /// spell does nothing and its use a day stays spent (S51).
    /// </summary>
    [Fact]
    public void Edition2024_TheCastersConSave_AMagesCounteredFireballUseStaysSpent()
    {
        for (ulong seed = 1; seed <= 300; seed++)
        {
            var fight = Scripted.Begin(Spec([Arch("wizard", 5, "2024", name: "Wizard"), Guard("A"), Guard("B"), Guard("C")], [Srd("2024", "mage")], "2024"), seed);
            var mage = fight.Named("Mage");
            var fireball = Action(mage, "Fireball");
            var log = new CombatLog(1_000_000);
            fight.Begin(seed, log);
            mage.UsesLeft[Action(mage, "Cone of Cold").UsageSlot] = 0; // its one Cone of Cold a day is gone: Fireball is its best spell
            fight.TakeTurn(mage);
            var text = log.Finish(string.Empty);
            if (!text.Contains("the spell is countered", StringComparison.Ordinal))
            {
                continue;
            }

            Assert.Contains("Wizard casts Counterspell (3rd-level slot, reaction) at Mage's level 4 spell", text, StringComparison.Ordinal);
            Assert.Contains("Mage vs Counterspell: con save d20 ", text, StringComparison.Ordinal);
            Assert.Contains(" vs DC 15 → failure", text, StringComparison.Ordinal);
            Assert.Contains("Fireball: no effect", text, StringComparison.Ordinal);
            Assert.Equal(1, mage.UsesLeft[fireball.UsageSlot]);
            Assert.Equal(1, fight.SpellsCountered);
            return;
        }

        Assert.Fail("no seed in 1-300 had the Mage's Fireball countered");
    }

    /// <summary>
    /// 2024 refund for a monster (B45): a 2014 Lich (twelve 2014 stat blocks have slot pools) fighting under 2024 rules gets
    /// its countered spell's slot back, through its real turn. Under <c>legendary_resistance "never"</c>: by default the Lich
    /// would spend a use on a failed save against its 3rd-level or higher spells, so nobody counters them (lane POLISH P1).
    /// </summary>
    [Fact]
    public void Edition2024_A2014LichsSlot_ComesBack()
    {
        for (ulong seed = 1; seed <= 300; seed++)
        {
            // At 10 HP the Lich is worth little to the wizard's own Fireball, so countering pays even against its Con +10.
            var fight = Scripted.Begin(Spec([Arch("wizard", 5, "2024", name: "Wizard"), Guard("A"), Guard("B"), Guard("C")], [Srd("2014", "lich", hp: 10)], "2024",
                policies: new PolicySpec { LegendaryResistance = "never" }), seed);
            var lich = fight.Named("Lich");
            var log = new CombatLog(1_000_000);
            fight.Begin(seed, log);
            var before = lich.PoolLeft.ToArray();
            fight.TakeTurn(lich);
            var text = log.Finish(string.Empty);
            if (!text.Contains("the spell is countered", StringComparison.Ordinal))
            {
                continue;
            }

            Assert.Equal(before, lich.PoolLeft);
            Assert.All(lich.PoolUsed, used => Assert.Equal(0, used));
            return;
        }

        Assert.Fail("no seed in 1-300 had the Lich's spell countered");
    }

    /// <summary>
    /// <c>RefundMonsterSlot</c> restores only the slot-pool half of a monster's payment, even when a routine paid the use
    /// (B45: <c>Consume</c> skips only the usage half then); a use a day is never given back (S51).
    /// </summary>
    [Fact]
    public void RefundMonsterSlot_OnlyTheSlotPool()
    {
        var fight = Scripted.Begin(Spec([Arch("wizard", 5, "2024")], [Srd("2014", "lich"), Srd("2024", "mage")], "2024"));
        var lich = fight.Named("Lich");
        var blight = Action(lich, "Blight");
        var left = lich.PoolLeft[blight.PoolSlot];
        lich.PoolLeft[blight.PoolSlot]--;
        lich.PoolUsed[blight.PoolSlot]++;

        Fight.RefundMonsterSlot(lich, blight);
        Assert.Equal(left, lich.PoolLeft[blight.PoolSlot]);
        Assert.Equal(0, lich.PoolUsed[blight.PoolSlot]);
        Fight.RefundMonsterSlot(lich, blight); // nothing was spent: nothing more comes back
        Assert.Equal(left, lich.PoolLeft[blight.PoolSlot]);

        var mage = fight.Named("Mage");
        var fireball = Action(mage, "Fireball");
        mage.UsesLeft[fireball.UsageSlot]--;
        Fight.RefundMonsterSlot(mage, fireball);
        Assert.Equal(1, mage.UsesLeft[fireball.UsageSlot]);
    }

    /// <summary>
    /// 2024 refund for a PC (B44): an enemy archetype counters a party cleric's slot spell; on the cleric's failed save the
    /// slot comes back (<c>RefundCast</c>) and its turn record is cleared (<c>ClearRecordedCast</c>), so it may still spend a
    /// slot on a Bonus Action spell that turn.
    /// </summary>
    [Fact]
    public void Edition2024_APcsSlotIsRefunded_AndItsTurnRecordCleared()
    {
        for (ulong seed = 1; seed <= 100; seed++)
        {
            var fight = Scripted.Begin(Spec([Arch("cleric", 5, "2024", name: "Cleric")], [Arch("wizard", 5, "2024", name: "Foe")], "2024"), seed);
            var cleric = fight.Named("Cleric");
            var foe = fight.Named("Foe");
            var plan = cleric.SlotState!.Plan;
            var mark = plan.DamageSpells.First(i => plan.Plan.Spells[i].BaseLevel == 1);
            var spell = plan.Plan.Spells[mark];
            var healingWord = plan.Plan.Spells.Single(s => s.Label == "Healing Word");
            var first = fight.SlotsLeft(cleric, 1);

            Assert.True(fight.TrySpendSlot(cleric, 1, 1, SlotChoice.Lowest, SpellUse.Damage, out _));
            fight.SpellCast(cleric, spell, expendedSlot: true);
            Assert.False(fight.SpellAllowed(cleric, healingWord, expendsSlot: true));

            if (fight.GateSpell(cleric, [foe], new SpellCastInfo(1, SpellCastKind.Damage, 1_000, true, true, mark, null)) == SpellGate.Resolves)
            {
                Assert.False(foe.ReactionAvailable); // countered, but the cleric saved
                continue;
            }

            Assert.Equal(first, fight.SlotsLeft(cleric, 1));
            Assert.True(fight.SpellAllowed(cleric, healingWord, expendsSlot: true));
            Assert.Equal(1, fight.SlotsLeft(foe, 3));
            return;
        }

        Assert.Fail("no seed in 1-100 had the cleric fail its save");
    }

    /// <summary>
    /// Only a spell slot comes back (S51): a countered Mystic Arcanum cast (it expends no slot) stays spent, and
    /// <c>RefundCast</c> gives nothing for a cast that expended no slot (a free use).
    /// </summary>
    [Fact]
    public void Edition2024_AnArcanumCastOrAFreeUse_StaysSpent()
    {
        for (ulong seed = 1; seed <= 100; seed++)
        {
            var fight = Scripted.Begin(Spec([Arch("warlock", 11, "2024", name: "Warlock")], [Arch("wizard", 5, "2024", name: "Foe")], "2024"), seed);
            var warlock = fight.Named("Warlock");
            var plan = warlock.SlotState!.Plan;
            var mark = Enumerable.Range(0, plan.Plan.Spells.Count).Single(i => plan.Plan.Spells[i].Pool == "arcanum:6");
            var pool = plan.SpellPool[mark];
            warlock.PoolLeft[pool]--;
            warlock.PoolUsed[pool]++;

            fight.RefundCast(warlock, new SpellCastInfo(6, SpellCastKind.Damage, 1_000, false, true, mark, null));
            Assert.Equal(0, warlock.PoolLeft[pool]);

            if (fight.GateSpell(warlock, [fight.Named("Foe")], new SpellCastInfo(6, SpellCastKind.Damage, 1_000, false, true, mark, null)) == SpellGate.Resolves)
            {
                continue;
            }

            Assert.Equal(0, warlock.PoolLeft[pool]);
            Assert.Equal(1, warlock.PoolUsed[pool]);
            return;
        }

        Assert.Fail("no seed in 1-100 had the warlock fail its save");
    }

    /// <summary>
    /// The save goes through the normal save path, and the policy decides Legendary Resistance (lane POLISH P1, S2-D6). Under
    /// <c>"always"</c>, and under the default against a spell of 3rd level or higher (the Lich's Fireball), the Lich would
    /// spend a use on a failure, so the wizard's chance to stop it is 0 and it does not counter: no slot, no reaction, no use
    /// spent. Under <c>"never"</c> it counters, and a failed save stops the spell with every use kept.
    /// </summary>
    [Theory]
    [InlineData("always", false)]
    [InlineData(null, false)]
    [InlineData("never", true)]
    public void Edition2024_LegendaryResistance_PerThePolicy(string? policy, bool counters)
    {
        for (ulong seed = 1; seed <= 200; seed++)
        {
            var fight = Scripted.Begin(Spec([Arch("wizard", 5, "2024", name: "Wizard")], [Srd("2014", "lich")], "2024",
                policies: new PolicySpec { LegendaryResistance = policy }), seed);
            var lich = fight.Named("Lich");
            var wizard = fight.Named("Wizard");
            var slots = Slots(fight, wizard);
            var log = new CombatLog(1_000_000);
            fight.Begin(seed, log);
            var gate = fight.GateSpell(lich, [wizard], MonsterCast(Action(lich, "Fireball")));
            var text = log.Finish(string.Empty);
            Assert.Equal(0, lich.LegendaryResistanceSpent);
            if (!counters)
            {
                Assert.Equal(SpellGate.Resolves, gate);
                Assert.Equal(slots, Slots(fight, wizard));
                Assert.True(wizard.ReactionAvailable);
                Assert.DoesNotContain("casts Counterspell", text, StringComparison.Ordinal);
                return;
            }

            if (!text.Contains("vs DC 15 → failure", StringComparison.Ordinal))
            {
                continue;
            }

            Assert.Equal(SpellGate.Fails, gate);
            return;
        }

        Assert.Fail("no seed in 1-200 had the Lich fail its save");
    }

    /// <summary>Magic Resistance gives Advantage on the save (a 2014 Archmage under 2024 rules), as against any spell.</summary>
    [Fact]
    public void Edition2024_MagicResistance_GivesAdvantage()
    {
        var fight = Scripted.Begin(Spec([Arch("wizard", 5, "2024", name: "Wizard")], [Srd("2014", "archmage")], "2024"));
        var archmage = fight.Named("Archmage");
        var log = new CombatLog(1_000_000);
        fight.Begin(3, log);

        fight.GateSpell(archmage, [fight.Named("Wizard")], MonsterCast(Action(archmage, "Lightning Bolt")));

        Assert.Contains("Archmage vs Counterspell: con save d20 adv ", log.Finish(string.Empty), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // What is never countered, the reserve, the reaction.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Never a cantrip, a heal, Shield (a reaction), another Counterspell, a site that gives no value (AT6), a build's save
    /// effect (S41), or a monster action with no spell level (the 2014 Lich's Paralyzing Touch, a "Melee Spell Attack").
    /// </summary>
    [Theory]
    [InlineData(0, "Damage", 1_000.0, true)]
    [InlineData(3, "Heal", 1_000.0, true)]
    [InlineData(1, "Reaction", 1_000.0, true)]
    [InlineData(3, "Counter", 1_000.0, true)]
    [InlineData(3, "Setup", 0.0, true)]
    [InlineData(1, "Damage", 1_000.0, false)]
    public void Never_ACantripHealShieldCounterspell_NoValue_OrNoRealSpell(int level, string kindName, double value, bool proper)
    {
        var kind = Enum.Parse<SpellCastKind>(kindName);
        var fight = Scripted.Begin(Spec([Arch("wizard", 5, "2014", name: "Wizard")], [Srd("2014", "mage")], "2014"));
        var wizard = fight.Named("Wizard");
        var slots = Slots(fight, wizard);

        Assert.Equal(SpellGate.Resolves, fight.GateSpell(fight.Named("Mage"), [wizard], new SpellCastInfo(level, kind, value, false, proper, -1, null)));
        Assert.True(wizard.ReactionAvailable);
        Assert.Equal(slots, Slots(fight, wizard));
        Assert.Equal(1, fight.CounterEvaluations);
    }

    [Fact]
    public void Never_AMonsterActionWithNoSpellLevel()
    {
        var fight = Scripted.Begin(Spec([Arch("wizard", 5, "2024", name: "Wizard")], [Srd("2014", "lich")], "2024"));
        var lich = fight.Named("Lich");
        var touch = lich.T.Actions.First(a => a.Name == "Paralyzing Touch" && a.IsSpell);
        Assert.Null(touch.Source.SpellLevel);

        Assert.Equal(SpellGate.Resolves, fight.GateSpell(lich, [fight.Named("Wizard")], new SpellCastInfo(1, SpellCastKind.Damage, 1_000, false, true, -1, touch)));
        Assert.True(fight.Named("Wizard").ReactionAvailable);
    }

    /// <summary>
    /// The reserve (S2-D2): a wizard keeps the last slot of its lowest level for Shield, so with one 3rd-level slot and nothing
    /// lower it does not counter; with two it does.
    /// </summary>
    [Fact]
    public void TheReserve_KeepsTheLastLowestSlot()
    {
        var fight = Scripted.Begin(Spec([Arch("wizard", 5, "2014", name: "Wizard")], [Srd("2014", "mage")], "2014"));
        var wizard = fight.Named("Wizard");
        var mage = fight.Named("Mage");
        SetSlots(wizard, 1, 0);
        SetSlots(wizard, 2, 0);
        SetSlots(wizard, 3, 1);

        Assert.Equal(SpellGate.Resolves, fight.GateSpell(mage, [wizard], MonsterCast(Action(mage, "Fireball"))));
        Assert.Equal(1, fight.SlotsLeft(wizard, 3));
        Assert.True(wizard.ReactionAvailable);

        SetSlots(wizard, 3, 2);
        Assert.Equal(SpellGate.Fails, fight.GateSpell(mage, [wizard], MonsterCast(Action(mage, "Fireball"))));
        Assert.Equal(1, fight.SlotsLeft(wizard, 3));
    }

    /// <summary>Shield and Counterspell share the one reaction: after a counter Shield is not cast, and after Shield no counter comes.</summary>
    [Fact]
    public void ShieldAndCounterspell_ShareTheReaction()
    {
        var fight = Scripted.Begin(Spec([Arch("wizard", 5, "2014", name: "Wizard")], [Srd("2014", "mage")], "2014"));
        var wizard = fight.Named("Wizard");
        var mage = fight.Named("Mage");
        var ac = wizard.Ac;

        Assert.Equal(SpellGate.Fails, fight.GateSpell(mage, [wizard], MonsterCast(Action(mage, "Fireball"))));
        Assert.False(fight.Parried(wizard, false, ac, ac));

        fight.Begin(2);
        Assert.True(fight.Parried(wizard, false, ac, ac));
        var slots = Slots(fight, wizard);
        Assert.Equal(SpellGate.Resolves, fight.GateSpell(mage, [wizard], MonsterCast(Action(mage, "Fireball"))));
        Assert.Equal(slots, Slots(fight, wizard));
    }

    /// <summary>A4.3: it counters the other side's casters, whoever they are: an enemy wizard archetype counters a party wizard's Fireball, through the party wizard's turn.</summary>
    [Fact]
    public void AnEnemyArchetype_CountersAPartyFireball()
    {
        for (ulong seed = 1; seed <= 100; seed++)
        {
            var fight = Scripted.Begin(Spec([Arch("wizard", 5, "2024", name: "Wizard")],
                [Arch("wizard", 5, "2024", name: "Foe"), Srd("2024", "ogre", name: "Ogre 1"), Srd("2024", "ogre", name: "Ogre 2"), Srd("2024", "ogre", name: "Ogre 3")], "2024"), seed);
            var log = new CombatLog(1_000_000);
            fight.Begin(seed, log);
            fight.TakeTurn(fight.Named("Wizard"));
            var text = log.Finish(string.Empty);
            if (!text.Contains("Foe casts Counterspell", StringComparison.Ordinal) || !text.Contains("Fireball", StringComparison.Ordinal))
            {
                continue;
            }

            Assert.Contains("Foe casts Counterspell (3rd-level slot, reaction) at Wizard's level 3 spell", text, StringComparison.Ordinal);
            Assert.Contains(text.Contains("the spell is countered", StringComparison.Ordinal) ? "casts Fireball (3rd-level slot): no effect" : "casts Fireball (3rd-level slot, DC",
                text, StringComparison.Ordinal);
            Assert.False(fight.Named("Foe").ReactionAvailable);
            return;
        }

        Assert.Fail("the enemy wizard never countered the party wizard's Fireball in seeds 1-100");
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Fields.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>A fully covered wizard casts no Counterspell (a full field allows no spell).</summary>
    [Fact]
    public void AFullyCoveredWizard_DoesNotCounter()
    {
        var fight = Scripted.Begin(Spec([Arch("wizard", 5, "2014", name: "Wizard")], [Srd("2014", "mage")], "2014",
            """{"fields": [{"kind": "full", "covers": "party"}]}"""));
        var wizard = fight.Named("Wizard");
        var slots = Slots(fight, wizard);

        Assert.Equal(SpellGate.Resolves, fight.GateSpell(fight.Named("Mage"), [], MonsterCast(Action(fight.Named("Mage"), "Fireball"))));
        Assert.True(wizard.ReactionAvailable);
        Assert.Equal(slots, Slots(fight, wizard));
    }

    /// <summary>
    /// A check field gates the Counterspell like any spell: one check with the wizard's Int at the field's DC; a failure
    /// spends the slot and the reaction and the spell goes on, a pass stops it (2014, outright).
    /// </summary>
    [Fact]
    public void ACheckField_GatesTheCounterspell()
    {
        var (failed, passed) = (false, false);
        for (ulong seed = 1; seed <= 100 && !(failed && passed); seed++)
        {
            var fight = Scripted.Begin(Spec([Arch("wizard", 5, "2014", name: "Wizard")], [Srd("2014", "mage")], "2014",
                """{"fields": [{"kind": "check", "dc": 15, "covers": "party"}]}"""), seed);
            var wizard = fight.Named("Wizard");
            var mage = fight.Named("Mage");
            var third = fight.SlotsLeft(wizard, 3);
            var log = new CombatLog(1_000_000);
            fight.Begin(seed, log);
            var gate = fight.GateSpell(mage, [], MonsterCast(Action(mage, "Fireball")));
            var text = log.Finish(string.Empty);

            Assert.Contains("cast check (level 3): d20 ", text, StringComparison.Ordinal);
            Assert.Equal(third - 1, fight.SlotsLeft(wizard, 3));
            Assert.False(wizard.ReactionAvailable);
            if (gate == SpellGate.Resolves)
            {
                Assert.Contains("Counterspell: no effect", text, StringComparison.Ordinal);
                failed = true;
            }
            else
            {
                passed = true;
            }
        }

        Assert.True(failed && passed);
    }

    /// <summary>
    /// Counterspell itself is never countered: an enemy wizard watching the party wizard counter its ally's spell keeps its
    /// reaction and slots, with or without a field (the field makes the counter go through the gate).
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("""{"fields": [{"kind": "check", "dc": 2, "covers": "party"}]}""")]
    public void Counterspell_IsNeverCountered(string? antimagic)
    {
        var fight = Scripted.Begin(Spec([Arch("wizard", 5, "2014", name: "Wizard")], [Arch("wizard", 5, "2014", name: "Foe"), Srd("2014", "mage")], "2014", antimagic));
        var foe = fight.Named("Foe");
        var mage = fight.Named("Mage");
        var slots = Slots(fight, foe);

        Assert.Equal(SpellGate.Fails, fight.GateSpell(mage, [], MonsterCast(Action(mage, "Fireball"))));
        Assert.False(fight.Named("Wizard").ReactionAvailable);
        Assert.True(foe.ReactionAvailable);
        Assert.Equal(slots, Slots(fight, foe));
    }

    // ------------------------------------------------------------------------------------------------------------------
    // S41.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// S41: a level 9 wizard facing a build whose only power is a save effect left at the default <c>magical</c> never counters
    /// it (a build feature is a spell for Counterspell only with the <c>spell</c> property, which only attacks carry), so the
    /// fight's numbers equal A3's last commit's (<see cref="CounterspellNeutralityTests"/>, committed on that engine). The
    /// same holds for a build's spell attack, whose site gives no value (AT6). The gate does evaluate the casts in both: a
    /// counterspeller opposes the build.
    /// </summary>
    [Theory]
    [InlineData("burst-save-effect-2014")]
    [InlineData("spell-attack-2024")]
    public void S41_ABuildsSaveEffectOrSpellAttack_IsNeverCountered_NumbersUnchanged(string name)
    {
        Assert.Equal(CounterspellNeutralityTests.Expected[name],
            AntimagicNeutralityTests.NumbersHash(Simulator.Run(CounterspellNeutralityTests.Fight(name), CounterspellNeutralityTests.Seed(name))));

        var fight = new Fight(SimulationPreparation.Prepare(CounterspellNeutralityTests.Fight(name)).Setup);
        for (ulong seed = 1; seed <= 100; seed++)
        {
            fight.Run(seed);
        }

        Assert.True(fight.CounterEvaluations > 0);
        Assert.Equal(0, fight.CounterspellsCast);
    }
}
