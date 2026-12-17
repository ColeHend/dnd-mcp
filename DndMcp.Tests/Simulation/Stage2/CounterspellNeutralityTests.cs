using DndMcp.Domain.Simulation;
using Xunit;

namespace DndMcp.Tests.Simulation.Stage2;

/// <summary>
/// Lane ANTI, builder A4's neutrality proof (contract 4.3b A4 tests, S41; decision 53 and the A2 check's AT6). Counterspell
/// moves numbers without an <c>antimagic</c> input only where a level 5+ wizard, sorcerer or warlock archetype faces an enemy
/// that casts a spell it counters. These fights put counterspellers against builds whose powers it never counters, so their
/// numbers must not move. The constants were taken on A3's last commit (529cd49), before any A4 code existed, and this file
/// was committed alone on that engine, so they provably come from it.
///
/// <list type="bullet">
/// <item><b>A build's save effect</b> left at the default <c>magical</c> (S41): a build feature is a spell for Counterspell
/// only with the <c>spell</c> property, which only attacks carry.</item>
/// <item><b>A build's <c>spell</c> attack</b> (a levelled spell, level 1 for the gate): its cast site gives the gate no value
/// (AT6: <c>SpellCastInfo.Value</c> 0 means "not countered").</item>
/// </list>
/// Each hash covers the report's numbers only (<see cref="AntimagicNeutralityTests.NumbersHash"/>), not its text.
/// </summary>
public sealed class CounterspellNeutralityTests
{
    /// <summary>Taken on 529cd49 (A3). Never edit these.</summary>
    internal static readonly Dictionary<string, string> Expected = new(StringComparer.Ordinal)
    {
        ["burst-save-effect-2014"] = "9F84D555A8F9E0BEDC26E5AB6D97982E25D1B7C5372AA7DE56D6217465D8F79E",
        ["spell-attack-2024"] = "1AFD426E75DD8C133A9A8A5309CFEEDFF5C1AAD5F7172B93890631031A6C5FDF",
    };

    public static IEnumerable<object[]> Names() => Expected.Keys.Select(k => new object[] { k });

    [Theory]
    [MemberData(nameof(Names))]
    public void Run_CounterspellersAgainstPowersTheyNeverCounter_NumbersEqualA3(string name)
    {
        var hash = AntimagicNeutralityTests.NumbersHash(Simulator.Run(Fight(name), Seed(name)));
        Assert.True(Expected[name] == hash, $"{name}: the report's numbers hash to {hash}, not {Expected[name]}.");
    }

    internal static ulong Seed(string name) => name.StartsWith("burst", StringComparison.Ordinal) ? 4_141UL : 4_142UL;

    internal static SimulationSpec Fight(string name) => name switch
    {
        // A level 9 wizard (and a fighter) against a build whose only power is a default-magical save effect.
        "burst-save-effect-2014" => SimKit.Spec(
            [Arch("wizard", 9, "2014"), Arch("fighter", 9, "2014")],
            [SimKit.Pc(BurstBuild, hp: 150, ac: 16, name: "Pyromancer")],
            iterations: 200, edition: "2014"),
        // Level 9 sorcerer and warlock against a build casting a levelled spell attack each turn.
        "spell-attack-2024" => SimKit.Spec(
            [Arch("sorcerer", 9, "2024"), Arch("warlock", 9, "2024"), Arch("fighter", 9, "2024")],
            [SimKit.Pc(BoltBuild, hp: 160, ac: 15, name: "Spellblade")],
            iterations: 200, edition: "2024"),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };

    private const string BurstBuild =
        """
        { "name": "Pyromancer", "edition": "2014", "level": 9, "abilities": {"str": 10, "dex": 14, "con": 16, "cha": 16},
          "attacks": [],
          "modifiers": [{ "kind": "save_effect", "name": "Fire Burst", "ability": "dex", "dc": 15, "dice": "4d6", "type": "fire", "targets": 2 }] }
        """;

    private const string BoltBuild =
        """
        { "name": "Spellblade", "edition": "2024", "level": 9, "abilities": {"str": 10, "dex": 14, "con": 16, "int": 18},
          "attacks": [{ "name": "Searing Bolt", "count": 2, "to_hit": {"ability": "int"}, "damage": "2d8", "damage_type": "fire",
                        "ability_to_damage": false, "properties": ["ranged", "spell"] }] }
        """;

    private static SimulationCombatant Arch(string archetype, int level, string edition) =>
        new(new CombatantSpec { Archetype = archetype, Level = level, Edition = edition });
}
