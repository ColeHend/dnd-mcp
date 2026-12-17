using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using DndMcp.Domain.Features;
using Plans = DndMcp.Domain.Simulation.SimulationValues.MagicWeapons;
using V = DndMcp.Domain.Features.DslValues;

namespace DndMcp.Domain.Simulation.Archetypes;

/// <summary>
/// The magic weapons plan for party archetypes (Stage 2, item 2.6, D7; S2-D4: party archetypes only): <c>magic_weapons</c>
/// <c>"by_level"</c> (the default), <c>"none"</c>, <c>"+1"</c>, <c>"+2"</c> or <c>"+3"</c>.
///
/// <para>
/// <b>Why a plan at all.</b> The archetypes take the DMG 2014 "Starting at Higher Levels" table's +1 weapon at level 11
/// (<see cref="ArchetypeParts"/>). Tables differ: some hand out a +1 weapon at level 3, some none at all. Against a 2014
/// monster that resists or ignores "nonmagical attacks" the choice decides the fight (the 2014 Iron Golem: a level 10
/// party wins about 8%, a level 11 party, with +1 weapons, almost always), so the user has to be able to say which table
/// this is. 2014 <c>5e-SRD-Magic-Items.json</c> "Weapon, +1, +2, or +3": "a bonus to attack and damage rolls"; 2024
/// "Weapon +1": "+1 bonus to attack rolls and damage rolls".
/// </para>
/// <para>
/// <b>A transform of the member, not of the definitions.</b> <see cref="Apply"/> runs after <see cref="ArchetypeCatalog.Build"/>
/// and rewrites only the member's own build, so the archetype definitions, the default's members and everything pinned on
/// them (the goldens, the DPR curves, the catalogue tests) stay as they are. Each weapon archetype's weapon is a split pair
/// (<see cref="ArchetypeParts.WeaponWithPlusOne"/>): the mundane X to level 10 and "+1 X" from 11. The plan keeps the half
/// active at the member's level, renamed "+b X" (or X for none), with the plan's bonus on to-hit and damage and the
/// <c>magical</c> property when b &gt; 0, drops the other half, and renames every modifier's reference to either half.
/// The 2014 rogue's offhand shortsword, the 2024 rogue's scimitar and the monk's strikes are not pairs: one magic weapon
/// per character, as by_level gives.
/// </para>
/// </summary>
internal static class MagicWeapons
{
    /// <summary>The words of <see cref="ArchetypeCatalog.SharedRules"/> the plan replaces.</summary>
    internal const string SharedRulesWeapon = "(but a +1 weapon from 11)";

    /// <summary>The member assumption <see cref="ArchetypeCatalog"/> ends every member with, which the plan replaces.</summary>
    internal const string MemberAssumption = "No feats, species traits or magic items except a +1 weapon from level 11 for weapon users.";

    /// <summary>The default plan: null or <c>"by_level"</c> (already canonical: the simulator matches the caller's spelling first).</summary>
    public static bool IsDefault(string? plan) => plan is null or Plans.ByLevel;

    /// <summary>
    /// <paramref name="m"/> with its weapon set by <paramref name="plan"/>, a canonical <c>magic_weapons</c> value; null or
    /// "by_level" returns <paramref name="m"/> itself, so the default changes nothing at all.
    /// </summary>
    public static ArchetypeMember Apply(ArchetypeMember m, string? plan)
    {
        if (IsDefault(plan))
        {
            return m;
        }

        var bonus = Plans.Bonus(plan!);
        var attacks = m.Build.Attacks ?? [];
        var renames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var kept = new List<AttackSpec>();
        foreach (var attack in attacks)
        {
            if (PartnerOf(attack, attacks) is { } plusOne)
            {
                var name = attack.Name!;
                var renamed = bonus > 0 ? $"+{Number(bonus)} {name}" : name;
                renames[name] = renamed;
                renames[plusOne.Name!] = renamed;
                var active = m.Level <= ArchetypeParts.LastMundaneLevel ? attack : plusOne;
                kept.Add(Rewrite(active, renamed, bonus, Dice(attack), attack.Properties ?? []));
            }
            else if (!IsPlusOneHalf(attack, attacks))
            {
                kept.Add(attack);
            }
        }

        var modifiers = (m.Build.Modifiers ?? []).Select(modifier => Renamed(modifier, renames)).ToList();
        return m with
        {
            Build = m.Build with { Attacks = kept, Modifiers = modifiers },
            Assumptions = m.Assumptions.Select(a => a == MemberAssumption ? Assumption(plan!) : a).ToList(),
        };
    }

    /// <summary>
    /// The member's build with each split weapon pair (X to level 10, "+1 X" from 11) cut to the half active at
    /// <paramref name="level"/>, under the DEFAULT plan, which <see cref="Apply"/> leaves alone. The inactive half goes, and
    /// every modifier reference to either half names the active one (Stage 3, ARCH C1: a feature that names "Greatsword" at
    /// level 11 would otherwise be refused, as the DSL checks an extra_attack's attack is active when the modifier is). A
    /// build with no pair (a non-default plan already cut it) comes back as it is. Only features and <c>compare</c> use it,
    /// so no entry without them changes.
    /// </summary>
    public static BuildSpec Collapse(BuildSpec build, int level)
    {
        var attacks = build.Attacks ?? [];
        if (!attacks.Any(a => PartnerOf(a, attacks) is not null))
        {
            return build;
        }

        var renames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var kept = new List<AttackSpec>();
        foreach (var attack in attacks)
        {
            if (PartnerOf(attack, attacks) is { } plusOne)
            {
                var active = level <= ArchetypeParts.LastMundaneLevel ? attack : plusOne;
                renames[attack.Name!] = active.Name!;
                renames[plusOne.Name!] = active.Name!;
                kept.Add(active);
            }
            else if (!IsPlusOneHalf(attack, attacks))
            {
                kept.Add(attack);
            }
        }

        return build with { Attacks = kept, Modifiers = (build.Modifiers ?? []).Select(m => Renamed(m, renames)).ToList() };
    }

    /// <summary>
    /// For each weapon the archetype has as a split pair (its default build's), the names a feature may give it (the mundane
    /// name, "+1 X", and the plan's "+2 X" and "+3 X") mapped to the name the member's build has now at its level (the
    /// active half, as the plan named it). A name the build already has maps to itself and is left out.
    /// </summary>
    public static IReadOnlyDictionary<string, string> ActiveNames(BuildSpec defaultBuild, BuildSpec current)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var defaults = defaultBuild.Attacks ?? [];
        var now = current.Attacks ?? [];
        foreach (var attack in defaults)
        {
            if (PartnerOf(attack, defaults) is null)
            {
                continue;
            }

            var names = new[] { attack.Name!, ArchetypeParts.PlusOne(attack.Name!), $"+2 {attack.Name}", $"+3 {attack.Name}" };
            if (now.FirstOrDefault(a => names.Contains(a.Name, StringComparer.OrdinalIgnoreCase))?.Name is not { } active)
            {
                continue;
            }

            foreach (var name in names.Where(n => !string.Equals(n, active, StringComparison.OrdinalIgnoreCase)))
            {
                map[name] = active;
            }
        }

        return map;
    }

    /// <summary>
    /// The shared rules line for <paramref name="plan"/> (a canonical value or null): <see cref="ArchetypeCatalog.SharedRules"/>
    /// with "(but a +1 weapon from 11)" as "(no magic weapons)" or "(but a +2 weapon)".
    /// </summary>
    public static string SharedRules(string? plan) =>
        IsDefault(plan)
            ? ArchetypeCatalog.SharedRules
            : ArchetypeCatalog.SharedRules.Replace(
                SharedRulesWeapon,
                Plans.Bonus(plan!) == 0 ? "(no magic weapons)" : $"(but a +{Number(Plans.Bonus(plan!))} weapon)",
                StringComparison.Ordinal);

    /// <summary>
    /// Whether the archetype carries a weapon the plan changes (fighter, barbarian, paladin, ranger, rogue), read from the
    /// definitions themselves: a caveat suggests magic_weapons only to members it would help.
    /// </summary>
    public static bool UsesWeapon(string archetype) => WeaponUsers.Value.Contains(archetype);

    private static readonly Lazy<HashSet<string>> WeaponUsers = new(() =>
        ArchetypeCatalog.Names
            .Where(name => V.Editions.Set.Values.Any(e => ArchetypeCatalog.Build(name, 1, e).Build.Attacks is { } a && a.Any(x => PartnerOf(x, a) is not null)))
            .ToHashSet(StringComparer.Ordinal));

    private static string Assumption(string plan)
    {
        var bonus = Plans.Bonus(plan);
        return bonus == 0
            ? $"No feats, species traits or magic items (magic_weapons {Plans.None})."
            : $"No feats, species traits or magic items except a +{Number(bonus)} weapon for weapon users (magic_weapons {plan}).";
    }

    // The "+1 X" half of the split pair whose mundane half is attack, or null when attack is no pair's mundane half.
    private static AttackSpec? PartnerOf(AttackSpec attack, IReadOnlyList<AttackSpec> attacks) =>
        attack is { Name: { } name, UntilLevel: ArchetypeParts.LastMundaneLevel }
            ? attacks.FirstOrDefault(a => a.FromLevel == ArchetypeParts.MagicWeaponLevel &&
                                          string.Equals(a.Name, ArchetypeParts.PlusOne(name), StringComparison.OrdinalIgnoreCase))
            : null;

    private static bool IsPlusOneHalf(AttackSpec attack, IReadOnlyList<AttackSpec> attacks) =>
        attacks.Any(a => PartnerOf(a, attacks) is { } plusOne && ReferenceEquals(plusOne, attack));

    // The mundane half's damage dice ("2d6"): the plan's bonus goes on X's dice, not on the +1 half's "2d6+1".
    private static string Dice(AttackSpec mundane) =>
        mundane.Damage is JsonElement { ValueKind: JsonValueKind.String } element && element.GetString() is { } dice
            ? dice
            : throw new InvalidOperationException($"The archetype weapon {mundane.Name} has no plain damage dice.");

    // The active half, copied through its own JSON (the binding options, as BuildResolver copies a modifier), so its count,
    // level range, mastery and every other field stay exactly as the definition wrote them.
    private static AttackSpec Rewrite(AttackSpec active, string name, int bonus, string dice, IReadOnlyList<string> mundaneProperties)
    {
        var json = JsonSerializer.SerializeToNode(active, DslJson.Options)!.AsObject();
        json["name"] = name;
        json["damage"] = bonus > 0 ? $"{dice}+{Number(bonus)}" : dice;
        var properties = new JsonArray();
        IReadOnlyList<string> given = bonus > 0 ? [.. mundaneProperties, V.Properties.Magical] : mundaneProperties;
        foreach (var property in given)
        {
            properties.Add(property);
        }

        json["properties"] = properties;
        if (json["to_hit"] is not JsonObject toHit)
        {
            toHit = new JsonObject();
            json["to_hit"] = toHit;
        }

        toHit.Remove("bonus");
        if (bonus > 0)
        {
            toHit["bonus"] = bonus;
        }

        return json.Deserialize<AttackSpec>(DslJson.Options)!;
    }

    // The modifier with its attack and attacks references renamed (duplicates merged: Steady Aim named both halves); one
    // that names neither half is returned as it is.
    private static ModifierSpec Renamed(ModifierSpec modifier, IReadOnlyDictionary<string, string> renames)
    {
        string Map(string name) => renames.TryGetValue(name.Trim(), out var renamed) ? renamed : name;
        var attackChanges = modifier.Attack is { } attack && renames.ContainsKey(attack.Trim());
        var attacksChange = modifier.Attacks is { } list && list.Any(a => renames.ContainsKey(a.Trim()));
        if (!attackChanges && !attacksChange)
        {
            return modifier;
        }

        var json = JsonSerializer.SerializeToNode(modifier, DslJson.Options)!.AsObject();
        if (attackChanges)
        {
            json["attack"] = Map(modifier.Attack!);
        }

        if (attacksChange)
        {
            var names = new JsonArray();
            foreach (var name in modifier.Attacks!.Select(Map).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                names.Add(name);
            }

            json["attacks"] = names;
        }

        return json.Deserialize<ModifierSpec>(DslJson.Options)!;
    }

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// The bonus of a magic weapon this plan renamed ("+b X": b, 1 to 3), else 0. Lane ANTI reads it (A2.6): a field takes
    /// the bonus away while it covers the wielder or the target.
    /// </summary>
    internal static int BonusOf(string name) =>
        name.Length > 3 && name[0] == '+' && name[1] is >= '1' and <= '3' && name[2] == ' ' ? name[1] - '0' : 0;
}
