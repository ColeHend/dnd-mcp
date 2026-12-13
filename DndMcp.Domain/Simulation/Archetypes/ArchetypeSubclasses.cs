namespace DndMcp.Domain.Simulation.Archetypes;

/// <summary>
/// The subclasses a model gives where an archetype goes ("battle master", "fighter (eldritch knight)", "bladesinger"),
/// each with its class, so the refusal can name the base class (Stage 1 decision D3: keep refusing). Mapping silently
/// would hand the model a Moon druid without Wild Shape and a result that says nothing of it; the refusal says what the
/// plain archetype leaves out and how to model the subclass instead.
///
/// <para>
/// <b>Coverage:</b> every subclass of the 2014 and 2024 Player's Handbooks, the SRD's own among them, plus a few others
/// models often name. Several names mean different subclasses in different classes ("storm"), so only names that belong
/// to one class are here; the longest name found in the text wins ("war magic" before "war").
/// </para>
/// </summary>
internal static class ArchetypeSubclasses
{
    // Each subclass: its class and the words it is named by (the first is the name shown), lower case.
    private static readonly (string Class, string Name, string[] Words)[] Table =
    [
        Sub("barbarian", "Path of the Berserker", "berserker"),
        Sub("barbarian", "Path of the Totem Warrior", "totem warrior", "totem"),
        Sub("barbarian", "Path of the Wild Heart", "wild heart"),
        Sub("barbarian", "Path of the World Tree", "world tree"),
        Sub("barbarian", "Path of the Zealot", "zealot"),
        Sub("barbarian", "Path of the Ancestral Guardian", "ancestral guardian"),
        Sub("bard", "College of Lore", "lore"),
        Sub("bard", "College of Valor", "valor", "valour"),
        Sub("bard", "College of Dance", "dance"),
        Sub("bard", "College of Glamour", "glamour", "glamor"),
        Sub("bard", "College of Swords", "swords"),
        Sub("bard", "College of Eloquence", "eloquence"),
        Sub("cleric", "Knowledge Domain", "knowledge"),
        Sub("cleric", "Life Domain", "life"),
        Sub("cleric", "Light Domain", "light"),
        Sub("cleric", "Nature Domain", "nature"),
        Sub("cleric", "Tempest Domain", "tempest"),
        Sub("cleric", "Trickery Domain", "trickery"),
        Sub("cleric", "War Domain", "war domain", "war"),
        Sub("cleric", "Twilight Domain", "twilight"),
        Sub("cleric", "Forge Domain", "forge"),
        Sub("druid", "Circle of the Land", "circle of the land", "land"),
        Sub("druid", "Circle of the Moon", "moon"),
        Sub("druid", "Circle of the Sea", "circle of the sea", "sea"),
        Sub("druid", "Circle of the Stars", "stars"),
        Sub("druid", "Circle of Spores", "spores"),
        Sub("fighter", "Champion", "champion"),
        Sub("fighter", "Battle Master", "battle master", "battlemaster"),
        Sub("fighter", "Eldritch Knight", "eldritch knight"),
        Sub("fighter", "Psi Warrior", "psi warrior"),
        Sub("fighter", "Echo Knight", "echo knight"),
        Sub("fighter", "Rune Knight", "rune knight"),
        Sub("fighter", "Samurai", "samurai"),
        Sub("monk", "Way of the Open Hand", "open hand"),
        Sub("monk", "Way of Shadow", "way of shadow", "shadow"),
        Sub("monk", "Way of the Four Elements", "four elements", "elements"),
        Sub("monk", "Warrior of Mercy", "mercy"),
        Sub("monk", "Way of the Kensei", "kensei"),
        Sub("monk", "Way of the Drunken Master", "drunken master"),
        Sub("paladin", "Oath of Devotion", "devotion"),
        Sub("paladin", "Oath of the Ancients", "ancients"),
        Sub("paladin", "Oath of Vengeance", "vengeance"),
        Sub("paladin", "Oath of Glory", "glory"),
        Sub("paladin", "Oath of Conquest", "conquest"),
        Sub("paladin", "Oath of Redemption", "redemption"),
        Sub("paladin", "Oathbreaker", "oathbreaker"),
        Sub("ranger", "Hunter", "hunter"),
        Sub("ranger", "Beast Master", "beast master", "beastmaster"),
        Sub("ranger", "Fey Wanderer", "fey wanderer"),
        Sub("ranger", "Gloom Stalker", "gloom stalker", "gloomstalker"),
        Sub("ranger", "Horizon Walker", "horizon walker"),
        Sub("ranger", "Monster Slayer", "monster slayer"),
        Sub("rogue", "Thief", "thief"),
        Sub("rogue", "Assassin", "assassin"),
        Sub("rogue", "Arcane Trickster", "arcane trickster"),
        Sub("rogue", "Soulknife", "soulknife", "soul knife"),
        Sub("rogue", "Swashbuckler", "swashbuckler"),
        Sub("rogue", "Inquisitive", "inquisitive"),
        Sub("rogue", "Mastermind", "mastermind"),
        Sub("sorcerer", "Draconic Bloodline", "draconic"),
        Sub("sorcerer", "Wild Magic", "wild magic"),
        Sub("sorcerer", "Aberrant Sorcery", "aberrant mind", "aberrant"),
        Sub("sorcerer", "Clockwork Sorcery", "clockwork soul", "clockwork"),
        Sub("sorcerer", "Divine Soul", "divine soul"),
        Sub("sorcerer", "Shadow Magic", "shadow magic"),
        Sub("warlock", "Archfey Patron", "archfey"),
        Sub("warlock", "Fiend Patron", "fiend"),
        Sub("warlock", "Great Old One Patron", "great old one"),
        Sub("warlock", "Celestial Patron", "celestial"),
        Sub("warlock", "Hexblade", "hexblade"),
        Sub("warlock", "Genie Patron", "genie"),
        Sub("wizard", "School of Abjuration", "abjuration", "abjurer"),
        Sub("wizard", "School of Conjuration", "conjuration", "conjurer"),
        Sub("wizard", "School of Divination", "divination", "diviner"),
        Sub("wizard", "School of Enchantment", "enchantment", "enchanter"),
        Sub("wizard", "School of Evocation", "evocation", "evoker"),
        Sub("wizard", "School of Illusion", "illusion", "illusionist"),
        Sub("wizard", "School of Necromancy", "necromancy", "necromancer"),
        Sub("wizard", "School of Transmutation", "transmutation", "transmuter"),
        Sub("wizard", "Bladesinging", "bladesinger", "bladesinging", "blade singer"),
        Sub("wizard", "War Magic", "war magic"),
    ];

    // Every subclass name with its entry, longest first: "war magic" is found before "war", "way of shadow" before "shadow".
    private static readonly (string[] Words, int Entry)[] Names = Table
        .SelectMany((s, i) => s.Words.Select(w => (Words: w.Split(' '), Entry: i)))
        .OrderByDescending(n => n.Words.Length)
        .ThenByDescending(n => n.Words.Sum(w => w.Length))
        .ToArray();

    /// <summary>The class and subclass named in <paramref name="text"/> ("Fighter (Battle Master)" → fighter, Battle Master), or null.</summary>
    public static (string Class, string Subclass)? Find(string? text)
    {
        var words = Words(text);
        if (words.Count == 0)
        {
            return null;
        }

        foreach (var (name, entry) in Names)
        {
            if (Contains(words, name))
            {
                return (Table[entry].Class, Table[entry].Name);
            }
        }

        return null;
    }

    /// <summary>The one archetype named as a word in <paramref name="text"/> ("human fighter" → fighter), or null.</summary>
    public static string? ClassIn(string? text)
    {
        var words = Words(text);
        var classes = ArchetypeCatalog.Names.Where(n => words.Contains(n, StringComparer.Ordinal) || words.Contains(n + "s", StringComparer.Ordinal)).ToList();
        return classes.Count == 1 ? classes[0] : null;
    }

    private static List<string> Words(string? text) =>
        string.IsNullOrWhiteSpace(text)
            ? []
            : new string(text.ToLowerInvariant().Select(c => char.IsLetter(c) ? c : ' ').ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();

    private static bool Contains(List<string> words, string[] name)
    {
        for (var i = 0; i + name.Length <= words.Count; i++)
        {
            if (name.Select((w, j) => words[i + j] == w).All(same => same))
            {
                return true;
            }
        }

        return false;
    }

    private static (string, string, string[]) Sub(string archetype, string name, params string[] words) => (archetype, name, words);
}
