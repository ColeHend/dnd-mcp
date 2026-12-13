using System.Text.Json.Nodes;
using DndMcp.Domain.Campaign;
using DndMcp.Domain.Core;
using DndMcp.Domain.Features;
using DndMcp.Domain.Rules;
using R = DndMcp.Domain.Combat.CombatValues.ResourceKeys;

namespace DndMcp.Domain.Combat;

/// <summary>
/// What a custom combatant carries that a stat block would give (K3): damage defences, a Challenge Rating and named
/// limited uses, on <c>add</c> and on <c>set</c>. A custom combatant is one with no stat block and no sheet (a typed name,
/// or a character without a sheet); a monster takes these from its stat block and a sheet-seeded character from its
/// sheet, so both refuse them, pointing at a condition effect for anything more.
/// </summary>
/// <remarks>
/// K3, from a homebrew fight: a trainer's twice-a-day "Stay Up, Soldier!" could not be counted ("no resources"), the
/// fight was worth 0 XP ("no stat block"), and a creature's resistances worked only as effects, which read as conditions
/// on the board and could be removed with one. Defences join the damage path where a stat block's do
/// (<see cref="CombatWork.Adjustments"/>), the CR gives the XP <c>end</c> counts, and the uses are ordinary
/// <c>"limited:&lt;name&gt;"</c> resources, spent and refused by <c>use</c> as a stat block's are.
/// </remarks>
public static partial class CombatTracker
{
    /// <summary>The most uses a custom combatant's limited use may have.</summary>
    public const int MaxCustomUses = 99;

    /// <summary>Whether an add or set entry gives any custom-combatant field.</summary>
    private static bool GivesCustom(IReadOnlyList<string>? resist, IReadOnlyList<string>? immune, IReadOnlyList<string>? vulnerable,
        Encounters.ChallengeRating? cr, IReadOnlyDictionary<string, int>? uses) =>
        resist is not null || immune is not null || vulnerable is not null || cr is not null || uses is not null;

    /// <summary>
    /// The refusal of a custom-combatant field on a combatant with a stat block or a sheet. It names the way to get what the
    /// refused field was for (check K-3): an effect for more defences, <c>end {xp}</c> for its XP, and for an extra limited
    /// use a custom combatant (a monster) or the sheet's resources (a character), so no field is left a dead end.
    /// </summary>
    private static DndInputException NotCustom(
        string where, string who, bool statBlock, IReadOnlyList<string>? resist, IReadOnlyList<string>? immune, IReadOnlyList<string>? vulnerable,
        Encounters.ChallengeRating? cr, IReadOnlyDictionary<string, int>? uses)
    {
        var ways = new List<string>();
        if (resist is not null || immune is not null || vulnerable is not null)
        {
            ways.Add("for more defences, add an effect: " +
                     CombatCalls.Combat("condition", ("targets", new[] { CombatCalls.Fill }), ("add", new[] { "<name>" }), ("effect", CombatCalls.Object(("resist", new[] { "fire" })))));
        }

        if (cr is not null)
        {
            ways.Add(statBlock
                ? "its XP is its stat block's CR's; for a different total, give xp at end: " + CombatCalls.Combat("end", ("xp", CombatCalls.Fill))
                : "a character with a sheet is worth no XP; to award some, give xp at end: " + CombatCalls.Combat("end", ("xp", CombatCalls.Fill)));
        }

        if (uses is not null)
        {
            ways.Add(statBlock
                ? "for a limited use its stat block lacks, add the creature as a custom combatant (name, hp and ac, no srd) with uses"
                : "its limited uses are its sheet's resources: add one with campaign_character update (sheet resources [{name, max}]) between fights");
        }

        return new DndInputException(
            $"{where}: resist, immune, vulnerable, cr and uses are for a custom combatant (a name with no srd, or a character without a sheet); " +
            $"{who} takes them from its {(statBlock ? "stat block" : "sheet")}. {char.ToUpperInvariant(ways[0][0])}{ways[0][1..]}" +
            string.Concat(ways.Skip(1).Select(w => "; " + w)) + ".");
    }

    /// <summary>Canonical damage types (or "all"), each refused by its field when it is not one.</summary>
    private static IReadOnlyList<string> DefenceTypes(IReadOnlyList<string>? types, string field) =>
        (types ?? []).Select(t => string.Equals(t?.Trim(), DamageAdjustmentEntry.AllTypes, StringComparison.OrdinalIgnoreCase)
                ? DamageAdjustmentEntry.AllTypes
                : DamageType(t ?? string.Empty, field)!)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    /// <summary>The named limited uses, checked: a one-line name with a letter or digit, given once, with 1 to <see cref="MaxCustomUses"/> uses.</summary>
    private static List<(string Name, int Max)> CustomUses(IReadOnlyDictionary<string, int>? uses, string where)
    {
        var list = new List<(string, int)>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (given, max) in uses ?? new Dictionary<string, int>())
        {
            var name = given?.Trim() ?? string.Empty;
            if (name.Length == 0 || name.Length > MaxConditionName || name.Any(char.IsControl))
            {
                throw new DndInputException($"{where} uses: a use's name is one line of 1 to {N(MaxConditionName)} characters, e.g. {{\"Second Wind\": 1}}.");
            }

            if (CampaignText.Key(name).Length == 0)
            {
                throw new DndInputException(NoLetterOrDigit($"{where} uses name", name, $"{where} uses"));
            }

            if (!keys.Add(CampaignText.Key(name)))
            {
                throw new DndInputException($"{where} uses names {name} twice; give each use once.");
            }

            // Worded for uses (review combat.10): "is 0; it is 1 to 99" read oddly and gave no way on.
            if (max is < 1 or > MaxCustomUses)
            {
                throw new DndInputException($"{where} uses \"{DslText.Echo(name)}\" is {N(max)}; a use has 1 to {N(MaxCustomUses)} uses" +
                    (max < 1 ? " (spend them with the use action; a use stays once added)." : "."));
            }

            list.Add((name, max));
        }

        return list;
    }

    /// <summary>Checks an add entry's custom-combatant fields (the refusals come before anything is planned).</summary>
    private static void ValidateCustom(AddEntry entry, string where, bool sheetSeeded)
    {
        if (!GivesCustom(entry.Resist, entry.Immune, entry.Vulnerable, entry.Cr, entry.Uses))
        {
            return;
        }

        if (entry.Monster is not null || sheetSeeded)
        {
            throw NotCustom(where, entry.Monster is not null ? "a monster" : entry.EntityHandle ?? entry.EntityName ?? "a character", entry.Monster is not null,
                entry.Resist, entry.Immune, entry.Vulnerable, entry.Cr, entry.Uses);
        }

        _ = DefenceTypes(entry.Resist, $"{where} resist");
        _ = DefenceTypes(entry.Immune, $"{where} immune");
        _ = DefenceTypes(entry.Vulnerable, $"{where} vulnerable");
        _ = CustomUses(entry.Uses, where);
    }

    /// <summary>A new custom combatant with its entry's defences, CR and limited uses.</summary>
    private static CombatantState WithCustom(CombatantState c, AddEntry entry, string where)
    {
        var stats = new CustomStats
        {
            Cr = entry.Cr,
            Resist = DefenceTypes(entry.Resist, $"{where} resist"),
            Immune = DefenceTypes(entry.Immune, $"{where} immune"),
            Vulnerable = DefenceTypes(entry.Vulnerable, $"{where} vulnerable"),
        };
        var resources = c.Resources;
        foreach (var (name, max) in CustomUses(entry.Uses, where))
        {
            resources = Copy(resources, R.Limited(name), new CombatResource { Name = name, Max = max, Used = 0 });
        }

        return c with { Custom = stats.IsEmpty ? null : stats, Resources = resources };
    }

    /// <summary>Checks a set entry's custom-combatant fields against the combatant it changes.</summary>
    private static void ValidateCustom(SetEntry entry, CombatantState c, string where)
    {
        if (!GivesCustom(entry.Resist, entry.Immune, entry.Vulnerable, entry.Cr, entry.Uses))
        {
            return;
        }

        if (c.StatBlock is not null || c.IsSheetSeeded)
        {
            throw NotCustom(where, c.Name, c.StatBlock is not null, entry.Resist, entry.Immune, entry.Vulnerable, entry.Cr, entry.Uses);
        }

        _ = DefenceTypes(entry.Resist, $"{where} resist");
        _ = DefenceTypes(entry.Immune, $"{where} immune");
        _ = DefenceTypes(entry.Vulnerable, $"{where} vulnerable");
        foreach (var (name, max) in CustomUses(entry.Uses, where))
        {
            if (CustomUse(c, name) is { } existing && (existing.Value.Used ?? 0) > max)
            {
                throw new DndInputException($"{where}: {c.Name}'s {existing.Value.Name ?? name} has {N(existing.Value.Used ?? 0)} used already; give it at least that many uses.");
            }
        }
    }

    /// <summary>
    /// A set entry's custom-combatant fields applied: each defence list given replaces the old one (an empty list clears
    /// it), cr replaces the CR, and each use given sets that use's maximum (what was used is kept; a new name adds one).
    /// What changed goes into <paramref name="updated"/> for the <c>set</c> row and line.
    /// </summary>
    private static void SetCustom(CombatWork w, string id, SetEntry entry, string where, JsonObject updated)
    {
        if (!GivesCustom(entry.Resist, entry.Immune, entry.Vulnerable, entry.Cr, entry.Uses))
        {
            return;
        }

        var c = w.Get(id);
        var before = c.Custom ?? new CustomStats();
        var after = before with
        {
            Resist = entry.Resist is null ? before.Resist : DefenceTypes(entry.Resist, $"{where} resist"),
            Immune = entry.Immune is null ? before.Immune : DefenceTypes(entry.Immune, $"{where} immune"),
            Vulnerable = entry.Vulnerable is null ? before.Vulnerable : DefenceTypes(entry.Vulnerable, $"{where} vulnerable"),
            Cr = entry.Cr ?? before.Cr,
        };
        foreach (var (field, was, now) in new[] { ("resist", before.Resist, after.Resist), ("immune", before.Immune, after.Immune), ("vulnerable", before.Vulnerable, after.Vulnerable) })
        {
            if (!was.SequenceEqual(now, StringComparer.Ordinal))
            {
                updated[field] = new JsonArray(now.Select(t => (JsonNode)t).ToArray());
            }
        }

        if (after.Cr != before.Cr)
        {
            updated["cr"] = after.Cr.ToString();
        }

        var resources = c.Resources;
        var uses = new JsonObject();
        foreach (var (name, max) in CustomUses(entry.Uses, where))
        {
            var existing = CustomUse(c, name);
            if (existing is { } e && e.Value.Max == max)
            {
                continue;
            }

            var key = existing?.Key ?? R.Limited(name);
            resources = Copy(resources, key, existing is { } old ? old.Value with { Max = max } : new CombatResource { Name = name, Max = max, Used = 0 });
            uses[existing?.Value.Name ?? name] = max;
        }

        if (uses.Count > 0)
        {
            updated["uses"] = uses;
        }

        w.Put(c with { Custom = after.IsEmpty ? null : after, Resources = resources });
    }

    /// <summary>A combatant's limited use of this name (its key compared), or null.</summary>
    private static KeyValuePair<string, CombatResource>? CustomUse(CombatantState c, string name)
    {
        var key = CampaignText.Key(name);
        foreach (var pair in c.Resources)
        {
            if (pair.Key.StartsWith(R.LimitedPrefix, StringComparison.Ordinal) && CampaignText.Key(pair.Value.Name ?? pair.Key[R.LimitedPrefix.Length..]) == key)
            {
                return pair;
            }
        }

        return null;
    }

    /// <summary>
    /// What a <c>set</c> line says of the custom fields it changed: "resist none → fire, cold", "cr none → 2",
    /// "Stay Up, Soldier! uses 2 → 3" (before is the combatant before the step).
    /// </summary>
    private static IEnumerable<string> CustomChanges(CombatantState before, JsonObject updated)
    {
        foreach (var (field, was) in new[] { ("resist", before.Custom?.Resist), ("immune", before.Custom?.Immune), ("vulnerable", before.Custom?.Vulnerable) })
        {
            if (updated[field] is JsonArray now)
            {
                yield return $"{field} {Types(was ?? [])} → {Types(now.Select(n => n!.GetValue<string>()).ToList())}";
            }
        }

        if (updated["cr"] is { } cr)
        {
            yield return $"cr {before.Custom?.Cr?.ToString() ?? "none"} → {cr.GetValue<string>()}";
        }

        if (updated["uses"] is JsonObject uses)
        {
            foreach (var (name, max) in uses)
            {
                yield return $"{name} uses {(CustomUse(before, name) is { } old ? N(old.Value.Max ?? 0) : "none")} → {max!.ToJsonString()}";
            }
        }

        static string Types(IReadOnlyList<string> types) => types.Count == 0 ? "none" : string.Join(", ", types);
    }

    /// <summary>The add line's parts for a custom combatant's stats: "CR 2", "resists fire", "Stay Up, Soldier! 2/2".</summary>
    private static IEnumerable<string> CustomParts(CombatantState c)
    {
        if (c.Custom is { } custom)
        {
            if (custom.Cr is { } cr)
            {
                yield return $"CR {cr}";
            }

            if (custom.Resist.Count > 0)
            {
                yield return $"resists {string.Join(", ", custom.Resist)}";
            }

            if (custom.Immune.Count > 0)
            {
                yield return $"immune to {string.Join(", ", custom.Immune)}";
            }

            if (custom.Vulnerable.Count > 0)
            {
                yield return $"vulnerable to {string.Join(", ", custom.Vulnerable)}";
            }
        }

        if (c.StatBlock is null && !c.IsSheetSeeded)
        {
            foreach (var (key, resource) in c.Resources.Where(p => p.Key.StartsWith(R.LimitedPrefix, StringComparison.Ordinal) && p.Value.Max is not null))
            {
                yield return $"{resource.Name ?? key[R.LimitedPrefix.Length..]} {N(resource.Left ?? 0)}/{N(resource.Max!.Value)}";
            }
        }
    }
}
