using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;

namespace DndMcp.Hosting;

/// <summary>
/// The shape repairs made before <see cref="Validate"/> (simulator plan 1.12, D2a): three mistakes whose meaning is never
/// in doubt, each read as what it plainly holds and reported in one "Read as:" line at the end of the result.
///
/// <list type="bullet">
/// <item>An array or object sent as a JSON string (<c>"party": "[{\"archetype\": \"fighter\"}]"</c>, B·J1–J5, and a
/// build inside an entry, B6) is parsed, only where the schema (or a <see cref="SameShapeAsAttribute"/> or
/// <see cref="CheckedAsAttribute"/> type) takes an array or object and not a string. A field that takes a string keeps
/// the text it was sent, however much it looks like JSON: a campaign note may hold a bracket.</item>
/// <item>One object where an array of objects goes (<c>"enemies": {"monster": "ogre"}</c>, B·A23, A24) is a list of
/// that one object.</item>
/// <item>"true" or "false" (any case) where a boolean goes and a string does not (B·O20) is that boolean. Numbers sent as
/// strings needed no repair: the binder already reads them.</item>
/// </list>
///
/// <para>
/// <b>Why repair these and nothing else.</b> Each was refused although the call could mean one thing only, and each cost
/// a retry, sometimes a model's conclusion that the tool was broken. Anything that could mean two things still refuses:
/// a string that is not JSON (<c>"enemies": "3 ogres"</c>), JSON of the wrong kind (an array where an object goes), an
/// array where one object goes (which item?), "yes" for a boolean, a word where a list goes. Names are never repaired
/// (D2b): an unknown field is refused with a suggestion (<see cref="Hint"/>).
/// </para>
/// <para>
/// <b>Why say so.</b> A repair the model never hears of teaches it nothing, and the next call makes the same mistake; a
/// repair that changed the meaning would go unnoticed. So every repair prints one line naming the place the way the
/// guard's refusals do ("Read as: argument 'party' item 1 field 'build' was a JSON string; read it as the object it
/// holds."), appended after the tool's own text, on an error as on a success: a refusal after a repair quotes the
/// argument by the name the model sent, and the line says what the guard read it as. At most
/// <see cref="MaxReadAsLines"/> lines, then a count, so a long list of stringified items cannot bury the result.
/// </para>
/// <para>
/// The arguments dictionary is the request's own (<see cref="CallToolRequestParams.Arguments"/>), rewritten in place
/// before the guard and the SDK's binder read it, so both see exactly the repaired call; ArgumentBindingAgreementTests
/// proves each repaired call binds to what the plain call binds to.
/// </para>
/// </summary>
internal static partial class ToolArgumentGuard
{
    private const int MaxReadAsLines = 5;

    /// <summary>
    /// Rewrites <paramref name="arguments"/> in place where a repair applies, and returns one "Read as: …" line per repair
    /// in argument order (empty when the call needed none). Arguments the schema does not list are left for
    /// <see cref="Validate"/> to refuse.
    /// </summary>
    public static IReadOnlyList<string> Repair(JsonElement inputSchema, IDictionary<string, JsonElement>? arguments, MethodInfo? method = null)
    {
        if (arguments is null || arguments.Count == 0 ||
            inputSchema.ValueKind != JsonValueKind.Object ||
            !inputSchema.TryGetProperty("properties", out var properties) ||
            properties.ValueKind != JsonValueKind.Object)
        {
            return [];
        }

        var notes = new List<string>();
        var sameShapes = SameShapeParameters(method);
        var checkedAs = CheckedAsParameters(method);
        var repaired = new List<(string Name, JsonElement Value)>();

        foreach (var (name, value) in arguments)
        {
            if (!properties.TryGetProperty(name, out var schema))
            {
                continue;
            }

            if (sameShapes?.GetValueOrDefault(name) is { } shapeOf)
            {
                if (!properties.TryGetProperty(shapeOf, out schema))
                {
                    continue;
                }

                schema = Spliced(method, shapeOf, schema);
            }
            else if (checkedAs?.GetValueOrDefault(name) is { } checkedAttribute)
            {
                if (checkedAttribute.IsLiteral(value))
                {
                    continue;
                }

                schema = SchemaOf(checkedAttribute.Type);
            }
            else
            {
                schema = Spliced(method, name, schema);
            }

            var before = notes.Count;
            try
            {
                var node = RepairNode(JsonNodeOf(value), schema, $"argument '{name}'", notes);
                RepairSpecs(name, node, notes);
                if (notes.Count > before)
                {
                    repaired.Add((name, JsonSerializer.SerializeToElement(node)));
                }
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or JsonException)
            {
                // A repair must never fail a call. JsonObject throws on a key sent twice ({"level": 5, "level": 6}), which
                // the guard and the binder accept (the last value wins), so an argument the walk cannot read is left exactly
                // as sent, with no line, for them to bind or refuse as they did before the repairs existed.
                notes.RemoveRange(before, notes.Count - before);
            }
        }

        foreach (var (name, value) in repaired)
        {
            arguments[name] = value;
        }

        return notes;
    }

    /// <summary>
    /// The text appended to a result after a repair: a blank line, then the "Read as:" lines, at most
    /// <see cref="MaxReadAsLines"/>, then "Read as: … and N more."; empty when there were none.
    /// </summary>
    public static string ReadAsText(IReadOnlyList<string> notes)
    {
        if (notes.Count == 0)
        {
            return string.Empty;
        }

        var shown = notes.Take(MaxReadAsLines).ToList();
        if (notes.Count > MaxReadAsLines)
        {
            shown.Add($"Read as: … and {(notes.Count - MaxReadAsLines).ToString(CultureInfo.InvariantCulture)} more.");
        }

        return "\n\n" + string.Join("\n", shown);
    }

    /// <summary>
    /// <paramref name="result"/> with <see cref="ReadAsText"/> after its last text block (a new text block when it has
    /// none), or the result itself when there is nothing to add. A text that ends in a line break keeps one after the
    /// lines, and one blank line, not two, comes before them.
    /// </summary>
    /// <param name="ceiling">
    /// The most characters the tool's results may have (contract Stage 1, 3.4), or null for a tool with none. The lines
    /// count against it: the formatters that cut leave room for them (<see cref="Formatting.ResultRoom"/>), and a text that
    /// would still pass it with them is cut here at a line, its code fence closed, with a note saying how much (Stage 1
    /// review F-H1: a result cut to 24,000 came back at 24,236 with the lines after the cut).
    /// </param>
    public static CallToolResult WithReadAs(CallToolResult result, IReadOnlyList<string> notes, int? ceiling = null)
    {
        if (notes.Count == 0)
        {
            return result;
        }

        var text = ReadAsText(notes);
        if (result.Content.OfType<TextContentBlock>().LastOrDefault() is { } last)
        {
            var endsWithLine = last.Text.EndsWith('\n');
            var end = text + (endsWithLine ? "\n" : string.Empty);
            var body = last.Text.TrimEnd('\n');
            if (ceiling is { } max)
            {
                var others = result.Content.OfType<TextContentBlock>().Where(b => !ReferenceEquals(b, last)).Sum(b => b.Text.Length);
                body = Fitted(body, max - others - end.Length);
            }

            last.Text = body + end;
        }
        else
        {
            result.Content.Add(new TextContentBlock { Text = text.TrimStart('\n') });
        }

        return result;
    }

    // The text within room characters: as it is when it fits, else cut at the last line that fits with an open code fence
    // closed and a note of how much was cut. The tool's own cut note, when it made one, is the part lost; the formatters
    // that cut leave room for the lines first, so this runs only for a result fitted to its ceiling by its own budgets.
    private static string Fitted(string text, int room)
    {
        if (text.Length <= room)
        {
            return text;
        }

        const string Note = "\n*[Cut to make room for the Read as lines below: {0} more characters not shown.]*";
        var allowance = room - Note.Length - 16;
        var cut = allowance > 0 ? text.LastIndexOf('\n', Math.Min(allowance, text.Length - 1)) : -1;
        if (cut <= 0)
        {
            cut = Math.Clamp(allowance, 0, text.Length);
        }

        var kept = text[..cut];
        var fence = kept.Split('\n').Count(l => l.TrimStart().StartsWith("```", StringComparison.Ordinal)) % 2 == 1 ? "\n```" : string.Empty;
        return kept + fence + string.Format(CultureInfo.InvariantCulture, Note, (text.Length - cut).ToString("N0", CultureInfo.InvariantCulture));
    }

    private static JsonNode? JsonNodeOf(JsonElement value) =>
        value.ValueKind is JsonValueKind.Undefined ? null : JsonNode.Parse(value.GetRawText());

    // The node with every repair that applies made, here and below; notes gets one line per repair.
    private static JsonNode? RepairNode(JsonNode? node, JsonElement schema, string label, List<string> notes)
    {
        var allowed = AllowedTypes(schema);
        if (allowed.Count == 0 || allowed.Contains("string"))
        {
            // Untyped (a step value, a value of any shape), or a string is itself valid: nothing to repair here. Below it,
            // an object or array is still walked.
            return Walk(node, schema, label, notes);
        }

        var takesArray = allowed.Contains("array");
        var takesObject = allowed.Contains("object");
        var arrayOfObjects = takesArray && schema.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Object &&
                             AllowedTypes(items).Contains("object");

        var wrapsOne = false;
        if (node is JsonValue value && value.GetValueKind() == JsonValueKind.String)
        {
            var text = value.GetValue<string>().Trim();
            if ((takesArray || takesObject) && ParsedContainer(text) is { } parsed &&
                (parsed is JsonArray ? takesArray : takesObject || arrayOfObjects))
            {
                // A string holding one object where a list goes is two repairs of one input, and gets one line (3.1).
                wrapsOne = parsed is JsonObject && arrayOfObjects && !takesObject;
                notes.Add(wrapsOne
                    ? $"Read as: {label} was a JSON string holding one object; read it as a list of that one object."
                    : $"Read as: {label} was a JSON string; read it as the {(parsed is JsonArray ? "array" : "object")} it holds.");
                node = parsed;
            }
            else if (allowed.Contains("boolean") && (text.Equals("true", StringComparison.OrdinalIgnoreCase) || text.Equals("false", StringComparison.OrdinalIgnoreCase)))
            {
                var truth = text.Equals("true", StringComparison.OrdinalIgnoreCase);
                notes.Add($"Read as: {label} was the string \"{Truncate(value.GetValue<string>())}\"; read it as the boolean {(truth ? "true" : "false")}.");
                return JsonValue.Create(truth);
            }
        }

        if (node is JsonObject && arrayOfObjects && !takesObject)
        {
            if (!wrapsOne)
            {
                notes.Add($"Read as: {label} was one object, not a list; read it as a list of that one object.");
            }

            node = new JsonArray(node.Parent is null ? node : node.DeepClone());
        }

        return Walk(node, schema, label, notes);
    }

    // Repairs inside an object (by its schema's properties) or an array (by its items' schema), in place.
    private static JsonNode? Walk(JsonNode? node, JsonElement schema, string label, List<string> notes)
    {
        if (node is JsonObject obj && schema.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object)
        {
            foreach (var (field, child) in obj.ToList())
            {
                if (properties.TryGetProperty(field, out var fieldSchema))
                {
                    var repaired = RepairNode(child, fieldSchema, $"{label} field '{Truncate(field)}'", notes);
                    if (!ReferenceEquals(repaired, child))
                    {
                        obj[field] = repaired?.Parent is null ? repaired : repaired.DeepClone();
                    }
                }
            }
        }
        else if (node is JsonArray array && schema.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Object)
        {
            for (var i = 0; i < array.Count; i++)
            {
                var child = array[i];
                var repaired = RepairNode(child, items, $"{label} item {(i + 1).ToString(CultureInfo.InvariantCulture)}", notes);
                if (!ReferenceEquals(repaired, child))
                {
                    array[i] = repaired?.Parent is null ? repaired : repaired.DeepClone();
                }
            }
        }

        return node;
    }

    // The array or object a string holds, or null when it holds anything else or is not JSON at all.
    private static JsonNode? ParsedContainer(string text)
    {
        if (text.Length < 2 || !(text[0] is '[' or '{'))
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(text) is var node && node is JsonArray or JsonObject ? node : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
