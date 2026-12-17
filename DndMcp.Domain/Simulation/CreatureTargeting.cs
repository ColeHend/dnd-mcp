using System.Text.Json;
using DndMcp.Domain.Features;

namespace DndMcp.Domain.Simulation;

/// <summary>
/// The per-creature targeting map, <c>policies creatures</c> (Stage 3 item 3.5): <c>{"Stone Bearer": "break_concentration"}</c>
/// gives one entry, or one creature, its own targeting policy in place of its side's. Keys are the labels the simulator gives
/// (<see cref="SimulationPreparation.UniqueLabel"/>), ignoring case: an entry's label covers every copy of every entry with
/// it, a copy's label ("Skirmisher 2") covers that one creature and beats its entry's key.
/// </summary>
internal static class CreatureTargeting
{
    /// <summary>The note for a map sent as a JSON string (the guard repairs only typed fields; this one is untyped).</summary>
    internal const string StringNote = $"{SimulationInput.ReadAsPrefix}policies creatures was a JSON string; read it as the object it holds.";

    /// <summary>One key of the map, resolved: the creatures it covers and the policy it gives them.</summary>
    internal sealed record Key(string Text, string Policy, int[] Entries, int Copy, string Label);

    /// <summary>
    /// A map sent as a string that holds a JSON object becomes that object, with its Read as note; anything else is returned as
    /// it is (a non-object is refused later).
    /// </summary>
    internal static object? Unquoted(object? creatures, List<string> notes)
    {
        if (creatures is JsonElement { ValueKind: JsonValueKind.String } text && text.GetString() is { } json)
        {
            try
            {
                using var document = JsonDocument.Parse(json);
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                {
                    notes.Add(StringNote);
                    return document.RootElement.Clone();
                }
            }
            catch (JsonException)
            {
            }
        }

        return creatures;
    }

    /// <summary>The map's pairs in order, or null when there is no map (null, JSON null, an empty object). Values are text, or null when not a string.</summary>
    private static List<(string Key, string? Value)>? Pairs(object? creatures, out bool notAnObject)
    {
        notAnObject = false;
        switch (creatures)
        {
            case null:
                return null;
            case IReadOnlyDictionary<string, string> map:
                return map.Count == 0 ? null : map.Select(p => (p.Key, (string?)p.Value)).ToList();
            case JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined }:
                return null;
            case JsonElement { ValueKind: JsonValueKind.Object } element:
                var pairs = element.EnumerateObject()
                    .Select(p => (p.Name, p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : null))
                    .ToList();
                return pairs.Count == 0 ? null : pairs;
            default:
                notAnObject = true;
                return null;
        }
    }

    /// <summary>The label of each creature, in compile order, as <see cref="SimulationPreparation.Prepare"/> gives them.</summary>
    private static (string Label, int Entry, int Copy)[] Labels(IReadOnlyList<AntimagicEntry> entries)
    {
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var labels = new List<(string, int, int)>();
        for (var e = 0; e < entries.Count; e++)
        {
            // Clamped as AntimagicPreparation.Names does: this runs before the count is refused, and an unclamped count would loop that long.
            for (var copy = 0; copy < Math.Clamp(entries[e].Count, 1, SimulationLimits.MaxCount); copy++)
            {
                labels.Add((SimulationPreparation.UniqueLabel(seen, entries[e].Label), e, copy));
            }
        }

        return labels.ToArray();
    }

    /// <summary>
    /// Reads and checks the map against the entries. Refusals go into <paramref name="problems"/>; the returned keys are the
    /// valid ones, in the map's order. Empty when there is no map.
    /// </summary>
    internal static List<Key> Resolve(object? creatures, IReadOnlyList<AntimagicEntry> entries, List<string> problems)
    {
        var result = new List<Key>();
        var pairs = Pairs(creatures, out var notAnObject);
        var example = DslText.Echo((entries.FirstOrDefault(e => e.Side == 1) ?? entries.FirstOrDefault())?.Label ?? "Guard");
        if (notAnObject)
        {
            problems.Add($"policies creatures must be an object of entry names to targeting policies, e.g. {{\"{example}\": \"focus_fire\"}}.");
            return result;
        }

        if (pairs is null)
        {
            return result;
        }

        var labels = Labels(entries);
        var byEntry = new Dictionary<string, (string Label, List<int> Entries)>(StringComparer.OrdinalIgnoreCase);
        for (var e = 0; e < entries.Count; e++)
        {
            if (!byEntry.TryAdd(entries[e].Label, (entries[e].Label, [e])))
            {
                byEntry[entries[e].Label].Entries.Add(e);
            }
        }

        var byCreature = new Dictionary<string, (string Label, int Entry, int Copy)>(StringComparer.OrdinalIgnoreCase);
        foreach (var label in labels)
        {
            byCreature.TryAdd(label.Label, label);
        }

        var seenKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (rawKey, value) in pairs)
        {
            var key = rawKey.Trim();
            var found = true;
            if (value is null)
            {
                problems.Add($"policies creatures \"{DslText.Echo(rawKey)}\": give the policy as a string, e.g. \"spread\".");
            }

            (string Label, int[] Entries, int Copy)? at = null;
            if (byEntry.TryGetValue(key, out var entryHit))
            {
                at = (entryHit.Label, entryHit.Entries.ToArray(), -1);
            }
            else if (byCreature.TryGetValue(key, out var creatureHit))
            {
                at = (creatureHit.Label, [creatureHit.Entry], creatureHit.Copy);
            }
            else
            {
                found = false;
                var names = entries.Where(x => x.Side == 1).Concat(entries.Where(x => x.Side != 1)).Select(x => x.Label)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var shown = string.Join(", ", names.Take(3).Select(l => $"\"{DslText.Echo(l)}\"")) + (names.Count > 3 ? " …" : string.Empty);
                var suggestion = SimulationInput.Nearest(names, SimulationInput.Key(key));
                problems.Add($"policies creatures \"{DslText.Echo(rawKey)}\" matches no entry; entries are {shown}" +
                             $"{(suggestion is null ? string.Empty : $" (did you mean \"{suggestion}\"?)")}.");
            }

            string? policy = null;
            if (value is not null && !SimulationValues.Targeting.Set.TryMatch(value, out policy))
            {
                problems.Add(SimulationInput.Refusal(SimulationValues.Targeting.Set, $"policies creatures \"{DslText.Echo(rawKey)}\":", value));
            }

            if (!found || value is null || policy is null)
            {
                continue;
            }

            // The same creatures twice at the same level: two entry keys for one entry, or two copy keys for one creature.
            var level = $"{(at!.Value.Copy < 0 ? "entry" : "copy")}:{key}";
            if (seenKeys.TryGetValue(level, out var first))
            {
                problems.Add($"policies creatures \"{DslText.Echo(rawKey)}\" names the same creatures as \"{DslText.Echo(first)}\"; give each once.");
                continue;
            }

            seenKeys[level] = rawKey;
            result.Add(new Key(rawKey, policy, at.Value.Entries, at.Value.Copy, at.Value.Label));
        }

        return result;
    }

    /// <summary>
    /// The map as a policy per creature id, or null when no key covers a creature that fights. A copy's key beats its entry's,
    /// whatever their order. <paramref name="ids"/> is each entry's creature ids, <paramref name="fights"/> whether a creature
    /// fights (a placeholder never does). <paramref name="covered"/> is each key that covers a creature that fights, in the
    /// map's order, with those creatures.
    /// </summary>
    internal static string?[]? Compile(IReadOnlyList<Key> keys, IReadOnlyList<int[]> ids, int creatures, Func<int, bool> fights, out List<(Key Key, int[] Covered)> covered)
    {
        covered = [];
        if (keys.Count == 0)
        {
            return null;
        }

        var own = new string?[creatures];
        var live = new int[keys.Count][];
        for (var k = 0; k < keys.Count; k++)
        {
            var key = keys[k];
            live[k] = (key.Copy >= 0 ? [ids[key.Entries[0]][key.Copy]] : key.Entries.SelectMany(e => ids[e]).ToArray()).Where(fights).ToArray();
        }

        // Entry keys first, then copy keys over them.
        foreach (var copyKeys in new[] { false, true })
        {
            for (var k = 0; k < keys.Count; k++)
            {
                if ((keys[k].Copy >= 0) == copyKeys)
                {
                    foreach (var id in live[k])
                    {
                        own[id] = keys[k].Policy;
                    }
                }
            }
        }

        covered = Enumerable.Range(0, keys.Count).Where(k => live[k].Length > 0).Select(k => (keys[k], live[k])).ToList();
        return own.Any(p => p is not null) ? own : null;
    }
}
