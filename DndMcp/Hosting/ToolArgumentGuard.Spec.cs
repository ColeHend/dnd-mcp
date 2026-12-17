using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DndMcp.Hosting;

/// <summary>
/// The two repairs of <c>balance_simulate</c>'s nested specs (Stage 3 fix round, X1 and X3), made with the shape repairs
/// (<see cref="Repair"/>) and told the same way, in one "Read as:" line each:
///
/// <list type="bullet">
/// <item>A <c>custom_monsters</c> block's <c>traits</c> sent as an object of flags (<c>{"ignores_fields": true}</c>, the shape
/// <c>antimagic.creatures</c> uses) is the list of its true keys. A key that is a field of the block (<c>sneak_attack</c>,
/// <c>regeneration</c>, ...) moves to that field when its value is that field's own shape; a key whose value is only
/// <c>true</c> has no value to move, so the object is left for the refusal, which shows the field's shape.</item>
/// <item>An antimagic object's <c>burst.save</c> sent as the actions' shape (<c>{"ability": "dex", "dc": 15}</c>) is that ability
/// as the save and that number as the burst's <c>dc</c>.</item>
/// </list>
/// </summary>
internal static partial class ToolArgumentGuard
{
    // The trait words that are a field of the block, with the JSON kind the field's own value has (the domain's FieldWords).
    private static readonly Dictionary<string, JsonValueKind> TraitFieldKinds = new(StringComparer.Ordinal)
    {
        ["sneak_attack"] = JsonValueKind.String,
        ["martial_advantage"] = JsonValueKind.String,
        ["regeneration"] = JsonValueKind.Object,
        ["absorbs_spells"] = JsonValueKind.Object,
        ["legendary_resistance"] = JsonValueKind.Number,
        ["absorb_damage"] = JsonValueKind.Array,
    };

    private static string KeyOf(string text) => string.Concat(text.Trim().ToLowerInvariant().Where(c => c is not (' ' or '-' or '_')));

    private static string? OwnFieldOf(string word) =>
        TraitFieldKinds.Keys.FirstOrDefault(k => KeyOf(k) == KeyOf(word));

    /// <summary>The repairs of <paramref name="node"/>, the value of <paramref name="argument"/>, in place.</summary>
    private static void RepairSpecs(string argument, JsonNode? node, List<string> notes)
    {
        if (argument == "custom_monsters" && node is JsonArray blocks)
        {
            for (var i = 0; i < blocks.Count; i++)
            {
                if (blocks[i] is JsonObject block && block["traits"] is JsonObject traits)
                {
                    RepairTraits(i, block, traits, notes);
                }
            }
        }
        else if (argument == "antimagic" && node is JsonObject antimagic && antimagic["fields"] is JsonArray fields)
        {
            for (var i = 0; i < fields.Count; i++)
            {
                if (fields[i] is JsonObject { } field && field["object"] is JsonObject { } obj && obj["burst"] is JsonObject burst)
                {
                    RepairBurstSave(i, burst, notes);
                }
            }
        }
    }

    // "custom_monsters item 1 (Stone Bearer)": the block as the refusals name it.
    private static string BlockLabel(int index, JsonObject block) =>
        $"custom_monsters item {(index + 1).ToString(CultureInfo.InvariantCulture)}" +
        (block["name"] is JsonValue v && v.TryGetValue<string>(out var name) && !string.IsNullOrWhiteSpace(name) ? $" ({Truncate(name)})" : string.Empty);

    private sealed record TraitsRead(List<string> Words, List<(string Field, JsonNode Value)> Moved, List<string> Unreadable, List<string> Coerced, List<string> OwnFlags);

    // Truthy and falsy spellings of a flag (FX2): "yes", 1 and "true" are on; "no", 0, "false" and null are off.
    private static bool? FlagOf(JsonNode? value)
    {
        if (value is null)
        {
            return false;
        }

        if (value is not JsonValue v)
        {
            return null;
        }

        if (v.TryGetValue<bool>(out var b))
        {
            return b;
        }

        if (v.TryGetValue<double>(out var d))
        {
            return d != 0;
        }

        if (v.TryGetValue<string>(out var text))
        {
            return text.Trim().ToLowerInvariant() switch
            {
                "yes" or "true" or "y" or "1" or "on" => true,
                "no" or "false" or "n" or "0" or "off" or "" => false,
                _ => null,
            };
        }

        return null;
    }

    /// <summary>
    /// What a <c>traits</c> object reads as: the true keys in order, the field words among them with the value each moves to,
    /// every key it cannot read (a field word that is only a flag and whose field the block lacks, or a value that is no flag
    /// at all), the flags read from a non-boolean, and the field words dropped because the block has the field.
    /// </summary>
    private static TraitsRead ReadTraitsObject(JsonObject traits, JsonObject? block)
    {
        var read = new TraitsRead([], [], [], [], []);
        foreach (var (key, value) in traits.ToList())
        {
            var own = OwnFieldOf(key);
            var flag = FlagOf(value);
            if (own is not null && value is not null && value.GetValueKind() == TraitFieldKinds[own] &&
                !(TraitFieldKinds[own] == JsonValueKind.String && flag is not null))
            {
                read.Moved.Add((own, value.DeepClone()));
                continue;
            }

            if (flag is null)
            {
                read.Unreadable.Add(own ?? key);
                if (own is null)
                {
                    read.Words.Add(key);
                }

                continue;
            }

            if (flag == false)
            {
                continue;
            }

            if (own is not null)
            {
                if (block?.ContainsKey(own) == true)
                {
                    read.OwnFlags.Add(own);
                }
                else
                {
                    read.Unreadable.Add(own);
                }

                continue;
            }

            read.Words.Add(key);
            if (value is not JsonValue { } v || !v.TryGetValue<bool>(out _))
            {
                read.Coerced.Add($"{Truncate(key)} {(value is null ? "null" : Truncate(value.ToJsonString()))}");
            }
        }

        return read;
    }

    private static string WordList(IEnumerable<string> words) => "[" + string.Join(", ", words.Select(w => "\"" + Truncate(w) + "\"")) + "]";

    private static void RepairTraits(int index, JsonObject block, JsonObject traits, List<string> notes)
    {
        var read = ReadTraitsObject(traits, block);
        if (read.Unreadable.Count > 0)
        {
            return;
        }

        // A field the block already has keeps its own value; the word only leaves traits (said when the values differ).
        var movedNames = new List<string>();
        var dropped = new List<string>();
        foreach (var (field, value) in read.Moved)
        {
            if (!block.ContainsKey(field))
            {
                block[field] = value.DeepClone();
                movedNames.Add(field);
            }
            else if (block[field]?.ToJsonString() != value.ToJsonString())
            {
                dropped.Add($"{field} {Truncate(value.ToJsonString())} dropped: the block's own {field} ({Truncate(block[field]?.ToJsonString())}) is kept");
            }
        }

        var list = new JsonArray();
        foreach (var word in read.Words)
        {
            list.Add(JsonValue.Create(word));
        }

        block["traits"] = list;
        var extra = new List<string>();
        if (movedNames.Count > 0)
        {
            extra.Add($"{string.Join(", ", movedNames)} moved to {(movedNames.Count == 1 ? "its" : "their")} own field{(movedNames.Count == 1 ? string.Empty : "s")}");
        }

        extra.AddRange(dropped);
        extra.AddRange(read.OwnFlags.Select(f => $"{f} is the block's own field"));
        extra.AddRange(read.Coerced.Select(c => $"{c} read as true"));
        notes.Add($"Read as: {BlockLabel(index, block)} traits: read the object's true keys as the list {WordList(read.Words)}" +
                  (extra.Count == 0 ? string.Empty : "; " + string.Join("; ", extra)) + ".");
    }

    /// <summary>
    /// The refusal's tail for a <c>traits</c> object that cannot be read, from the model's own keys (every unreadable word is
    /// named, each field word with its shape); null when it can be. No final period: the message carries none.
    /// </summary>
    internal static string? TraitsObjectAdvice(JsonElement traits)
    {
        if (traits.ValueKind != JsonValueKind.Object || JsonNode.Parse(traits.GetRawText()) is not JsonObject obj)
        {
            return null;
        }

        var read = ReadTraitsObject(obj, null);
        if (read.Unreadable.Count == 0)
        {
            return null;
        }

        var parts = read.Unreadable.Distinct().Where(w => ShapeExamples.For(w) is not null)
            .Select(w => $"{w} is a field of its own: \"{w}\": {ShapeExamples.For(w)}");
        return $"Give it as \"traits\": {WordList(read.Words)}" + string.Concat(parts.Select(p => ". " + p));
    }

    private static int? IntOf(JsonNode? node) =>
        node is JsonValue v && (v.TryGetValue<int>(out var n) ? n : v.TryGetValue<string>(out var t) && int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out var m) ? m : (int?)null) is { } r ? r : null;

    private static void RepairBurstSave(int index, JsonObject burst, List<string> notes)
    {
        if (burst["save"] is not JsonObject save || save["ability"] is not JsonValue ability || !ability.TryGetValue<string>(out var name))
        {
            return;
        }

        // The actions' shape is {ability, dc, on_success}; a burst's own rule is a save for half, so "half" is read too.
        var onSuccess = save["on_success"] is JsonValue o && o.TryGetValue<string>(out var half) ? half : null;
        var dc = IntOf(save["dc"]);
        var existing = IntOf(burst["dc"]);
        if (save.Any(p => p.Key is not ("ability" or "dc" or "on_success")) || (save["dc"] is not null && dc is null) ||
            (onSuccess is not null && !onSuccess.Equals("half", StringComparison.OrdinalIgnoreCase)) ||
            (dc is not null && existing is not null && dc != existing))
        {
            return;
        }

        var raw = Truncate(save.ToJsonString());
        burst["save"] = JsonValue.Create(name);
        if (dc is not null && existing is null)
        {
            burst["dc"] = JsonValue.Create(dc.Value);
        }

        notes.Add($"Read as: antimagic fields item {(index + 1).ToString(CultureInfo.InvariantCulture)} object burst save was {raw}; read it as save \"{Truncate(name)}\"" +
                  (dc is null || existing is not null ? string.Empty : $" with dc {dc.Value.ToString(CultureInfo.InvariantCulture)}") + ".");
    }
}
