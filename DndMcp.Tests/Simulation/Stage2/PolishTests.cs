using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DndMcp.Domain.Simulation;
using DndMcp.Domain.Simulation.Archetypes;
using Xunit;
using static DndMcp.Tests.Simulation.Stage2.CounterspellTests;

namespace DndMcp.Tests.Simulation.Stage2;

/// <summary>
/// Lane POLISH (contract 4.3c, wave 2c): the fixes the wave 1, 2 and 2b checks found, landed before CAL measures. Each test
/// names its item (P1-P12) and the finding it closes.
/// </summary>
public sealed class PolishTests
{
    private static int Slots(Fight fight, Creature c) => Enumerable.Range(1, 9).Sum(l => fight.SlotsLeft(c, l));

    private static string Hash(SimulationReport report) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(report))));

    // ------------------------------------------------------------------------------------------------------------------
    // P1. Legendary Resistance against Counterspell (S2-D6, the user's decision; AC1, AC2).
    // 2024 5e-SRD-Spells.json "counterspell": "The creature makes a Constitution saving throw. On a failed save, the spell
    // dissipates with no effect"; 2024 5e-SRD-Monsters.json "lich", Legendary Resistance: "If the lich fails a saving throw,
    // it can choose to succeed instead." A GM spends a use to keep a big spell from being stopped, so the default policy now
    // spends one on a failed Counterspell save when the spell is 3rd level or higher. 2014 Counterspell has no save.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// P1: a 2024 Lich that fails its save against a Counterspell resists it under the default policy when its spell is 3rd
    /// level or higher (a use is spent and the spell resolves), and keeps its uses against a lower one (the spell is
    /// stopped). Driven through the cast itself, since the counter policy no longer chooses to counter a 3rd-level spell
    /// while a use is left (the next test).
    /// </summary>
    [Theory]
    [InlineData(3, true)]
    [InlineData(5, true)]
    [InlineData(2, false)]
    [InlineData(1, false)]
    public void Edition2024_ALichResists_ACounterOnA3rdLevelOrHigherSpell_NotOnALowerOne(int level, bool resists)
    {
        for (ulong seed = 1; seed <= 300; seed++)
        {
            var fight = Scripted.Begin(Spec([Arch("wizard", 5, "2024", name: "Wizard")], [CounterspellTests.Srd("2024", "lich")], "2024"), seed);
            var lich = fight.Named("Lich");
            var wizard = fight.Named("Wizard");
            var log = new CombatLog(1_000_000);
            fight.Begin(seed, log);
            var stopped = fight.CastCounterspell(wizard, lich, new SpellCastInfo(level, SpellCastKind.Damage, 1_000, false, true, -1, null), 3);
            var text = log.Finish(string.Empty);
            if (!text.Contains("vs DC 15 → failure", StringComparison.Ordinal))
            {
                continue;
            }

            Assert.Equal(resists ? 1 : 0, lich.LegendaryResistanceSpent);
            Assert.Equal(!resists, stopped);
            Assert.True(resists == text.Contains($"Lich uses Legendary Resistance ({lich.T.LegendaryResistance - 1} left): success", StringComparison.Ordinal), text);
            return;
        }

        Assert.Fail("no seed in 1-300 had the Lich fail its save");
    }

    /// <summary>
    /// P1 (AC2's other half): a counterspeller's chance to stop a spell counts the caster's uses left. A wizard does not
    /// counter a 2024 Lich's 3rd-level or higher spell while the Lich has a use it would spend under the default policy (no
    /// slot, no reaction), and counters it once the uses are gone.
    /// </summary>
    [Fact]
    public void Edition2024_AWizard_SpendsNoSlotCounteringALichWithUsesLeft_AndCountersOnceTheyAreGone()
    {
        var fight = Scripted.Begin(Spec([Arch("wizard", 5, "2024", name: "Wizard")], [CounterspellTests.Srd("2024", "lich")], "2024"));
        var lich = fight.Named("Lich");
        var wizard = fight.Named("Wizard");
        var spell = lich.T.Actions.Concat(lich.T.Limited).First(a => a.IsSpell && a.Source.SpellLevel >= 3);
        var slots = Slots(fight, wizard);

        Assert.Equal(SpellGate.Resolves, fight.GateSpell(lich, [wizard], MonsterCast(spell)));
        Assert.Equal(slots, Slots(fight, wizard));
        Assert.True(wizard.ReactionAvailable);
        Assert.Equal(0, fight.CounterspellsCast);

        lich.LegendaryResistanceLeft = 0;
        fight.GateSpell(lich, [wizard], MonsterCast(spell));
        Assert.Equal(1, fight.CounterspellsCast);
        Assert.Equal(slots - 1, Slots(fight, wizard));
    }

    /// <summary>
    /// P1: below 3rd level the default policy keeps the uses, so the wizard counters a 2014 Lich's Magic Missile (1st) in a
    /// 2024 fight, and a failed save stops it with every use kept; its Fireball (3rd) it leaves alone.
    /// </summary>
    [Fact]
    public void Edition2024_TheDefault_CountersALichsMagicMissile_NotItsFireball()
    {
        for (ulong seed = 1; seed <= 300; seed++)
        {
            var fight = Scripted.Begin(Spec([Arch("wizard", 5, "2024", name: "Wizard")], [CounterspellTests.Srd("2014", "lich")], "2024"), seed);
            var lich = fight.Named("Lich");
            var wizard = fight.Named("Wizard");
            Assert.Equal(SpellGate.Resolves, fight.GateSpell(lich, [wizard], MonsterCast(Action(lich, "Fireball"))));
            Assert.Equal(0, fight.CounterspellsCast);

            var gate = fight.GateSpell(lich, [wizard], MonsterCast(Action(lich, "Magic Missile")));
            Assert.Equal(1, fight.CounterspellsCast);
            if (gate == SpellGate.Resolves)
            {
                continue;
            }

            Assert.Equal(0, lich.LegendaryResistanceSpent);
            Assert.Equal(lich.T.LegendaryResistance, lich.LegendaryResistanceLeft);
            return;
        }

        Assert.Fail("no seed in 1-300 had the Lich fail its save");
    }

    /// <summary>
    /// P1: <c>legendary_resistance "never"</c> keeps today's numbers. Four level 13 counterspellers and martials against a
    /// 2024 Lich: the whole serialized report hashes as it did at <c>stage2-w2b</c>, before the change.
    /// Re-taken in Stage 3 (FEAT-S): the 2024 Lich now casts its own Counterspell, so the report hash moved; the policy is still inert.
    /// </summary>
    [Fact]
    public void Edition2024_Never_KeepsTheNumbers()
    {
        var spec = Spec([Arch("wizard", 13, "2024"), Arch("sorcerer", 13, "2024"), Arch("fighter", 13, "2024"), Arch("rogue", 13, "2024")],
            [CounterspellTests.Srd("2024", "lich")], "2024", policies: new PolicySpec { LegendaryResistance = "never" }, iterations: 400);

        Assert.Equal("92DB0D2DBEE27D1EE9D86DDC46D192B646E031A097DBF8B550D77D041E17DBDA", Hash(Simulator.Run(spec, 13))); // Stage 3 wave 2: FEAT-PIN Q2 (the lich recasts an empty Fear) and Q3 (turn-costing spells valued by their length); wave 1 merge was 2EE9FC23…
    }

    /// <summary>
    /// P1: the policy's echo names the Counterspell clause only where it can apply (a 2024 fight, a creature with
    /// Legendary Resistance casting a spell of 3rd level or higher, and a counterspeller against it); elsewhere the text is
    /// unchanged, as the goldens that hash it require.
    /// </summary>
    [Theory]
    [InlineData("2024", "wizard", "lich", true)]
    [InlineData("2014", "wizard", "lich", false)]
    [InlineData("2024", "fighter", "lich", false)]
    [InlineData("2024", "wizard", "adult-red-dragon", true)] // the 2024 dragon casts Fireball once a day
    [InlineData("2014", "wizard", "adult-red-dragon", false)]
    public void Edition2024_ThePolicyEcho_NamesCounterspell_OnlyWhereItApplies(string edition, string member, string monster, bool named)
    {
        var report = Simulator.Run(Spec([Arch(member, 5, edition)], [CounterspellTests.Srd(edition, monster)], edition, iterations: 10), 1);
        var echo = report.Policies.Single(p => p.Name == "legendary_resistance");

        Assert.Equal(named
            ? "spent when a failed save would impose a condition, drop it to 0 HP or counter its spell of 3rd level or higher"
            : "spent when a failed save would impose a condition or drop it to 0 HP", echo.Meaning);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // P4. Heals before Bless when an ally is dying (check AL6).
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// P4: a cleric whose ally is at 0 HP heals it before Bless. Cast first, Bless would make the spells-per-turn rule
    /// refuse the heal (2024: one slot a turn; 2014: no bonus-action spell after a levelled Action spell), leaving the ally
    /// down a round (before the fix: "casts Bless (Action) (1st-level slot) on Cleric, Barbarian, Rogue" and no heal). With
    /// nobody down the cleric still opens with Bless.
    /// </summary>
    [Theory]
    [InlineData("2014")]
    [InlineData("2024")]
    public void Heals_ComeBeforeBless_WhenAnAllyIsAt0Hp(string edition)
    {
        var party = new[]
        {
            Arch("cleric", 3, edition, name: "Cleric"), Arch("fighter", 3, edition, name: "Fighter"), Arch("barbarian", 3, edition, name: "Barbarian"),
            Arch("rogue", 3, edition, name: "Rogue"), Arch("ranger", 3, edition, name: "Ranger"),
        };
        var enemies = new[] { SimKit.Monster(TestStatBlocks.Sandbag(ac: 10)) };

        var fight = Scripted.Begin(party, enemies, edition: edition);
        var log = new CombatLog(1_000_000);
        fight.Begin(1, log);
        var fighter = fight.Named("Fighter");
        fight.ApplyDamage(null, fighter, Scripted.Damage(fighter.Hp), false, false, false, false, false);
        Assert.True(fighter.Down && !fighter.Dead);

        fight.TakeTurn(fight.Named("Cleric"));

        var text = log.Finish(string.Empty);
        Assert.Contains("Healing Word: Fighter regains", text, StringComparison.Ordinal);
        Assert.True(fighter.Hp > 0, text);
        Assert.False(fighter.Down, text);
        Assert.DoesNotContain("casts Bless", text, StringComparison.Ordinal);

        var fresh = Scripted.Begin(party, enemies, edition: edition);
        var freshLog = new CombatLog(1_000_000);
        fresh.Begin(1, freshLog);
        fresh.TakeTurn(fresh.Named("Cleric"));
        Assert.Contains("casts Bless", freshLog.Finish(string.Empty), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // P10. Objects and smites (checks AX1, AX3).
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// P10 (AX1): Graze ("misses a creature"), Vex ("hit a creature") and Sneak Attack ("one creature you hit") do not
    /// apply to an object, as Cleave does not. Over 40 logged fights the fighter's misses on the Set Stone deal nothing, the
    /// rogue's hits on it add no Sneak Attack and give no Vex; against the Ogre all three still happen.
    /// </summary>
    [Fact]
    public void Objects_TakeNoGraze_NoVex_NoSneakAttack()
    {
        var spec = Spec([Arch("cleric", 8, "2024", name: "Cleric"), Arch("fighter", 8, "2024", name: "Fighter"), Arch("rogue", 8, "2024", name: "Rogue")],
            [CounterspellTests.Srd("2024", "ogre", name: "Ogre", hp: 400)], "2024",
            """{"fields": [{"name": "Set Stone", "kind": "check", "dc": 15, "object": {"side": "enemies", "position": "front", "ac": 12, "hp": 120}}]}""");
        var (stoneGraze, ogreGraze, stoneSneak, ogreSneak, stoneVex, ogreVex, stoneAttacks) = (0, 0, 0, 0, 0, 0, 0);
        for (ulong seed = 1; seed <= 40; seed++)
        {
            var fight = new Fight(SimulationPreparation.Prepare(spec).Setup);
            var log = new CombatLog(1_000_000);
            fight.Run(seed, log);
            var lines = log.Finish(string.Empty).Split('\n');
            for (var i = 0; i + 1 < lines.Length; i++)
            {
                var stone = lines[i].Contains(" vs Set Stone: d20", StringComparison.Ordinal);
                var ogre = lines[i].Contains(" vs Ogre: d20", StringComparison.Ordinal);
                if (!stone && !ogre)
                {
                    continue;
                }

                stoneAttacks += stone ? 1 : 0;
                var graze = lines[i].EndsWith("→ miss", StringComparison.Ordinal) && lines[i + 1].Contains(stone ? "Set Stone takes" : "Ogre takes", StringComparison.Ordinal);
                var sneak = lines[i + 1].Contains("+ Sneak Attack", StringComparison.Ordinal);
                var vex = lines[i].EndsWith("(Vex)", StringComparison.Ordinal);
                (stoneGraze, ogreGraze) = (stoneGraze + (stone && graze ? 1 : 0), ogreGraze + (ogre && graze ? 1 : 0));
                (stoneSneak, ogreSneak) = (stoneSneak + (stone && sneak ? 1 : 0), ogreSneak + (ogre && sneak ? 1 : 0));
                (stoneVex, ogreVex) = (stoneVex + (stone && vex ? 1 : 0), ogreVex + (ogre && vex ? 1 : 0));
            }
        }

        Assert.True(stoneAttacks > 20, $"{stoneAttacks} attacks on the stone");
        Assert.Equal((0, 0, 0), (stoneGraze, stoneSneak, stoneVex));
        Assert.True(ogreGraze > 0 && ogreSneak > 0 && ogreVex > 0, $"against the Ogre: Graze {ogreGraze}, Sneak Attack {ogreSneak}, Vex {ogreVex}");
    }

    /// <summary>
    /// P10 (AX3): a 2024 paladin's smite at a creature that absorbs spells of 1st level is weighed, and paid, at a level past
    /// the absorber. It was weighed at its base level (worth 0 at every slot level under a valued policy) and paid at the
    /// lowest level that kills, so against a creature a 1st-level smite would drop, the slot went into the absorber. Over 40
    /// logged fights against a 15-HP absorber, every smite is paid with a 2nd-level slot and none is absorbed.
    /// </summary>
    [Fact]
    public void Smite_AtAnAbsorber_IsPaidPastItsLevel()
    {
        var spec = Spec([Arch("paladin", 5, "2024", name: "Paladin")], [CounterspellTests.Srd("2024", "ogre", name: "Absorber", hp: 15)], "2024",
            """{"creatures": [{"name": "Absorber", "absorbs_spells": {"max_level": 1, "temp_hp": 5}}]}""");
        var smites = new List<string>();
        var absorbed = 0;
        for (ulong seed = 1; seed <= 40; seed++)
        {
            var fight = new Fight(SimulationPreparation.Prepare(spec).Setup);
            var log = new CombatLog(1_000_000);
            fight.Run(seed, log);
            var lines = log.Finish(string.Empty).Split('\n');
            smites.AddRange(lines.Where(l => l.Contains("+ Divine Smite", StringComparison.Ordinal)));
            absorbed += lines.Count(l => l.Contains("Absorber absorbs the spell", StringComparison.Ordinal));
        }

        Assert.NotEmpty(smites);
        Assert.Equal(0, absorbed);
        Assert.All(smites, l => Assert.DoesNotContain("1st-level slot", l, StringComparison.Ordinal));
        Assert.DoesNotContain(smites, l => l.Contains("free", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------------------------------------------------------
    // P11. Missing tests (checks AC3, AT2, AT3, AT5). AX2 is not testable: see the report.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// P11 (AC3): a 2014 stat block's slot spell under 2024 rules, countered inside a use_actions routine that has paid its
    /// use: <c>Consume</c> charges only the slot (the routine paid the use), and <c>RefundMonsterSlot</c> gives back only the
    /// slot, never the use (B45, S51). No SRD monster has a routine that casts a slot spell with a use of its own, so the
    /// Androsphinx's Flame Strike is given its First Roar's use slot and the routine's payment is set as
    /// <c>Execute</c> sets it.
    /// </summary>
    [Fact]
    public void RefundMonsterSlot_InsideARoutineThatPaid_GivesBackOnlyTheSlot()
    {
        var fight = Scripted.Begin(Spec([Arch("wizard", 5, "2024")], [CounterspellTests.Srd("2014", "androsphinx")], "2024"));
        var sphinx = fight.Named("Androsphinx");
        var flame = Action(sphinx, "Flame Strike");
        flame.UsageSlot = 0;
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        typeof(Fight).GetField("_paidBy", flags)!.SetValue(fight, sphinx.Id);
        typeof(Fight).GetField("_paidSlots", flags)!.SetValue(fight, 1UL);
        var (uses, limited, ready, pool) = (sphinx.UsesLeft[0], sphinx.LimitedUsed[0], sphinx.RechargeReady[0], sphinx.PoolLeft[flame.PoolSlot]);

        typeof(Fight).GetMethod("Consume", flags)!.Invoke(fight, [sphinx, flame]);
        Assert.Equal((uses, limited, ready, pool - 1), (sphinx.UsesLeft[0], sphinx.LimitedUsed[0], sphinx.RechargeReady[0], sphinx.PoolLeft[flame.PoolSlot]));

        Fight.RefundMonsterSlot(sphinx, flame);
        Assert.Equal((uses, limited, ready, pool, 0), (sphinx.UsesLeft[0], sphinx.LimitedUsed[0], sphinx.RechargeReady[0], sphinx.PoolLeft[flame.PoolSlot], sphinx.PoolUsed[flame.PoolSlot]));
    }

    // A martial whose Action is two greatsword swings and whose Bonus Action is a melee spell attack.
    private const string SpiritBladeBuild = """
        {"name": "Blade", "edition": "2024", "level": 5, "abilities": {"str": 18, "cha": 16},
         "attacks": [{"name": "Greatsword", "count": 2, "damage": "2d6", "damage_type": "slashing", "properties": ["melee", "heavy", "two-handed"]},
                     {"name": "Spirit Blade", "action": "bonus_action", "to_hit": {"ability": "cha"}, "damage": "2d8", "damage_type": "force", "properties": ["melee", "spell"]}]}
        """;

    /// <summary>
    /// P11 (AT2): "spells kept from being cast" counts a turn whose Bonus Action spell the full field keeps, though its
    /// Action was a weapon anyway (A1.7: "best Action or Bonus Action option").
    /// </summary>
    [Fact]
    public void KeptCount_CountsABonusActionSpell_WhenTheActionIsAWeapon()
    {
        var fight = Scripted.Begin(Spec([SimKit.Pc(SpiritBladeBuild, hp: 60, ac: 18, name: "Blade")], [CounterspellTests.Srd("2024", "ogre", hp: 500)], "2024",
            """{"fields": [{"kind": "full", "covers": "all"}]}"""));
        var log = new CombatLog(1_000_000);
        fight.Begin(1, log);

        fight.TakeTurn(fight.Named("Blade"));

        var text = log.Finish(string.Empty);
        Assert.Contains("Greatsword (attack) vs Ogre", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Spirit Blade", text, StringComparison.Ordinal);
        Assert.Equal(1, fight.Antimagic!.KeptFromCasting);
    }

    /// <summary>
    /// P11 (AT3): a held bolt (not a fresh cast) about to pick its creature counts as suppressed this fight when an enemy it
    /// could have hit stands inside a full field; a fresh cast does not count there (its cast check does).
    /// </summary>
    [Fact]
    public void Ongoing_AHeldBolt_KeptFromACreatureInAFullField_IsSuppressed()
    {
        var fight = Scripted.Begin(Spec([Arch("druid", 5, "2024", name: "Druid", position: "back")],
            [CounterspellTests.Srd("2024", "ogre", name: "Carrier"), CounterspellTests.Srd("2024", "ogre", name: "Back")], "2024",
            """{"fields": [{"kind": "full", "carried_by": "Carrier"}]}"""));
        var druid = fight.Named("Druid");
        var bolt = druid.Pc!.Build.SaveEffects.First(e => e.Source.Label == "Call Lightning");

        fight.OngoingKeptOut(druid, bolt, fresh: true);
        Assert.Empty(fight.Antimagic!.OngoingNames);

        fight.OngoingKeptOut(druid, bolt, fresh: false);
        Assert.Equal(["Call Lightning"], fight.Antimagic.OngoingNames);
        Assert.True(Assert.Single(fight.Antimagic.OngoingSuppressed));
    }

    /// <summary>
    /// P11 (AT5): the 2024 smite's value at the hit is its dice × the field's factor: the cast check's P(pass) in a check
    /// field (DC 15, so between 0 and 1), 0 in a full field where it cannot be cast, 1 with no field.
    /// </summary>
    [Fact]
    public void SmiteGain_IsTimesTheCastChecksOdds()
    {
        static double SmiteGain(string? antimagic)
        {
            var fight = Scripted.Begin(Spec([Arch("paladin", 5, "2024", name: "Paladin")], [CounterspellTests.Srd("2024", "ogre", hp: 500)], "2024", antimagic));
            var paladin = fight.Named("Paladin");
            var state = paladin.Pc!;
            var r = Array.FindIndex(state.Build.Riders, x => x.Source.Label == "Divine Smite");
            var attack = state.Build.Attacks.First(a => a.Riders.Contains(r));
            return fight.Gain(paladin, state, state.Turn, Fight.OptionKind.Rider, r, attack, LineKind.Action, fight.Named("Ogre"), false, 0);
        }

        var plain = SmiteGain(null);
        var check = SmiteGain("""{"fields": [{"kind": "check", "dc": 15, "covers": "all"}]}""");
        var full = SmiteGain("""{"fields": [{"kind": "full", "covers": "all"}]}""");

        Assert.True(plain > 0);
        Assert.InRange(check, 0.05 * plain, 0.95 * plain);
        Assert.Equal(0, full);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // P12. Cosmetic.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>P12 (check AC4): a level 1-4 wizard, sorcerer or warlock's summary does not name Counterspell, which its plan cannot cast before level 5.</summary>
    [Theory]
    [InlineData("2014")]
    [InlineData("2024")]
    public void Text_CounterspellFrom5_OnlyFromLevel5(string edition)
    {
        foreach (var name in new[] { "wizard", "sorcerer", "warlock" })
        {
            for (var level = 1; level <= 4; level++)
            {
                var summary = ArchetypeCatalog.Build(name, level, edition).Summary;
                Assert.DoesNotContain("Counterspell", summary, StringComparison.Ordinal);
                Assert.Contains(" Not modelled: ", summary, StringComparison.Ordinal);
            }

            Assert.Contains(", Counterspell from 5 (a levelled spell when it pays). Not modelled: ", ArchetypeCatalog.Build(name, 5, edition).Summary, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// P12 (check AX4): with no field nothing can suppress an ongoing spell, so the result line names no suppression
    /// (it used to read "Spirit Guardians suppressed in 0%"). The cleric's Spirit Guardians and the bearer's trait still
    /// give the line.
    /// </summary>
    [Fact]
    public void Line_NoField_NamesNoSuppression()
    {
        var report = Simulator.Run(Spec([Arch("cleric", 8, "2024", name: "Cleric"), Arch("fighter", 8, "2024", name: "Fighter")],
            [CounterspellTests.Srd("2024", "ogre", name: "Brute"), CounterspellTests.Srd("2024", "ogre", name: "Grunt")], "2024",
            """{"creatures": [{"name": "Brute", "hits_end_concentration": true}]}""", iterations: 200), 1);
        var line = Assert.Single(report.RunNotes, n => n.StartsWith("Antimagic creature traits, per fight: ", StringComparison.Ordinal));

        Assert.Contains("hits ended concentration", line, StringComparison.Ordinal);
        Assert.DoesNotContain("suppressed in", line, StringComparison.Ordinal);
    }
}
