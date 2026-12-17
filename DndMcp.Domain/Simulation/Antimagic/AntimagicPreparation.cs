using System.Globalization;
using DndMcp.Domain.Core;
using DndMcp.Domain.Features;
using DndMcp.Domain.Simulation.Archetypes;
using V = DndMcp.Domain.Features.DslValues;

namespace DndMcp.Domain.Simulation;

/// <summary>One entry as the <c>antimagic</c> names see it: its label (the entry's name, else its default label), side and count.</summary>
/// <param name="Build">A build entry's own spec (not an archetype's), for the save-effect note; else null.</param>
/// <param name="Block">A monster entry's stat block, for the creature features it carries (Stage 3, C3); else null.</param>
internal sealed record AntimagicEntry(string Label, int Side, int Count, BuildSpec? Build = null, StatBlock? Block = null);

/// <summary>
/// Checks and compiles <c>balance_simulate</c>'s <c>antimagic</c> (contract 4.3b, A1.1, A1.4, A1.5). The refusals name the
/// item ("antimagic fields item 2: …") in plain words, with a "did you mean" where Stage 1's synonym-then-edit-distance
/// rule gives one, and are collected with the run's other problems. With no input, or with both lists empty, nothing is
/// compiled and <see cref="FightSetup.Fields"/> stays null.
/// </summary>
internal static class AntimagicPreparation
{
    public const int MaxFields = 4;
    public const int MaxCreatures = 8;
    public const int MaxDc = 30;
    public const int MaxObjectAc = 30;
    public const int MaxObjectHp = 1_000;
    public const int MaxAbsorbLevel = 9;
    public const int MaxAbsorbTempHp = 100;

    private const string CheckKind = "check";
    private const string FullKind = "full";
    private const string Spells = "spells";
    private static readonly string[] Kinds = [CheckKind, FullKind];
    private static readonly string[] CoversValues = ["all", "party", "enemies"];
    private static readonly string[] Sides = ["party", "enemies"];
    private const string KindGive = "give \"check\" (each spell needs a DC check) or \"full\" (no spells at all).";
    private const string BurstExample = "{\"dice\": \"6d6\", \"type\": \"force\", \"save\": \"dex\", \"dc\": 15}";

    /// <summary>The input has at least one field or creature: anything to compile.</summary>
    public static bool Any(AntimagicSpec? spec) => spec is not null && ((spec.Fields?.Count ?? 0) > 0 || (spec.Creatures?.Count ?? 0) > 0);

    /// <summary>
    /// <see cref="Any(AntimagicSpec?)"/>, or an entry's stat block carries one of the three creature features
    /// (<c>hits_end_concentration</c>, <c>absorbs_spells</c>): a custom block's features work with no <c>antimagic</c> input,
    /// through the creatures-only plan (Stage 3, C3). <c>ignores_fields</c> alone does not: it does nothing without a field,
    /// and its plan would print an empty traits line.
    /// </summary>
    public static bool Any(AntimagicSpec? spec, IReadOnlyList<AntimagicEntry> entries) => Any(spec) || entries.Any(e => BlockTraits(e.Block) is { HitsEndConcentration: true } or { AbsorbMaxLevel: >= 0 });

    /// <summary>The creature features a stat block's traits give, or null when it has none of the three.</summary>
    private static CreatureFieldTraits? BlockTraits(StatBlock? block)
    {
        if (block?.Traits is not { Count: > 0 } traits)
        {
            return null;
        }

        var ignores = false;
        var hits = false;
        var level = -1;
        var temp = 0;
        foreach (var trait in traits)
        {
            switch (trait.Kind)
            {
                case StatBlockValues.TraitKinds.IgnoresFields:
                    ignores = true;
                    break;
                case StatBlockValues.TraitKinds.HitsEndConcentration:
                    hits = true;
                    break;
                case StatBlockValues.TraitKinds.AbsorbsSpells when trait.MaxLevel is { } max:
                    level = max;
                    temp = trait.Amount ?? 0;
                    break;
            }
        }

        return ignores || hits || level >= 0 ? new CreatureFieldTraits(-1, ignores, hits, level, temp) : null;
    }

    /// <summary>The input has at least one field: caster archetypes get their fallback weapon (A1.6).</summary>
    public static bool HasField(AntimagicSpec? spec) => (spec?.Fields?.Count ?? 0) > 0;

    // ------------------------------------------------------------------------------------------------------------------
    // Refusals.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>Adds a refusal per problem in <paramref name="spec"/> to <paramref name="problems"/>.</summary>
    public static void Check(AntimagicSpec? spec, IReadOnlyList<AntimagicEntry> entries, List<string> problems)
    {
        if (!Any(spec))
        {
            return;
        }

        var fields = spec!.Fields ?? [];
        var creatures = spec.Creatures ?? [];
        if (fields.Count > MaxFields || creatures.Count > MaxCreatures)
        {
            var has = new List<string>();
            if (fields.Count > MaxFields)
            {
                has.Add(Plural(fields.Count, "field"));
            }

            if (creatures.Count > MaxCreatures)
            {
                has.Add(Plural(creatures.Count, "creature"));
            }

            problems.Add($"antimagic: at most {MaxFields} fields and {MaxCreatures} creatures (it has {string.Join(" and ", has)}).");
            return;
        }

        var names = new Names(entries);
        for (var i = 0; i < fields.Count; i++)
        {
            CheckField(FieldWhere(i, fields[i]), fields[i], names, problems);
        }

        var seen = new HashSet<int>();
        for (var i = 0; i < creatures.Count; i++)
        {
            var where = $"antimagic creatures item {Number(i + 1)}";
            var creature = creatures[i];
            if (creature is null)
            {
                problems.Add($"{where}: is null; give an object with name, e.g. {{\"name\": \"Stone Bearer\", \"ignores_fields\": true}}.");
                continue;
            }

            if (string.IsNullOrWhiteSpace(creature.Name))
            {
                problems.Add($"{where}: name is required; give an entry's name, e.g. {{\"name\": \"{names.Example}\", \"ignores_fields\": true}}.");
            }
            else if (names.Find(where, "name", creature.Name, "creature traits go on one creature", problems) is { } entry && !seen.Add(entry))
            {
                problems.Add($"{where}: name \"{DslText.Echo(creature.Name)}\" is given twice; give each creature's traits in one item.");
            }

            if (creature.AbsorbsSpells is { MaxLevel: { } givenLevel, TempHp: { } givenTemp } && !string.IsNullOrWhiteSpace(creature.Name) &&
                names.Find(creature.Name) is { } found && BlockTraits(entries[found].Block) is { AbsorbMaxLevel: >= 0 } own &&
                (own.AbsorbMaxLevel != givenLevel || own.AbsorbTempHp != givenTemp))
            {
                problems.Add($"{where}: {DslText.Echo(entries[found].Label)} has absorbs_spells in both custom_monsters (max_level {Number(own.AbsorbMaxLevel)}, " +
                             $"temp_hp {Number(own.AbsorbTempHp)}) and antimagic creatures (max_level {Number(givenLevel)}, temp_hp {Number(givenTemp)}); give it once.");
            }

            if (creature.AbsorbsSpells is { } absorb)
            {
                if (absorb.MaxLevel is not { } level)
                {
                    problems.Add($"{where}: absorbs_spells needs max_level, 0-{MaxAbsorbLevel} (0: cantrips only), e.g. 3.");
                }
                else if (level is < 0 or > MaxAbsorbLevel)
                {
                    problems.Add($"{where}: absorbs_spells max_level {Number(level)} is out of range; give 0-{MaxAbsorbLevel}.");
                }

                if (absorb.TempHp is not { } temp)
                {
                    problems.Add($"{where}: absorbs_spells needs temp_hp, 1-{MaxAbsorbTempHp}, e.g. 15.");
                }
                else if (temp is < 1 or > MaxAbsorbTempHp)
                {
                    problems.Add($"{where}: absorbs_spells temp_hp {Number(temp)} is out of range; give 1-{MaxAbsorbTempHp}.");
                }
            }
        }
    }

    // "antimagic fields item 2 (Set Stone)": the field as the refusals count it, named when it has a name (FX10).
    private static string FieldWhere(int index, AntimagicFieldSpec? field) =>
        $"antimagic fields item {Number(index + 1)}" + (field?.Name is { } name && !string.IsNullOrWhiteSpace(name) ? $" ({DslText.Echo(name.Trim())})" : string.Empty);

    private static void CheckField(string where, AntimagicFieldSpec? field, Names names, List<string> problems)
    {
        if (field is null)
        {
            problems.Add($"{where}: is null; give a field, e.g. {{\"kind\": \"check\", \"dc\": 15, \"covers\": \"all\"}}.");
            return;
        }

        var kind = KindOf(field.Kind);
        if (field.Kind is null)
        {
            problems.Add($"{where}: kind is required; {KindGive}");
        }
        else if (kind is null)
        {
            var text = field.Kind.Trim();
            // "null" names a check field as often as a full one, so it never gets a guess (it is one edit from "full").
            var suggestion = SimulationInput.Key(text) == "null" ? null : SimulationInput.Nearest(Kinds, SimulationInput.Key(text));
            problems.Add($"{where}: kind \"{DslText.Echo(text)}\" is not a value{DidYouMean(suggestion)}; {KindGive}");
        }

        if (kind == CheckKind && field.Dc is not (>= 1 and <= MaxDc))
        {
            problems.Add($"{where}: kind \"check\" needs dc, 1-{MaxDc}, e.g. 15{(field.Dc is { } dc ? $" (it has {Number(dc)})" : string.Empty)}.");
        }
        else if (kind == FullKind && field.Dc is not null)
        {
            problems.Add($"{where}: kind \"full\" takes no dc; a full field stops every spell with no check.");
        }

        var carried = field.CarriedBy is not null;
        var hasObject = field.Object is not null;
        var covers = field.Covers is not null;
        if (covers && hasObject && !carried)
        {
            problems.Add($"{where}: object cannot go with covers; a covers field has no object (give carried_by with object, or object alone).");
        }
        else if ((carried ? 1 : 0) + (covers ? 1 : 0) + (hasObject && !carried ? 1 : 0) != 1)
        {
            var has = new List<string>();
            if (carried)
            {
                has.Add("carried_by");
            }

            if (hasObject)
            {
                has.Add("object");
            }

            if (covers)
            {
                has.Add("covers");
            }

            problems.Add($"{where}: give one anchor: carried_by (optionally with object), object, or covers (it has {(has.Count == 0 ? "none" : Join(has))}).");
        }

        if (carried && !string.IsNullOrWhiteSpace(field.CarriedBy))
        {
            var before = problems.Count;
            names.Find(where, "carried_by", field.CarriedBy, "a field is carried by one creature", problems);
            if (problems.Count > before && hasObject)
            {
                problems[^1] = problems[^1].TrimEnd('.') + "; an object stands alone: give object without carried_by.";
            }
        }
        else if (carried)
        {
            problems.Add($"{where}: carried_by is empty; give an entry's name, e.g. \"{names.Example}\".");
        }

        if (covers && CoversSide(field.Covers) is null)
        {
            var text = field.Covers!.Trim();
            problems.Add($"{where}: covers \"{DslText.Echo(text)}\" is not a value{DidYouMean(SideSuggestion(CoversValues, text))}; " +
                         "give \"all\", \"party\" or \"enemies\".");
        }

        if (field.Concentration == true && !carried)
        {
            problems.Add($"{where}: concentration goes with carried_by only.");
        }

        // An object refused with covers is not checked for a side as well: the one fix is to drop one of the two.
        if (field.Object is { } obj && !(covers && !carried))
        {
            CheckObject(where, obj, carried, problems);
        }
    }

    private static void CheckObject(string where, AntimagicObjectSpec obj, bool carried, List<string> problems)
    {
        if (carried && (obj.Side is not null || obj.Position is not null))
        {
            problems.Add($"{where}: a carried object takes no side or position; it drops into its carrier's line.");
        }
        else if (!carried)
        {
            if (obj.Side is null)
            {
                problems.Add($"{where}: a free-standing object needs side, \"party\" or \"enemies\".");
            }
            else if (SideOf(obj.Side) is null)
            {
                var text = obj.Side.Trim();
                problems.Add($"{where}: object side \"{DslText.Echo(text)}\" is not a value{DidYouMean(SideSuggestion(Sides, text))}; " +
                             "give \"party\" or \"enemies\".");
            }

            if (obj.Position is { } position && !SimulationValues.Positions.Set.TryMatch(position, out _))
            {
                var text = position.Trim();
                var suggestion = SimulationInput.Suggest(SimulationValues.Positions.Set, text); // Stage 1's synonyms first: "melee" → front
                problems.Add($"{where}: object position \"{DslText.Echo(text)}\" is not a value{DidYouMean(suggestion)}; give \"front\" or \"back\".");
            }
        }

        // With no stats to give, the object is not the anchor: a field that covers a side needs none (X6).
        var noStats = carried ? "; or, with no stats, leave object out (carried_by alone)." : "; or, with no stats, replace object with covers \"enemies\".";
        var needsAc = obj.Ac is not (>= 1 and <= MaxObjectAc);
        var needsHp = obj.Hp is not (>= 1 and <= MaxObjectHp);
        if (needsAc)
        {
            problems.Add($"{where}: object needs ac, 1-{MaxObjectAc}, e.g. 17{(obj.Ac is { } ac ? $" (it has {Number(ac)})" : string.Empty)}{(needsHp ? "." : noStats)}");
        }

        if (needsHp)
        {
            problems.Add($"{where}: object needs hp, 1-1,000, e.g. 45{(obj.Hp is { } hp ? $" (it has {Number(hp)})" : string.Empty)}{noStats}");
        }

        foreach (var immune in obj.Immune ?? [])
        {
            if (ImmuneOf(immune) is null)
            {
                var text = (immune ?? string.Empty).Trim();
                var suggestion = SimulationInput.Nearest([.. V.DamageTypes.Set.Values, Spells], SimulationInput.Key(text));
                problems.Add($"{where}: object immune \"{DslText.Echo(text)}\" is not a value; give damage types or \"spells\"{DidYouMean(suggestion)}.");
            }
        }

        if (obj.Burst is { } burst)
        {
            var has = new List<string>();
            if (burst.Dice is not null)
            {
                has.Add("dice");
            }

            if (burst.Type is not null)
            {
                has.Add("type");
            }

            if (burst.Save is not null)
            {
                has.Add("save");
            }

            if (burst.Dc is not null)
            {
                has.Add("dc");
            }

            if (has.Count < 4)
            {
                problems.Add($"{where}: object burst needs dice, type, save and dc (it has {(has.Count == 0 ? "none" : Join(has))}), e.g. {BurstExample}.");
                return;
            }

            if (BurstDice(burst.Dice) is null)
            {
                problems.Add($"{where}: object burst dice \"{DslText.Echo(burst.Dice)}\" is not dice; give e.g. \"6d6\".");
            }

            if (!V.DamageTypes.Set.TryMatch(burst.Type!, out _))
            {
                var text = burst.Type!.Trim();
                var suggestion = SimulationInput.Nearest(V.DamageTypes.Set.Values, SimulationInput.Key(text));
                problems.Add($"{where}: object burst type \"{DslText.Echo(text)}\" is not a damage type{DidYouMean(suggestion)}; give e.g. \"force\".");
            }

            if (!V.Abilities.Set.TryMatch(burst.Save!, out _))
            {
                var text = burst.Save!.Trim();
                var suggestion = SimulationInput.Nearest(V.Abilities.All, SimulationInput.Key(text));
                problems.Add($"{where}: object burst save \"{DslText.Echo(text)}\" is not an ability{DidYouMean(suggestion)}; give str, dex, con, int, wis or cha.");
            }

            if (burst.Dc is not (>= 1 and <= MaxDc))
            {
                problems.Add($"{where}: object burst dc {Number(burst.Dc!.Value)} is out of range; give 1-{MaxDc}, e.g. 15.");
            }
        }
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Compiling.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The compiled input, or null with none (or both lists empty). Runs after every creature is compiled, so names find
    /// their creature ids and objects are numbered after the last template. The input was checked (<see cref="Check"/>).
    /// </summary>
    /// <param name="entries">Per entry, in order (party first): its label, side, count and build.</param>
    /// <param name="ids">Per entry: its creatures' ids.</param>
    /// <param name="resumed">The fight picks up a live one: fields start fresh and objects at full HP (the tracker has no field state).</param>
    public static FieldPlan? Compile(AntimagicSpec? spec, IReadOnlyList<AntimagicEntry> entries, IReadOnlyList<int[]> ids,
                                     IReadOnlyList<CombatantTemplate> templates, bool resumed)
    {
        if (!Any(spec, entries))
        {
            return null;
        }

        var names = new Names(entries);
        var specs = spec?.Fields ?? [];
        var fields = new CompiledField[specs.Count];
        var objects = new List<CombatantTemplate>();
        var objectField = new List<int>();
        var bursts = new List<TraitEffect?>();
        var carriedObjects = new List<bool>();
        for (var f = 0; f < specs.Count; f++)
        {
            var given = specs[f]!;
            var name = string.IsNullOrWhiteSpace(given.Name) ? $"Field {Number(f + 1)}" : given.Name.Trim();
            var carrier = given.CarriedBy is { } carriedBy ? ids[names.Find(carriedBy)!.Value][0] : -1;
            var obj = -1;
            if (given.Object is { } o)
            {
                obj = objects.Count;
                var side = carrier >= 0 ? templates[carrier].Side : SideOf(o.Side)!.Value;
                var front = carrier >= 0 ? templates[carrier].Front : !string.Equals(o.Position?.Trim(), SimulationValues.Positions.Back, StringComparison.OrdinalIgnoreCase);
                objects.Add(ObjectTemplate(templates.Count + obj, side, name, front, o));
                objectField.Add(f);
                bursts.Add(Burst(name, o.Burst));
                carriedObjects.Add(carrier >= 0);
            }

            fields[f] = new CompiledField
            {
                Name = name,
                Kind = KindOf(given.Kind) == FullKind ? FieldKind.Full : FieldKind.Check,
                Dc = given.Dc ?? 0,
                Converge = given.Converge == true,
                Anchor = carrier >= 0 ? FieldAnchor.Carried : obj >= 0 ? FieldAnchor.Object : FieldAnchor.Covers,
                Carrier = carrier,
                Object = obj,
                CoversSide = given.Covers is { } covers ? CoversSide(covers)!.Value : -1,
                Concentration = given.Concentration == true,
            };
        }

        // The input's creatures first (one copy each), then every copy of an entry whose block carries a feature and that
        // the input does not name; an entry both name gets the union (a conflicting absorbs_spells was refused in Check).
        var creatures = new List<CreatureFieldTraits>();
        var named = new HashSet<int>();
        foreach (var c in spec?.Creatures ?? [])
        {
            var e = names.Find(c!.Name!)!.Value;
            var id = ids[e][0];
            named.Add(e);
            var own = BlockTraits(entries[e].Block);
            var givenLevel = c.AbsorbsSpells?.MaxLevel ?? -1;
            creatures.Add(new CreatureFieldTraits(
                id,
                c.IgnoresFields == true || own?.IgnoresFields == true,
                c.HitsEndConcentration == true || own?.HitsEndConcentration == true,
                givenLevel >= 0 || own is null ? givenLevel : own.AbsorbMaxLevel,
                givenLevel >= 0 || own is null ? c.AbsorbsSpells?.TempHp ?? 0 : own.AbsorbTempHp));
        }

        for (var e = 0; e < entries.Count; e++)
        {
            if (!named.Contains(e) && BlockTraits(entries[e].Block) is { } own)
            {
                creatures.AddRange(ids[e].Select(id => own with { Id = id }));
            }
        }

        var notes = new List<string>();
        for (var f = 0; f < specs.Count; f++)
        {
            if (specs[f]!.CarriedBy is null && specs[f]!.Object is { } sided && SideRead(sided.Side) is { } side)
            {
                notes.Add($"{SimulationInput.ReadAsPrefix}{FieldWhere(f, specs[f])} object side \"{DslText.Echo(sided.Side!.Trim())}\" is not a value; read it as \"{side}\".");
            }
        }

        if (resumed && fields.Length > 0)
        {
            notes.Add("Antimagic in a resumed fight: the live fight keeps no field state, so every field starts fresh and every object at full HP.");
        }

        if (fields.Length > 0)
        {
            notes.AddRange(TrapNotes(entries));
        }

        return new FieldPlan
        {
            Fields = fields,
            Creatures = [.. creatures],
            Objects = [.. objects],
            ObjectField = [.. objectField],
            Bursts = [.. bursts],
            StartsCarried = [.. carriedObjects],
            Opening = Opening(fields, objects, templates),
            CanBeFull = fields.Any(f => f.Kind == FieldKind.Full) || fields.Count(f => f.Kind == FieldKind.Check && f.Converge) >= 2,
            HasCheck = fields.Any(f => f.Kind == FieldKind.Check),
            InputNotes = notes,
            Resumed = resumed,
        };
    }

    /// <summary>
    /// An object as a template on its side (A1.5): AC, HP and immunities, no saves (it never makes one), immune to every
    /// condition, inert, and left out of the initiative order (it is not in the fight's creature array at all).
    /// </summary>
    private static CombatantTemplate ObjectTemplate(int id, int side, string label, bool front, AntimagicObjectSpec spec)
    {
        var immune = new int[DamageTypes.Count];
        var spells = false;
        foreach (var name in spec.Immune ?? [])
        {
            var value = ImmuneOf(name)!;
            if (value == Spells)
            {
                spells = true;
            }
            else
            {
                immune[DamageTypes.Of(value)] = Qualifier.Always;
            }
        }

        return new CombatantTemplate
        {
            Id = id,
            Side = side,
            Label = label,
            Edition = V.Editions.Default,
            PcLike = false,
            AverageHp = spec.Hp!.Value,
            ArmorClass = spec.Ac!.Value,
            Saves = new int[V.Abilities.All.Count],
            InitiativeBonus = 0,
            Front = front,
            Resist = new int[DamageTypes.Count],
            Immune = immune,
            Vulnerable = new int[DamageTypes.Count],
            ConditionImmunities = ~0,
            CanStand = false,
            Inert = true,
            IsObject = true,
            ImmuneToSpellDamage = spells,
        };
    }

    private static TraitEffect? Burst(string name, AntimagicBurstSpec? burst) =>
        burst is null
            ? null
            : new TraitEffect
            {
                Name = $"{name} burst",
                Damage = [new RollPart(BurstDice(burst.Dice)!.Dice, BurstDice(burst.Dice)!.Flat, DamageTypes.Of(Canonical(V.DamageTypes.Set, burst.Type!)))],
                Save = new SaveSpec(Canonical(V.Abilities.Set, burst.Save!), burst.Dc!.Value, V.OnSuccess.Half),
            };

    /// <summary>
    /// The result line's opening (A1.7), from the input and the creatures' lines at the start: each field with its kind
    /// and anchor, then where two or more converging check fields cover the same line, which makes a full field there.
    /// </summary>
    private static string Opening(CompiledField[] fields, List<CombatantTemplate> objects, IReadOnlyList<CombatantTemplate> templates)
    {
        if (fields.Length == 0)
        {
            return "Antimagic: no fields.";
        }

        var described = fields.Select(f =>
        {
            var kind = f.Kind == FieldKind.Full ? "full" : $"DC {Number(f.Dc)} check";
            var anchor = f.Anchor switch
            {
                FieldAnchor.Carried => $"carried by {templates[f.Carrier].Label}{(f.Concentration ? " while it concentrates" : string.Empty)}",
                FieldAnchor.Object => null, // its figures follow in the line (A2: AC and HP left out to keep the result typical)
                _ => f.CoversSide switch { 0 => "covers the party", 1 => "covers the enemies", _ => "covers everyone" },
            };
            return anchor is null ? $"{f.Name} ({kind})" : $"{f.Name} ({kind}, {anchor})";
        }).ToList();

        var text = $"Antimagic: {Join(described)}";
        var converging = fields.Where(f => f.Kind == FieldKind.Check && f.Converge).ToList();
        if (converging.Count >= 2)
        {
            // Lines as (side, front): where two or more converging fields cover at the start.
            var counts = new Dictionary<(int Side, bool Front), int>();
            foreach (var field in converging)
            {
                foreach (var line in LinesAtStart(field, objects, templates))
                {
                    counts[line] = counts.GetValueOrDefault(line) + 1;
                }
            }

            var overlap = counts.Where(c => c.Value >= 2).Select(c => c.Key).ToHashSet();
            var where = overlap.Count == 0 ? "nowhere at the start" : Lines(overlap);
            text += $" make a full field where {(converging.Count == 2 ? "both" : "two")} cover ({where})";
        }

        return text + ".";
    }

    /// <summary>The lines a field covers at the start (A2.1's geometry): its anchor's line and, in melee contact, the other side's front line.</summary>
    private static IEnumerable<(int Side, bool Front)> LinesAtStart(CompiledField field, List<CombatantTemplate> objects, IReadOnlyList<CombatantTemplate> templates)
    {
        if (field.Anchor == FieldAnchor.Covers)
        {
            foreach (var side in field.CoversSide < 0 ? [0, 1] : new[] { field.CoversSide })
            {
                yield return (side, true);
                yield return (side, false);
            }

            yield break;
        }

        var anchor = field.Anchor == FieldAnchor.Carried ? templates[field.Carrier] : objects[field.Object];
        yield return (anchor.Side, anchor.Front);
        if (anchor.Front || !templates.Any(t => t.Side == anchor.Side && t.Front && !t.Inert))
        {
            yield return (1 - anchor.Side, true);
        }
    }

    private static string Lines(HashSet<(int Side, bool Front)> lines)
    {
        if (lines.Count == 4)
        {
            return "every line";
        }

        if (lines.SetEquals([(0, true), (1, true)]))
        {
            return "both front lines";
        }

        return Join(lines.OrderBy(l => l.Side).ThenBy(l => l.Front ? 0 : 1)
            .Select(l => $"the {(l.Side == 0 ? "party's" : "enemies'")} {(l.Front ? "front" : "back")} line").ToList());
    }

    /// <summary>A build entry's save effect left at the default "magical": a spell in fields (the trap, 4.3b).</summary>
    private static IEnumerable<string> TrapNotes(IReadOnlyList<AntimagicEntry> entries)
    {
        foreach (var entry in entries)
        {
            foreach (var modifier in entry.Build?.Modifiers ?? [])
            {
                if (modifier is { Magical: null } && string.Equals(modifier.Kind, V.Kinds.SaveEffect, StringComparison.OrdinalIgnoreCase))
                {
                    yield return $"{entry.Label}'s \"{DslText.Echo(modifier.Name)}\" counts as a spell in fields; give it \"magical\": false if it is not a spell.";
                }
            }
        }
    }

    // ------------------------------------------------------------------------------------------------------------------
    // The fallback weapon (A1.6).
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// A caster archetype's simple weapon for when its spells are refused or worthless (A1.6): the cleric's Mace and the
    /// druid's Quarterstaff (1d6 bludgeoning, Str), everyone else's Dagger (1d4 piercing, finesse: the better of Str and
    /// Dex), resolved by <see cref="BuildResolver"/> as a one-attack build with the entry's abilities and level, so its to-hit and
    /// damage are the resolver's. Null for any other entry.
    /// </summary>
    public static ResolvedAttack? FallbackWeapon(SimulationCombatant combatant, ResolvedBuild resolved)
    {
        var archetype = combatant.Spec?.Archetype is { } named ? PartyArchetypes.Canonical(named) : null;
        var (name, dice, type, finesse) = archetype switch
        {
            "cleric" => ("Mace", "1d6", "bludgeoning", false),
            "druid" => ("Quarterstaff", "1d6", "bludgeoning", false),
            "bard" or "wizard" or "sorcerer" or "warlock" => ("Dagger", "1d4", "piercing", true),
            _ => (null, null, null, false),
        };
        if (name is null)
        {
            return null;
        }

        var a = resolved.Abilities;
        var ability = finesse && a.Dex > a.Str ? V.Abilities.Dex : V.Abilities.Str;
        var spec = new BuildSpec
        {
            Name = $"{name} (fallback weapon)",
            Edition = resolved.Edition,
            Level = resolved.Level,
            Abilities = new AbilitiesSpec { Str = a.Str, Dex = a.Dex, Con = a.Con, Int = a.Int, Wis = a.Wis, Cha = a.Cha },
            Attacks =
            [
                new AttackSpec
                {
                    Name = name,
                    ToHit = new ToHitSpec { Ability = ability },
                    Damage = dice,
                    DamageType = type,
                    Properties = finesse ? [V.Properties.Melee, V.Properties.Finesse] : [V.Properties.Melee],
                },
            ],
        };
        return BuildResolver.Resolve(spec, resolved.Level, null, $"{name} fallback weapon", BuildUse.Simulation).Attacks[0];
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Values.
    // ------------------------------------------------------------------------------------------------------------------

    private static string? KindOf(string? text) => text is null ? null : Kinds.FirstOrDefault(k => SimulationInput.Key(text) == k);

    private static int? CoversSide(string? text) => text is null ? null : SimulationInput.Key(text) switch
    {
        "all" => -1,
        "party" => 0,
        "enemies" => 1,
        _ => null,
    };

    // "enemy" and "pc" are read as the side they plainly name (X6), with a "Read as:" line.
    private static int? SideOf(string? text) => text is null ? null : SimulationInput.Key(text) switch
    {
        "party" or "pc" or "partymember" => 0,
        "enemies" or "enemy" => 1,
        _ => null,
    };

    private static string? SideRead(string? text) => text is null ? null : SimulationInput.Key(text) switch
    {
        "pc" or "partymember" => "party",
        "enemy" => "enemies",
        _ => null,
    };

    private static string? ImmuneOf(string? text) =>
        text is null ? null : SimulationInput.Key(text) == Spells ? Spells : V.DamageTypes.Set.TryMatch(text, out var type) ? type : null;

    private static DamageFormula? BurstDice(string? text)
    {
        try
        {
            var formula = DamageFormula.ParseDamage(text, "burst dice");
            return formula.HasDice ? formula : null;
        }
        catch (DndInputException)
        {
            return null;
        }
    }

    private static string Canonical(DslValueSet set, string text) => set.TryMatch(text, out var canonical) ? canonical : text;

    /// <summary>
    /// A "did you mean" for a side (<paramref name="values"/>: the sides, or "all" too): Stage 1's synonym-then-edit-distance
    /// rule, with the surprise table's words for a side ("enemy", "monsters", "foes" → enemies; "players", "pcs" → party),
    /// then the nearest value (lane POLISH P12, check AN1).
    /// </summary>
    private static string? SideSuggestion(IReadOnlyList<string> values, string text) =>
        SimulationInput.Suggest(SimulationValues.Surprise.Set, text) is { } side && values.Contains(side) ? side : SimulationInput.Nearest(values, SimulationInput.Key(text));

    private static string DidYouMean(string? suggestion) => suggestion is null ? string.Empty : $" (did you mean \"{suggestion}\"?)";

    private static string Number(int value) => value.ToString("N0", CultureInfo.InvariantCulture);

    private static string Plural(int count, string noun) => $"{Number(count)} {noun}{(count == 1 ? string.Empty : "s")}";

    private static string Join(IReadOnlyList<string> items) =>
        items.Count switch
        {
            0 => string.Empty,
            1 => items[0],
            _ => $"{string.Join(", ", items.Take(items.Count - 1))} and {items[^1]}",
        };

    /// <summary>
    /// Names as the input gives them: a creature's label ("Skirmisher 2") or an entry's ("Skirmisher"), ignoring case, as
    /// the simulator labels them (<see cref="SimulationPreparation.UniqueLabel"/>). An entry with copies is refused: a field
    /// or a trait belongs to one creature.
    /// </summary>
    private sealed class Names
    {
        private readonly IReadOnlyList<AntimagicEntry> _entries;
        private readonly Dictionary<string, int> _byLabel = new(StringComparer.OrdinalIgnoreCase);

        public Names(IReadOnlyList<AntimagicEntry> entries)
        {
            _entries = entries;
            var labels = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var e = 0; e < entries.Count; e++)
            {
                for (var copy = 0; copy < Math.Clamp(entries[e].Count, 1, SimulationLimits.MaxCount); copy++)
                {
                    _byLabel.TryAdd(SimulationPreparation.UniqueLabel(labels, entries[e].Label), e);
                }

                _byLabel.TryAdd(entries[e].Label, e);
            }
        }

        /// <summary>An entry's label for the examples: the first enemy's, else the first entry's.</summary>
        public string Example => DslText.Echo((_entries.FirstOrDefault(e => e.Side == 1) ?? _entries.FirstOrDefault())?.Label ?? "Guard");

        /// <summary>The entry a checked name finds.</summary>
        public int? Find(string name) => _byLabel.TryGetValue(name.Trim(), out var e) ? e : null;

        /// <summary>The entry <paramref name="name"/> finds, or null with its refusal added (no such entry, or one with copies).</summary>
        public int? Find(string where, string field, string name, string why, List<string> problems)
        {
            var text = name.Trim();
            if (Find(text) is not { } e)
            {
                // Enemies first: fields and their traits are most often the enemies'.
                var labels = _entries.Where(x => x.Side == 1).Concat(_entries.Where(x => x.Side != 1)).Select(x => x.Label)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var shown = string.Join(", ", labels.Take(3).Select(l => $"\"{DslText.Echo(l)}\"")) + (labels.Count > 3 ? " …" : string.Empty);
                var suggestion = SimulationInput.Nearest(labels, SimulationInput.Key(text));
                problems.Add($"{where}: {field} \"{DslText.Echo(text)}\" matches no entry; entries are {shown}{DidYouMean(suggestion)}.");
                return null;
            }

            if (_entries[e].Count > 1)
            {
                problems.Add($"{where}: {field} \"{DslText.Echo(text)}\" has count {Number(_entries[e].Count)}; {why}, so split it: one entry with count 1 " +
                             "and its own name, the rest in another entry.");
                return null;
            }

            return e;
        }
    }
}
