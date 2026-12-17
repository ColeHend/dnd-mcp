using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using DndMcp.Domain.Simulation;
using DndMcp.Tests.Srd.Combatants;
using Xunit;

namespace DndMcp.Tests.Simulation.Stage2;

/// <summary>
/// Lane ANTI's neutrality proof (contract 4.3b, A1 tests; decision 48). Anti-magic fields are opt-in: with no input, no
/// number may move. These six fights were hashed on the engine at <c>stage2-w2</c>, before any ANTI code existed, so the
/// constants below provably come from that engine; no ANTI builder ever changes them.
///
/// <para>
/// Each hash covers a report's <b>numbers</b> only (outcome counts, rounds, and per combatant the damage dealt, HP lost,
/// kills, drops, deaths and resources used), not its text, so a wording change elsewhere cannot hide a moved number.
/// </para>
///
/// <para>
/// The fights pair no wizard, sorcerer or warlock of level 5 or higher with an opponent that casts a spell (fight 6's save
/// effect has no <c>spell</c> property, so it is not a spell for Counterspell, decision 53), so archetype Counterspell
/// (A4) never fires in them and the hashes hold through all four builders.
/// </para>
/// </summary>
public sealed class AntimagicNeutralityTests
{
    private const int Fights = 200;

    /// <summary>
    /// Taken on <c>stage2-w2</c> (7c07ef4). Never edit these for antimagic's sake. Lane POLISH (4.3c lets it, where an item
    /// changes the fight) re-took two: 1 for P4 (its cleric, druid and bard heal a dying ally before their setups; was
    /// 711692AF…749740D), and 3 for P4 and P5 (the level 3 cleric heals first, and ranks Bless targets by attack-roll
    /// damage; was 9E218404…1DAEA913). With an empty antimagic each still equals the run without it.
    ///
    /// <para>
    /// Stage 3 lane FEAT-S re-took three, each on purpose and each still equal with an empty antimagic. 1: the 2024 lich's
    /// legendary Frightening Gaze casts Fear (F4: Frightened, loses its turns), and its Protective Magic is a working
    /// Counterspell (F6); was 40EA7A6C…1644D1. 3: the 2014 mage's Counterspell is a stat block reaction now (F6: it counters
    /// the cleric's and the wizard's spells it can, and the fight's resource list gains it); was EEBA57F5…FCE49B. 4: the two
    /// 2024 mages' Protective Magic gains its Counterspell beside Shield (F6), which adds its use to the resource list the
    /// hash covers (no party spell is there to counter, so the fight itself is the same dice); was 192BE30E…E54F04. Fight 4
    /// is also DEFLECT's to re-take if its monk's Deflect moves it, which the merge settles. Fight 1 moved again in wave 2 (FEAT-PIN,
    /// Q2 and Q3): the 2024 lich recasts a Fear that holds nothing and values its turn-costing spells by their expected length;
    /// was 9F8E84C6…BBB5FB9ABDBF. Fights 2-5 and the equality of an empty antimagic with none did not move.
    /// </para>
    /// </summary>
    private static readonly Dictionary<string, string> Expected = new(StringComparer.Ordinal)
    {
        ["1-casters-2024-vs-lich"] = "D021E26F9EF88D97E5FE34CD352E36DE973B6D10ED090E4B30F70B6DD5949CAB",
        ["2-casters-2014-vs-giants"] = "825E69F5A050CD379A9E391049026FEBE04EA2C4F829B0626AD66858CC67A9A1",
        ["3-low-2014-vs-mage"] = "F8D14394B208ECB4D45C459CC412775CBD3356809BCAA6B3ED470F2649153A66",
        ["4-martials-2024-vs-mages"] = "789A3EDEC8230F4AC3CE97CBB10E9FA40BF0BC754A03114D4F5A92376694B40D",
        ["5-skirmish-builds"] = "28C65607D4405E21B053A88BC234A54D43C5E28D460F2653F0951A074C8ECB64",
        ["6-casters-2014-vs-build-power"] = "3508CE96539ACF5412B02D2B839460F031069263D94128E186536F51E46F1061",
    };

    public static IEnumerable<object[]> Names() => Expected.Keys.Select(k => new object[] { k });

    [Theory]
    [MemberData(nameof(Names))]
    public void Run_WithoutAntimagic_NumbersEqualTheStage2W2Engine(string name)
    {
        var hash = NumbersHash(Simulator.Run(Fight(name), Seed(name)));
        Assert.True(Expected[name] == hash, $"{name}: the report's numbers hash to {hash}, not {Expected[name]}.");
    }

    /// <summary>
    /// An empty <c>antimagic</c> (no field, no creature trait; contract A1.4: "accepted and changes nothing") gives the same
    /// numbers as none. <see cref="SimulationSpec.Antimagic"/> is init-only, so the fight's spec is given it by reflection.
    /// </summary>
    [Theory]
    [MemberData(nameof(Names))]
    public void Run_WithAnEmptyAntimagic_NumbersEqualTheStage2W2Engine(string name)
    {
        var spec = Fight(name);
        typeof(SimulationSpec).GetProperty(nameof(SimulationSpec.Antimagic))!.SetValue(spec, new AntimagicSpec { Fields = [], Creatures = [] });

        var hash = NumbersHash(Simulator.Run(spec, Seed(name)));
        Assert.True(Expected[name] == hash, $"{name} with an empty antimagic: the report's numbers hash to {hash}, not {Expected[name]}.");
    }

    internal static ulong Seed(string name) => 9_000UL + (ulong)(name[0] - '0');

    internal static SimulationSpec Fight(string name) => name switch
    {
        // Monster spells; no counterspeller on the party.
        "1-casters-2024-vs-lich" => SimKit.Spec(
            [Arch("cleric", 5, "2024"), Arch("druid", 5, "2024"), Arch("bard", 5, "2024"), Arch("paladin", 5, "2024")],
            [Srd("2024", "lich"), Srd("2024", "zombie", 4)],
            iterations: Fights, edition: "2024"),
        // Counterspellers on the party; no monster casts a spell.
        "2-casters-2014-vs-giants" => SimKit.Spec(
            [Arch("wizard", 9, "2014"), Arch("sorcerer", 9, "2014"), Arch("warlock", 9, "2014"), Arch("ranger", 9, "2014")],
            [Srd("2014", "hill-giant", 2), Srd("2014", "ogre", 2)],
            iterations: Fights, edition: "2014"),
        // Bless and a monster caster; the wizard is below level 5.
        "3-low-2014-vs-mage" => SimKit.Spec(
            [Arch("cleric", 3, "2014"), Arch("wizard", 3, "2014"), Arch("fighter", 3, "2014"), Arch("rogue", 3, "2014")],
            [Srd("2014", "mage")],
            iterations: Fights, edition: "2014"),
        // Rage and monk strikes; no party spells.
        "4-martials-2024-vs-mages" => SimKit.Spec(
            [Arch("monk", 11, "2024"), Arch("barbarian", 11, "2024"), Arch("fighter", 11, "2024"), Arch("rogue", 11, "2024")],
            [Srd("2024", "mage", 2)],
            iterations: Fights, edition: "2024"),
        // The skirmish golden's fight (builds only).
        "5-skirmish-builds" => SimKit.Spec(
            [SimKit.Pc(SimKit.Fighter2024, hp: 44, ac: 18, name: "Fighter", count: 2)],
            [SimKit.Monster(TestStatBlocks.Goblin, count: 3), SimKit.Monster(TestStatBlocks.Wolf, count: 2), SimKit.Monster(TestStatBlocks.Troll)],
            iterations: Fights, enemyHp: "roll"),
        // Counterspellers facing a build's magical non-spell power: a save effect left at the default "magical" and an
        // attack without the spell property (S41).
        "6-casters-2014-vs-build-power" => SimKit.Spec(
            [Arch("wizard", 9, "2014"), Arch("sorcerer", 9, "2014"), Arch("warlock", 9, "2014"), Arch("fighter", 9, "2014")],
            [SimKit.Pc(Pyromancer, hp: 150, ac: 16, name: "Pyromancer")],
            iterations: Fights, edition: "2014"),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };

    private const string Pyromancer =
        """
        { "name": "Pyromancer", "edition": "2014", "level": 9, "abilities": {"str": 16, "dex": 14, "con": 16, "cha": 16},
          "attacks": [{ "name": "Claw", "count": 2, "damage": "1d8", "damage_type": "slashing", "properties": ["melee"] }],
          "modifiers": [{ "kind": "save_effect", "name": "Fire Burst", "ability": "dex", "dc": 15, "dice": "6d6", "type": "fire",
                          "targets": 2, "resource": {"uses": 2, "per": "long_rest"} }] }
        """;

    private static SimulationCombatant Arch(string archetype, int level, string edition) =>
        new(new CombatantSpec { Archetype = archetype, Level = level, Edition = edition });

    private static SimulationCombatant Srd(string edition, string slug, int? count = null) =>
        SimKit.Monster(CorrectedSrd.Shipped.StatBlock(edition, slug), count: count);

    /// <summary>A SHA-256 of the report's numbers, written with round-trip formatting in a fixed order.</summary>
    internal static string NumbersHash(SimulationReport report)
    {
        var text = new StringBuilder();
        void Add(string label, object value) =>
            text.Append(label).Append('=').Append(value switch
            {
                double d => d.ToString("R", CultureInfo.InvariantCulture),
                IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
                _ => value.ToString(),
            }).Append('\n');
        void Share(string label, Proportion p) => Add(label, $"{p.Count}/{p.Total}");
        void Mean(string label, MeanEstimate m)
        {
            Add(label, m.Mean);
            Add(label + ".se", m.StandardError);
            Add(label + ".n", m.Samples);
        }

        Share("wins", report.PartyWins);
        Share("defeated", report.PartyDefeated);
        Share("draw", report.Draw);
        Share("death", report.AnyPartyDeath);
        Share("dying", report.AnyPartyDying);
        Mean("rounds", report.Rounds.Mean);
        Add("rounds.p50", report.Rounds.P50);
        Add("rounds.p90", report.Rounds.P90);
        Add("rounds.hist", string.Join(",", report.Rounds.Histogram));
        foreach (var c in report.Combatants)
        {
            var p = c.Name + ".";
            Add(p + "count", c.Count);
            Add(p + "maxhp", c.MaxHp);
            Add(p + "dropped", $"{c.DroppedToZero.Count}/{c.DroppedToZero.Total}");
            Add(p + "dead", $"{c.DeadAtEnd.Count}/{c.DeadAtEnd.Total}");
            Add(p + "dying", $"{c.DyingAtEnd.Count}/{c.DyingAtEnd.Total}");
            Mean(p + "hplost", c.HpLost);
            Add(p + "hplost.p50", c.HpLostP50);
            Add(p + "hplost.p90", c.HpLostP90);
            Mean(p + "dealt", c.DamageDealt);
            Mean(p + "dealt.eff", c.DamageDealtEffective);
            Mean(p + "taken", c.DamageTaken);
            Mean(p + "taken.eff", c.DamageTakenEffective);
            Mean(p + "kills", c.Kills);
            foreach (var r in c.Resources)
            {
                Add(p + "res." + r.Name, $"{r.Available}:{r.MeanUsed.ToString("R", CultureInfo.InvariantCulture)}");
            }

            Add(p + "lr", c.LegendaryResistanceSpent ?? -1);
            Add(p + "la", c.LegendaryActions ?? -1);
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }
}
