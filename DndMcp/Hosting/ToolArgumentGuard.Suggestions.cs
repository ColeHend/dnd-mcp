using DndMcp.Repository.Srd.Index;

namespace DndMcp.Hosting;

/// <summary>
/// "Did you mean" for an unknown argument or field: the valid name the model most likely meant, or none.
///
/// <para>
/// <b>Why suggest, not accept</b> (simulator plan D2b). An unknown name is still refused: System.Text.Json would drop it
/// silently (<c>{"monster": "Ogre", "quantity": 3}</c> would fight one ogre), and an alias quietly accepted is one more
/// spelling every reader of a call has to know. A refusal that names the field to use makes the retry certain, which
/// the bare list of every field did not: it never says which field <c>class</c> (B·A1), <c>quantity</c> (A4) or
/// <c>players</c> (A10) should have been.
/// </para>
/// <para>
/// <b>How a name is chosen</b>, first rule that finds one, and only among the names valid at that place:
/// the same name once case, underscores and a plural are set aside (<c>Enemy</c> → <c>enemies</c>, <c>knownas</c> →
/// <c>known_as</c>); then a short table of words models use for a field (<see cref="Synonyms"/>: <c>class</c> →
/// <c>archetype</c>, <c>quantity</c> → <c>count</c>, <c>players</c> → <c>party</c>), each with the fields it may mean in
/// order, so the same word finds <c>count</c> in a simulator entry and <c>qty</c> in an inventory item; then
/// <see cref="SrdNames.EditDistance"/> within a cut-off that grows with the name (<c>cuont</c> → <c>count</c>,
/// <c>perspecitve</c> → <c>perspective</c>; a compound name only when each word is within one edit, so
/// <c>damage_dice</c> never finds <c>damage_type</c>); then a prefix only one field has (<c>expr</c> → <c>expression</c>,
/// <c>body</c> → <c>body_md</c>, <c>batch</c> → <c>batch_id</c>, but not <c>party_size</c> → <c>party</c> or
/// <c>damage</c> → <c>damage_type</c>); last, the same rules for the name without a count's prefix
/// (<c>num_simulations</c> → <c>iterations</c>). Two names equally close are both offered; more are none. A name under
/// three characters gets only the table (<c>cr</c> is two edits from <c>ac</c>, and suggesting armour class for a
/// challenge rating would send the model the wrong way); with no suggestion the message lists every field as before, once
/// for all the names in one object that have none. A name already given in the same object is never offered: the refusal
/// says to drop the extra key instead (<see cref="Hint"/>).
/// </para>
/// <para>
/// <b>A suggestion must not mean something else.</b> The review of Stage 1 found near-spellings with another meaning:
/// <c>damage</c> → <c>damage_type</c> (the number goes in <c>amount</c>), <c>fact</c> → <c>fact_type</c> (the text goes in
/// <c>statement</c>), <c>participants</c> → <c>parts</c> (damage parts), and a sheet resource's <c>uses</c> → <c>used</c>,
/// which, followed, recorded the uses as spent. Each now has a table row, which comes before the spelling rules, and the
/// rules no longer reach them: a prefix followed by a separator in the field is a compound with its own meaning (only the
/// suffixes in <see cref="SameThingSuffixes"/> keep it), and a field's name under five letters no longer starts a longer
/// sent name.
/// </para>
/// </summary>
internal static partial class ToolArgumentGuard
{
    /// <summary>
    /// Words models send for a field, each with the fields it may mean in the order to try them, keyed by normalized form
    /// (<see cref="Normalize"/>: a plural has a row of its own, since "monsters" names a list and "monster" a creature's
    /// field). Only names valid where the word was sent are offered, so <c>type</c> suggests <c>archetype</c> or
    /// <c>monster</c> in a simulator entry and nothing where <c>type</c> is itself a field (it is never unknown there).
    /// </summary>
    private static readonly Dictionary<string, string[]> Synonyms = new (string Word, string[] Meanings)[]
        {
            // Simulator entries and sides (B·A1–A11, A17), and the encounter and combat lists, whose monster field has
            // other names (encounter_difficulty's name, combat's srd).
            // "type" names a class in a party entry and a monster in an enemies entry, which share one shape, so both are
            // offered ('a|b': every valid one of them).
            ("class", ["archetype"]),
            // A build attack's or a campaign op's own words come after (pins.6: an attack's "type" is its damage_type; an op's
            // is its kind; rules_search takes kinds). In an enemies entry the monster is offered first (Stage 1 review F-H5).
            ("type", ["archetype|monster", "damage_type", "kind", "kinds"]),
            ("category", ["kind", "kinds"]),
            ("entity_type", ["kind"]),
            // A singular may name one creature's field (combat's srd or name); a plural names a list, never a field like
            // combat's top-level name, which is the fight's (the Stage 1 check's V1 and V2: combat "monsters" must find
            // combatants).
            ("monster", ["srd", "name"]),
            ("monsters", ["enemies", "monsters", "combatants"]),
            ("creature", ["monster", "srd", "name"]),
            ("creatures", ["enemies", "monsters", "combatants"]),
            ("monster_name", ["monster", "srd", "name"]),
            ("name_of_monster", ["monster", "srd", "name"]),
            ("participants", ["combatants"]),
            ("quantity", ["count", "qty"]),
            ("qty", ["count"]),
            ("number", ["count", "qty"]),
            ("num", ["count", "qty"]),
            ("amount", ["count", "qty"]),
            ("count", ["qty", "times"]),
            // Hit points. On a simulator entry hp is the maximum and current_hp what is left; on a sheet hp is what is left
            // and max_hp the maximum (pins.5), so each word lists both and only the one valid there is offered.
            ("hit_points", ["hp", "max_hp"]),
            ("health", ["hp", "max_hp"]),
            ("hp", ["max_hp"]),
            ("max_hp", ["hp"]),
            ("max_hit_points", ["max_hp", "hp"]),
            ("maximum_hp", ["max_hp", "hp"]),
            ("hp_max", ["max_hp", "hp"]),
            ("current_hp", ["hp"]),
            ("hp_current", ["current_hp", "hp"]),
            ("current_hit_points", ["current_hp", "hp"]),
            ("current_health", ["current_hp", "hp"]),
            ("hp_left", ["current_hp", "hp"]),
            ("remaining_hp", ["current_hp", "hp"]),
            ("temporary_hp", ["temp_hp"]),
            ("temp_hit_points", ["temp_hp"]),
            ("temporary_hit_points", ["temp_hp"]),
            ("armor_class", ["ac"]),
            ("armour_class", ["ac"]),
            ("armor", ["ac"]),
            ("armour", ["ac"]),
            // Saves: a simulator entry and a target say saves, a sheet save_bonus; a save effect names its ability (ux.10).
            ("save_bonus", ["saves"]),
            ("saves", ["save_bonus"]),
            ("saving_throws", ["saves", "save_bonus"]),
            ("save", ["ability", "save_bonus"]),
            ("spell_dc", ["spell_save_dc", "dc"]),
            ("save_dc", ["spell_save_dc", "dc"]),
            ("dc", ["spell_save_dc"]),
            ("challenge_rating", ["cr"]),
            ("lvl", ["level"]),
            // The server's own words differ between tools (host.3): balance_simulate's initiative_bonus is combat's
            // init_bonus; balance_dpr's immunities and vulnerabilities are combat's immune and vulnerable, a sheet's defenses.
            ("initiative", ["init_bonus", "initiative_bonus"]),
            ("init", ["init_bonus", "initiative_bonus"]),
            ("initiative_bonus", ["init_bonus"]),
            ("init_bonus", ["initiative_bonus"]),
            ("resistances", ["resist", "defenses"]),
            ("resistance", ["resist", "defenses"]),
            ("resist", ["resistances", "defenses"]),
            ("immunities", ["immune", "defenses"]),
            ("immunity", ["immune", "defenses"]),
            ("immune", ["immunities", "defenses"]),
            ("vulnerabilities", ["vulnerable", "defenses"]),
            ("vulnerability", ["vulnerable", "defenses"]),
            ("vulnerable", ["vulnerabilities", "defenses"]),
            // Limited uses: a simulator entry's uses_left, combat's uses, a sheet resource's max (never its used, which is
            // the opposite: host.2 recorded the uses as spent), a sheet's slots.
            ("uses", ["uses_left", "max"]),
            ("uses_left", ["uses"]),
            ("remaining_uses", ["uses_left", "uses"]),
            ("limited_uses", ["uses_left", "uses"]),
            ("resources", ["uses_left", "uses"]),
            ("spell_slots", ["slots", "uses_left"]),
            ("slots_left", ["uses_left", "slots"]),
            // Damage: the number is amount, rolled damage dice (combat, a part, a modifier), an attack's own is damage
            // (host.1: 'damage' found damage_type, the wrong field).
            ("damage", ["amount|dice"]),
            ("dmg", ["amount|dice", "damage"]),
            ("damage_dice", ["damage", "dice"]),
            ("heal", ["healing", "amount"]),
            ("attack_bonus", ["to_hit"]),
            ("hit_bonus", ["to_hit"]),
            ("hit", ["to_hit"]),
            ("bonus", ["to_hit"]),
            ("modifier", ["total"]),
            ("value", ["total"]),
            ("stats", ["abilities"]),
            ("ability_scores", ["abilities"]),
            ("str", ["abilities"]),
            ("dex", ["abilities"]),
            ("con", ["abilities"]),
            ("int", ["abilities"]),
            ("wis", ["abilities"]),
            ("cha", ["abilities"]),
            ("race", ["species"]),
            ("perception", ["passive_perception"]),
            ("spell_level", ["slot_level", "level"]),
            ("spell_slot", ["slot_level"]),
            ("slot", ["slot_level"]),
            ("conditions", ["add"]),
            ("condition", ["add"]),
            ("team", ["side"]),
            ("faction", ["side"]),
            ("row", ["position"]),
            ("players", ["party"]),
            ("player", ["character", "party"]),
            ("pcs", ["party"]),
            ("pc", ["character"]),
            ("characters", ["party"]),
            ("heroes", ["party"]),
            ("allies", ["party"]),
            ("party_members", ["party"]),
            ("members", ["party"]),
            ("party_list", ["party"]),
            ("party_levels", ["party"]),
            ("levels", ["party"]),
            // A row of its own, empty, so "level" never takes "levels"' meaning by its folded form: one level is an entry's
            // field, and "level" sent beside balance_simulate's party means the model left an entry's field outside it.
            ("level", []),
            ("enemy", ["monsters", "combatants"]),
            ("enemies", ["monsters", "combatants"]),
            ("foes", ["enemies", "monsters", "combatants"]),
            ("opponents", ["enemies", "monsters", "combatants"]),
            ("enemy_hit_points", ["enemy_hp"]),
            ("encounter_name", ["encounter"]),
            ("runs", ["iterations"]),
            ("simulations", ["iterations"]),
            ("trials", ["iterations"]),
            ("fights", ["iterations"]),
            // round_cap no longer starts with a prefix match (cap is a word of its own), so the plain words have rows.
            ("rounds", ["round_cap"]),
            ("round", ["round_cap"]),
            ("max_rounds", ["round_cap"]),
            ("round_limit", ["round_cap"]),
            ("rules", ["rulings"]),
            ("reference", ["ref"]),
            ("slug", ["ref"]),
            ("id", ["ref"]),
            ("parent_ref", ["parent"]),
            // The campaign tool's word for an edition (the Stage 1 check's V24), and the other way round (a sheet, campaign).
            ("ruleset", ["edition"]),
            ("edition", ["ruleset"]),
            ("damage_type", ["type"]),
            // Names: whose (campaign_character, an attendance entry, a knower), which item, class or alias.
            ("name", ["character", "who", "item", "class", "alias"]),
            ("character", ["who"]),
            ("title", ["name"]),
            // A campaign op's words.
            ("operation", ["op"]),
            ("action", ["op"]),
            ("operations", ["ops"]),
            ("changes", ["ops"]),
            ("fact", ["statement"]),
            ("description", ["summary", "summary_md", "body_md"]),
            ("content", ["body_md"]),
            ("relation", ["rel"]),
            ("relationship", ["rel"]),
            ("size", ["segments"]),
            ("preview", ["dry_run"]),
            ("summary", ["recap_md", "summary_md"]),
            // dice_roll, the searches and rules_get.
            ("formula", ["expression"]),
            ("notation", ["expression"]),
            ("roll", ["expression"]),
            ("dice", ["expression", "damage"]),
            ("reason", ["label"]),
            ("q", ["query"]),
            ("search", ["query"]),
            ("term", ["query"]),
            ("text", ["query"]),
            ("keywords", ["query"]),
            // Coins: campaign_character's coins and combat's currency take the abbreviations.
            ("gold", ["gp"]),
            ("silver", ["sp"]),
            ("copper", ["cp"]),
            ("platinum", ["pp"]),
            ("electrum", ["ep"]),
        }
        .ToDictionary(s => Normalize(s.Word), s => s.Meanings, StringComparer.Ordinal);

    /// <summary>
    /// <see cref="Synonyms"/> by folded form, for a word the table has only in another number ("player" finds players'
    /// meanings, "foe" finds foes'). A word the table has as sent uses its own row alone, so a plural never takes a
    /// singular's meanings.
    /// </summary>
    private static readonly Dictionary<string, string[]> FoldedSynonyms = Synonyms
        .GroupBy(s => Fold(s.Key), StringComparer.Ordinal)
        .ToDictionary(g => g.Key, g => g.SelectMany(s => s.Value).Distinct(StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);

    /// <summary>
    /// What follows an unknown name in a refusal: <c>(did you mean 'count'?)</c>; or, when the name it most likely meant is
    /// already in the same object, <c>('monster' is already given: remove 'type')</c>; or null when no rule finds one.
    /// </summary>
    /// <remarks>
    /// A field already given is never suggested (Stage 1 review F-H5): following "did you mean 'archetype' or 'monster'?"
    /// for <c>{"monster": "ogre", "type": "giant"}</c> sent a second field that cannot go with the first, or the same key
    /// twice. The name already given says what the extra one was, so the refusal says to drop it. In an enemies entry
    /// (<paramref name="monsterFirst"/>) <c>monster</c> leads a pair, since an enemy is far more often a monster than an
    /// archetype and a small model takes the first name offered.
    /// </remarks>
    internal static string? Hint(string sent, IReadOnlyCollection<string> valid, IReadOnlyCollection<string>? present = null, bool monsterFirst = false)
    {
        if (SuggestNames(sent, valid, monsterFirst) is not { } names)
        {
            return null;
        }

        var given = present is null ? [] : names.Where(present.Contains).ToList();
        return given.Count > 0
            ? $"({Quote(given)} {(given.Count == 1 ? "is" : "are")} already given: remove '{Truncate(sent)}')"
            : $"(did you mean {Quote(names)}?)";
    }

    /// <summary>
    /// The valid name or names <paramref name="sent"/> most likely meant (one, or two equally likely), or null when no rule
    /// finds one.
    /// </summary>
    private static List<string>? SuggestNames(string sent, IReadOnlyCollection<string> valid, bool monsterFirst)
    {
        var folded = Fold(sent);
        if (folded.Length == 0 || valid.Count == 0)
        {
            return null;
        }

        // The same name but for case, underscores or a plural comes first: "monsters" inside an entry means its monster
        // field, though at the top level the table reads it as enemies.
        var keys = valid.Select(v => (Name: v, Key: Fold(v))).ToList();
        var same = keys.Where(k => k.Key == folded).Select(k => k.Name).ToList();
        if (same.Count > 0)
        {
            return same.Count <= 2 ? same : null;
        }

        var meanings = Synonyms.GetValueOrDefault(Normalize(sent)) ?? FoldedSynonyms.GetValueOrDefault(folded) ?? [];
        foreach (var meaning in meanings)
        {
            var offered = meaning.Split('|').Where(valid.Contains).ToList();
            if (offered.Count > 0)
            {
                return monsterFirst ? [.. offered.OrderBy(n => n == "monster" ? 0 : 1)] : offered;
            }
        }

        if (folded.Length < 3)
        {
            return null;
        }

        return Near(sent, folded, keys) ?? Prefixed(sent, folded, keys) ?? WithoutCountPrefix(sent, valid, monsterFirst);
    }

    // Within an edit-distance cut-off that grows with the name: the closest, or the two closest when they tie. Two compound
    // names of as many words are near only word by word (each within one edit): damage_dice is three edits from damage_type,
    // within the cut-off for its length, but a different thing (host.2).
    private static List<string>? Near(string sent, string folded, List<(string Name, string Key)> keys)
    {
        var cutoff = folded.Length <= 5 ? 1 : folded.Length <= 9 ? 2 : 3;
        var sentWords = Words(sent);
        var near = keys
            .Select(k => (k.Name, Distance: SrdNames.EditDistance(folded, k.Key, cutoff)))
            .Where(k => k.Distance <= cutoff && WordByWord(sentWords, Words(k.Name)))
            .ToList();
        if (near.Count > 0)
        {
            var best = near.Min(k => k.Distance);
            var closest = near.Where(k => k.Distance == best).Select(k => k.Name).ToList();
            return closest.Count <= 2 ? closest : null;
        }

        return null;
    }

    // Whether two names' words are each within one edit, when both are compounds of as many words; true otherwise.
    private static bool WordByWord(string[] sent, string[] field) =>
        sent.Length < 2 || sent.Length != field.Length ||
        sent.Zip(field).All(w => SrdNames.EditDistance(w.First, w.Second, 1) <= 1);

    private static string[] Words(string name) =>
        name.ToLowerInvariant().Split(['_', '-', ' '], StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// What a field may add after a separator to the name sent and still mean the same thing: the text's format
    /// (<c>body</c> → <c>body_md</c>), a handle (<c>batch</c> → <c>batch_id</c>), a relation's side (<c>known</c> →
    /// <c>known_by</c>). Any other word makes a different field (<c>damage_type</c>, <c>fact_type</c>, <c>slot_level</c>,
    /// <c>round_cap</c>), offered only by a table row.
    /// </summary>
    private static readonly HashSet<string> SameThingSuffixes = new(StringComparer.Ordinal) { "md", "id", "by", "as" };

    // The sent name starts a field's name (expr → expression), or a field's name of five or more letters starts the sent one
    // (iterationcount → iterations): only when exactly one field fits, since "save" alone starts two. A field's name followed
    // by a separator in the sent one is a different thing compounded from it (party_size is a number, not the party: the
    // Stage 1 check's V22), and so is a field that adds a word of its own after the sent name (damage_type is not the damage:
    // host.1); a four-letter field's name starts too many words (participants and partial are not parts).
    private static List<string>? Prefixed(string sent, string folded, List<(string Name, string Key)> keys)
    {
        var starts = keys
            .Where(k => k.Key.StartsWith(folded, StringComparison.Ordinal) &&
                        !(SeparatorAfter(k.Name, folded.Length) && !SameThingSuffixes.Contains(Normalize(k.Name)[folded.Length..])))
            .Select(k => k.Name)
            .ToList();
        if (starts.Count == 1)
        {
            return starts;
        }

        var started = keys
            .Where(k => k.Key.Length >= 5 && folded.StartsWith(k.Key, StringComparison.Ordinal) && !SeparatorAfter(sent, k.Key.Length))
            .Select(k => k.Name)
            .ToList();
        return started.Count == 1 ? started : null;
    }

    // Whether a separator follows the first <paramref name="letters"/> letters of <paramref name="sent"/> (separators not
    // counted).
    private static bool SeparatorAfter(string sent, int letters)
    {
        var seen = 0;
        for (var i = 0; i < sent.Length; i++)
        {
            if (sent[i] is '_' or '-' or ' ')
            {
                if (seen == letters)
                {
                    return true;
                }

                continue;
            }

            if (seen == letters)
            {
                return false;
            }

            seen++;
        }

        return false;
    }

    // "num_simulations" or "number_of_runs" means the field the rest names (iterations): models put a count's prefix on a
    // field's word (B·A19).
    private static List<string>? WithoutCountPrefix(string sent, IReadOnlyCollection<string> valid, bool monsterFirst)
    {
        foreach (var prefix in (string[])["num_", "number_of_", "num-", "number-of-"])
        {
            if (sent.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && sent.Length > prefix.Length)
            {
                return SuggestNames(sent[prefix.Length..], valid, monsterFirst);
            }
        }

        return null;
    }

    // Lower case, without underscores, hyphens and spaces: the form the synonym table is keyed by.
    private static string Normalize(string name) =>
        new(name.Where(c => c is not ('_' or '-' or ' ')).Select(char.ToLowerInvariant).ToArray());

    /// <summary>
    /// The form names are compared in: lower case, without underscores, hyphens and spaces, and singular by the two
    /// plurals field names use ("enemies" → "enemy", "clues" → "clue"), so a name differing only in those is the same name.
    /// </summary>
    private static string Fold(string name)
    {
        var letters = Normalize(name);
        if (letters.Length > 4 && letters.EndsWith("ies", StringComparison.Ordinal))
        {
            return letters[..^3] + "y";
        }

        return letters.Length > 3 && letters.EndsWith('s') && !letters.EndsWith("ss", StringComparison.Ordinal) ? letters[..^1] : letters;
    }

    private static string Quote(IEnumerable<string> names) => string.Join(" or ", names.Select(n => $"'{n}'"));
}
