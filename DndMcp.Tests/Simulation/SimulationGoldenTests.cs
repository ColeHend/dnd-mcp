using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DndMcp.Domain.Simulation;
using DndMcp.Domain.Simulation.Archetypes;
using DndMcp.Tests.Srd.Combatants;
using Xunit;

namespace DndMcp.Tests.Simulation;

/// <summary>
/// Invariant: a fight that is not seeded from a live state (no <see cref="CombatantStart"/>, no <see cref="FightResume"/>,
/// not in a lair) runs exactly as it did before Phase 7 added seeding (contract §11.5 "an unseeded spec is byte-identical
/// to today"). Each scenario's serialized reports — every probability, mean, histogram, resource count and the replayed
/// fight's full combat log, which records every die rolled — are hashed, and the hashes were taken on the stage-1 base
/// BEFORE any seeding code existed. Seeding touches the hot path (Begin, the first round, the tallies' start HP), so a
/// shifted random draw or a changed tally anywhere shows up here.
///
/// <para>
/// <b>When a deliberate engine change moves these</b>, run the tests, check that the change explains every moved hash, and
/// paste the new values from the failure messages; never update them to make an unexplained difference pass.
/// </para>
/// </summary>
public sealed class SimulationGoldenTests
{
    // Stage 3, srd-2014 and srd-2024, settled once by FEAT-PIN P1: each lane's share of the move (the hashes are of whole reports,
    // so a share is the lane's own re-take, in order; the values are 2014 / 2024 from the 0.7.2 hashes BDD89763 / E596DCCC):
    //   FEAT-N (monster reading F1-F3, F5, F7, F8):  0EA2279A / 4660AA76 (35 and 24 fewer not_modelled warnings, 21 and 13 more approximated);
    //   FEAT-S (spells F4, Counterspell F6; its own content/overrides): 5E4D2E20 / C48F2671, on top of N;
    //   FEAT-E (the engine for F1-F3, F5, F7): none alone (no normalizer emitted its features until N), it moves these hashes only with N's data;
    //   the wave 1 merge's follow-up fix (a charge's follow-up valued with the charge spent): FCEECA98 / 8E234767 with the merged data;
    //   FEAT-PIN Q1-Q3 (save-kind drains simulated: 2024 wight, vampire forms and spawn, both succubi; a monster recasts a concentration
    //   spell that holds nothing; Fear, Dominate and Power Word Stun valued by their expected length, so the 2014 lich casts Power Word Stun):
    //   BAFD1515 / 649C20D4, the hashes below;
    //   FEAT-PIN P1: no move (the gap classifier reads only the caveat, which is not serialized; the combatant view is not a simulation input);
    //   FEAT-PIN after-check fixes FP2 (Dominate valued by a save once a round, not its 10 rounds) and FP7 (no drain on a dead target): 8197032C / EA14A6E5, the hashes below.
    //   (FP1, a carried concentration field, touches no SRD fight: the srd scenarios carry no antimagic.)
    // The other scenarios use hand-made stat blocks and did not move. Warning counts, 2014 / 2024, before -> after the whole stage:
    // not_modelled 211 -> 176 / 180 -> 125, approximated 96 -> 123 / 116 -> 144 (MonsterNormalizerCoverageTests).
    /// <summary>
    /// The hashes taken on the stage-1 base (before seeding), per scenario. Re-taken in Stage 1 (0.7.1, 1.4) for text only:
    /// the reports' assumption lines and one policy meaning were worded shorter to pay for the header's new lines; with
    /// Assumptions and Policies blanked, every scenario's serialized reports hashed the same before and after. srd-2014 and
    /// srd-2024 also moved for lane M's monster fixes (1.10), which remove stat-block warnings the reports carry: the
    /// merged reports equal the base's but for lane M's Warnings and lane S's Assumptions and Policies (checked report by
    /// report at the Stage 1 merge; empty InputNotes are left out of the JSON).
    /// <para>
    /// <b>Stage 2 (0.7.2), the final re-baseline (lane CAL, C4).</b> Only dragon and archetypes moved, because only they
    /// fight party archetypes (dragon's level 15 fighter, cleric, wizard and barbarian are archetypes, so five goldens are
    /// archetype-free, not six). Every Stage 2 mechanic is archetype-only, reached through internal traits (S2-D3), and
    /// the five others are byte-identical to 0.7.1 (stage2-base). What moved them, by lane: MARTIAL (Reckless Attack, Brutal
    /// Strike, Uncanny Dodge, Evasion, Indomitable, Rage's gating); WIRE, which switched on the casters' slot plans (new
    /// routine and SharedRules text and new fights) built on SLOTS' slot pools, upcasting, Shield and one-slot rules and
    /// SPELLS' tables, neither of which moved a hash alone; FORM's Wild Shape (archetypes only: dragon has no druid); ALLY Bless,
    /// Bardic Inspiration and Aura of Protection (archetypes only: dragon has no bard, paladin or cleric below 5); ANTI
    /// archetype Counterspell (text alone here: neither fight has an enemy spellcaster); POLISH heals before setups when an
    /// ally is dying (dragon's cleric), Bless targets by attack-roll damage and the level 1-4 routine text (archetypes).
    /// Each lane re-took the two hashes in turn and explained them in its report; the values below are the stage2-w2c tree's,
    /// which CAL's own work (calibration tests, the many-enemies caveat threshold, the version) leaves unchanged: caveats
    /// are not serialized.
    /// </para>
    /// <para>
    /// <b>Stage 3 (DEFLECT, S3-D4).</b> Only archetypes moved (four monks at 1, 5, 11 and 17): the monk's routine and
    /// "Not modelled" note changed text (serialized Assumptions) and from level 3 it fights with Deflect Attacks / Deflect Missiles.
    /// </para>
    /// </summary>
    private static readonly Dictionary<string, string> Golden = new(StringComparer.Ordinal)
    {
        ["skirmish"] = "AB74CCCAD22EA45BDE638EEC9C45E50D7339130C39866192CA732231534AC0CE",
        ["dragon"] = "9C247335C54AE45FA6689C5198456B7C4B99352626EAC75EFB0E012735F39133",
        ["compare"] = "A8AE39F4F1549A7C0AC135E178BA33E89640860E23B5E9D5B29E9A67B3D96CEA",
        ["surprise-precision"] = "AB3ED39DACB12AF82FBC77B1CB95E1F3D72C89184F66600927573DFC37FDF98B",
        ["archetypes"] = "3FD3E78B76FAE2D89523C448E4B1F1C1FC32537E9DB7E3F67B8887762DE5A791",
        ["srd-2014"] = "8197032C57543FCADD01F788DFC527320739388B4F4AD3482F31E67456A26241",
        ["srd-2024"] = "EA14A6E570CE0C6A726CF244D0C83780425007E9A294E54520723488843E3CEA",
    };

    public static IEnumerable<object[]> Scenarios() => Golden.Keys.Select(k => new object[] { k });

    [Theory]
    [MemberData(nameof(Scenarios))]
    public void Run_UnseededSpec_ByteIdenticalToThePhase6Engine(string scenario)
    {
        var hash = Hash(Reports(scenario));
        Assert.True(Golden[scenario] == hash, $"{scenario}: the serialized reports hash to {hash}, not {Golden[scenario]}.");
    }

    private static string Hash(IEnumerable<SimulationReport> reports)
    {
        var text = new StringBuilder();
        foreach (var report in reports)
        {
            text.Append(JsonSerializer.Serialize(report)).Append('\n');
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    private static readonly SimulationCombatant TempHpBuild = SimKit.Pc("""
        { "name": "Warden", "edition": "2014", "level": 6, "abilities": {"str": 16, "con": 16},
          "attacks": [{ "name": "Longsword", "count": 2, "damage": "1d8", "damage_type": "slashing", "properties": ["melee"] }],
          "modifiers": [{ "kind": "temp_hp", "name": "Armor of Agathys", "amount": 10 }] }
        """, hp: 52, ac: 17, name: "Warden");

    private static readonly SimulationCombatant Hexer = SimKit.Pc("""{ "name": "Warlock", "preset": "warlock_baseline", "level": 5 }""", hp: 38, ac: 13, name: "Warlock");

    private static IEnumerable<SimulationReport> Reports(string scenario) => scenario switch
    {
        "skirmish" =>
        [
            Simulator.Run(SimKit.Spec(
                [SimKit.Pc(SimKit.Fighter2024, hp: 44, ac: 18, name: "Fighter", count: 2)],
                [SimKit.Monster(TestStatBlocks.Goblin, count: 3), SimKit.Monster(TestStatBlocks.Wolf, count: 2), SimKit.Monster(TestStatBlocks.Troll)],
                iterations: 3_000, enemyHp: "roll", replay: 3), 42),
        ],
        "dragon" =>
        [
            Simulator.Run(SimKit.Spec(
                [
                    new SimulationCombatant(new CombatantSpec { Archetype = "fighter", Level = 15, Edition = "2014" }),
                    new SimulationCombatant(new CombatantSpec { Archetype = "cleric", Level = 15, Edition = "2014" }),
                    new SimulationCombatant(new CombatantSpec { Archetype = "wizard", Level = 15, Edition = "2014" }),
                    new SimulationCombatant(new CombatantSpec { Archetype = "barbarian", Level = 15, Edition = "2014" }),
                    TempHpBuild,
                ],
                [SimKit.Monster(TestStatBlocks.AdultRedDragon), SimKit.Monster(TestStatBlocks.Zombie, count: 2)],
                iterations: 1_500, replay: 1, edition: "2014",
                policies: new PolicySpec { Enemies = "break_concentration", LegendaryResistance = "always" }), 7),
        ],
        "compare" =>
        [
            Simulator.Run(SimKit.Spec(
                [SimKit.Pc(SimKit.Fighter2024, hp: 44, ac: 18, name: "Fighter"), Hexer],
                [SimKit.Monster(TestStatBlocks.Ogre, count: 2)],
                iterations: 2_000, replay: 5,
                compare: new CompareSpec
                {
                    Member = 1,
                    Feature = SimKit.Feature("""{ "name": "Third attack", "attacks": [{ "name": "Greatsword", "count": 3, "damage": "2d6", "damage_type": "slashing", "properties": ["melee", "heavy", "two-handed"] }] }"""),
                }), 8),
        ],
        "surprise-precision" =>
        [
            Simulator.Run(SimKit.Spec(
                [SimKit.Pc(SimKit.Fighter2024, hp: 44, ac: 18, name: "Fighter", count: 2), Hexer],
                [SimKit.Monster(TestStatBlocks.Goblin, count: 4), SimKit.Monster(TestStatBlocks.Ogre)],
                edition: "2014", surprise: "enemies", precision: 0.02, replay: 2), 11),
            Simulator.Run(SimKit.Spec(
                [SimKit.Pc(SimKit.Fighter2024, hp: 44, ac: 18, name: "Fighter", count: 2)],
                [SimKit.Monster(TestStatBlocks.Goblin, count: 4)],
                edition: "2024", surprise: "party", iterations: 1_000, policies: new PolicySpec { PcsWinTies = true, FinishDowned = true }), 12),
        ],
        "archetypes" =>
            from name in ArchetypeCatalog.Names
            from edition in new[] { "2014", "2024" }
            from level in new[] { 1, 5, 11, 17 }
            select Simulator.Run(SimKit.Spec(
                [new SimulationCombatant(new CombatantSpec { Archetype = name, Level = level, Edition = edition, Count = 2 })],
                [SimKit.Monster(level < 5 ? TestStatBlocks.Goblin : TestStatBlocks.Troll, count: level < 5 ? 3 : 1 + (level / 6))],
                iterations: 40, roundCap: 12, replay: 1, enemyHp: "roll"), (ulong)(level * 31)),
        "srd-2014" => Srd("2014"),
        "srd-2024" => Srd("2024"),
        _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, null),
    };

    /// <summary>Every shipped SRD monster of an edition, a pair against a mixed party (temp HP, Hex, healing, a save effect held by concentration).</summary>
    private static IEnumerable<SimulationReport> Srd(string edition)
    {
        var party = new List<SimulationCombatant>
        {
            SimKit.Pc(SimKit.Fighter2024, hp: 90, ac: 18, name: "Fighter", count: 2),
            TempHpBuild,
            Hexer,
            SimKit.Pc("""
                { "name": "Cleric", "edition": "2024", "level": 9, "abilities": {"wis": 18},
                  "attacks": [{ "name": "Mace", "damage": "1d6", "damage_type": "bludgeoning", "properties": ["melee"] }],
                  "modifiers": [{ "kind": "heal", "name": "Healing Word", "dice": "2d4", "amount": "wis", "action_cost": "bonus_action", "resource": {"uses": 3, "per": "long_rest"} },
                                { "kind": "save_effect", "name": "Hold Monster", "ability": "wis", "dc": 16, "condition": "paralyzed", "concentration": true, "resource": {"uses": 1, "per": "long_rest"} }] }
                """, hp: 60, ac: 18, name: "Cleric"),
        };

        var seed = 1UL;
        foreach (var block in CorrectedSrd.Shipped.StatBlocks(edition))
        {
            yield return Simulator.Run(SimKit.Spec(party, [SimKit.Monster(block, count: 2)], iterations: 16, roundCap: 8, replay: 2, enemyHp: "roll",
                policies: new PolicySpec { Enemies = "healer_first", LegendaryResistance = "conditions" }), seed++);
        }
    }
}
