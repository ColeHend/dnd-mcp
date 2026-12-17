using System.Globalization;
using System.Text.RegularExpressions;
using DndMcp.Domain.Characters;
using DndMcp.Domain.Features;
using DndMcp.Domain.Simulation.Archetypes;

namespace DndMcp.Domain.Simulation;

/// <summary>
/// A <c>balance_simulate</c> entry's own starting state (contract Stage 1, 1.7 and 1.13): <c>current_hp</c>,
/// <c>temp_hp</c> and <c>uses_left</c> read into the entry's <see cref="CombatantStart"/>
/// (<see cref="CombatantStart.FromEntry"/>), so "who wins from here" for a wounded party is one call, with no live fight
/// and no lowered <c>hp</c> (which also lowered the maximum, so healing stopped short and massive damage read the wrong
/// number).
///
/// <para>
/// <b>Read by the Domain, not the host.</b> The plan put the mapping in the host's <c>Combatants()</c>; it is here instead
/// so that every refusal names the fields the model sent (<c>current_hp</c>, not the loader's "start hp"), the archetype's
/// slots can be read from its class table, and a direct <see cref="Simulator"/> caller gets the same reading. The host
/// passes the entry through unchanged, on the encounter path too (an appended entry may be wounded).
/// </para>
/// <para>
/// <b>Two stages, as a live start has.</b> <see cref="Check"/> runs with the other entry problems, before anything is
/// compiled: the count of 1, the ranges, blank names. <see cref="Resolve"/> runs once the creature is compiled: each
/// <c>uses_left</c> name must be one of its limited uses or spell slots (else refused listing the keys it has, the split
/// <see cref="CombatantStart"/> documents), no more than it has. An archetype caster's <c>"slot:N"</c> (and
/// <c>"arcanum:N"</c>) keys set its slot pools directly (Stage 2, WIRE X5: the pools of <see cref="SlotPlans"/>), and a key
/// that names one of its spells ("Fireball") is refused with the slot key to give instead, since the spells share the
/// pools and have no uses of their own.
/// </para>
/// </summary>
internal static partial class EntryStart
{
    /// <summary>The most keys a refusal lists before "and N more".</summary>
    private const int MaxKeysListed = 12;

    /// <summary>Whether the entry gives any of the three fields.</summary>
    public static bool Gives(CombatantSpec? spec) => spec is { CurrentHp: not null } or { TempHp: not null } or { UsesLeft: not null };

    /// <summary>
    /// The entry's fields checked (problems for <see cref="DslProblems"/>) and, when they are sound, read into its start;
    /// an entry that gives none, or whose fields have a problem, is returned unchanged (the problem is the answer).
    /// </summary>
    /// <param name="expanded">The entry as checked (an archetype expanded): its count and hit point maximum.</param>
    public static SimulationCombatant Check(string where, SimulationCombatant combatant, CombatantSpec expanded, List<string> problems)
    {
        var spec = combatant.Spec;
        if (!Gives(spec))
        {
            return combatant;
        }

        var before = problems.Count;
        var fields = Fields(spec);
        if (combatant.Start is not null)
        {
            problems.Add($"{where}: {fields.Text} {(fields.One ? "sets" : "set")} how a fresh entry starts, but this entry already starts from the live fight; leave {(fields.One ? "it" : "them")} out.");
            return combatant;
        }

        var count = expanded.Count ?? 1;
        if (count != 1)
        {
            problems.Add($"{where}: {fields.Text} {(fields.One ? "is" : "are")} one creature's, but count is {Number(count)}; give that creature an entry of its own with count 1 " +
                         $"(and the others another entry, count {Number(count - 1)}).");
        }

        var max = expanded.Hp ?? combatant.Monster?.HitPoints;
        if (spec.CurrentHp is { } hp)
        {
            if (hp < 0)
            {
                problems.Add(max is { } m
                    ? $"{where}: current_hp is {Number(hp)}; it is 0 (down, making death saves) to its hit point maximum, {Number(m)}."
                    : $"{where}: current_hp is {Number(hp)}; it is 0 or more.");
            }
            else if (max is { } most && hp > most)
            {
                problems.Add($"{where}: current_hp is {Number(hp)}, above its hit point maximum, {Number(most)} ({MaxSource(combatant, expanded)}); " +
                             $"give current_hp {Number(most)} or less, or set hp to give it a higher maximum.");
            }
        }

        if (spec.TempHp is { } temp && (temp < 0 || temp > SimulationLimits.MaxHp))
        {
            problems.Add($"{where}: temp_hp is {Number(temp)}; it is 0 to {SimulationLimits.MaxHp:N0}.");
        }

        foreach (var (name, uses) in spec.UsesLeft ?? new Dictionary<string, int>())
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                problems.Add($"{where}: uses_left has a blank name; give each feature's name, or a slot key such as \"slot:3\".");
            }
            else if (uses < 0)
            {
                problems.Add($"{where}: uses_left \"{DslText.Echo(name.Trim())}\" is {Number(uses)}; it is 0 (none left) or more.");
            }
        }

        if (problems.Count > before)
        {
            return combatant;
        }

        return combatant with
        {
            Start = new CombatantStart { FromEntry = true, Hp = spec.CurrentHp, TempHp = spec.TempHp, UsesLeft = spec.UsesLeft },
        };
    }

    /// <summary>
    /// An entry's start resolved against its compiled creature: every <c>uses_left</c> name checked (one of its keys, no
    /// more than it has; problems for <see cref="DslProblems"/>), slot keys spelled "slot:N" and read into an archetype
    /// caster's slot pools, and a key naming one of its plan's spells refused. A live state's start is returned as is.
    /// </summary>
    /// <param name="given">The entry as the call gave it (its archetype and level).</param>
    /// <param name="expanded">The entry as checked: an archetype's build carries its edition.</param>
    /// <param name="read">Receives each name as read, for the assumptions: "Action Surge 0", "slot:3 1".</param>
    /// <param name="readAs">Receives a <c>Read as:</c> line for each slot key spelled another way ("slot 3" → "slot:3"; letter case aside).</param>
    public static CombatantStart Resolve(CombatantStart start, CombatantSpec given, CombatantSpec expanded, CombatantTemplate template, string where,
                                         List<string> problems, List<string> read, List<string>? readAs = null)
    {
        if (!start.FromEntry || start.UsesLeft is not { Count: > 0 } named)
        {
            return start;
        }

        var archetype = given.Archetype is { } a && given.Level is { } level && PartyArchetypes.Canonical(a) is { } canonical
            ? (Name: canonical, Level: level, Edition: expanded.Build?.Edition ?? DslValues.Editions.Default)
            : ((string Name, int Level, string Edition)?)null;
        // An archetype caster with a slot plan (Stage 2) has its pools on the template; one without (a 2024 paladin at level 1)
        // still has its class table's slots, which nothing it casts here spends.
        var plan = archetype is not null ? template.Pc?.Slots?.Plan : null;
        var slots = archetype is not { } arch ? null : plan is not null ? PoolSlots(template) : Slots(arch.Name, arch.Level, arch.Edition);
        var spellNames = plan is not null ? SpellNames(plan, archetype!.Value.Edition) : null;
        var uses = new Dictionary<string, int>(StringComparer.Ordinal);
        var givenSlots = new SortedDictionary<int, int>();
        var unknown = new List<string>();
        var before = problems.Count;
        foreach (var (raw, count) in named)
        {
            var name = SlotLevel(raw) is { } slotLevel ? $"slot:{Number(slotLevel)}" : raw.Trim();
            if (!string.Equals(name, raw.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                // Read silently, "slot 3" showed only as "slot:3" in the start line (review ux.6).
                readAs?.Add($"{SimulationInput.ReadAsPrefix}{where} uses_left \"{DslText.Echo(raw.Trim())}\" → \"{name}\".");
            }

            if (spellNames is not null && spellNames.TryGetValue(DslValueSet.Key(name), out var spellLevel))
            {
                // The example names a slot level the caster has: the spell's own, else the next one up, else its highest.
                var example = Enumerable.Range(1, 9).Where(l => slots![l] > 0).OrderBy(l => l >= spellLevel ? l : 10 + (9 - l)).FirstOrDefault(3);
                problems.Add($"{where}: uses_left \"{DslText.Echo(name)}\" names a spell; archetype casters share slot pools, so give the slots left per level, " +
                             $"e.g. \"slot:{Number(example)}\": 1.");
                continue;
            }

            if (slots is not null && SlotLevel(name) is { } own)
            {
                if (own >= slots.Length || slots[own] == 0)
                {
                    unknown.Add(name);
                }
                else if (count > slots[own])
                {
                    problems.Add($"{where}: uses_left \"{name}\" is {Number(count)}, but a level {Number(archetype!.Value.Level)} {archetype.Value.Name} has " +
                                 $"{Number(slots[own])} level {Number(own)} {(slots[own] == 1 ? "slot" : "slots")}; give 0 to {Number(slots[own])}.");
                }
                else
                {
                    givenSlots[own] = count;
                }

                continue;
            }

            if (!StartPreparation.MatchesUses(template, name))
            {
                unknown.Add(name);
                continue;
            }

            var fresh = FreshCount(template, name);
            if (count > fresh)
            {
                problems.Add($"{where}: uses_left \"{DslText.Echo(name)}\" is {Number(count)}, but it has {Number(fresh)} {(fresh == 1 ? "use" : "uses")} in a fresh fight; give 0 to {Number(fresh)}.");
                continue;
            }

            uses[name] = count;
            read.Add($"{DslText.Echo(name)} {Number(count)}");
        }

        if (unknown.Count > 0)
        {
            var keys = Keys(template, plan is null ? slots : null);
            var one = unknown.Count == 1;
            problems.Add($"{where}: uses_left {string.Join(", ", unknown.Select(n => $"\"{DslText.Echo(n)}\""))} {(one ? "is" : "are")} none of its limited uses or spell slots; " +
                         (keys.Count == 0
                             ? "it has none the simulation counts, so leave uses_left out."
                             : $"its keys are {string.Join(", ", keys.Take(MaxKeysListed))}{(keys.Count > MaxKeysListed ? $" and {Number(keys.Count - MaxKeysListed)} more" : string.Empty)}."));
        }

        if (problems.Count > before)
        {
            return start;
        }

        // A caster's slot keys set its pools ("slot:3 1"); with no plan nothing spends them, and the start line says so.
        foreach (var (slotLevel, count) in givenSlots)
        {
            if (plan is not null)
            {
                uses[$"slot:{Number(slotLevel)}"] = count;
            }

            read.Add($"slot:{Number(slotLevel)} {Number(count)}{(plan is null ? " (no spell it casts here uses it)" : string.Empty)}");
        }

        return start with { UsesLeft = uses, Unavailable = [] };
    }

    /// <summary>
    /// The names a plan-funded spell answers to, by key, with the slot level an example slot key starts from: the plan's
    /// spells and marks, and every per-spell key the 0.7.1 archetypes took (their slot-funded and once-a-fight spells), so a
    /// call written for 0.7.1 is told what to give now.
    /// </summary>
    private static Dictionary<string, int> SpellNames(SlotPlan plan, string edition)
    {
        var names = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var spell in plan.Spells)
        {
            names.TryAdd(DslValueSet.Key(spell.Label), spell.BaseLevel);
            if (spell.Modifier is { } modifier)
            {
                names.TryAdd(DslValueSet.Key(modifier), spell.BaseLevel);
            }
        }

        foreach (var funded in ArchetypeCatalog.SlotFundedSpells)
        {
            names.TryAdd(DslValueSet.Key(funded.Modifier), funded.SlotLevel);
        }

        foreach (var cast in ArchetypeCatalog.SlotCastSpells(edition))
        {
            names.TryAdd(DslValueSet.Key(cast.Name), cast.SlotLevel);
        }

        return names;
    }

    /// <summary>A plan caster's slots by level (index 1-9) from its "slot:N" pools.</summary>
    private static int[] PoolSlots(CombatantTemplate template)
    {
        var slots = new int[10];
        for (var i = 0; i < template.PoolNames.Length; i++)
        {
            if (SlotLevel(template.PoolNames[i]) is { } level)
            {
                slots[level] = template.PoolSizes[i];
            }
        }

        return slots;
    }

    /// <summary>
    /// The line for the entries that start as their own fields say (none when none does): who starts how, and that everyone
    /// else starts fresh. The report prints it under the meta line (<see cref="SimulationReport.Start"/>, Stage 1 1.4),
    /// not among the assumptions: it is the answer's premise.
    /// </summary>
    /// <param name="starts">Per such entry: its label, hit point maximum and start, and what its slot keys paid for.</param>
    public static IEnumerable<string> Assumptions(IReadOnlyList<(string Label, int MaxHp, CombatantStart Start, IReadOnlyList<string> Read)> starts)
    {
        if (starts.Count == 0)
        {
            yield break;
        }

        var parts = starts.Select(s =>
        {
            var said = new List<string>();
            if (s.Start.Hp is { } hp)
            {
                said.Add(hp == 0 ? $"at 0 of {Number(s.MaxHp)} HP (dying)" : $"at {Number(hp)} of {Number(s.MaxHp)} HP");
            }

            if (s.Start.TempHp is { } temp)
            {
                said.Add($"with {Number(temp)} temporary HP");
            }

            if (s.Read.Count > 0)
            {
                said.Add($"with uses left {string.Join(", ", s.Read)}");
            }

            return $"{s.Label} {string.Join(", ", said)}";
        });
        yield return $"Starting state from the entries: {string.Join("; ", parts)}. Everyone else starts at full HP with every resource; " +
               "HP at start and HP lost count from that start, and healing can restore up to each maximum.";
    }

    /// <summary>The level of a slot key: "slot:3", "Slot 3", "slot_3" → 3; anything else null.</summary>
    public static int? SlotLevel(string? key) =>
        key is not null && SlotKey().Match(key) is { Success: true } m && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var level) &&
        level is >= 1 and <= 9
            ? level
            : null;

    [GeneratedRegex(@"^\s*slot\s*[:_\- ]?\s*(\d)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SlotKey();

    /// <summary>
    /// An archetype's spell slots by level (index 1-9; Pact Magic at its level) from the SRD class table at its level, or
    /// null for a class that casts nothing from slots.
    /// </summary>
    private static int[]? Slots(string archetype, int level, string edition)
    {
        if (ClassTable.Find(archetype) is not { IsCaster: true } info || level is < DslLimits.MinLevel or > DslLimits.MaxLevel)
        {
            return null;
        }

        var row = SpellSlotTables.For(info.CasterKind, level, edition);
        var slots = new int[10];
        for (var l = 1; l <= 9; l++)
        {
            slots[l] = row.At(l);
        }

        if (row.Pact is { } pact)
        {
            slots[pact.Level] += pact.Count;
        }

        return slots;
    }

    /// <summary>A uses_left name's count in a fresh fight: a build resource's uses, a per-day action's, a slot pool's size; a recharge is ready (1) or not (0).</summary>
    private static int FreshCount(CombatantTemplate template, string name)
    {
        static bool Same(string a, string b) => DslValueSet.Key(a) == DslValueSet.Key(b);
        var most = 0;
        foreach (var resource in template.Pc?.Resources ?? [])
        {
            most = Same(resource.Label, name) ? Math.Max(most, resource.Uses) : most;
        }

        for (var i = 0; i < template.Limited.Length; i++)
        {
            if (Same(template.LimitedNames[i], name))
            {
                var usage = template.Limited[i].Source.Usage;
                most = Math.Max(most, usage.Kind == StatBlockValues.UsageKinds.PerDay ? usage.Uses ?? 1 : 1);
            }
        }

        for (var i = 0; i < template.PoolNames.Length; i++)
        {
            most = Same(template.PoolNames[i], name) ? Math.Max(most, template.PoolSizes[i]) : most;
        }

        return most;
    }

    /// <summary>
    /// Every key uses_left takes on this creature, with its fresh count: its resources, limited actions and slot pools (an
    /// archetype caster's "slot:N" among them), and the class table's slots of an archetype with no slot plan.
    /// </summary>
    private static List<string> Keys(CombatantTemplate template, int[]? slots)
    {
        var names = (template.Pc?.Resources.Select(r => r.Label) ?? [])
            .Concat(template.LimitedNames)
            .Concat(template.PoolNames)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(n => $"\"{DslText.Echo(n)}\" ({Number(FreshCount(template, n))})")
            .ToList();
        for (var l = 1; slots is not null && l < slots.Length; l++)
        {
            if (slots[l] > 0)
            {
                names.Add($"\"slot:{Number(l)}\" ({Number(slots[l])})");
            }
        }

        return names;
    }

    private static (string Text, bool One) Fields(CombatantSpec spec)
    {
        var fields = new List<string>();
        if (spec.CurrentHp is not null)
        {
            fields.Add("current_hp");
        }

        if (spec.TempHp is not null)
        {
            fields.Add("temp_hp");
        }

        if (spec.UsesLeft is not null)
        {
            fields.Add("uses_left");
        }

        return (fields.Count == 1 ? fields[0] : $"{string.Join(", ", fields.Take(fields.Count - 1))} and {fields[^1]}", fields.Count == 1);
    }

    private static string MaxSource(SimulationCombatant combatant, CombatantSpec expanded) =>
        combatant.Spec.Hp is not null || combatant.Spec.Character is not null ? "its hp"
        : combatant.Spec.Archetype is { } archetype && expanded.Level is { } level ? $"the level {Number(level)} {PartyArchetypes.Canonical(archetype) ?? archetype} archetype's"
        : combatant.Monster is { } block ? $"the {block.Name} stat block's"
        : "its hp";

    // Thousands separated, as every other number the results print (contract 3.5): "current_hp is 1,500" (review pins.7).
    private static string Number(int value) => value.ToString("N0", CultureInfo.InvariantCulture);
}
