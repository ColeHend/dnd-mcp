namespace DndMcp.Hosting;

/// <summary>
/// The value each <c>custom_monsters</c> field takes, by field name, for the wrong-type refusals inside that parameter
/// (Stage 3 item G3). A small model that sent <c>"save": "dex 16"</c> is told the shape in the refusal, because the tool's
/// description has no room to show every field's value. A field not listed has no example and keeps the bare message.
/// </summary>
internal static class ShapeExamples
{
    private static readonly Dictionary<string, string> Examples = new(StringComparer.Ordinal)
    {
        ["abilities"] = """{"str": 18, "dex": 12, "con": 16}""",
        ["saves"] = """{"dex": 5, "wis": 3}""",
        ["speed"] = """{"walk": 30, "fly": 60}""",
        ["save"] = """{"ability": "dex", "dc": 15, "on_success": "half"}""",
        ["area"] = """{"shape": "cone", "size": 30}""",
        ["condition"] = """{"name": "grappled", "ends": "escape", "escape_dc": 14}""",
        ["riders"] = """[{"damage": "2d6", "damage_type": "fire"}]""",
        ["multiattack"] = """[{"Claw": 3}]""",
        ["actions"] = """[{"name": "Claw", "to_hit": 7, "damage": "2d6+4", "damage_type": "slashing"}]""",
        ["regeneration"] = """{"hp": 10, "stopped_by": ["fire"]}""",
        ["absorbs_spells"] = """{"max_level": 3, "temp_hp": 15}""",
        ["charge"] = """{"damage": "2d6", "damage_type": "piercing", "save": {"ability": "str", "dc": 13}, "condition": {"name": "prone"}}""",
        ["drain"] = """{"save": {"ability": "con", "dc": 15}, "damage_type": "necrotic", "heals_self": true}""",
        ["legendary_actions"] = "3 (uses a round; each legendary action goes in actions with legendary_cost)",
        ["legendary_resistance"] = "3",
        ["resistances"] = """["fire", "nonmagical"]""",
        ["immunities"] = """["fire", "nonmagical"]""",
        ["vulnerabilities"] = """["fire", "nonmagical"]""",
        ["condition_immunities"] = """["poisoned", "frightened"]""",
        ["traits"] = """["magic_resistance", "pack_tactics"]""",
        ["sneak_attack"] = "\"3d6\"",
        ["martial_advantage"] = "\"2d6\"",
        ["absorb_damage"] = """["fire"]""",
        ["not_modelled"] = """["Extract Brain: kills a grappled target"]""",
        ["cr"] = """5 (or "1/2")""",
    };

    /// <summary>The example value for <paramref name="field"/>, or null when it has none.</summary>
    public static string? For(string field) => Examples.GetValueOrDefault(field);
}
