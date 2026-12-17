using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using DndMcp.Domain.Core;
using DndMcp.Domain.Features;
using DndMcp.Domain.Simulation.Archetypes;
using V = DndMcp.Domain.Features.DslValues;

namespace DndMcp.Domain.Simulation;

/// <summary>
/// <c>features</c> on a party or enemy entry (Stage 3, 3.3): "fighter 6 with Great Weapon Master" without writing a build.
/// Each feature (as <c>balance_compare</c>'s) is merged into the entry's build by <see cref="FeatureMerge"/>, the merge
/// <c>compare</c> already uses, in list order; <c>compare</c>'s own feature goes on top for the compared member.
///
/// <para>
/// <b>Why collision rules.</b> An archetype's build carries names its traits look for: a weapon is a pair "X" (to level
/// 10) and "+1 X" (from 11); a slot plan funds the modifier or attack named like its spell; Rage and Reckless Attack are
/// found by name; Dueling and Archery are modifiers. A feature that reuses one of those names, or names the inactive half
/// of a weapon, would be refused for a reason the model never wrote, or would run twice without a word. U-ARCH measured
/// six such cases on 0.7.2's <c>compare</c>; the rules below (C1-C5, C7', C8) settle them, for features and for
/// <c>compare</c> on an archetype member alike. A <c>build</c> or a <c>character</c>'s sim_profile has no traits, so it
/// takes the merge as it stands.
/// </para>
/// <para>
/// <b>What is not recomputed.</b> Traits come from the archetype name and level, so a feature's ability scores reach the
/// build (attacks, spell DCs, HP, AC) but not ally buffs (the paladin's aura, Bardic Inspiration) or class features (a monk's
/// Deflect, Stunning Strike DC): they keep the archetype's scores, and a Read as line says so (review B8, option b).
/// </para>
/// </summary>
internal static class EntryFeatures
{
    /// <summary>At most this many features an entry.</summary>
    public const int MaxFeatures = 5;

    // The fighting style a class takes as a modifier (the fighter's is the build's field, which a feature replaces by itself).
    // Kept here because MartialArchetypes is not this lane's: the names are the ones it writes (paladin Dueling, ranger Archery).
    private static readonly IReadOnlyDictionary<string, string> StyleModifiers =
        new Dictionary<string, string> { ["paladin"] = "Dueling", ["ranger"] = "Archery" };

    private const string ReadAs = SimulationInput.ReadAsPrefix;

    /// <summary>
    /// The entry with its features merged: the expanded entry whose build is the merged build and whose hit points and AC
    /// are re-derived from the merged scores when the entry gave none. Problems go to <paramref name="problems"/> (the
    /// entry comes back unchanged), Read as lines to <paramref name="notes"/> (null: dropped, for a lookup that only
    /// matches names).
    /// </summary>
    /// <param name="where">The entry as messages name it ("party item 1 (fighter)").</param>
    public static CombatantSpec Apply(
        string where, SimulationCombatant combatant, CombatantSpec expanded, RulingsSpec? rulings, List<string> problems, List<string>? notes)
    {
        var features = combatant.Features;
        if (features is not { Count: > 0 })
        {
            return expanded;
        }

        var spec = combatant.Spec;
        if (spec.Monster is not null)
        {
            problems.Add(
                CustomStatBlocks.IsCustomRef(combatant.Monster?.Ref)
                    ? $"{where}: features go on an archetype, build or character; a custom block's features go in its custom_monsters block."
                    : $"{where}: features go on an archetype, build or character; a monster's come from its stat block (for a homebrew one, use custom_monsters).");
            return expanded;
        }

        if (expanded.Build is not { } baseline)
        {
            problems.Add($"{where}: features go on an archetype, build or character; a placeholder has none.");
            return expanded;
        }

        if (features.Count > MaxFeatures)
        {
            problems.Add($"{where}: features has {Number(features.Count)} items; give at most {Number(MaxFeatures)}.");
            return expanded;
        }

        var level = expanded.Level ?? baseline.Level ?? 1;
        var arch = Arch.Of(spec, baseline, level);
        var before = problems.Count;
        var local = new List<string>();

        // A build entry's own notes first (its resolution is not run on its own once it has features).
        if (arch is null)
        {
            try
            {
                local.AddRange(BuildResolver.Resolve(baseline, level, rulings, where + " build", BuildUse.Simulation).InputNotes);
            }
            catch (DndInputException ex)
            {
                problems.Add(ex.Message);
                return expanded;
            }
        }

        var build = arch is null ? baseline : MagicWeapons.Collapse(baseline, level);
        ItemOrigins? origins = null;
        for (var f = 0; f < features.Count; f++)
        {
            var label = $"features item {Number(f + 1)}";
            if (features[f] is not { } given)
            {
                problems.Add($"{where}: {label} is null; give a feature like {{\"name\": \"Great Weapon Master\", \"modifiers\": [...]}}.");
                continue;
            }

            var feature = given;
            if (arch is not null)
            {
                var step = arch.Prepare(where, label, "features", build, feature, problems, local);
                if (step is null)
                {
                    continue;
                }

                (build, feature) = step.Value;
            }

            try
            {
                (build, origins) = FeatureMerge.MergeWithOrigins(build, feature);
            }
            catch (DndInputException ex)
            {
                problems.Add($"{where}: {label}: {ex.Message}");
            }
        }

        if (problems.Count > before)
        {
            return expanded;
        }

        ResolvedBuild resolved;
        try
        {
            // One feature: each item is named in the list the model wrote it in, as compare names them. Several: the merged
            // positions (an item's feature cannot be told from the merge's origins).
            var names = features.Count == 1 && origins is not null ? ItemNames.Merged(origins) : ItemNames.Positional;
            resolved = BuildResolver.Resolve(build, [level], rulings, where + " build with its features", BuildUse.Simulation, names, $"{where} features item 1")[0];
        }
        catch (DndInputException ex)
        {
            problems.Add(ex.Message);
            return expanded;
        }

        // A baseline item's own note was said with the baseline (a build) or never exists (an archetype): the merged
        // resolution's notes name the features' items only when one feature was given.
        local.AddRange(resolved.InputNotes);
        notes?.AddRange(local);
        var merged = expanded with { Build = build with { Name = baseline.Name } }; // the entry keeps its own name, not "X + Feature"
        return arch is null ? merged : arch.WithAbilities(where, "features", spec, merged, resolved.Abilities, arch.DefaultAbilities, notes);
    }

    /// <summary>
    /// <c>compare</c>'s variant: the member's build with <paramref name="feature"/> merged in, under the same collision
    /// rules when the member is an archetype (Stage 3 A3: "applied to <c>features</c> and to <c>compare</c> on an archetype
    /// member"), else exactly <see cref="FeatureMerge.MergeWithOrigins"/>.
    /// </summary>
    /// <exception cref="DndInputException">The feature collides with the archetype, or is not valid.</exception>
    public static (BuildSpec Variant, ItemOrigins Origins) ForCompare(
        string where, SimulationCombatant combatant, CombatantSpec entry, FeatureSpec feature, List<string> notes)
    {
        var baseline = entry.Build!;
        var level = entry.Level ?? baseline.Level ?? 1;
        if (Arch.Of(combatant.Spec, baseline, level) is not { } arch)
        {
            return FeatureMerge.MergeWithOrigins(baseline, feature);
        }

        var problems = new List<string>();
        var build = MagicWeapons.Collapse(baseline, level);
        if (arch.Prepare(where, "compare feature", "compare feature", build, feature, problems, notes) is not { } step)
        {
            DslProblems.ThrowIfAny(problems, "simulation");
            throw new DndInputException(string.Join(" ", problems));
        }

        return FeatureMerge.MergeWithOrigins(step.Build, step.Feature);
    }

    /// <summary>
    /// The entry with hit points and AC re-derived when <c>compare</c>'s feature changed an archetype member's scores
    /// (the same rule as <see cref="Apply"/>); a score the entry's own features already set is not said again
    /// (<paramref name="featured"/> is the entry's scores before compare). Any other entry comes back as it is.
    /// </summary>
    public static CombatantSpec ForCompareStats(string where, SimulationCombatant combatant, CombatantSpec entry, ResolvedAbilities merged, ResolvedAbilities featured, List<string> notes)
    {
        var level = entry.Level ?? entry.Build?.Level ?? 1;
        return entry.Build is { } build && Arch.Of(combatant.Spec, build, level) is { } arch
            ? arch.WithAbilities(where, "compare feature", combatant.Spec, entry, merged, featured, notes)
            : entry;
    }

    /// <summary>
    /// The entry's feature items as a build fragment, for the anti-magic checks' note on a save effect left at the default
    /// "magical" (C8): an archetype entry has no build of its own, so its features' items stand for it. Null when the entry
    /// has none.
    /// </summary>
    public static BuildSpec? Fragment(SimulationCombatant combatant)
    {
        if (combatant.Features is not { Count: > 0 } features)
        {
            return null;
        }

        var items = features.Where(f => f is not null).ToList();
        return new BuildSpec
        {
            Name = "features",
            Attacks = items.SelectMany(f => f.Attacks ?? []).ToList(),
            Modifiers = items.SelectMany(f => f.Modifiers ?? []).ToList(),
        };
    }

    /// <summary>"Great Weapon Master" or "Great Weapon Master +2": the first feature's name (30 characters at most), then how many more.</summary>
    public static string FromSuffix(SimulationCombatant combatant)
    {
        var names = Names(combatant);
        if (names.Count == 0)
        {
            return string.Empty;
        }

        var first = DslText.Echo(names[0]);
        first = first.Length > 30 ? first[..29] + "…" : first;
        return names.Count == 1 ? $" + {first}" : $" + {first} +{Number(names.Count - 1)}";
    }

    /// <summary>The feature names an entry gave, in order; empty for none.</summary>
    public static IReadOnlyList<string> Names(SimulationCombatant combatant) =>
        combatant.Features?.Where(f => f is not null).Select(f => f.Name?.Trim() ?? "feature").ToList() ?? [];

    /// <summary>
    /// The one assumption line, "Features: Fighter: Great Weapon Master; Rogue: Alert, Sharpshooter; and 1 more" (at most 4
    /// entries named), or null when no entry has features.
    /// </summary>
    public static string? AssumptionLine(IReadOnlyList<(string Label, IReadOnlyList<string> Names, bool Druid)> entries)
    {
        var featured = entries.Where(e => e.Names.Count > 0).ToList();
        if (featured.Count == 0)
        {
            return null;
        }

        var shown = featured.Take(4).Select(e => $"{e.Label}: {string.Join(", ", e.Names.Select(DslText.Echo))}{(e.Druid ? " (features apply out of beast form)" : string.Empty)}");
        var more = featured.Count > 4 ? $"; and {Number(featured.Count - 4)} more" : string.Empty;
        return $"Features: {string.Join("; ", shown)}{more}";
    }

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>The archetype an entry is, as the collision rules need it.</summary>
    private sealed class Arch
    {
        private readonly ArchetypeMember _default;
        private readonly ArchetypeTraits _traits;
        private readonly HashSet<string> _modifierNames;
        private readonly HashSet<string> _slotNames;
        private readonly HashSet<string> _buffNames;
        private readonly HashSet<string> _traitAttacks;

        private Arch(string name, string edition, int level)
        {
            Name = name;
            Edition = edition;
            Level = level;
            _default = ArchetypeCatalog.Build(name, level, edition);
            _traits = ArchetypeCatalog.Traits(name, level, edition);
            var ordinal = StringComparer.OrdinalIgnoreCase;
            _modifierNames = (_default.Build.Modifiers ?? []).Select(m => m.Name?.Trim()).OfType<string>().ToHashSet(ordinal);
            var spells = _traits.Slots?.Spells ?? [];
            _slotNames = spells.SelectMany(s => new[] { s.Label, s.Modifier }).OfType<string>().Select(s => s.Trim()).ToHashSet(ordinal);
            _buffNames = _traits.Buffs.Select(b => b.Label.Trim()).ToHashSet(ordinal);
            var attacks = (_default.Build.Attacks ?? []).Select(a => a.Name?.Trim()).OfType<string>().ToHashSet(ordinal);
            _traitAttacks = spells.Select(s => s.Modifier).OfType<string>().Where(attacks.Contains).Select(s => s.Trim()).ToHashSet(ordinal);
        }

        public string Name { get; }

        public string Edition { get; }

        public int Level { get; }

        /// <summary>The archetype of an entry, or null for a build (or anything without an <c>archetype</c>).</summary>
        public static Arch? Of(CombatantSpec spec, BuildSpec build, int level) =>
            spec.Archetype is { } archetype && PartyArchetypes.Canonical(archetype) is { } name && build.Edition is { } edition
                ? new Arch(name, edition, level)
                : null;

        /// <summary>
        /// One feature read against the archetype: C1 (weapon halves read as the active one), C2 (names the traits use),
        /// C3 (concentration), C5 (a fighting style) and C7' (a reaction attack). Null, with problems added, when the
        /// feature cannot be merged; else the build (a style modifier removed) and the feature (references renamed).
        /// </summary>
        public (BuildSpec Build, FeatureSpec Feature)? Prepare(
            string where, string label, string readLabel, BuildSpec build, FeatureSpec feature, List<string> problems, List<string> notes)
        {
            var at = At(where);
            var before = problems.Count;

            // C2: names the archetype's traits look for.
            var modifiers = feature.Modifiers ?? [];
            for (var m = 0; m < modifiers.Count; m++)
            {
                if (modifiers[m]?.Name?.Trim() is not { Length: > 0 } name)
                {
                    continue;
                }

                var kind = _buffNames.Contains(name) ? "an ally buff" : _slotNames.Contains(name) ? "its slots cast it" : _modifierNames.Contains(name) ? "a class feature" : null;
                if (kind is not null)
                {
                    problems.Add(
                        $"{at} {label} modifiers item {Number(m + 1)} is named \"{DslText.Echo(name)}\", which the {Name} archetype already has ({kind}); give it another name.");
                }
            }

            var attacks = feature.Attacks ?? [];
            for (var a = 0; a < attacks.Count; a++)
            {
                if (attacks[a]?.Name?.Trim() is not { Length: > 0 } name)
                {
                    continue;
                }

                var trait = _traitAttacks.Contains(name) ? "slot plan"
                    : Edition == V.Editions.E2014 && Name == "monk" && string.Equals(name, MartialArchetypes.KiEmpoweredStrike, StringComparison.OrdinalIgnoreCase) ? "Ki-Empowered Strike rule"
                    : null;
                if (trait is not null)
                {
                    problems.Add($"{at} {label} attacks item {Number(a + 1)} is named \"{DslText.Echo(name)}\", which the {Name} archetype's {trait} uses; give it another name.");
                }
            }

            // C3: the build has one concentration effect at this level already.
            // Only the archetype's own concentration counts: two concentrating features are the build validator's to refuse.
            if (Concentrating(modifiers) && ConcentrationNow(_default.Build) is { } spell)
            {
                problems.Add($"{at}: the {Name} archetype concentrates on {DslText.Echo(spell)} at level {Number(Level)}; a feature that needs Concentration needs a build instead.");
            }

            if (problems.Count > before)
            {
                return null;
            }

            // C1: a weapon named as its inactive half, or by its base name under a magic_weapons plan, is the active one.
            var map = MagicWeapons.ActiveNames(_default.Build, build);
            var renamedAttacks = new List<AttackSpec>();
            var changed = false;
            for (var a = 0; a < attacks.Count; a++)
            {
                if (attacks[a]?.Name?.Trim() is { } name && map.TryGetValue(name, out var active))
                {
                    renamedAttacks.Add(WithName(attacks[a], active));
                    notes.Add($"{ReadAs}{where} {label} attacks item {Number(a + 1)} (\"{DslText.Echo(name)}\") is the {Name}'s \"{active}\" at level {Number(Level)}.");
                    changed = true;
                }
                else
                {
                    renamedAttacks.Add(attacks[a]);
                }
            }

            var renamedModifiers = new List<ModifierSpec>();
            for (var m = 0; m < modifiers.Count; m++)
            {
                var (renamed, said) = WithReferences(modifiers[m], map);
                renamedModifiers.Add(renamed);
                if (said is { } pair)
                {
                    var named = modifiers[m].Name is { } n && !string.IsNullOrWhiteSpace(n) ? $" ({modifiers[m].Kind} \"{DslText.Echo(n.Trim())}\")" : $" ({modifiers[m].Kind})";
                    notes.Add($"{ReadAs}{where} {label} modifiers item {Number(m + 1)}{named} attack \"{DslText.Echo(pair.From)}\" is the {Name}'s \"{pair.To}\" at level {Number(Level)}.");
                    changed = true;
                }
            }

            // C5: a feature's fighting style takes the place of the class's style modifier.
            var forBuild = build;
            if (feature.FightingStyle is { } style && StyleModifiers.TryGetValue(Name, out var old) && (build.Modifiers ?? []).Any(m => IsNamed(m, old)))
            {
                var active = (build.Modifiers ?? []).Any(m => IsNamed(m, old) && (m.FromLevel ?? DslLimits.MinLevel) <= Level && Level <= (m.UntilLevel ?? DslLimits.MaxLevel));
                forBuild = build with { Modifiers = (build.Modifiers ?? []).Where(m => !IsNamed(m, old)).ToList() };
                if (active)
                {
                    notes.Add($"{ReadAs}{where} {readLabel} fighting_style \"{DslText.Echo(style)}\" replaces the {Name}'s {old}.");
                }
            }

            // C7': a reaction attack takes the one reaction before the archetype's own reaction trait does.
            if (modifiers.Any(IsReactionAttack) && ReactionsLine() is { } reactions)
            {
                notes.Add($"{ReadAs}{where} {label}: its reaction attack takes the {Name}'s reaction before {reactions}.");
            }

            var result = changed
                ? new FeatureSpec
                {
                    Name = feature.Name,
                    Attacks = feature.Attacks is null ? null : renamedAttacks,
                    Modifiers = feature.Modifiers is null ? null : renamedModifiers,
                    Abilities = feature.Abilities,
                    FightingStyle = feature.FightingStyle,
                }
                : feature;
            return (forBuild, result);
        }

        /// <summary>
        /// C4: the entry's HP and AC from the merged scores when it gave none, and a Read as line for each score the
        /// feature changed: abilities SET a score, the archetype keeps its own for ally buffs and class features.
        /// </summary>
        public CombatantSpec WithAbilities(
            string where, string label, CombatantSpec given, CombatantSpec entry, ResolvedAbilities merged, ResolvedAbilities before, List<string>? notes)
        {
            var changed = V.Abilities.All.Where(a => merged.Score(a) != before.Score(a)).ToList();
            if (changed.Count == 0)
            {
                return entry;
            }

            var (hp, ac) = ArchetypeCatalog.Rederive(Name, Edition, Level, merged);
            var result = entry with { Hp = given.Hp is null ? hp : entry.Hp, Ac = given.Ac is null ? ac : entry.Ac };
            var (hpBefore, acBefore) = ArchetypeCatalog.Rederive(Name, Edition, Level, before);
            foreach (var ability in changed)
            {
                // "for HP and AC" only when this one score, alone, moves an HP or AC the entry did not give.
                var alone = new ResolvedAbilities(
                    ability == V.Abilities.Str ? merged.Str : before.Str, ability == V.Abilities.Dex ? merged.Dex : before.Dex,
                    ability == V.Abilities.Con ? merged.Con : before.Con, ability == V.Abilities.Int ? merged.Int : before.Int,
                    ability == V.Abilities.Wis ? merged.Wis : before.Wis, ability == V.Abilities.Cha ? merged.Cha : before.Cha);
                var (hpAlone, acAlone) = ArchetypeCatalog.Rederive(Name, Edition, Level, alone);
                var derived = (given.Hp is null && hpAlone != hpBefore) || (given.Ac is null && acAlone != acBefore);
                notes?.Add(
                    $"{ReadAs}{where} {label} abilities {ability} {Number(merged.Score(ability))} replaces the {Name}'s {Number(before.Score(ability))} " +
                    $"at level {Number(Level)}{(derived ? " for HP and AC" : string.Empty)} (abilities set a score; give the total); " +
                    $"ally buffs and class features keep {Number(before.Score(ability))}.");
            }

            return result;
        }

        // "party item 1 (fighter)" already names the archetype when the entry has no name of its own; else add it.
        private string At(string where) => where.EndsWith($"({Name})", StringComparison.OrdinalIgnoreCase) ? where : $"{where} ({Name})";

        private static bool IsNamed(ModifierSpec modifier, string name) => string.Equals(modifier.Name?.Trim(), name, StringComparison.OrdinalIgnoreCase);

        private bool Concentrating(IReadOnlyList<ModifierSpec> modifiers) =>
            modifiers.Any(m => m?.Concentration == true && (m.FromLevel ?? DslLimits.MinLevel) <= Level && Level <= (m.UntilLevel ?? DslLimits.MaxLevel));

        public ResolvedAbilities DefaultAbilities => _default.Abilities;

        // The archetype's own concentration modifier active at the entry's level: what the feature would be a second of.
        private string? ConcentrationNow(BuildSpec build) =>
            (build.Modifiers ?? []).Where(m =>
                m.Concentration == true && (m.FromLevel ?? DslLimits.MinLevel) <= Level && Level <= (m.UntilLevel ?? DslLimits.MaxLevel))
                .Select(m => m.Name ?? "an effect").FirstOrDefault();

        private static bool IsReactionAttack(ModifierSpec? modifier) =>
            modifier is not null && V.Kinds.Set.TryMatch(modifier.Kind, out var kind) && kind == V.Kinds.ExtraAttack &&
            V.ExtraAttackActions.Set.TryMatch(modifier.Action, out var action) && action == V.ExtraAttackActions.Reaction;

        // What the archetype's own reaction is spent on at this level, in the words of its routine; null when it has none.
        private string? ReactionsLine()
        {
            var names = new List<string>();
            foreach (var spell in _traits.Slots?.Spells ?? [])
            {
                if (spell.Use == SpellUse.Shield)
                {
                    names.Add("Shield");
                }
                else if (spell.Use == SpellUse.Counter)
                {
                    names.Add("Counterspell");
                }
            }

            if (_traits.Martial is { UncannyDodge: true })
            {
                names.Add("Uncanny Dodge");
            }

            if (Name == "monk" && Level >= 3)
            {
                names.Add(Edition == V.Editions.E2014 ? "Deflect Missiles" : "Deflect Attacks");
            }

            return names.Count == 0 ? null : string.Join(" and ", names);
        }

        private static AttackSpec WithName(AttackSpec attack, string name)
        {
            var json = JsonSerializer.SerializeToNode(attack, DslJson.Options)!.AsObject();
            json["name"] = name;
            return json.Deserialize<AttackSpec>(DslJson.Options)!;
        }

        // The modifier with its attack and attacks references renamed through the map, and the first pair it changed.
        private static (ModifierSpec Modifier, (string From, string To)? Said) WithReferences(ModifierSpec modifier, IReadOnlyDictionary<string, string> map)
        {
            (string From, string To)? said = null;
            var json = JsonSerializer.SerializeToNode(modifier, DslJson.Options)!.AsObject();
            var changed = false;
            if (modifier.Attack?.Trim() is { } attack && map.TryGetValue(attack, out var one))
            {
                json["attack"] = one;
                said = (attack, one);
                changed = true;
            }

            if (modifier.Attacks is { } list && list.Any(a => map.ContainsKey(a.Trim())))
            {
                var names = new JsonArray();
                foreach (var name in list.Select(a => map.TryGetValue(a.Trim(), out var to) ? to : a).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    names.Add(name);
                }

                said ??= list.Where(a => map.ContainsKey(a.Trim())).Select(a => (a, map[a.Trim()])).First();
                json["attacks"] = names;
                changed = true;
            }

            return changed ? (json.Deserialize<ModifierSpec>(DslJson.Options)!, said) : (modifier, null);
        }
    }
}
