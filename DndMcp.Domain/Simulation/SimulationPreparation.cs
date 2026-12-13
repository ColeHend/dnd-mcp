using System.Globalization;
using DndMcp.Domain.Core;
using DndMcp.Domain.Features;
using DndMcp.Domain.Simulation.Archetypes;
using V = DndMcp.Domain.Features.DslValues;

namespace DndMcp.Domain.Simulation;

/// <summary>One entry as compiled: its label, side, where it came from, and its creatures' ids.</summary>
/// <param name="Where">The entry as messages name it ("party item 2 (Fighter)"), for a problem found after compiling (the comparison's variant).</param>
/// <param name="Placeholder">A resumed fight's dead creature kept only for its place in the order (<see cref="CombatantStart.Placeholder"/>): left out of the report.</param>
/// <param name="Archetype">The archetype's catalogue name for an archetype entry (for the report's caveats), else null.</param>
/// <param name="Level">The entry's level as simulated (a build's or archetype's), else 0.</param>
internal sealed record PreparedEntry(string Label, int Side, string Source, int[] Ids, bool DeathSaves, string Where, bool Placeholder = false,
                                     string? Archetype = null, int Level = 0);

/// <summary>A validated, compiled run: what every fight shares, and what the report echoes.</summary>
internal sealed record PreparedRun(
    FightSetup Setup,
    FightSetup? Variant,
    IReadOnlyList<PreparedEntry> Entries,
    int Iterations,
    string EnemyHp,
    double? Precision,
    int? Replay,
    IReadOnlyList<PolicyEcho> Policies,
    IReadOnlyList<string> Assumptions,
    IReadOnlyList<StatBlockWarnings> Warnings,
    int CompareMember,
    string? CompareMemberName,
    string? CompareFeature,
    bool Resumed = false,
    IReadOnlyList<string>? InputNotes = null,
    string? Start = null)
{
    public int Combatants => Setup.Templates.Length;
}

/// <summary>
/// Validates a <see cref="SimulationSpec"/> and compiles it (contract §5.1, §5.3). Field problems are collected — up to five
/// in one <see cref="DndInputException"/>, each starting with the item as the host's argument guard names it
/// ("party item 2 (Fighter): hp is required with a build …") — before anything is resolved; a build that fails its own
/// validation is reported by the resolver, with the item in its subject.
/// </summary>
internal static class SimulationPreparation
{
    public static PreparedRun Prepare(SimulationSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var inputNotes = new List<string>();
        spec = Unwrapped(spec, inputNotes);
        var problems = new List<string>();
        var party = spec.Party ?? [];
        var enemies = spec.Enemies ?? [];
        if (party.Count == 0)
        {
            // The smallest entry, as the description teaches it (review ux.11), not a build with an elided body.
            problems.Add("party is empty; give at least one combatant, e.g. [{\"archetype\": \"fighter\", \"level\": 5}].");
        }

        if (enemies.Count == 0)
        {
            problems.Add("enemies is empty; give at least one combatant, e.g. [{\"monster\": \"Ogre\", \"count\": 3}].");
        }

        CheckTopLevel(spec, problems);
        var entries = party.Select((c, i) => (Side: 0, Item: i, Combatant: c))
            .Concat(enemies.Select((c, i) => (Side: 1, Item: i, Combatant: c)))
            .ToList();
        var expanded = new List<CombatantSpec>();
        var fightEdition = Match(V.Editions.Set, spec.Edition);
        for (var e = 0; e < entries.Count; e++)
        {
            var (side, item, combatant) = entries[e];
            var where = Where(side, item, combatant?.Spec);
            expanded.Add(CheckEntry(where, combatant, fightEdition, problems));

            // The entry's own current_hp, temp_hp and uses_left become its start (contract Stage 1, 1.7, 1.13).
            if (combatant is not null && EntryStart.Gives(combatant.Spec))
            {
                entries[e] = (side, item, EntryStart.Check(where, combatant, expanded[e], problems));
            }
        }

        StartPreparation.Check(spec, entries, expanded, problems);

        var total = expanded.Sum(e => Math.Clamp(e.Count ?? 1, 1, SimulationLimits.MaxCount));
        if (total > SimulationLimits.MaxCombatants)
        {
            problems.Add($"the fight has {Number(total)} combatants (counting copies); at most {SimulationLimits.MaxCombatants} are simulated. Lower some counts.");
        }

        CheckCompare(spec, party, expanded, problems);
        DslProblems.ThrowIfAny(problems, "simulation");

        var policies = spec.Policies ?? new PolicySpec();
        var partyTargeting = Match(SimulationValues.Targeting.PartySet, policies.Party) ?? SimulationValues.Targeting.FocusFire;
        var enemyTargeting = Match(SimulationValues.Targeting.EnemiesSet, policies.Enemies) ?? SimulationValues.Targeting.Spread;
        var legendary = Match(SimulationValues.LegendaryResistance.Set, policies.LegendaryResistance) ?? SimulationValues.LegendaryResistance.Conditions;
        var healing = Match(SimulationValues.Healing.Set, policies.Healing) ?? SimulationValues.Healing.Downed;
        var surprise = Match(SimulationValues.Surprise.Set, spec.Surprise) ?? SimulationValues.Surprise.None;
        var enemyHp = Match(SimulationValues.EnemyHp.Set, spec.EnemyHp) ?? SimulationValues.EnemyHp.Average;

        // Resolve builds (each throws its own exception, with the item in its subject) and compile every creature.
        var templates = new List<CombatantTemplate>();
        var prepared = new List<PreparedEntry>();
        var labels = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var resolved = new ResolvedBuild?[expanded.Count];
        for (var e = 0; e < expanded.Count; e++)
        {
            var (side, item, combatant) = entries[e];
            var entry = expanded[e];
            var where = Where(side, item, combatant.Spec);
            if (entry.Build is { } build)
            {
                resolved[e] = BuildResolver.Resolve(build, entry.Level ?? build.Level ?? 1, spec.Rulings, where + " build", BuildUse.Simulation);
                inputNotes.AddRange(resolved[e]!.InputNotes);
            }

            // An archetype's expansion always has a name (the catalogue's, "Wizard"), so it never falls through to its spelling.
            var baseLabel = OneLine(entry.Name) ?? (combatant.Monster is { } block ? block.Name : entry.Build?.Name ?? "combatant");
            var count = entry.Count ?? 1;
            var ids = new int[count];
            var deathSaves = entry.Build is not null ? side == 0 || entry.DeathSaves == true : entry.DeathSaves == true;
            for (var copy = 0; copy < count; copy++)
            {
                var label = UniqueLabel(labels, baseLabel);
                var id = templates.Count;
                ids[copy] = id;
                templates.Add(combatant.Monster is { } monster
                    ? CombatantCompiler.FromStatBlock(monster, entry, id, side, label, enemyHp == SimulationValues.EnemyHp.Roll && side == 1, spec.Lair)
                    : resolved[e] is { } resolvedBuild
                        ? CombatantCompiler.FromBuild(resolvedBuild, entry, id, side, label, deathSaves)
                        : CombatantCompiler.Placeholder(id, side, label));
            }

            var source = combatant.Monster is { } m
                ? $"monster {m.Ref}"
                : resolved[e] is null
                    ? "placeholder"
                    : combatant.Spec.Archetype is { } archetype
                        ? $"archetype {PartyArchetypes.Canonical(archetype) ?? archetype} (level {Number(resolved[e]!.Level)}, {resolved[e]!.Edition})"
                        : $"build \"{resolved[e]!.Name}\" (level {Number(resolved[e]!.Level)}, {resolved[e]!.Edition})";
            prepared.Add(new PreparedEntry(baseLabel, side, source, ids, deathSaves || (combatant.Monster is not null && entry.DeathSaves == true), where,
                StartPreparation.IsPlaceholder(combatant),
                combatant.Spec.Archetype is { } named && resolved[e] is not null ? PartyArchetypes.Canonical(named) : null,
                resolved[e]?.Level ?? 0));
        }

        var resume = spec.Resume is { } given ? StartPreparation.Order(given, prepared.Select(p => p.Ids).ToList()) : ((int[] Order, int StartAt)?)null;
        var resumedCreature = resume is { } at ? at.Order[at.StartAt] : -1;
        var (unmatched, starts, entryStarts) = CompileStarts(entries, expanded, prepared, templates, resumedCreature, inputNotes);
        var first = Enumerable.Range(0, entries.Count).First(e => entries[e].Side != 0 || !prepared[e].Placeholder);
        var edition = Match(V.Editions.Set, spec.Edition) ?? EditionOf(entries[first].Combatant, resolved[first]);
        var setup = new FightSetup
        {
            Templates = templates.ToArray(),
            Entries = prepared.Select(p => p.Ids).ToArray(),
            Edition = edition,
            Surprise = surprise,
            RoundCap = spec.RoundCap,
            PartyTargeting = partyTargeting,
            EnemyTargeting = enemyTargeting,
            LegendaryResistance = legendary,
            Healing = healing,
            FinishDowned = policies.FinishDowned == true,
            PcsWinTies = policies.PcsWinTies == true,
            FixedOrder = resume?.Order,
            StartAt = resume?.StartAt ?? 0,
            StartRound = spec.Resume?.Round ?? 1,
            Seeded = resume is not null || templates.Any(t => t.Start is not null),
        };
        SetThreat(templates);

        FightSetup? variant = null;
        string? memberName = null;
        string? featureName = null;
        var member = spec.Compare?.Member ?? 0;
        if (spec.Compare is { } compare)
        {
            var e = member - 1;
            var entry = expanded[e];
            // Items named in the list the model wrote them in, and Read as lines for the feature's own items only, placed as
            // the call placed them ("compare feature modifiers item 1"): the base build's were printed with it (review F-S2).
            var (merged, origins) = FeatureMerge.MergeWithOrigins(entry.Build!, compare.Feature!);
            var variantBuild = BuildResolver.Resolve(
                merged, [entry.Level ?? merged.Level ?? 1], spec.Rulings, prepared[e].Where + " variant", BuildUse.Simulation, ItemNames.Merged(origins), "compare feature")[0];
            inputNotes.AddRange(variantBuild.InputNotes);
            var variantTemplates = templates.ToArray();
            foreach (var id in prepared[e].Ids)
            {
                variantTemplates[id] = CombatantCompiler.FromBuild(variantBuild, entry, id, 0, templates[id].Label, prepared[e].DeathSaves);
                variantTemplates[id].Threat = templates[id].Threat;
                if (starts[e] is { } start)
                {
                    // The same live state, matched against the variant's own resources and setups (its names may differ).
                    variantTemplates[id].Start = StartPreparation.Compile(start, variantTemplates[id], setup.Entries, resumedCreature, prepared[e].Where, [], []);
                }
            }

            variant = new FightSetup
            {
                Templates = variantTemplates,
                Entries = setup.Entries,
                Edition = setup.Edition,
                Surprise = setup.Surprise,
                RoundCap = setup.RoundCap,
                PartyTargeting = setup.PartyTargeting,
                EnemyTargeting = setup.EnemyTargeting,
                LegendaryResistance = setup.LegendaryResistance,
                Healing = setup.Healing,
                FinishDowned = setup.FinishDowned,
                PcsWinTies = setup.PcsWinTies,
                FixedOrder = setup.FixedOrder,
                StartAt = setup.StartAt,
                StartRound = setup.StartRound,
                Seeded = setup.Seeded,
            };
            memberName = prepared[e].Label;
            featureName = compare.Feature!.Name;
        }

        var echo = new List<PolicyEcho>
        {
            new("party", partyTargeting, SimulationValues.Targeting.Meaning(partyTargeting)),
            new("enemies", enemyTargeting, SimulationValues.Targeting.Meaning(enemyTargeting)),
            new("legendary_resistance", legendary, SimulationValues.LegendaryResistance.Meaning(legendary)),
            new("healing", healing, SimulationValues.Healing.Meaning(healing)),
            new("finish_downed", setup.FinishDowned ? "true" : "false", setup.FinishDowned ? "enemies keep attacking party members at 0 HP" : "creatures at 0 HP are not attacked (an area with room can still catch them)"),
            new("pcs_win_ties", setup.PcsWinTies ? "true" : "false", setup.PcsWinTies ? "initiative ties go to the party" : "initiative ties: higher modifier, then a roll-off"),
        };

        return new PreparedRun(
            setup,
            variant,
            prepared,
            spec.Iterations,
            enemyHp,
            spec.Precision,
            spec.Replay,
            echo,
            [
                .. Assumptions(templates.Where(t => t.Start is not { Placeholder: true }).ToList(), setup, enemyHp, surprise, spec.Lair),
                .. PartyArchetypes.ReportAssumptions(entries
                    .Select((entry, e) => (entry.Combatant.Spec.Archetype, Build: resolved[e], prepared[e].Placeholder))
                    .Where(a => a.Archetype is not null && !a.Placeholder)
                    .Select(a => (a.Archetype!, a.Build!.Level, a.Build.Edition))),
                .. StartAssumptions(setup, prepared, unmatched),
            ],
            Warnings(entries.Where((_, e) => !prepared[e].Placeholder).Select(e => (e.Side, e.Combatant.Monster)).ToList()),
            member,
            memberName,
            featureName,
            setup.Seeded,
            inputNotes.Distinct(StringComparer.Ordinal).ToList(),
            StartLine(setup, entryStarts));
    }

    /// <summary>
    /// Who starts how, for the report's header (contract Stage 1, 1.4): the fresh-fight line when nothing changes the start;
    /// else the entries' own starts (<see cref="EntryStart.Assumptions"/>, which says that everyone else starts fresh), and
    /// a live state's, said in a line of its own. Who starts wounded or spent is the answer's premise, so it is in the
    /// header, not in the assumptions near the end.
    /// </summary>
    private static string? StartLine(FightSetup setup, IReadOnlyList<(string Label, int MaxHp, CombatantStart Start, IReadOnlyList<string> Read)> entryStarts)
    {
        var lines = EntryStart.Assumptions(entryStarts).ToList();
        if (setup.FixedOrder is not null)
        {
            lines.Add("Resumed from a live fight: each combatant starts with the live state's HP, conditions and uses left (HP at start in the table).");
        }
        else if (setup.Templates.Any(t => t.Start is { FromEntry: false, Placeholder: false }))
        {
            lines.Add(entryStarts.Count == 0
                ? "Some combatants start from a live state (HP at start in the table); everyone else starts at full HP with every resource."
                : "Some combatants start from a live state (HP at start in the table).");
        }

        return lines.Count == 0 ? null : string.Join(" ", lines);
    }

    /// <summary>
    /// <paramref name="spec"/> with every value that matches only once one pair of extra quotes is taken off
    /// (<c>"surprise": "\"party\""</c>, sonnet P05) read as that value, each with its <c>Read as:</c> line in
    /// <paramref name="notes"/> (contract Stage 1, 1.5): the top-level choices, the policies, and each entry's archetype,
    /// position and edition. Anything else is left exactly as given, so a value that is not one is still refused, quoting
    /// what the model sent; a spec with nothing to unwrap is returned as is.
    /// </summary>
    private static SimulationSpec Unwrapped(SimulationSpec spec, List<string> notes)
    {
        var before = notes.Count;
        var edition = SimulationInput.Unwrapped(V.Editions.Set, "edition", spec.Edition, notes);
        var surprise = SimulationInput.Unwrapped(SimulationValues.Surprise.Set, "surprise", spec.Surprise, notes);
        var enemyHp = SimulationInput.Unwrapped(SimulationValues.EnemyHp.Set, "enemy_hp", spec.EnemyHp, notes);
        var policies = spec.Policies is not { } given
            ? null
            : new PolicySpec
            {
                Party = SimulationInput.Unwrapped(SimulationValues.Targeting.PartySet, "policies party", given.Party, notes),
                Enemies = SimulationInput.Unwrapped(SimulationValues.Targeting.EnemiesSet, "policies enemies", given.Enemies, notes),
                LegendaryResistance = SimulationInput.Unwrapped(SimulationValues.LegendaryResistance.Set, "policies legendary_resistance", given.LegendaryResistance, notes),
                Healing = SimulationInput.Unwrapped(SimulationValues.Healing.Set, "policies healing", given.Healing, notes),
                FinishDowned = given.FinishDowned,
                PcsWinTies = given.PcsWinTies,
            };
        var party = UnwrappedEntries(spec.Party, 0, notes);
        var enemies = UnwrappedEntries(spec.Enemies, 1, notes);
        if (notes.Count == before)
        {
            return spec;
        }

        return new SimulationSpec
        {
            Party = party,
            Enemies = enemies,
            Iterations = spec.Iterations,
            RoundCap = spec.RoundCap,
            Edition = edition,
            Surprise = surprise,
            EnemyHp = enemyHp,
            Precision = spec.Precision,
            Replay = spec.Replay,
            Policies = policies,
            Compare = spec.Compare,
            Rulings = spec.Rulings,
            Resume = spec.Resume,
            Lair = spec.Lair,
        };
    }

    private static IReadOnlyList<SimulationCombatant> UnwrappedEntries(IReadOnlyList<SimulationCombatant>? entries, int side, List<string> notes)
    {
        if (entries is null)
        {
            return [];
        }

        var result = new List<SimulationCombatant>(entries.Count);
        for (var item = 0; item < entries.Count; item++)
        {
            if (entries[item] is not { Spec: { } spec } combatant)
            {
                result.Add(entries[item]);
                continue;
            }

            var where = Where(side, item, spec);
            var before = notes.Count;
            var unwrapped = spec with
            {
                Archetype = SimulationInput.Unwrapped(ArchetypeCatalog.Values, $"{where} archetype", spec.Archetype, notes),
                Position = SimulationInput.Unwrapped(SimulationValues.Positions.Set, $"{where} position", spec.Position, notes),
                Edition = SimulationInput.Unwrapped(V.Editions.Set, $"{where} edition", spec.Edition, notes),
            };
            result.Add(notes.Count == before ? combatant : combatant with { Spec = unwrapped });
        }

        return result;
    }

    /// <summary>
    /// Compiles every seeded entry's start against its creature (after all are compiled: conditions name other creatures),
    /// throwing the problems only the compiled creature reveals; returns, per entry label, the names its start gave that
    /// matched nothing (left at their fresh value, said in the assumptions), each entry's start as compiled (an entry's own
    /// resolved by <see cref="EntryStart.Resolve"/>: its uses_left names checked, its slot keys read as its spells' uses),
    /// and the entries that start as their own fields say, for the assumptions.
    /// </summary>
    /// <param name="resumedCreature">The creature whose turn a resume starts at (−1: no resume).</param>
    private static (List<(string Label, List<string> Names)> Unmatched, CombatantStart?[] Starts, List<(string, int, CombatantStart, IReadOnlyList<string>)> EntryStarts)
        CompileStarts(IReadOnlyList<(int Side, int Item, SimulationCombatant Combatant)> entries, IReadOnlyList<CombatantSpec> expanded,
                      IReadOnlyList<PreparedEntry> prepared, List<CombatantTemplate> templates, int resumedCreature, List<string> inputNotes)
    {
        var problems = new List<string>();
        var unmatched = new List<(string, List<string>)>();
        var starts = new CombatantStart?[entries.Count];
        var entryStarts = new List<(string, int, CombatantStart, IReadOnlyList<string>)>();
        var ids = prepared.Select(p => p.Ids).ToList();
        for (var e = 0; e < entries.Count; e++)
        {
            if (entries[e].Combatant.Start is not { } start)
            {
                continue;
            }

            if (start.FromEntry)
            {
                var read = new List<string>();
                var before = problems.Count;
                start = EntryStart.Resolve(start, entries[e].Combatant.Spec, expanded[e], templates[prepared[e].Ids[0]], prepared[e].Where, problems, read, inputNotes);
                if (problems.Count > before)
                {
                    continue;
                }

                entryStarts.Add((prepared[e].Label, templates[prepared[e].Ids[0]].AverageHp, start, read));
            }

            starts[e] = start;
            var names = new List<string>();
            foreach (var id in prepared[e].Ids)
            {
                templates[id].Start = StartPreparation.Compile(start, templates[id], ids, resumedCreature, prepared[e].Where, problems, names);
            }

            if (names.Count > 0)
            {
                unmatched.Add((prepared[e].Label, names.Distinct(StringComparer.OrdinalIgnoreCase).ToList()));
            }
        }

        DslProblems.ThrowIfAny(problems, "simulation");
        return (unmatched, starts, entryStarts);
    }

    /// <summary>What a fight picked up from a live state assumes: where it resumes, the placeholders, the names that matched nothing.</summary>
    private static IEnumerable<string> StartAssumptions(FightSetup setup, IReadOnlyList<PreparedEntry> prepared, List<(string Label, List<string> Names)> unmatched)
    {
        if (setup.FixedOrder is { } order)
        {
            yield return $"Resumed from a live fight in round {Number(setup.StartRound)} at {setup.Templates[order[setup.StartAt]].Label}'s turn, in its order: " +
                         "that turn's start is played again (a recharge or death save rolled anew), the rounds and the round cap count from the resumed round as round 1, " +
                         "and hit points (HP at start, HP lost) are from the live state.";
        }
        else if (setup.Templates.Any(t => t.Start is { FromEntry: false }))
        {
            yield return "Some combatants start from a live state: their hit points (HP at start, HP lost) are from it.";
        }

        var placeholders = prepared.Where(p => p.Placeholder).Select(p => p.Label).ToList();
        if (placeholders.Count > 0)
        {
            yield return $"Placeholders (dead; they only keep their place in the order, so what they imposed still ends on their turns, and are left out of the results): {string.Join(", ", placeholders)}.";
        }

        foreach (var (label, names) in unmatched)
        {
            var one = names.Count == 1;
            yield return $"{label}: the live state's {string.Join(", ", names.Select(n => $"\"{DslText.Echo(n)}\""))} {(one ? "matches" : "match")} none of its uses, " +
                         $"recharges, slot pools or setups here, so {(one ? "it starts" : "they start")} as in a fresh fight.";
        }
    }

    private static void CheckTopLevel(SimulationSpec spec, List<string> problems)
    {
        if (spec.Precision is null && spec.Iterations is < 1 or > SimulationLimits.MaxIterations)
        {
            problems.Add($"iterations is {Number(spec.Iterations)}; it is 1 to {SimulationLimits.MaxIterations:N0} (default {SimulationLimits.DefaultIterations:N0}).");
        }

        if (spec.RoundCap is < 1 or > SimulationLimits.MaxRoundCap)
        {
            problems.Add($"round_cap is {Number(spec.RoundCap)}; it is 1 to {SimulationLimits.MaxRoundCap} (default {SimulationLimits.DefaultRoundCap}).");
        }

        Known(V.Editions.Set, "edition", spec.Edition, problems);
        Known(SimulationValues.Surprise.Set, "surprise", spec.Surprise, problems);
        Known(SimulationValues.EnemyHp.Set, "enemy_hp", spec.EnemyHp, problems);
        if (spec.Precision is { } precision && (!double.IsFinite(precision) || precision < SimulationLimits.MinPrecision || precision > SimulationLimits.MaxPrecision))
        {
            problems.Add(FormattableString.Invariant(
                $"precision is {(double.IsFinite(precision) ? precision.ToString("0.#####", CultureInfo.InvariantCulture) : "not a finite number")}; it is the 95% half-width of P(party wins) to reach, {SimulationLimits.MinPrecision} to {SimulationLimits.MaxPrecision}, e.g. 0.01 for ±1%."));
        }

        var maxReplay = spec.Precision is null ? spec.Iterations : SimulationLimits.MaxIterations;
        if (spec.Replay is { } replay && (replay < 1 || replay > Math.Max(1, maxReplay)))
        {
            problems.Add($"replay is {Number(replay)}; give the number of one fight, 1 to {Number(Math.Max(1, maxReplay))}.");
        }

        if (spec.Policies is { } policies)
        {
            Known(SimulationValues.Targeting.PartySet, "policies party", policies.Party, problems);
            Known(SimulationValues.Targeting.EnemiesSet, "policies enemies", policies.Enemies, problems);
            Known(SimulationValues.LegendaryResistance.Set, "policies legendary_resistance", policies.LegendaryResistance, problems);
            Known(SimulationValues.Healing.Set, "policies healing", policies.Healing, problems);
        }
    }

    /// <summary>
    /// One combatant compiled alone, exactly as <see cref="Prepare"/> compiles an entry (its problems checked the same way,
    /// an archetype expanded, a build resolved), for <see cref="SimulationStartNames.Match"/>: what a start's names are
    /// matched against. Its problems name it "combatant (its name)", since it is no list's item here.
    /// </summary>
    internal static CombatantTemplate CompileAlone(SimulationCombatant combatant, string? edition, RulingsSpec? rulings)
    {
        var problems = new List<string>();
        Known(V.Editions.Set, "edition", edition, problems);
        var name = combatant.Spec is { } spec
            ? OneLine(spec.Name) ?? OneLine(spec.Character) ?? OneLine(spec.Monster) ?? OneLine(spec.Build?.Name) ?? OneLine(spec.Archetype)
            : null;
        var where = name is null ? "combatant" : $"combatant ({DslText.Echo(name)})";
        var entry = CheckEntry(where, combatant, Match(V.Editions.Set, edition), problems);
        DslProblems.ThrowIfAny(problems, "simulation");
        var label = OneLine(entry.Name) ?? (combatant.Monster is { } block ? block.Name : entry.Build?.Name ?? "combatant");
        if (combatant.Monster is { } monster)
        {
            return CombatantCompiler.FromStatBlock(monster, entry, 0, 0, label, rollHp: false);
        }

        return entry.Build is { } build
            ? CombatantCompiler.FromBuild(BuildResolver.Resolve(build, entry.Level ?? build.Level ?? 1, rulings, where + " build", BuildUse.Simulation), entry, 0, 0, label, pcLike: true)
            : CombatantCompiler.Placeholder(0, 0, label);
    }

    /// <param name="where">The entry as messages name it ("party item 2 (Fighter)").</param>
    /// <param name="fightEdition">The fight's edition when the spec gives one: an archetype entry without its own follows it.</param>
    private static CombatantSpec CheckEntry(string where, SimulationCombatant? combatant, string? fightEdition, List<string> problems)
    {
        var spec = combatant?.Spec;
        if (combatant is null || spec is null)
        {
            problems.Add($"{where}: is null; give an object with monster, build, archetype or character.");
            return new CombatantSpec();
        }

        var sources = (spec.Monster is not null ? 1 : 0) + (spec.Build is not null ? 1 : 0) + (spec.Archetype is not null ? 1 : 0) +
                      (spec.Character is not null ? 1 : 0);
        if (sources == 0 && StartPreparation.IsPlaceholder(combatant))
        {
            // A dead creature kept only for its place needs no way to fight (CombatantCompiler.Placeholder): its name is enough.
            if (spec.Name is { } label && !DslText.IsOneLine(label, DslLimits.MaxBuildNameLength))
            {
                problems.Add($"{where}: name must be one line of at most {DslLimits.MaxBuildNameLength} characters.");
            }

            return spec;
        }

        if (sources != 1)
        {
            problems.Add(sources == 0
                ? $"{where}: give exactly one of monster (an SRD monster, e.g. \"Ogre\"), build (a DSL build with hp and ac), archetype or character (a campaign character with a sheet)."
                : $"{where}: give only one of monster, build, archetype and character.");
            return spec;
        }

        if (spec.Monster is not null && combatant.Monster is null)
        {
            throw new ArgumentException($"{where}: monster \"{spec.Monster}\" reached the simulator without its stat block; the host resolves monsters first.", nameof(combatant));
        }

        if (spec.Character is not null)
        {
            // The host expands a character from its sheet (contract D7) before the Domain sees it, as it resolves a monster:
            // one that arrives unexpanded would otherwise be simulated as nothing at all.
            throw new ArgumentException($"{where}: a character entry reached the simulator unexpanded; the host expands characters from their sheets first.", nameof(combatant));
        }

        var expanded = spec;
        if (spec.Archetype is { } archetype)
        {
            if (spec.Level is null)
            {
                // The name first, then the level, in one refusal: "Fighter 5" was told it needs a level, then, with level 5,
                // that "fighter 5" is not an archetype (review ux.12).
                problems.Add(PartyArchetypes.Canonical(archetype) is not null
                    ? $"{where}: archetype needs a level, e.g. \"level\": 5."
                    : LevelInName(archetype) is { } split
                        ? $"{where}: archetype \"{DslText.Echo(archetype)}\" is not a party archetype (did you mean \"archetype\": \"{split.Archetype}\", \"level\": {Number(split.Level)}?)."
                        : $"{where}: {ArchetypeCatalog.Refusal(archetype)} It also needs a level, e.g. \"level\": 5.");
                return spec;
            }

            try
            {
                expanded = Overlay(PartyArchetypes.Expand(archetype, spec.Level.Value, spec.Edition ?? fightEdition), spec);
            }
            catch (DndInputException ex)
            {
                problems.Add($"{where}: {ex.Message}");
                return spec;
            }
        }

        if (spec.Build is not null)
        {
            if (spec.Hp is null)
            {
                problems.Add($"{where}: hp is required with a build, e.g. \"hp\": 44.");
            }

            if (spec.Ac is null)
            {
                problems.Add($"{where}: ac is required with a build, e.g. \"ac\": 18.");
            }

            if (spec.Edition is not null)
            {
                problems.Add($"{where}: edition goes inside the build (build.edition); the entry's edition is for archetypes and monsters.");
            }

            SaveEffectsGivenAttacks(where, spec.Build, problems);
        }
        else if (spec.SaveProficiencies is not null && spec.Archetype is null)
        {
            problems.Add($"{where}: save_proficiencies needs a build; a monster's saves come from its stat block (override one with saves).");
        }

        if (spec.Name is { } name && !DslText.IsOneLine(name, DslLimits.MaxBuildNameLength))
        {
            problems.Add($"{where}: name must be one line of at most {DslLimits.MaxBuildNameLength} characters.");
        }

        InRange(where, "level", spec.Level, DslLimits.MinLevel, DslLimits.MaxLevel, problems);
        InRange(where, "hp", spec.Hp, 1, SimulationLimits.MaxHp, problems);
        InRange(where, "ac", spec.Ac, DslLimits.MinTargetAc, DslLimits.MaxTargetAc, problems);
        InRange(where, "count", spec.Count, 1, SimulationLimits.MaxCount, problems);
        InRange(where, "initiative_bonus", spec.InitiativeBonus, SimulationLimits.MinInitiativeBonus, SimulationLimits.MaxInitiativeBonus, problems);
        Known(SimulationValues.Positions.Set, $"{where}: position", spec.Position, problems);
        Known(V.Editions.Set, $"{where}: edition", spec.Edition, problems);
        foreach (var ability in spec.SaveProficiencies ?? [])
        {
            if (!V.Abilities.Set.TryMatch(ability, out _))
            {
                problems.Add($"{where}: save_proficiencies has \"{DslText.Echo(ability)}\", which is not an ability; they are {V.Abilities.Set.List}.");
            }
        }

        if (spec.Saves is { } saves)
        {
            foreach (var ability in V.Abilities.All)
            {
                InRange(where, $"saves {ability}", saves.Get(ability), DslLimits.MinSaveBonus, DslLimits.MaxSaveBonus, problems);
            }
        }

        return expanded;
    }

    /// <summary>
    /// A save_effect given <c>attacks</c> (haiku P03 tied its breath weapon to an attack of the same name): refused with a
    /// complete save_effect built from its own fields, so the retry is a copy. The build validator's own refusal lists the
    /// fields a save_effect takes, but not that it is an action of its own and needs no attack, and the model kept the
    /// attack that stood for it.
    /// </summary>
    private static void SaveEffectsGivenAttacks(string where, BuildSpec build, List<string> problems)
    {
        var modifiers = build.Modifiers ?? [];
        for (var i = 0; i < modifiers.Count; i++)
        {
            if (modifiers[i] is not { } modifier || !V.Kinds.Set.TryMatch(modifier.Kind, out var kind) || kind != V.Kinds.SaveEffect ||
                (modifier.Attacks is null && modifier.Attack is null))
            {
                continue;
            }

            var item = ItemNames.Positional.One(ItemRef.Of(new ModifierRef(i + 1, V.Kinds.SaveEffect, modifier.Name)));
            var field = modifier.Attacks is not null ? "attacks" : "attack";
            problems.Add(
                $"{where} build: {item}: does not take \"{field}\": a save_effect is an action of its own that forces a saving throw, not part of an " +
                "attack. Leave it out, and drop any attack that only stands for it (an attack rolls to hit); a save forced by a hit is " +
                $"condition_on_hit, which takes attacks. A complete save_effect: {CompleteSaveEffect(modifier)}.");
        }
    }

    // The save_effect without attacks, every field it was given kept and the ones it needs filled with a typical value.
    private static string CompleteSaveEffect(ModifierSpec modifier)
    {
        var json = System.Text.Json.JsonSerializer.SerializeToNode(modifier, DslJson.Options)!.AsObject();
        json.Remove("attacks");
        json.Remove("attack");
        json["kind"] = V.Kinds.SaveEffect;
        json.TryAdd("name", "Breath");
        json.TryAdd("ability", "dex");
        json.TryAdd("dc", 15);
        if (!json.ContainsKey("dice") && !json.ContainsKey("amount"))
        {
            json["dice"] = "8d6";
        }

        json.TryAdd("type", "fire");
        json.TryAdd("on_success", "half");
        return json.ToJsonString(DslJson.Options).Replace("\":", "\": ", StringComparison.Ordinal).Replace(",\"", ", \"", StringComparison.Ordinal);
    }

    /// <summary>
    /// An archetype's expansion with the fields the caller gave laid over it. Saves merge per ability (a given
    /// <c>{"wis": 9}</c> must not drop a paladin's aura on the other five); the archetype's computed saves were made from
    /// its own proficiencies, so given save_proficiencies retire them (else the new proficiencies would change nothing).
    /// </summary>
    private static CombatantSpec Overlay(CombatantSpec archetype, CombatantSpec given) => new()
    {
        Name = given.Name ?? archetype.Name,
        Build = archetype.Build,
        Level = given.Level ?? archetype.Level,
        Hp = given.Hp ?? archetype.Hp,
        Ac = given.Ac ?? archetype.Ac,
        SaveProficiencies = given.SaveProficiencies ?? archetype.SaveProficiencies,
        Saves = MergeSaves(given.Saves, given.SaveProficiencies is null ? archetype.Saves : null),
        InitiativeBonus = given.InitiativeBonus ?? archetype.InitiativeBonus,
        Position = given.Position ?? archetype.Position,
        Count = given.Count ?? archetype.Count,
        DeathSaves = given.DeathSaves ?? archetype.DeathSaves,
    };

    private static SavesSpec? MergeSaves(SavesSpec? given, SavesSpec? archetype) =>
        given is null ? archetype
        : archetype is null ? given
        : new SavesSpec
        {
            Str = given.Str ?? archetype.Str,
            Dex = given.Dex ?? archetype.Dex,
            Con = given.Con ?? archetype.Con,
            Int = given.Int ?? archetype.Int,
            Wis = given.Wis ?? archetype.Wis,
            Cha = given.Cha ?? archetype.Cha,
        };

    private static void CheckCompare(SimulationSpec spec, IReadOnlyList<SimulationCombatant> party, List<CombatantSpec> expanded, List<string> problems)
    {
        if (spec.Compare is not { } compare)
        {
            return;
        }

        if (compare.Member is not { } member)
        {
            problems.Add("compare: member is required: the 1-based position in party of the member to change, e.g. 1.");
        }
        else if (member < 1 || member > party.Count)
        {
            problems.Add($"compare: member is {Number(member)}; the party has {Number(party.Count)} {(party.Count == 1 ? "entry" : "entries")}, so give 1 to {Number(Math.Max(1, party.Count))}.");
        }
        else if (StartPreparation.IsPlaceholder(party[member - 1]))
        {
            problems.Add($"compare: member {Number(member)} is a placeholder (dead, holding its place); compare a member who fights.");
        }
        else if (expanded[member - 1].Build is null)
        {
            problems.Add($"compare: member {Number(member)} is a monster; the feature needs a build or an archetype to add to.");
        }

        if (compare.Feature is null)
        {
            problems.Add("compare: feature is required, e.g. {\"name\": \"Great Weapon Master\", \"modifiers\": [...]}.");
        }
    }

    private static string EditionOf(SimulationCombatant first, ResolvedBuild? build) =>
        first.Monster?.Edition ?? build?.Edition ?? (first.Spec.Edition is { } e && V.Editions.Set.TryMatch(e, out var c) ? c : V.Editions.Default);

    internal static string Where(int side, int item, CombatantSpec? spec)
    {
        var list = side == 0 ? "party" : "enemies";
        var name = spec is null ? null : OneLine(spec.Name) ?? OneLine(spec.Character) ?? OneLine(spec.Monster) ?? OneLine(spec.Build?.Name) ?? OneLine(spec.Archetype);
        return name is null ? $"{list} item {Number(item + 1)}" : $"{list} item {Number(item + 1)} ({DslText.Echo(name)})";
    }

    private static string? OneLine(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    // "Fighter 5", "fighter level 5", "5th-level wizard": an archetype and a level written into one name, or null.
    private static (string Archetype, int Level)? LevelInName(string archetype)
    {
        var words = archetype.Split([' ', '-', ',', '_'], StringSplitOptions.RemoveEmptyEntries)
            .Where(w => !w.Equals("level", StringComparison.OrdinalIgnoreCase) && !w.Equals("lvl", StringComparison.OrdinalIgnoreCase) &&
                        !w.Equals("lv", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var numbers = words.Select((w, i) => (Index: i, Digits: w.TrimEnd('s', 't', 'n', 'd', 'r', 'h', 'S', 'T', 'N', 'D', 'R', 'H')))
            .Where(w => w.Digits.Length is 1 or 2 && w.Digits.All(char.IsAsciiDigit))
            .ToList();
        if (numbers.Count != 1 || numbers[0].Index is not 0 && numbers[0].Index != words.Count - 1 || words.Count < 2)
        {
            return null;
        }

        var level = int.Parse(numbers[0].Digits, NumberStyles.None, CultureInfo.InvariantCulture);
        var name = string.Join(' ', words.Where((_, i) => i != numbers[0].Index));
        return level is >= DslLimits.MinLevel and <= DslLimits.MaxLevel && PartyArchetypes.Canonical(name) is { } canonical ? (canonical, level) : null;
    }

    private static string UniqueLabel(Dictionary<string, int> labels, string label)
    {
        if (!labels.TryGetValue(label, out var seen))
        {
            labels[label] = 1;
            return label;
        }

        while (true)
        {
            seen++;
            var candidate = $"{label} {Number(seen)}";
            if (!labels.ContainsKey(candidate))
            {
                labels[label] = seen;
                labels[candidate] = 1;
                return candidate;
            }
        }
    }

    private static string? Match(DslValueSet set, string? text) => text is not null && set.TryMatch(text, out var canonical) ? canonical : null;

    // A value that is not one is refused naming the nearest that is ("did you mean party?"), never read as it (D2b).
    private static void Known(DslValueSet set, string field, string? text, List<string> problems)
    {
        if (text is not null && !set.TryMatch(text, out _))
        {
            problems.Add(SimulationInput.Refusal(set, field, text));
        }
    }

    private static void InRange(string where, string field, int? value, int min, int max, List<string> problems)
    {
        if (value is { } v && (v < min || v > max))
        {
            problems.Add($"{where}: {field} is {Number(v)}; it is {Number(min)} to {Number(max)}.");
        }
    }

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Each creature's expected damage per round against the other side (for "threat"): its best option's expected damage
    /// against an average opponent — a quick estimate with the opponents' mean AC and saves, at normal odds.
    /// </summary>
    private static void SetThreat(List<CombatantTemplate> templates)
    {
        foreach (var t in templates)
        {
            var opponents = templates.Where(o => o.Side != t.Side && o.Start is not { Placeholder: true }).ToList();
            if (opponents.Count == 0)
            {
                continue;
            }

            var ac = (int)Math.Round(opponents.Average(o => o.ArmorClass));
            if (t.Pc is { } pc)
            {
                var action = pc.ActionQueue.Sum(a => AttackMean(pc.Attacks[a], ac));
                var saves = pc.ActionSaves.Select(s => pc.SaveDamage[s]?.Mean * Math.Min(pc.SaveEffects[s].Targets, opponents.Count) * 0.6 ?? 0).DefaultIfEmpty(0).Max();
                t.Threat = Math.Max(action, saves) + pc.BonusQueue.Sum(a => AttackMean(pc.Attacks[a], ac));
            }
            else
            {
                var best = 0.0;
                foreach (var routine in t.Multiattacks)
                {
                    best = Math.Max(best, routine.Steps.Sum(s => s.Count * ActionMean(s.Action, ac, opponents.Count)) +
                                          (routine.Choose * routine.Options.Select(o => ActionMean(o, ac, opponents.Count)).DefaultIfEmpty(0).Max()));
                }

                foreach (var action in t.Actions)
                {
                    best = Math.Max(best, ActionMean(action, ac, opponents.Count));
                }

                t.Threat = best;
            }
        }
    }

    private static double HitChance(int bonus, int ac) => Math.Clamp((21 + bonus - ac) / 20.0, 0.05, 0.95);

    private static double AttackMean(PcAttack attack, int ac) =>
        HitChance(attack.AttackBonus, ac) * (attack.DiceMean + attack.Flat[(int)LineKind.Action]);

    private static double ActionMean(MonsterAction action, int ac, int opponents) =>
        action.IsAttack ? HitChance(action.AttackBonus, ac) * action.MeanDamage
        : action.IsSave ? action.MeanDamage * 0.6 * Math.Min(opponents, action.AreaCount > 0 ? action.AreaCount : action.Targets)
        : action.IsAutoHit ? action.MeanDamage * action.Targets
        : 0;

    /// <param name="templates">The creatures that fight (placeholders left out: they never act).</param>
    private static IReadOnlyList<string> Assumptions(List<CombatantTemplate> templates, FightSetup setup, string enemyHp, string surprise, bool lair)
    {
        var list = new List<string>
        {
            "No grid, movement, cover, light, terrain or morale; creatures never flee or surrender.",
            "Engagement: each side has a front line (melee) and a back line; melee reaches a standing enemy front-liner (anyone once none stands; fliers reach the back line), ranged attacks and spells reach anyone.",
            "No opportunity attacks but a build's reaction extra attacks (at their per-round chance). A monster's only reactions are Parry (that one attack; only a melee attack if its text says melee attack) and Shield (+5 AC until the start of the caster's next turn), each used when it turns a hit (not a critical hit) into a miss.",
            lair
                ? "In a lair: legendary action and Legendary Resistance counts are the in-lair ones where the stat block has them; lair actions themselves are never simulated."
                : "No lair actions: the fight is not in a lair (legendary action and Legendary Resistance counts are the non-lair ones).",
            "Monster spells are cast at their own level (no upcasting); a monster does not start a concentration spell while concentrating.",
            "Frightened and charmed ignore line of sight; frightened gives Disadvantage while its source lives.",
            "Monsters choose by expected damage (greedy) against the targets their side's policy picks, heal an ally at 25% HP or less, and Dodge when nothing is usable. A condition an action imposes adds its worth times its chance to land: the target's damage per round if it takes its turns (paralyzed, stunned, incapacitated), a quarter if it hampers it (restrained, frightened, prone …), a tenth for exhaustion.",
            "Areas catch the DMG's typical number of creatures (\"Targets in Areas of Effect\", ±1d3 not modelled), never an ally: the standing ones first, front line before back, then those at 0 HP while there is room (a dying creature fails a death save); the damage is rolled once for all.",
            "A creature restrained by something with an escape DC spends its Action trying to escape every turn.",
        };

        var builds = templates.Where(t => t.Pc is not null).Select(t => t.Pc!.Build).DistinctBy(b => b.Name).ToList();
        if (builds.Any(b => b.SetupCosts.Count > 0 || b.Riders.Any(r => r.Concentration) || b.ExtraAttacks.Any(e => e.Concentration) ||
                            b.SaveEffects.Any(e => e.Concentration) || b.ConditionsOnHit.Any(c => c.Concentration)))
        {
            list.Add("Builds: setup costs are paid on the first turn; a concentration modifier lost to damage is set up again when worth its cost (without a setup cost it stays lost); to_hit, bonus_damage and advantage modifiers marked concentration stay on.");
        }

        if (builds.Any(b => b.Riders.Any(r => r.IsOptional && r.Policy == V.Policies.Optimal) || b.DamageRerolls.Any(r => r.Policy == V.Policies.Optimal) ||
                            b.ConditionsOnHit.Any(c => c.Policy == V.Policies.Optimal)))
        {
            list.Add("Builds: the optimal policy is approximated turn by turn (spend now if that beats holding for the turn's remaining attacks), where the closed form optimises exactly.");
        }

        if (builds.Any(b => b.PowerAttacks.Any(p => p.Policy == V.PowerAttackPolicies.Auto)))
        {
            list.Add("Builds: power attack auto is switched on per turn when it raises the turn's expected damage against the current target.");
        }

        foreach (var build in builds)
        {
            // Nick only moves the Light weapon's extra attack from the Bonus Action into the Attack action: noted while the
            // build still makes that attack with the Bonus Action, by balance_dpr's rule and in its words
            // (ResolvedBuild.UnmodelledNickNote; the 2024 rogue archetype's scimitar has modelled it).
            if (build.UnmodelledNickNote() is { } nick)
            {
                list.Add($"{build.Name}: {nick}");
            }

            foreach (var attack in build.Attacks.Where(a => a.Mastery is V.Masteries.Push or V.Masteries.Slow))
            {
                list.Add($"{build.Name}: {attack.Name}'s {attack.Mastery} does nothing without a grid.");
            }
        }

        if (builds.Any(b => b.Attacks.Any(a => a.Mastery == V.Masteries.Sap)))
        {
            list.Add("Sap: a sapped creature has Disadvantage on its next attack roll before the build's next turn.");
        }

        list.Add(setup.Edition == V.Editions.E2024
            ? "The fight follows the 2024 rules: surprise is Disadvantage on initiative, exhaustion is −2 per level on d20 tests, the concentration DC is capped at 30, Grappled gives Disadvantage on attacks against others."
            : "The fight follows the 2014 rules: surprised creatures lose their first turn and have no reactions until it ends, exhaustion level 3 gives Disadvantage on attacks and saves, the concentration DC has no cap.");
        // The meta line names the surprised side; the 2014 rule adds what it costs a legendary creature.
        if (surprise != SimulationValues.Surprise.None && setup.Edition != V.Editions.E2024)
        {
            list.Add($"Surprised: {(surprise == SimulationValues.Surprise.Party ? "the party" : "the enemies")} (a surprised creature also takes no legendary actions until its first turn ends).");
        }

        list.Add(enemyHp == SimulationValues.EnemyHp.Roll
            ? "Enemy hit points are rolled from their hit dice each fight."
            : "Enemy hit points are the stat blocks' averages.");
        // The engine aims a save or auto-hit kill that is not an area at a standing creature it kills (Fight.KillableAmong),
        // which the monsters line's "the targets their side's policy picks" does not say.
        if (templates.Any(t => MonsterActions(t).Any(a => a.KillAtOrBelowHp is not null && a.AreaCount == 0 && (a.IsSave || a.IsAutoHit))))
        {
            list.Add("An outright kill by hit points (Power Word Kill, the 2024 solar's Slaying Bow) is aimed at a standing creature it kills, the side's policy choosing among those, and is valued at the hit points it takes; with none, the policy picks as usual.");
        }

        if (templates.Any(t => t.RegenerationAmount > 0 && t.RegeneratesFromZero))
        {
            list.Add("A regenerating creature at 0 HP (the troll) gets up at the start of its turn unless acid or fire stopped its regeneration, but the fight ends when a side has nobody above 0 HP, so a troll down with its allies counts as beaten (finish it with fire or acid afterwards).");
        }

        // The healing policy "downed" already says so in its meaning.
        if (setup.Healing != SimulationValues.Healing.Downed && templates.Any(t => t.Pc?.Heals.Any(h => h.SelfOnly) == true))
        {
            list.Add("Self-only heals (Second Wind) are used at half HP or less.");
        }

        return list;
    }

    /// <summary>
    /// Everything a monster template can do: its actions, bonus actions and legendary actions, and the actions its
    /// Multiattacks name (the 2024 solar's "It can replace one attack with a use of Slaying Bow"), which are resolved by
    /// name and so are scanned too, in case one is reached only that way. Empty for a party build.
    /// </summary>
    private static IEnumerable<MonsterAction> MonsterActions(CombatantTemplate template) =>
        template.Actions
            .Concat(template.BonusActions)
            .Concat(template.LegendaryActions)
            .Concat(template.Multiattacks.SelectMany(p => p.Steps.Select(s => s.Action).Concat(p.Options)));

    private static IReadOnlyList<StatBlockWarnings> Warnings(IReadOnlyList<(int Side, StatBlock? Monster)> entries)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<StatBlockWarnings>();
        foreach (var (side, monster) in entries.OrderByDescending(e => e.Side))
        {
            if (monster is null || !seen.Add(monster.Ref) || monster.Warnings.Count == 0)
            {
                continue;
            }

            list.Add(new StatBlockWarnings(monster.Name, monster.Ref, side == 0 ? "party" : "enemies", monster.Warnings.Distinct().ToList()));
        }

        return list;
    }
}
