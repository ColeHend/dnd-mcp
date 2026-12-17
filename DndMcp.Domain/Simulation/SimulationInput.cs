using System.Globalization;
using System.Text.RegularExpressions;
using DndMcp.Domain.Encounters;
using DndMcp.Domain.Features;

namespace DndMcp.Domain.Simulation;

/// <summary>
/// How <c>balance_simulate</c> reads what a model actually sends (contract Stage 1, 1.5 and 1.8): the "did you mean" of an
/// unknown value, an enum value in extra quotes, a count written into a monster's name, and the build to offer for a
/// creature the SRD lacks. Each repair prints one <c>Read as: </c> line (<see cref="ReadAsPrefix"/>); nothing is read as
/// something the model did not plainly mean.
///
/// <para>
/// <b>Suggest, never alias</b> (Stage 1 decision D2b): a value that is not one is refused, naming the nearest valid value,
/// first from a small table of words models use for this server's values ("players" for party), then by edit distance
/// within a cutoff. A silent alias would turn a typo into a different fight; a "did you mean" makes the retry certain.
/// The Domain cannot reference the repository's edit distance (<c>SrdNames.EditDistance</c>), so it has its own, here.
/// </para>
/// </summary>
public static partial class SimulationInput
{
    /// <summary>How every line about a repaired or reinterpreted input starts (contract §3.1).</summary>
    public const string ReadAsPrefix = "Read as: ";

    /// <summary>
    /// Words models use for a value of one of the simulator's sets, by what the set calls one value
    /// (<see cref="DslValueSet.What"/>): suggested, never accepted.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Synonyms =
        new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal)
        {
            [SimulationValues.Surprise.Set.What] = Table(
                ("players", SimulationValues.Surprise.Party), ("player", SimulationValues.Surprise.Party), ("pcs", SimulationValues.Surprise.Party),
                ("heroes", SimulationValues.Surprise.Party), ("allies", SimulationValues.Surprise.Party),
                ("monsters", SimulationValues.Surprise.Enemies), ("monster", SimulationValues.Surprise.Enemies), ("enemy", SimulationValues.Surprise.Enemies),
                ("foes", SimulationValues.Surprise.Enemies), ("npcs", SimulationValues.Surprise.Enemies), ("no", SimulationValues.Surprise.None),
                ("nobody", SimulationValues.Surprise.None), ("neither", SimulationValues.Surprise.None), ("false", SimulationValues.Surprise.None)),
            [SimulationValues.EnemyHp.Set.What] = Table(
                ("avg", SimulationValues.EnemyHp.Average), ("mean", SimulationValues.EnemyHp.Average), ("fixed", SimulationValues.EnemyHp.Average),
                ("rolled", SimulationValues.EnemyHp.Roll), ("random", SimulationValues.EnemyHp.Roll), ("dice", SimulationValues.EnemyHp.Roll)),
            [SimulationValues.Positions.Set.What] = Table(
                ("melee", SimulationValues.Positions.Front), ("frontline", SimulationValues.Positions.Front),
                ("ranged", SimulationValues.Positions.Back), ("rear", SimulationValues.Positions.Back), ("backline", SimulationValues.Positions.Back)),
            [SimulationValues.Targeting.Set.What] = Table(
                ("focus", SimulationValues.Targeting.FocusFire), ("lowest_hp", SimulationValues.Targeting.FocusFire),
                ("random", SimulationValues.Targeting.Spread), ("dangerous", SimulationValues.Targeting.Threat),
                ("healers", SimulationValues.Targeting.HealerFirst), ("concentration", SimulationValues.Targeting.BreakConcentration)),
        };

    /// <summary>
    /// The refusal of a value that is not one of <paramref name="set"/>'s: <c>surprise "players" is not a surprise (did you
    /// mean party?); give none, party or enemies.</c> Values the simulator deliberately lacks say so instead of guessing
    /// (<c>enemy_hp "max"</c>, <c>surprise "both"</c>).
    /// </summary>
    /// <param name="field">The field as messages name it, with its item when it has one ("party item 1 (Fighter): position").</param>
    public static string Refusal(DslValueSet set, string field, string text)
    {
        ArgumentNullException.ThrowIfNull(set);
        // A value that holds double quotes is echoed in single ones, as its Read as line echoes it: surprise ""players"" read
        // as a typo of its own (review ux.9).
        var echoed = text.Contains('"', StringComparison.Ordinal) ? $"'{DslText.Echo(text)}'" : $"\"{DslText.Echo(text)}\"";
        var head = $"{field} {echoed} is not {Problems<object>.Article(set.What)} {set.What}";
        var give = $"give {Problems<object>.Or(set)}.";

        // A value both quoted and wrong ("\"players\"") is suggested for as its inner text: the quotes are not the mistake.
        var inner = Unquote(text) ?? text;
        var key = Key(inner);
        if (set.What == SimulationValues.EnemyHp.Set.What && key is "max" or "maximum" or "maxhp" or "full")
        {
            return $"{head}: maximum hit points are not offered; {give} To give a monster more hit points, set hp on its entry.";
        }

        if (set.What == SimulationValues.Surprise.Set.What && key is "both" or "all" or "everyone")
        {
            return $"{head}: surprise on both sides is not modelled; give {Problems<object>.Or(set)} (none is closest: neither side gets the first-round edge).";
        }

        return Suggest(set, inner) is { } suggestion ? $"{head} (did you mean {suggestion}?); {give}" : $"{head}; {give}";
    }

    /// <summary>
    /// The nearest value of <paramref name="set"/> to <paramref name="text"/>, or null: the synonym table first, then an
    /// edition's year written inside other words ("2024 rules", "5.5e"), then the closest value by edit distance within a
    /// third of its length (at least 1, at most 3), when exactly one value is that close.
    /// </summary>
    public static string? Suggest(DslValueSet set, string text)
    {
        ArgumentNullException.ThrowIfNull(set);
        var key = Key(text);
        if (key.Length == 0)
        {
            return null;
        }

        if (Synonyms.TryGetValue(set.What, out var table) && table.TryGetValue(key, out var synonym))
        {
            return synonym;
        }

        if (set.What == DslValues.Editions.Set.What && Edition(key) is { } edition)
        {
            return edition;
        }

        return Nearest(set.Values, key);
    }

    /// <summary>The closest of <paramref name="values"/> to <paramref name="key"/> by edit distance, when only one is that close.</summary>
    public static string? Nearest(IEnumerable<string> values, string key)
    {
        var scored = values
            .Select(v => (Value: v, Key: Key(v)))
            .Select(v => (v.Value, Distance: EditDistance(key, v.Key, Cutoff(v.Key))))
            .Where(v => v.Distance <= Cutoff(Key(v.Value)))
            .OrderBy(v => v.Distance)
            .ToList();
        return scored.Count switch
        {
            0 => null,
            1 => scored[0].Value,
            _ => scored[0].Distance < scored[1].Distance ? scored[0].Value : null,
        };
    }

    // An edition named inside other words: a year, or the names models give the 2024 rules ("5.5e", "SRD 5.2", "One D&D").
    // "5e" alone names both and suggests neither.
    private static string? Edition(string key)
    {
        var has2014 = key.Contains("2014", StringComparison.Ordinal);
        var has2024 = key.Contains("2024", StringComparison.Ordinal);
        if (has2014 != has2024)
        {
            return has2014 ? DslValues.Editions.E2014 : DslValues.Editions.E2024;
        }

        if (has2014)
        {
            return null;
        }

        return key.Contains("5.5", StringComparison.Ordinal) || key.Contains("5.2", StringComparison.Ordinal) || key.Contains("oned&d", StringComparison.Ordinal) ||
               key.Contains("onednd", StringComparison.Ordinal)
            ? DslValues.Editions.E2024
            : key.Contains("5.1", StringComparison.Ordinal) ? DslValues.Editions.E2014 : null;
    }

    // A third of the value's length, at least 1 and at most 3: "figther" finds fighter, "enemy" does not find every
    // short word.
    private static int Cutoff(string key) => Math.Clamp(key.Length / 3, 1, 3);

    /// <summary>
    /// <paramref name="text"/> without one pair of quotes around it (<c>"\"party\""</c> → <c>party</c>; straight, single,
    /// back or curly quotes), or null when it has none: a model that quotes a value inside its JSON string still means the
    /// value.
    /// </summary>
    public static string? Unquote(string? text)
    {
        if (text is null)
        {
            return null;
        }

        var trimmed = text.Trim();
        if (trimmed.Length < 3)
        {
            return null;
        }

        var (first, last) = (trimmed[0], trimmed[^1]);
        var paired = (first, last) is ('"', '"') or ('\'', '\'') or ('`', '`') or ('“', '”') or ('‘', '’');
        return paired && trimmed[1..^1].Trim() is { Length: > 0 } inner && inner.IndexOfAny(['"', '\'', '`']) < 0 ? inner : null;
    }

    /// <summary>
    /// <paramref name="text"/> as <paramref name="set"/> would match it, unwrapped from extra quotes when that is what
    /// keeps it from matching, with the <c>Read as:</c> line that says so in <paramref name="notes"/>; anything else is
    /// returned as given (null stays null, a value that matches nothing even unwrapped is left for the refusal, which
    /// quotes what the model sent).
    /// </summary>
    /// <param name="field">The field as messages name it ("surprise", "party item 1 (Fighter) position").</param>
    public static string? Unwrapped(DslValueSet set, string field, string? text, ICollection<string> notes)
    {
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(notes);
        if (text is null || set.TryMatch(text, out _) || Unquote(text) is not { } inner || !set.TryMatch(inner, out var canonical))
        {
            return text;
        }

        notes.Add($"{ReadAsPrefix}{field} {Quoted(DslText.Echo(text.Trim()))} had extra quotes; read it as {canonical}.");
        return canonical;
    }

    /// <summary>
    /// A value sent in extra quotes, as a <c>Read as:</c> line quotes it: in single quotes, unless the quotes it was sent in
    /// already are single ones, so <c>'ogre'</c> is echoed once and not as <c>''ogre''</c> (review n2). Only the first
    /// character is checked: the caller passes a value <see cref="Unquote"/> took a matched pair off, and an echo cut short
    /// ends in an ellipsis rather than its closing quote.
    /// </summary>
    public static string Quoted(string echoed)
    {
        ArgumentNullException.ThrowIfNull(echoed);
        return echoed.StartsWith('\'') ? echoed : $"'{echoed}'";
    }

    /// <summary>
    /// A count written into a monster's name, "Ogre x3", "Ogre ×3", "3x Ogre" or "3 ogres": the plain name and the count,
    /// or null when the name carries none. The count is 1 to 99 here; the simulator's own range check (1 to 20) still
    /// applies to it.
    /// </summary>
    public static (string Name, int Count)? CountInName(string? monster)
    {
        if (string.IsNullOrWhiteSpace(monster))
        {
            return null;
        }

        var match = TrailingCountRegex().Match(monster.Trim());
        if (!match.Success)
        {
            match = LeadingCountRegex().Match(monster.Trim());
        }

        if (!match.Success || !int.TryParse(match.Groups["count"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count < 1)
        {
            return null;
        }

        var name = match.Groups["name"].Value.Trim();
        return name.Length == 0 || char.IsDigit(name[0]) ? null : (name, count);
    }

    /// <summary>
    /// The forms of a monster name to look up: the name itself first, then the singulars its last word (or a slug's last
    /// part, "vampire-mists") could have, most specific first: "harpies" → "harpy"; "wolves" → "wolf" (or "-fe", as
    /// "knives" → "knife"); "vampires" → "vampire"; "liches" → "lich"; "Pegasi" → "Pegasus". The caller takes the first
    /// that resolves, so a form that names nothing costs only a lookup. The SRD lookup reads "ogres" and "zombies" as
    /// given, but not a singular it finds only as a form ("Vampire, Vampire Form") or a slug, nor -es and -i plurals: "2
    /// liches", "2 vampires" and "2 vampire-mists" were refused (review F-S1). The endings are read in any case, and
    /// trailing punctuation is left off the singulars ("OGRES", "Ogres." → "Ogre"; "PEGASI" → "PEGASUS"): the lookup folds
    /// those to the singular too, so without a form here they ran as one creature with no line (review R5.1).
    /// </summary>
    public static IReadOnlyList<string> NameForms(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var trimmed = name.Trim();
        var forms = new List<string> { trimmed };
        var end = trimmed.Length;
        while (end > 0 && !char.IsLetterOrDigit(trimmed[end - 1]))
        {
            end--;
        }

        var core = trimmed[..end];
        var cut = core.LastIndexOfAny([' ', '-']);
        var (head, last) = (core[..(cut + 1)], core[(cut + 1)..]);
        var upper = last.Length > 0 && last.All(c => !char.IsLetter(c) || char.IsUpper(c));
        void Add(string stem, string ending)
        {
            var singular = head + stem + (upper ? ending.ToUpperInvariant() : ending);
            if (!forms.Contains(singular, StringComparer.OrdinalIgnoreCase))
            {
                forms.Add(singular);
            }
        }

        var irregular = last.Length > 4 && (last.EndsWith("ies", StringComparison.OrdinalIgnoreCase) || last.EndsWith("ves", StringComparison.OrdinalIgnoreCase));
        if (irregular && last.EndsWith("ies", StringComparison.OrdinalIgnoreCase))
        {
            Add(last[..^3], "y");
        }
        else if (irregular)
        {
            Add(last[..^3], "f");
            Add(last[..^3], "fe");
        }

        if (last.Length > 3 && last.EndsWith("s", StringComparison.OrdinalIgnoreCase) && !last.EndsWith("ss", StringComparison.OrdinalIgnoreCase))
        {
            Add(last[..^1], string.Empty);
        }

        // "-es" off "-ies" or "-ves" leaves no word ("harpi", "wolv").
        if (!irregular && last.Length > 4 && last.EndsWith("es", StringComparison.OrdinalIgnoreCase))
        {
            Add(last[..^2], string.Empty);
        }

        if (last.Length > 3 && last.EndsWith("i", StringComparison.OrdinalIgnoreCase))
        {
            Add(last[..^1], "us");
        }

        return forms;
    }

    /// <summary>
    /// The build entry a creature the SRD lacks can be simulated as, complete so it runs as given: one or two weapon
    /// attacks with a fixed to_hit, damage, hp and ac sized as a typical SRD monster of a Challenge Rating
    /// (<see cref="MonsterStatsEmpirical"/> for AC, HP and attack bonus; the DMG's damage per round,
    /// <see cref="ChallengeRatingTables.MonsterStats"/>). The CR is the entry's level when it gives one, else the CR whose
    /// typical HP is nearest the entry's hp, else 5. The entry's own hp and ac are kept.
    /// </summary>
    /// <param name="name">The creature's name as the model gave it.</param>
    /// <param name="edition">"2014" or "2024": whose SRD monsters size it.</param>
    /// <param name="count">How many: a count above 1 (at most <see cref="SimulationLimits.MaxCount"/>) goes on the entry.</param>
    /// <returns>The entry as JSON, and the CR it was sized for.</returns>
    public static (string Json, int ChallengeRating) NotFoundBuild(string name, string edition, int? level, int? hp, int? ac, int count = 1)
    {
        name = TemplateName(name);
        var (cr, t) = TemplateSize(edition, level, hp, ac);
        var json =
            $"{{\"name\": \"{Json(name)}\", " +
            (count is > 1 and <= SimulationLimits.MaxCount ? $"\"count\": {count.ToString(CultureInfo.InvariantCulture)}, " : string.Empty) +
            $"\"build\": {{\"name\": \"{Json(name)}\", \"level\": {t.Level.ToString(CultureInfo.InvariantCulture)}, " +
            $"\"attacks\": [{{\"name\": \"{TypicalAttack}\", \"count\": {t.Attacks.ToString(CultureInfo.InvariantCulture)}, \"to_hit\": {{\"total\": {t.ToHit.ToString(CultureInfo.InvariantCulture)}}}, " +
            $"\"damage\": \"{t.Damage}\", \"damage_type\": \"bludgeoning\", \"ability_to_damage\": false, \"properties\": [\"melee\"]}}]}}, " +
            $"\"hp\": {t.HitPoints.ToString(CultureInfo.InvariantCulture)}, \"ac\": {t.ArmorClass.ToString(CultureInfo.InvariantCulture)}}}";
        return (json, cr);
    }

    /// <summary>
    /// The same creature as a <c>custom_monsters</c> block that runs as given (Stage 3, 3.1), sized exactly as
    /// <see cref="NotFoundBuild"/> sizes it (same CR rule, same typical numbers): <c>{"name", "cr", "ac", "hp", "multiattack"
    /// (only when the typical creature attacks twice), "actions"}</c>.
    /// </summary>
    /// <returns>The block as JSON, and the CR it was sized for.</returns>
    public static (string Json, int ChallengeRating) NotFoundCustomBlock(string name, string edition, int? level, int? hp, int? ac)
    {
        name = TemplateName(name);
        var (cr, t) = TemplateSize(edition, level, hp, ac);
        var json =
            $"{{\"name\": \"{Json(name)}\", \"cr\": {cr.ToString(CultureInfo.InvariantCulture)}, " +
            $"\"ac\": {t.ArmorClass.ToString(CultureInfo.InvariantCulture)}, \"hp\": {t.HitPoints.ToString(CultureInfo.InvariantCulture)}, " +
            (t.Attacks > 1 ? $"\"multiattack\": [{{\"{TypicalAttack}\": {t.Attacks.ToString(CultureInfo.InvariantCulture)}}}], " : string.Empty) +
            $"\"actions\": [{{\"name\": \"{TypicalAttack}\", \"to_hit\": {t.ToHit.ToString(CultureInfo.InvariantCulture)}, " +
            $"\"damage\": \"{t.Damage}\", \"damage_type\": \"bludgeoning\"}}]}}";
        return (json, cr);
    }

    private static string TemplateName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        name = string.Concat(name.Trim().Where(c => !char.IsControl(c)));
        return name.Length == 0 ? "Creature" : name.Length > DslLimits.MaxBuildNameLength ? name[..DslLimits.MaxBuildNameLength].TrimEnd() : name;
    }

    // The CR is the entry's level when it gives one, else the CR whose typical HP is nearest the entry's hp, else 5.
    private static (int ChallengeRating, TypicalCreature Typical) TemplateSize(string edition, int? level, int? hp, int? ac)
    {
        var rows = MonsterStatsEmpirical.Rows(edition == DslValues.Editions.E2014 ? DslValues.Editions.E2014 : DslValues.Editions.E2024);
        int cr;
        if (level is { } l)
        {
            cr = Math.Clamp(l, 1, ChallengeRating.MaxWhole);
        }
        else if (hp is { } h)
        {
            cr = rows.Where(r => r.ChallengeRating.Whole is not null).MinBy(r => Math.Abs(r.HitPoints - h))!.ChallengeRating.Whole!.Value;
        }
        else
        {
            cr = 5;
        }

        return (cr, Typical(edition, ChallengeRating.All.First(c => c.Whole == cr), hp, ac));
    }

    /// <summary>The attack's name in a typical creature's build.</summary>
    public const string TypicalAttack = "Strike";

    /// <summary>
    /// A typical SRD monster of <paramref name="rating"/>, as <see cref="NotFoundBuild"/> sizes one: its attack bonus, AC and
    /// HP from <see cref="MonsterStatsEmpirical"/>, one or two attacks dealing the DMG's damage per round
    /// (<see cref="ChallengeRatingTables.MonsterStats"/>), its build level the CR (at least 1); <paramref name="hp"/> and
    /// <paramref name="ac"/>, when given, replace the typical ones.
    /// </summary>
    public static TypicalCreature Typical(string edition, ChallengeRating rating, int? hp, int? ac)
    {
        var typical = MonsterStatsEmpirical.MonsterStats(edition == DslValues.Editions.E2014 ? DslValues.Editions.E2014 : DslValues.Editions.E2024, rating);
        var dmg = ChallengeRatingTables.MonsterStats(rating);
        var perRound = (dmg.DamagePerRoundMin + dmg.DamagePerRoundMax) / 2.0;
        var attacks = perRound >= 12 ? 2 : 1;
        return new TypicalCreature(
            rating,
            Math.Clamp(rating.Whole ?? 1, 1, DslLimits.MaxLevel),
            (int)Math.Round(typical.AttackBonus),
            attacks,
            Damage(perRound / attacks),
            Math.Clamp(hp ?? (int)Math.Round(typical.HitPoints), 1, SimulationLimits.MaxHp),
            Math.Clamp(ac ?? (int)Math.Round(typical.ArmorClass), DslLimits.MinTargetAc, DslLimits.MaxTargetAc));
    }

    /// <summary>
    /// <paramref name="creature"/> as a build entry that runs as given (the JSON <see cref="NotFoundBuild"/> prints, as
    /// objects), with a resistance modifier per type in <paramref name="resist"/> ("all": every damage type).
    /// </summary>
    public static CombatantSpec TypicalEntry(string name, string edition, TypicalCreature creature, IReadOnlyList<string> resist)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(creature);
        ArgumentNullException.ThrowIfNull(resist);
        var types = resist.Contains(Rules.DamageAdjustmentEntry.AllTypes, StringComparer.Ordinal)
            ? DslValues.DamageTypes.Set.Values
            : resist.Where(DslValues.DamageTypes.Set.Contains).Distinct(StringComparer.Ordinal).ToList();
        return new CombatantSpec
        {
            Name = name,
            Build = new BuildSpec
            {
                Name = name,
                Edition = edition == DslValues.Editions.E2014 ? DslValues.Editions.E2014 : DslValues.Editions.E2024,
                Level = creature.Level,
                Attacks =
                [
                    new AttackSpec
                    {
                        Name = TypicalAttack,
                        Count = creature.Attacks,
                        ToHit = new ToHitSpec { Total = creature.ToHit },
                        Damage = creature.Damage,
                        DamageType = "bludgeoning",
                        AbilityToDamage = false,
                        Properties = [DslValues.Properties.Melee],
                    },
                ],
                Modifiers = types.Count == 0
                    ? null
                    : types.Select(type => new ModifierSpec { Kind = DslValues.Kinds.Resistance, Name = $"Resistance ({type})", Type = type }).ToList(),
            },
            Hp = creature.HitPoints,
            Ac = creature.ArmorClass,
        };
    }

    // Dice averaging about mean, as stat blocks write damage ("2d8+4"): about half of it from d8s, the rest flat; at least
    // 1d4.
    private static string Damage(double mean)
    {
        if (mean < 4)
        {
            return "1d4";
        }

        var dice = Math.Max(1, (int)Math.Round(mean / 2 / 4.5));
        var flat = (int)Math.Round(mean - (dice * 4.5));
        return flat > 0
            ? $"{dice.ToString(CultureInfo.InvariantCulture)}d8+{flat.ToString(CultureInfo.InvariantCulture)}"
            : $"{dice.ToString(CultureInfo.InvariantCulture)}d8";
    }

    // A name inside a JSON string: quotes and backslashes escaped, control characters dropped.
    private static string Json(string text) =>
        string.Concat(text.Trim().Where(c => !char.IsControl(c)).Select(c => c is '"' or '\\' ? $"\\{c}" : c.ToString()));

    /// <summary>The comparison key: lower case with spaces, hyphens and underscores removed, as <see cref="DslValueSet"/> matches.</summary>
    public static string Key(string text) =>
        string.Concat(text.Trim().ToLowerInvariant().Where(c => c is not (' ' or '-' or '_')));

    /// <summary>
    /// The Levenshtein distance between <paramref name="a"/> and <paramref name="b"/>, or <paramref name="max"/> + 1 as soon
    /// as it is known to exceed <paramref name="max"/>.
    /// </summary>
    internal static int EditDistance(string a, string b, int max)
    {
        if (Math.Abs(a.Length - b.Length) > max)
        {
            return max + 1;
        }

        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
        {
            previous[j] = j;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            var best = current[0];
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
                best = Math.Min(best, current[j]);
            }

            if (best > max)
            {
                return max + 1;
            }

            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }

    private static IReadOnlyDictionary<string, string> Table(params (string Word, string Value)[] pairs) =>
        pairs.ToDictionary(p => Key(p.Word), p => p.Value, StringComparer.Ordinal);

    // "Ogre x3", "Ogre ×3", "Ogre (x3)", "Ogre*3": an x only after a space or an opening parenthesis, so a name that ends in
    // x is never cut.
    [GeneratedRegex(@"^(?<name>.+?)(?:\s+\(?\s*x|\s*\(\s*x|\s*[×*])\s*(?<count>\d{1,2})\s*\)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TrailingCountRegex();

    // "3 ogres", "3x Ogre", "3 × Ogre".
    [GeneratedRegex(@"^(?<count>\d{1,2})\s*(?:[x×*]\s*|\s)(?<name>.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LeadingCountRegex();
}

/// <summary>
/// A typical SRD monster of a Challenge Rating as a build (<see cref="SimulationInput.Typical"/>): its CR, build level, one
/// attack bonus, how many attacks a turn and the damage of each, and its HP and AC (its own when it has them).
/// </summary>
public sealed record TypicalCreature(ChallengeRating Rating, int Level, int ToHit, int Attacks, string Damage, int HitPoints, int ArmorClass);
