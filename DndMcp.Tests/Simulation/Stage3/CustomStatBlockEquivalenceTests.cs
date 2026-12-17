using System.Text.Json;
using DndMcp.Domain.Simulation;
using DndMcp.Tests.Srd.Combatants;
using Xunit;
using K = DndMcp.Domain.Simulation.StatBlockValues;

namespace DndMcp.Tests.Simulation.Stage3;

/// <summary>
/// Stage 3, lane BLOCK-A, the strongest check of the converter: a custom block that copies every field of a stat block
/// must fight exactly as the original does, so the whole simulation reads it as the original (same dice, same decisions,
/// same report). Each case builds the copy through the Domain API from a hand-written spec, runs both against the same
/// party and seed, and compares the serialized reports with the copy's ref swapped for the original's (the ref is the
/// only thing a report must tell apart).
///
/// <para>
/// What a copy cannot say, and the difference taken out of both sides:
/// </para>
/// <list type="bullet">
/// <item>2024 5e-SRD-Monsters.json "young-red-dragon": its Rend is one action with two damage rolls (slashing, then fire);
/// a custom action has one damage plus riders, so the copy gives the fire as a damage rider. Both are the same dice in the
/// same order, so the report is identical anyway.</item>
/// <item>The hand-made Adult Red Dragon's XP and proficiency bonus are placeholders (100 and +2) where the CR 17 tables say
/// 18,000 and +6; they enter no number of this fight, and the check proved a run with no override at all identical. Its
/// prone "until it stands" is what a custom prone is stored as, so it needs no override either.</item>
/// </list>
/// </summary>
public class CustomStatBlockEquivalenceTests
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, PropertyNameCaseInsensitive = true };

    // 2024 5e-SRD-Monsters.json "ogre": Greatclub +6 2d8+4, Javelin +6 2d6+4 (melee or ranged), 68 HP (8d10+24), Large giant, speed 40.
    private const string OgreCopy = """
        {"name": "Ogre", "edition": "2024", "cr": 2, "size": "Large", "type": "giant", "ac": 11, "hp": 68, "hit_dice": "8d10+24",
         "abilities": {"str": 19, "dex": 8, "con": 16, "int": 5, "wis": 7, "cha": 7},
         "saves": {"str": 4, "dex": -1, "con": 3, "int": -3, "wis": -2, "cha": -2}, "initiative_bonus": -1, "speed": {"walk": 40},
         "actions": [{"name": "Greatclub", "to_hit": 6, "damage": "2d8+4", "damage_type": "bludgeoning"},
                     {"name": "Javelin", "to_hit": 6, "range": "both", "damage": "2d6+4", "damage_type": "piercing"}]}
        """;

    // 2024 5e-SRD-Monsters.json "young-red-dragon": Multiattack three Rend; Fire Breath Recharge 5-6; fire immune; fly 80, climb 40.
    private const string YoungRedDragonCopy = """
        {"name": "Young Red Dragon", "edition": "2024", "cr": 10, "size": "Large", "type": "dragon", "ac": 18, "hp": 178, "hit_dice": "17d10+85",
         "abilities": {"str": 23, "dex": 10, "con": 21, "int": 14, "wis": 11, "cha": 19},
         "saves": {"str": 6, "dex": 4, "con": 5, "int": 2, "wis": 4, "cha": 4}, "initiative_bonus": 4,
         "speed": {"walk": 40, "fly": 80, "climb": 40}, "immunities": ["fire"], "multiattack": [{"Rend": 3}],
         "actions": [{"name": "Rend", "to_hit": 10, "damage": "2d6+6", "damage_type": "slashing", "riders": [{"damage": "1d6", "damage_type": "fire"}]},
                     {"name": "Fire Breath", "save": {"ability": "dex", "dc": 17}, "damage": "16d6", "damage_type": "fire",
                      "area": {"shape": "cone", "size": 30}, "recharge": "5-6"}]}
        """;

    // TestStatBlocks.AdultRedDragon (the `dragon` golden's): Legendary Resistance 3, legendary actions 3 with costs, recharge breath.
    private const string AdultRedDragonCopy = """
        {"name": "Adult Red Dragon", "edition": "2014", "cr": 17, "size": "Huge", "type": "monstrosity", "ac": 19, "hp": 256, "hit_dice": "19d12+133",
         "abilities": {"str": 27, "dex": 10, "con": 25, "int": 16, "wis": 13, "cha": 21},
         "saves": {"str": 8, "dex": 6, "con": 13, "int": 3, "wis": 7, "cha": 11}, "initiative_bonus": 0,
         "speed": {"walk": 40, "fly": 80}, "immunities": ["fire"], "legendary_resistance": 3, "legendary_actions": 3,
         "multiattack": [{"Bite": 1, "Claw": 2}],
         "actions": [
           {"name": "Bite", "to_hit": 14, "damage": "2d10+8", "damage_type": "piercing", "riders": [{"damage": "2d6", "damage_type": "fire"}]},
           {"name": "Claw", "to_hit": 14, "damage": "2d6+8", "damage_type": "slashing"},
           {"name": "Tail", "to_hit": 14, "damage": "2d8+8", "damage_type": "bludgeoning"},
           {"name": "Fire Breath", "save": {"ability": "dex", "dc": 21}, "damage": "18d6", "damage_type": "fire", "area": {"shape": "cone", "size": 60}, "recharge": "5-6"},
           {"name": "Tail Attack", "use": "Tail", "legendary_cost": 1},
           {"name": "Wing Attack", "save": {"ability": "dex", "dc": 22, "on_success": "none"}, "damage": "2d6+8", "damage_type": "bludgeoning",
            "area": {"shape": "sphere", "size": 10}, "condition": {"name": "prone"}, "legendary_cost": 2}]}
        """;

    private static StatBlock CustomOf(string json, string edition)
    {
        var problems = new List<string>();
        var blocks = CustomStatBlocks.Build([JsonSerializer.Deserialize<CustomStatBlockSpec>(json, Json)!], new StatBlock?[] { null }, edition, problems, new List<string>());
        Assert.Empty(problems);
        return Assert.Single(blocks);
    }

    private static List<SimulationCombatant> Party(string edition, int level) =>
        new[] { "fighter", "cleric", "wizard", "rogue" }.Select(a => new SimulationCombatant(new CombatantSpec { Archetype = a, Level = level, Edition = edition })).ToList();

    private static string Run(IReadOnlyList<SimulationCombatant> enemies, string edition, int level, string maskFrom, string maskTo)
    {
        var report = Simulator.Run(SimKit.Spec(Party(edition, level), enemies, iterations: 400, edition: edition, replay: 1,
            policies: new PolicySpec { Enemies = "break_concentration", LegendaryResistance = "always" }), 17);
        // The From column says "custom block" for a custom copy (BLOCK-C, C1); the original's says "monster {ref}".
        return JsonSerializer.Serialize(report).Replace(maskFrom, maskTo, StringComparison.Ordinal)
            .Replace("\"Source\":\"custom block\"", $"\"Source\":\"monster {maskTo}\"", StringComparison.Ordinal);
    }

    private static void AssertSameReport(string original, string custom)
    {
        if (original == custom)
        {
            return;
        }

        var at = Enumerable.Range(0, Math.Min(original.Length, custom.Length)).First(i => original[i] != custom[i]);
        Assert.Fail($"The reports differ at character {at}: original \"{original[Math.Max(0, at - 80)..Math.Min(original.Length, at + 120)]}\" against custom \"{custom[Math.Max(0, at - 80)..Math.Min(custom.Length, at + 120)]}\".");
    }

    [Fact]
    public void Ogre2024_ACustomCopyFightsExactlyAsTheOriginal()
    {
        var original = CorrectedSrd.Shipped.StatBlock("2024", "ogre");
        var copy = CustomOf(OgreCopy, "2024");
        Assert.Equal(original.Xp, copy.Xp);
        Assert.Equal(original.ProficiencyBonus, copy.ProficiencyBonus);
        AssertSameReport(
            Run([SimKit.Monster(original, count: 2)], "2024", 3, copy.Ref, original.Ref),
            Run([SimKit.Monster(copy, count: 2)], "2024", 3, copy.Ref, original.Ref));
    }

    [Fact]
    public void YoungRedDragon2024_ACustomCopyFightsExactlyAsTheOriginal_WithRechargeAndMultiattack()
    {
        var original = CorrectedSrd.Shipped.StatBlock("2024", "young-red-dragon");
        var copy = CustomOf(YoungRedDragonCopy, "2024");
        Assert.Equal((original.Xp, original.ProficiencyBonus), (copy.Xp, copy.ProficiencyBonus));
        Assert.Equal(new UsageSpec(K.UsageKinds.Recharge, RechargeMin: 5), copy.Actions.Single(a => a.Name == "Fire Breath").Usage);
        AssertSameReport(
            Run([SimKit.Monster(original), SimKit.Monster(CorrectedSrd.Shipped.StatBlock("2024", "ogre"))], "2024", 8, copy.Ref, original.Ref),
            Run([SimKit.Monster(copy), SimKit.Monster(CorrectedSrd.Shipped.StatBlock("2024", "ogre"))], "2024", 8, copy.Ref, original.Ref));
    }

    [Fact]
    public void AdultRedDragon2014_ACustomCopyWithLegendaryFeaturesFightsExactlyAsTheOriginal()
    {
        var original = TestStatBlocks.AdultRedDragon;
        var copy = CustomOf(AdultRedDragonCopy, "2014");
        Assert.Equal((3, 3), (copy.LegendaryResistance, copy.Legendary!.Uses));
        Assert.Equal(["Tail Attack", "Wing Attack"], copy.Legendary.Actions.Select(a => a.Name));
        Assert.Equal([1, 2], copy.Legendary.Actions.Select(a => a.LegendaryCost));
        var zombie = SimKit.Monster(TestStatBlocks.Zombie, count: 2);
        AssertSameReport(
            Run([SimKit.Monster(original), zombie], "2014", 15, copy.Ref, original.Ref),
            Run([SimKit.Monster(copy), zombie], "2014", 15, copy.Ref, original.Ref));
    }

    [Fact]
    public void ACopy_IsNotTheSameFightAsADifferentBlock()
    {
        // Guards the harness: a copy with one number changed must change the report, or the equality above proves nothing.
        var original = CorrectedSrd.Shipped.StatBlock("2024", "ogre");
        var changed = CustomOf(OgreCopy.Replace("\"to_hit\": 6, \"damage\": \"2d8+4\"", "\"to_hit\": 9, \"damage\": \"2d8+4\"", StringComparison.Ordinal), "2024");
        Assert.NotEqual(
            Run([SimKit.Monster(original, count: 2)], "2024", 3, changed.Ref, original.Ref),
            Run([SimKit.Monster(changed, count: 2)], "2024", 3, changed.Ref, original.Ref));
    }
}
