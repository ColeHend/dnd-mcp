using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using DndMcp.Domain.Core;
using DndMcp.Domain.Encounters;
using DndMcp.Domain.Features;
using K = DndMcp.Domain.Simulation.StatBlockValues;
using V = DndMcp.Domain.Features.DslValues;

namespace DndMcp.Domain.Simulation;

/// <summary>
/// Turns a call's <c>custom_monsters</c> (<see cref="CustomStatBlockSpec"/>) into <see cref="StatBlock"/>s: homebrew and
/// non-SRD creatures the simulator can fight, with exact recharge, resistances, legendary resistance and the three
/// anti-magic creature features (Stage 3, item 3.1). Pure: no I/O, no cache, nothing shared is changed.
///
/// <para>
/// <b>One refusal per problem, all at once.</b> Every field is checked and every problem is added to the caller's list in
/// the Domain's style (item named, value echoed, one fix, "did you mean" where a set exists), so a model corrects its
/// whole call in one retry. A block with any problem is not built.
/// </para>
/// <para>
/// <b>What did not map is said, never hidden.</b> A <c>not_modelled</c> item becomes a not_modelled trait and a warning the
/// result prints and <see cref="SimulationGaps"/> reads as a declared gap; a condition the engine gives no effect gets an
/// approximated warning. Defaults that were used are listed in the block's notes, and the two that change the numbers
/// (an estimated CR, saves left at +0) also come back as the notes this method adds to its <c>notes</c> list.
/// </para>
/// <para>
/// <b>Rules text.</b> A parry's synthesized text says "melee attack" because the compiler reads that phrase to decide
/// whether it works against ranged attacks (<c>CombatantCompiler</c>); a regeneration trait's text never says "starts its
/// turn with 0 hit points", so the troll's rule (dies only at 0 HP at the start of its turn) stays off.
/// </para>
/// </summary>
public static partial class CustomStatBlocks
{
    /// <summary>A custom block's ref starts with this; an SRD ref never does.</summary>
    public const string RefPrefix = "custom/";

    public const int MaxBlocks = 8;
    public const int MaxActions = 16;

    /// <summary>How a declared (not_modelled) warning's message starts; <see cref="SimulationGaps"/> reads it.</summary>
    internal const string DeclaredPrefix = "Given as not modelled in custom_monsters";

    public static bool IsCustomRef(string? reference) => reference is not null && reference.StartsWith(RefPrefix, StringComparison.Ordinal);

    // The Domain's own naming for the hash: the same snake_case the host publishes (McpJson.Options), nulls left out.
    private static readonly JsonSerializerOptions HashOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly DslValueSet Sizes = new("size", ["Tiny", "Small", "Medium", "Large", "Huge", "Gargantuan"]);
    private static readonly DslValueSet SpeedKeys = new("speed", ["walk", "fly", "swim", "climb", "burrow"]);
    private static readonly DslValueSet ConditionNames = new("condition", K.Conditions.All);
    private static readonly DslValueSet Shapes = new("shape", K.Shapes.All);

    private const string QNonmagical = K.DamageQualifiers.Nonmagical;
    private const string QNotSilvered = K.DamageQualifiers.NonmagicalNotSilvered;
    private const string QNotAdamantine = K.DamageQualifiers.NonmagicalNotAdamantine;

    private static readonly DslValueSet DamageWords = new("damage type", [.. V.DamageTypes.Set.Values, QNonmagical, QNotSilvered, QNotAdamantine]);

    private static readonly string[] PhysicalTypes = ["bludgeoning", "piercing", "slashing"];

    /// <summary>The eleven trait words (BA1): each is a flag trait with no number or text of its own.</summary>
    private static readonly IReadOnlyDictionary<string, (string Name, string Kind, string Text)> FlagTraits =
        new Dictionary<string, (string, string, string)>(StringComparer.Ordinal)
        {
            ["magic_resistance"] = ("Magic Resistance", K.TraitKinds.MagicResistance, "It has advantage on saving throws against spells and other magical effects."),
            ["pack_tactics"] = ("Pack Tactics", K.TraitKinds.PackTactics, "It has advantage on an attack roll against a creature if at least one of its allies is within 5 feet of the creature and the ally doesn't have the Incapacitated condition."),
            ["evasion"] = ("Evasion", K.TraitKinds.Evasion, "If it is subjected to an effect that allows a Dexterity saving throw for half damage, it takes no damage on a success and half damage on a failure."),
            ["magic_weapons"] = ("Magic Weapons", K.TraitKinds.MagicWeapons, "Its weapon attacks are magical."),
            ["reckless"] = ("Reckless", K.TraitKinds.Reckless, "At the start of its turn it can gain advantage on all melee weapon attack rolls that turn, but attack rolls against it have advantage until its next turn."),
            ["blood_frenzy"] = ("Blood Frenzy", K.TraitKinds.BloodFrenzy, "It has advantage on melee attack rolls against any creature that doesn't have all its hit points."),
            ["advantage_while_bloodied"] = ("Advantage While Bloodied", K.TraitKinds.AdvantageWhileBloodied, "It has advantage on attack rolls while it has half its hit points or fewer."),
            ["undead_fortitude"] = ("Undead Fortitude", K.TraitKinds.UndeadFortitude, "If damage reduces it to 0 hit points, it makes a Constitution saving throw (DC 5 plus the damage taken) unless the damage is radiant or from a critical hit; on a success it drops to 1 hit point instead."),
            ["greater_magic_resistance"] = ("Greater Magic Resistance", K.TraitKinds.GreaterMagicResistance, "It automatically succeeds on saving throws against spells and other magical effects."),
            ["ignores_fields"] = ("Ignores Fields", K.TraitKinds.IgnoresFields, "Anti-magic fields do not affect it."),
            ["hits_end_concentration"] = ("Hits End Concentration", K.TraitKinds.HitsEndConcentration, "A creature it hits loses concentration."),
        };

    /// <summary>
    /// What to say where a stone (a thing with no attack) was written as a creature: it is the field's <c>object</c>, and the
    /// field's <c>carried_by</c> goes, since an object stands alone (the trials' category F).
    /// </summary>
    public static string ObjectClause(string what) =>
        $"a stone or other object is no creature: remove this {what} and the field's carried_by, and give the field \"object\": " +
        "{\"side\": \"enemies\", \"position\": \"front\", \"ac\": 17, \"hp\": 45} (add \"burst\" when it bursts)";

    /// <summary>Whether the block already has the field a trait word names (X4): then the word only needs to leave traits.</summary>
    private static bool HasOwnField(CustomStatBlockSpec s, string field) => field switch
    {
        "sneak_attack" => s.SneakAttack is not null,
        "martial_advantage" => s.MartialAdvantage is not null,
        "regeneration" => s.Regeneration is not null,
        "legendary_resistance" => s.LegendaryResistance is not null,
        "absorbs_spells" => s.AbsorbsSpells is not null,
        "absorb_damage" => s.AbsorbDamage is not null,
        _ => false,
    };

    private static readonly DslValueSet TraitWords = new("trait the simulator reads", [.. FlagTraits.Keys]);

    /// <summary>Trait words that are a field of the block (review S8), keyed by <see cref="DslValueSet.Key"/>, with the example the refusal shows.</summary>
    private static readonly IReadOnlyDictionary<string, (string Field, string Example)> FieldWords =
        new Dictionary<string, (string, string)>(StringComparer.Ordinal)
        {
            [DslValueSet.Key("sneak_attack")] = ("sneak_attack", "\"sneak_attack\": \"3d6\""),
            [DslValueSet.Key("martial_advantage")] = ("martial_advantage", "\"martial_advantage\": \"2d6\""),
            [DslValueSet.Key("regeneration")] = ("regeneration", "\"regeneration\": {\"hp\": 10, \"stopped_by\": [\"fire\"]}"),
            [DslValueSet.Key("legendary_resistance")] = ("legendary_resistance", "\"legendary_resistance\": 3"),
            [DslValueSet.Key("absorbs_spells")] = ("absorbs_spells", "\"absorbs_spells\": {\"max_level\": 3, \"temp_hp\": 15}"),
            [DslValueSet.Key("absorb_damage")] = ("absorb_damage", "\"absorb_damage\": [\"fire\"]"),
        };

    /// <param name="bases">bases[i] is spec i's resolved based_on block, or null.</param>
    /// <param name="fightEdition">The fight's lookup edition, used when a spec has neither edition nor based_on.</param>
    /// <returns>One block per spec, in order; empty when problems were added.</returns>
    public static IReadOnlyList<StatBlock> Build(IReadOnlyList<CustomStatBlockSpec> specs, IReadOnlyList<StatBlock?> bases,
        string fightEdition, List<string> problems, List<string> notes, List<string>? readAs = null)
    {
        ArgumentNullException.ThrowIfNull(specs);
        ArgumentNullException.ThrowIfNull(bases);
        ArgumentNullException.ThrowIfNull(problems);
        ArgumentNullException.ThrowIfNull(notes);
        if (specs.Count > MaxBlocks)
        {
            problems.Add($"custom_monsters has {DslText.Number(specs.Count)} blocks; give at most {DslText.Number(MaxBlocks)}.");
            return [];
        }

        var before = problems.Count;
        var names = new string?[specs.Count];
        for (var i = 0; i < specs.Count; i++)
        {
            var name = specs[i].Name?.Trim() ?? string.Empty;
            if (name.Length == 0)
            {
                problems.Add($"custom_monsters item {DslText.Number(i + 1)}: give the block a name (the name monster entries use).");
            }
            else if (!DslText.IsOneLine(name, DslLimits.MaxBuildNameLength))
            {
                problems.Add($"custom_monsters item {DslText.Number(i + 1)}: name must be one line of at most {DslText.Number(DslLimits.MaxBuildNameLength)} characters.");
            }
            else
            {
                names[i] = name;
            }
        }

        for (var j = 1; j < specs.Count; j++)
        {
            for (var i = 0; i < j && names[j] is not null; i++)
            {
                if (names[i] is not null && string.Equals(names[i], names[j], StringComparison.OrdinalIgnoreCase))
                {
                    problems.Add($"custom_monsters items {DslText.Number(i + 1)} and {DslText.Number(j + 1)} are both named \"{DslText.Echo(names[i])}\"; give each block its own name.");
                    break;
                }
            }
        }

        var blocks = new List<StatBlock>();
        for (var i = 0; i < specs.Count; i++)
        {
            if (names[i] is { } name && BuildOne(i + 1, specs[i], i < bases.Count ? bases[i] : null, name, fightEdition, problems, notes, readAs) is { } block)
            {
                blocks.Add(block);
            }
        }

        return problems.Count > before ? [] : blocks;
    }

    // One block's problems are told apart from the others' by this prefix, which every message starts with.
    private sealed class Item(int index, string name, List<string> problems, List<string>? readAs = null)
    {
        public int Index { get; } = index;
        public string Name { get; } = name;
        private readonly int _start = problems.Count;
        public string Prefix => $"custom_monsters item {DslText.Number(Index)} ({DslText.Echo(Name)})";
        public bool Failed => problems.Count > _start;

        /// <summary>"custom_monsters item 1 (X) {text}".</summary>
        public void Add(string text) => problems.Add($"{Prefix} {text}");

        /// <summary>"custom_monsters item 1 (X): {text}".</summary>
        public void Colon(string text) => problems.Add($"{Prefix}: {text}");

        /// <summary>A "Read as: " line for a value read as another (the result prints it with the call's other repairs).</summary>
        public void ReadAs(string text) => readAs?.Add($"{SimulationInput.ReadAsPrefix}{Prefix} {text}");
    }

    private static StatBlock? BuildOne(int index, CustomStatBlockSpec s, StatBlock? b, string name, string fightEdition, List<string> problems, List<string> notes, List<string>? readAs)
    {
        var it = new Item(index, name, problems, readAs);
        if (!string.IsNullOrWhiteSpace(s.BasedOn) && b is null)
        {
            it.Colon($"based_on \"{DslText.Echo(s.BasedOn)}\" was not found.");
            return null;
        }

        if (string.IsNullOrWhiteSpace(s.BasedOn))
        {
            b = null;
        }

        var blockNotes = new List<string>();
        var warnings = new List<NormalizationWarning>();
        var edition = b?.Edition ?? fightEdition;
        if (s.Edition is not null && Pick(it, "edition", V.Editions.Set, s.Edition) is { } given)
        {
            edition = given;
        }

        if (b is null && (s.Hp is null && s.HitDice is null || s.Ac is null || s.Actions is not { Length: > 0 }))
        {
            it.Colon($"without based_on, give hp, ac and at least one action, e.g. {{\"name\": \"{JsonText(name)}\", \"ac\": 15, \"hp\": 60, " +
                     "\"actions\": [{\"name\": \"Strike\", \"to_hit\": 6, \"damage\": \"2d8+3\", \"damage_type\": \"bludgeoning\"}]}" +
                     (s.Actions is { Length: > 0 } ? "." : "; " + ObjectClause("block and its entry") + "."));
        }

        if (s.Actions is { Length: > MaxActions })
        {
            it.Add($"has {DslText.Number(s.Actions.Length)} actions; give at most {DslText.Number(MaxActions)}.");
        }

        // Abilities, saves, initiative: the scores first, because a change of score shifts every save the block already has.
        var abilities = b?.Abilities ?? new ResolvedAbilities(10, 10, 10, 10, 10, 10);
        if (s.Abilities is not null)
        {
            foreach (var (key, score) in s.Abilities)
            {
                if (Pick(it, "abilities", V.Abilities.Set, key) is { } ability && InRange(it, $"abilities {ability}", score, 1, 30))
                {
                    abilities = WithScore(abilities, ability, score);
                }
            }

            if (b is not null && s.Abilities.Count > 0)
            {
                blockNotes.Add($"abilities change its saves and initiative; its actions keep their to_hit and damage (give them to change them).");
                notes.Add($"{name}: abilities change its saves and initiative; its actions keep their to_hit and damage (give them to change them).");
            }
        }

        var saves = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var ability in V.Abilities.All)
        {
            var delta = b is null ? 0 : abilities.Modifier(ability) - b.Modifier(ability);
            saves[ability] = b is null ? abilities.Modifier(ability) : b.SaveBonuses.GetValueOrDefault(ability, b.Modifier(ability)) + delta;
        }

        if (s.Saves is not null)
        {
            foreach (var (key, bonus) in s.Saves)
            {
                if (Pick(it, "saves", V.Abilities.Set, key) is { } ability && InRange(it, $"saves {ability}", bonus, -10, 20))
                {
                    saves[ability] = bonus;
                }
            }
        }

        var initiative = b is null ? abilities.Modifier(V.Abilities.Dex) : b.InitiativeBonus + abilities.Modifier(V.Abilities.Dex) - b.Modifier(V.Abilities.Dex);
        if (s.InitiativeBonus is { } initiativeGiven && InRange(it, "initiative_bonus", initiativeGiven, -10, 20))
        {
            initiative = initiativeGiven;
        }

        if (b is null && s.Abilities is null && s.Saves is null)
        {
            var text = s.InitiativeBonus is null
                ? $"{name} (custom_monsters item {DslText.Number(index)}): no abilities or saves given, so every save is +0 and initiative +0."
                : $"{name} (custom_monsters item {DslText.Number(index)}): no abilities or saves given, so every save is +0.";
            blockNotes.Add("No abilities or saves given: every save is +0 and initiative is " + (s.InitiativeBonus is null ? "+0" : "as given") + ".");
            notes.Add(text);
        }

        // Hit points and hit dice. A new hp with no hit_dice is a flat formula: rolled HP then uses the average.
        var hitDice = b?.HitDice ?? DamageFormula.Constant(1);
        var hp = b?.HitPoints ?? 1;
        if (s.HitDice is not null)
        {
            if (ParseHitDice(s.HitDice) is { } dice)
            {
                hitDice = dice;
                hp = AverageHp(dice);
            }
            else
            {
                it.Add($"hit_dice \"{DslText.Echo(s.HitDice)}\" is not hit dice; give e.g. \"12d10+36\".");
            }
        }

        if (s.Hp is { } hpGiven && InRange(it, "hp", hpGiven, 1, 5000))
        {
            hp = hpGiven;
            if (s.HitDice is null)
            {
                hitDice = DamageFormula.Constant(hpGiven);
                blockNotes.Add("No hit_dice given: rolled hit points use the average.");
            }
        }
        else if (s.HitDice is not null && hp is < 1 or > 5000)
        {
            it.Add($"hit_dice \"{DslText.Echo(s.HitDice)}\" averages {DslText.Number(hp)} hit points, which is outside 1-5000.");
        }

        var ac = b?.ArmorClass ?? 10;
        if (s.Ac is { } acGiven && InRange(it, "ac", acGiven, 1, 40))
        {
            ac = acGiven;
        }

        // Challenge rating: given, else the base's, else the one whose typical HP is nearest (the rule NotFoundBuild uses).
        ChallengeRating cr;
        var crGiven = false;
        if (s.Cr is not null)
        {
            if (ParseCr(s.Cr) is { } parsed)
            {
                (cr, crGiven) = (parsed, true);
            }
            else
            {
                it.Add($"cr \"{DslText.Echo(CrText(s.Cr))}\" is not a challenge rating; give 0-30, or 1/8, 1/4, 1/2.");
                cr = ChallengeRating.Zero;
            }
        }
        else if (b is not null)
        {
            cr = b.ChallengeRating;
        }
        else
        {
            var rows = MonsterStatsEmpirical.Rows(edition == V.Editions.E2014 ? V.Editions.E2014 : V.Editions.E2024);
            cr = rows.Where(r => r.ChallengeRating.Whole is not null).MinBy(r => Math.Abs(r.HitPoints - hp))!.ChallengeRating;
            notes.Add($"{name} (custom_monsters item {DslText.Number(index)}): no cr given, so CR {cr} (the typical HP nearest {DslText.Number(hp)}) sets its XP and proficiency bonus.");
            blockNotes.Add($"No cr given: CR {cr} (the typical HP nearest {DslText.Number(hp)}) sets its XP and proficiency bonus.");
        }

        var size = b?.Size ?? "Medium";
        if (s.Size is not null && Pick(it, "size", Sizes, s.Size) is { } sizeGiven)
        {
            size = sizeGiven;
        }

        var type = b?.CreatureType ?? "creature";
        if (s.Type is not null)
        {
            if (DslText.IsOneLine(s.Type.Trim(), 40) && s.Type.Trim().Length > 0)
            {
                type = s.Type.Trim();
            }
            else
            {
                it.Add("type must be one line of at most 40 characters.");
            }
        }

        var speeds = new Dictionary<string, int>(b?.Speeds ?? new Dictionary<string, int>(), StringComparer.Ordinal);
        if (b is null)
        {
            speeds["walk"] = 30;
        }

        if (s.Speed is not null)
        {
            foreach (var (key, feet) in s.Speed)
            {
                if (Pick(it, "speed", SpeedKeys, key) is { } mode && InRange(it, $"speed {mode}", feet, 0, 200))
                {
                    speeds[mode] = feet;
                }
            }
        }

        // Defences: added to the base's.
        var resistances = Adjustments(it, "resistances", s.Resistances, b?.Resistances);
        var immunities = Adjustments(it, "immunities", s.Immunities, b?.Immunities);
        var vulnerabilities = Adjustments(it, "vulnerabilities", s.Vulnerabilities, b?.Vulnerabilities);
        var conditionImmunities = new List<string>(b?.ConditionImmunities ?? []);
        foreach (var word in s.ConditionImmunities ?? [])
        {
            if (Pick(it, "condition_immunities", ConditionNames, word) is { } condition && !conditionImmunities.Contains(condition))
            {
                conditionImmunities.Add(condition);
            }
        }

        // remove: names of the base's actions or traits.
        var removed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (s.Remove is { Length: > 0 })
        {
            if (b is null)
            {
                it.Colon("remove needs based_on.");
            }
            else
            {
                var candidates = b.Actions.Concat(b.BonusActions).Concat(b.Reactions).Concat(b.Spells).Concat(b.Legendary?.Actions ?? []).Select(a => a.Name)
                    .Concat(b.Traits.Select(t => t.Name)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                foreach (var word in s.Remove)
                {
                    var wanted = word?.Trim() ?? string.Empty;
                    if (string.Equals(wanted, "Multiattack", StringComparison.OrdinalIgnoreCase) && b.Multiattacks.Count > 0)
                    {
                        removed.Add("Multiattack"); // drops the routines
                    }
                    else if (candidates.FirstOrDefault(c => string.Equals(c, wanted, StringComparison.OrdinalIgnoreCase)) is { } match)
                    {
                        removed.Add(match);
                    }
                    else
                    {
                        var near = SimulationInput.Nearest(candidates, SimulationInput.Key(wanted));
                        it.Add($"remove \"{DslText.Echo(word)}\" names no action or trait of {b.Name}" + (near is null ? $"; its actions and traits are {string.Join(", ", candidates)}." : $" (did you mean \"{near}\"?)."));
                    }
                }
            }
        }

        var traits = (b?.Traits ?? []).Where(t => !removed.Contains(t.Name)).ToList();
        var legendaryResistance = b?.LegendaryResistance ?? 0;
        if ((b?.Traits ?? []).Any(t => removed.Contains(t.Name) && t.Kind == K.TraitKinds.LegendaryResistance))
        {
            legendaryResistance = 0;
        }

        void AddTrait(StatBlockTrait trait)
        {
            traits.RemoveAll(t => t.Kind == trait.Kind);
            traits.Add(trait);
        }

        foreach (var word in s.Traits ?? [])
        {
            var key = DslValueSet.Key(word ?? string.Empty);
            if (FieldWords.TryGetValue(key, out var own))
            {
                it.Add(HasOwnField(s, own.Field)
                    ? $"traits \"{DslText.Echo(word)}\": the block's own \"{own.Field}\" field already gives it; remove \"{DslText.Echo(word)}\" from traits."
                    : $"traits \"{DslText.Echo(word)}\" is a field of its own: give {own.Example} on the block.");
            }
            else if (TraitWords.TryMatch(word, out var canonical))
            {
                var (traitName, kind, text) = FlagTraits[canonical];
                if (!traits.Any(t => t.Kind == kind))
                {
                    traits.Add(new StatBlockTrait { Name = traitName, Kind = kind, Text = text });
                }
            }
            else
            {
                var refusal = SimulationInput.Refusal(TraitWords, "traits", word ?? string.Empty);
                it.Add(refusal.TrimEnd('.') + ", or list it in not_modelled.");
            }
        }

        if (s.Regeneration is { } regeneration)
        {
            var types = new List<string>();
            foreach (var word in regeneration.StoppedBy ?? [])
            {
                if (Pick(it, "regeneration stopped_by", V.DamageTypes.Set, word) is { } stop && !types.Contains(stop))
                {
                    types.Add(stop);
                }
            }

            if (regeneration.Hp is not { } regained)
            {
                it.Add("regeneration needs hp, e.g. {\"hp\": 10, \"stopped_by\": [\"fire\"]}.");
            }
            else if (InRange(it, "regeneration hp", regained, 1, 200))
            {
                var stops = types.Count == 0 ? string.Empty : $" If it takes {string.Join(" or ", types)} damage, this trait doesn't function at the start of its next turn.";
                AddTrait(new StatBlockTrait
                {
                    Name = "Regeneration",
                    Kind = K.TraitKinds.Regeneration,
                    Amount = regained,
                    DamageTypes = types,
                    Text = $"It regains {DslText.Number(regained)} hit points at the start of its turn.{stops}",
                });
            }
        }

        foreach (var (field, kindName, value) in new[]
                 {
                     ("sneak_attack", K.TraitKinds.SneakAttack, s.SneakAttack),
                     ("martial_advantage", K.TraitKinds.MartialAdvantage, s.MartialAdvantage),
                 })
        {
            if (value is null)
            {
                continue;
            }

            try
            {
                var dice = DamageFormula.ParseDamage(value, field);
                AddTrait(new StatBlockTrait
                {
                    Name = field == "sneak_attack" ? "Sneak Attack" : "Martial Advantage",
                    Kind = kindName,
                    Dice = dice,
                    Text = $"Once per turn, it deals an extra {dice.Text} damage when it hits with a weapon attack and has advantage on the roll or an ally is next to the target.",
                });
            }
            catch (DndInputException e)
            {
                it.Add($"{field} \"{DslText.Echo(value)}\": {e.Message}");
            }
        }

        if (s.AbsorbsSpells is { } absorbs)
        {
            if (absorbs.MaxLevel is not { } maxLevel || absorbs.TempHp is not { } tempHp)
            {
                it.Add("absorbs_spells needs max_level (0-9) and temp_hp (1-100), e.g. {\"max_level\": 3, \"temp_hp\": 15}.");
            }
            else if (InRange(it, "absorbs_spells max_level", maxLevel, 0, 9) & InRange(it, "absorbs_spells temp_hp", tempHp, 1, 100))
            {
                AddTrait(new StatBlockTrait
                {
                    Name = "Absorbs Spells",
                    Kind = K.TraitKinds.AbsorbsSpells,
                    MaxLevel = maxLevel,
                    Amount = tempHp,
                    Text = $"A spell of level {DslText.Number(maxLevel)} or lower that targets it or whose area catches it is absorbed: the spell has no effect on anyone and it gains {DslText.Number(tempHp)} temporary hit points.",
                });
            }
        }

        if (s.AbsorbDamage is { Length: > 0 })
        {
            var types = new List<string>(traits.FirstOrDefault(t => t.Kind == K.TraitKinds.AbsorbDamage)?.DamageTypes ?? []);
            foreach (var word in s.AbsorbDamage)
            {
                if (Pick(it, "absorb_damage", V.DamageTypes.Set, word) is { } type2 && !types.Contains(type2))
                {
                    types.Add(type2);
                }
            }

            AddTrait(new StatBlockTrait
            {
                Name = "Absorb Damage",
                Kind = K.TraitKinds.AbsorbDamage,
                DamageTypes = types,
                Text = $"Whenever it is subjected to {string.Join(" or ", types)} damage, it takes no damage and regains hit points equal to the damage dealt.",
            });
            // A healer who aims a fire spell at it must not heal it: every absorber is immune to what it absorbs (review S16).
            var added = false;
            foreach (var type3 in types)
            {
                if (!immunities.Any(a => a.DamageType == type3 && a.Qualifier is null))
                {
                    immunities.Add(new DamageAdjustment(type3, null, type3));
                    added = true;
                }
            }

            if (added)
            {
                blockNotes.Add($"absorb_damage ({string.Join(", ", types)}) also makes it immune to that damage, so a caster is never steered into healing it.");
            }
        }

        if (s.LegendaryResistance is { } lr && InRange(it, "legendary_resistance", lr, 1, 5))
        {
            legendaryResistance = lr;
            AddTrait(new StatBlockTrait
            {
                Name = "Legendary Resistance",
                Kind = K.TraitKinds.LegendaryResistance,
                Uses = lr,
                Text = $"({DslText.Number(lr)}/Day) If it fails a saving throw, it can choose to succeed instead.",
            });
        }

        var legendaryUses = b?.Legendary?.Uses ?? 0;
        if (s.LegendaryActions is { } legendaryGiven && InRange(it, "legendary_actions", legendaryGiven, 1, 5))
        {
            legendaryUses = legendaryGiven;
        }

        // Actions (CustomStatBlocks.Actions.cs): the lists, the usage, the multiattack and the warnings they carry.
        var actions = BuildActions(it, s, b, removed, warnings, legendaryUses, s.LegendaryActions is not null);

        // not_modelled: each item is a trait and a warning, so the result says what the numbers leave out.
        var declared = 0;
        foreach (var item in s.NotModelled ?? [])
        {
            declared++;
            var trimmed = item?.Trim() ?? string.Empty;
            var colon = trimmed.IndexOf(':');
            var featureName = (colon < 0 ? trimmed : trimmed[..colon]).Trim();
            var what = colon < 0 ? string.Empty : trimmed[(colon + 1)..].Trim().TrimEnd('.').TrimEnd();
            if (featureName.Length == 0)
            {
                it.Add($"not_modelled item {DslText.Number(declared)} is empty; give \"Name\" or \"Name: what it does\".");
                continue;
            }

            traits.Add(new StatBlockTrait
            {
                Name = featureName,
                Kind = K.TraitKinds.NotModelled,
                Text = what.Length == 0 ? "Given as not modelled in custom_monsters." : what,
            });
            warnings.Add(new NormalizationWarning(K.WarningCodes.NotModelled, $"trait {featureName}",
                $"{DeclaredPrefix}: {(what.Length == 0 ? "not simulated" : what)}."));
        }

        if (it.Failed)
        {
            return null;
        }

        var keptWarnings = (b?.Warnings ?? []).Where(w => !Names(w.Where, actions.Replaced.Concat(removed))).Concat(warnings).ToList();
        if (b is not null)
        {
            blockNotes.Insert(0, $"Built from {b.Ref} (custom_monsters item {DslText.Number(index)}).");
        }

        var xp = crGiven || b is null ? ChallengeRatingTables.Xp(cr) : b.Xp;
        var proficiency = crGiven || b is null ? ChallengeRatingTables.ProficiencyBonus(cr) : b.ProficiencyBonus;
        var block = new StatBlock
        {
            Ref = RefFor(s, b, edition, name),
            Name = name,
            BasedOn = b?.Ref,
            Edition = edition,
            Size = size,
            CreatureType = type,
            ChallengeRating = cr,
            Xp = xp,
            XpInLair = crGiven || b is null ? null : b.XpInLair,
            ProficiencyBonus = proficiency,
            ArmorClass = ac,
            ArmorClassNote = null,
            HitPoints = hp,
            HitDice = hitDice,
            Abilities = abilities,
            SaveBonuses = saves,
            InitiativeBonus = initiative,
            Speeds = speeds,
            Hovers = b?.Hovers ?? false,
            Resistances = resistances,
            Immunities = immunities,
            Vulnerabilities = vulnerabilities,
            ConditionImmunities = conditionImmunities,
            Traits = traits,
            Actions = actions.Actions,
            BonusActions = actions.Bonus,
            Reactions = actions.Reactions,
            Spells = actions.Spells,
            SpellSlots = b?.SpellSlots ?? new Dictionary<int, int>(),
            Multiattacks = actions.Multiattacks,
            Legendary = actions.Legendary.Count == 0 ? null : new LegendaryActions(legendaryUses, null, actions.Legendary),
            LegendaryResistance = legendaryResistance,
            LegendaryResistanceInLair = s.LegendaryResistance is not null ? null : b?.LegendaryResistanceInLair,
            Forms = [],
            Notes = blockNotes,
            Warnings = keptWarnings,
        };
        return block;
    }

    // ---- reading values -------------------------------------------------------------------------------------------

    /// <summary>The canonical member of <paramref name="set"/>, or null after adding the refusal (the wording of <see cref="SimulationInput.Refusal"/>).</summary>
    private static string? Pick(Item it, string path, DslValueSet set, string? value)
    {
        if (set.TryMatch(value, out var canonical))
        {
            return canonical;
        }

        it.Add(SimulationInput.Refusal(set, path, value ?? string.Empty));
        return null;
    }

    private static bool InRange(Item it, string path, int value, int low, int high)
    {
        if (value >= low && value <= high)
        {
            return true;
        }

        it.Add($"{path} {DslText.Number(value)} is outside {DslText.Number(low)}{(low < 0 ? ' ' + "to" + ' ' : "-")}{DslText.Number(high)}.");
        return false;
    }

    private static ResolvedAbilities WithScore(ResolvedAbilities a, string ability, int score) => ability switch
    {
        V.Abilities.Str => a with { Str = score },
        V.Abilities.Dex => a with { Dex = score },
        V.Abilities.Con => a with { Con = score },
        V.Abilities.Int => a with { Int = score },
        V.Abilities.Wis => a with { Wis = score },
        _ => a with { Cha = score },
    };

    private static List<DamageAdjustment> Adjustments(Item it, string path, string[]? words, IReadOnlyList<DamageAdjustment>? existing)
    {
        var result = new List<DamageAdjustment>(existing ?? []);
        void Add(string type, string? qualifier, string text)
        {
            if (!result.Any(a => a.DamageType == type && a.Qualifier == qualifier))
            {
                result.Add(new DamageAdjustment(type, qualifier, text));
            }
        }

        foreach (var word in words ?? [])
        {
            if (Pick(it, path, DamageWords, word) is not { } canonical)
            {
                continue;
            }

            if (canonical is QNonmagical or QNotSilvered or QNotAdamantine)
            {
                var suffix = canonical == QNonmagical ? "from nonmagical attacks" : canonical == QNotSilvered ? "from nonmagical attacks that aren't silvered" : "from nonmagical attacks that aren't adamantine";
                foreach (var physical in PhysicalTypes)
                {
                    Add(physical, canonical, $"{physical} {suffix}");
                }
            }
            else
            {
                Add(canonical, null, canonical);
            }
        }

        return result;
    }

    private static readonly Regex HitDiceText = new(@"^\s*(?<n>\d{1,3})d(?<s>\d{1,3})\s*(?<f>[+-]\s*\d{1,4})?\s*$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static DamageFormula? ParseHitDice(string text)
    {
        var m = HitDiceText.Match(text);
        if (!m.Success)
        {
            return null;
        }

        var count = int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture);
        var sides = int.Parse(m.Groups["s"].Value, CultureInfo.InvariantCulture);
        var flat = m.Groups["f"].Success ? int.Parse(m.Groups["f"].Value.Replace(" ", string.Empty), CultureInfo.InvariantCulture) : 0;
        return count < 1 || sides < 2 ? null : DamageFormula.Of([new DiceTerm(count, sides)], flat);
    }

    /// <summary>The average a stat block prints for hit dice: each die (sides + 1) / 2, the total rounded down ("7d10+21" is 59).</summary>
    private static int AverageHp(DamageFormula dice) =>
        (int)Math.Floor(dice.Dice.Sum(d => d.Count * (d.Sides + 1) / 2.0 * (d.Negative ? -1 : 1))) + dice.Flat;

    private static ChallengeRating? ParseCr(object value)
    {
        switch (value)
        {
            case JsonElement { ValueKind: JsonValueKind.Number } number:
                return ChallengeRating.FromNumber(number.GetDouble());
            case JsonElement { ValueKind: JsonValueKind.String } text:
                return ParseCrText(text.GetString());
            case string plain:
                return ParseCrText(plain);
            case int or long or short or byte or double or float or decimal:
                return ChallengeRating.FromNumber(Convert.ToDouble(value, CultureInfo.InvariantCulture));
            default:
                return null;
        }
    }

    private static ChallengeRating? ParseCrText(string? text)
    {
        try
        {
            return ChallengeRating.Parse(text);
        }
        catch (DndInputException)
        {
            return null;
        }
    }

    private static string CrText(object value) => value switch
    {
        JsonElement { ValueKind: JsonValueKind.String } text => text.GetString() ?? string.Empty,
        JsonElement other => other.GetRawText(),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty,
    };

    private static string JsonText(string text) => text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);

    // ---- the ref ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// <c>custom/{h}/{slug}</c>: <c>h</c> is the first 8 hex characters of SHA-256 over the spec re-serialized in snake_case,
    /// the base's ref and the edition, so the same block always has the same ref and any change gives another (the ref is
    /// the identity in the warnings' dedupe, the gaps lookup and the replay).
    /// </summary>
    private static string RefFor(CustomStatBlockSpec spec, StatBlock? basis, string edition, string name)
    {
        var text = JsonSerializer.Serialize(spec, HashOptions) + "\n" + (basis?.Ref ?? string.Empty) + "\n" + edition;
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..8].ToLowerInvariant();
        return $"{RefPrefix}{hash}/{Slug(name)}";
    }

    private static string Slug(string name)
    {
        var slug = Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9]+", "-", RegexOptions.CultureInvariant).Trim('-');
        return slug.Length == 0 ? "block" : slug;
    }

    /// <summary>Whether a warning's <c>Where</c> ("Fire Breath", "trait Shapechanger", "legendary action Pounce") names one of <paramref name="names"/>.</summary>
    private static bool Names(string where, IEnumerable<string> names) =>
        names.Any(n => where.Equals(n, StringComparison.OrdinalIgnoreCase) || where.EndsWith(" " + n, StringComparison.OrdinalIgnoreCase));
}
