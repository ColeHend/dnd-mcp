using System.Text.RegularExpressions;
using Xunit;

namespace DndMcp.IntegrationTests;

/// <summary>
/// The host's half of contract Stage 1, 1.5, 1.6 and 1.8, with lane B's probes as written (B·ids): what <c>balance_simulate</c>
/// reads differently from what it was sent says so in one <c>Read as: </c> line, first in the notes and never cut; what
/// it cannot read is refused with the fix a model can copy.
/// </summary>
public sealed partial class SimulateToolTests
{
    private const string TwoFighters = """[{"archetype": "fighter", "level": 5, "count": 2}]""";

    /// <summary>The result's notes section, from its heading to the seed line.</summary>
    private static string NotesOf(string text)
    {
        var start = text.IndexOf("### Notes\n\n", StringComparison.Ordinal);
        Assert.True(start >= 0, text);
        var end = text.IndexOf("\n\nSeed ", start, StringComparison.Ordinal);
        return text[start..end];
    }

    [Theory]
    // B·G1, G2: a count written into the name, read as the count when the plain name is a monster and count is absent or equal.
    [InlineData("Ogre x3", null, "monster \"Ogre x3\" → monster \"Ogre\", count 3.")]
    [InlineData("3 ogres", null, "monster \"3 ogres\" → monster \"Ogre\", count 3.")]
    [InlineData("Ogre x3", 3, "monster \"Ogre x3\" → monster \"Ogre\", count 3.")]
    public async Task CallTool_CountInAMonstersName_IsReadAsItsCount(string monster, int? count, string line)
    {
        var countField = count is null ? string.Empty : $", \"count\": {count}";
        var text = await Simulate($$"""{"party": {{TwoFighters}}, "enemies": [{"monster": "{{monster}}"{{countField}}}], "iterations": 30, "seed": 1}""");

        Assert.StartsWith("# Fight simulation: Fighter ×2 vs Ogre ×3\n", text, StringComparison.Ordinal);
        Assert.StartsWith("### Notes\n\n- Read as: enemies item 1 " + line, NotesOf(text), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CallTool_CountInAMonstersNameAndADifferentCount_IsRefusedNamingBoth()
    {
        // Either count could be the one meant, so neither is guessed.
        var text = await Error($$"""{"party": {{TwoFighters}}, "enemies": [{"monster": "Ogre x3", "count": 2}], "iterations": 30, "seed": 1}""");

        Assert.Equal(
            Prefix + "Invalid simulation: enemies item 1 (Ogre x3): monster \"Ogre x3\" carries a count of 3, but count is 2; give the name alone and the " +
            "count you mean, e.g. {\"monster\": \"Ogre\", \"count\": 3}.",
            text);
    }

    [Fact]
    public async Task CallTool_CountInANameThatIsNoMonster_GetsTheLookupsOwnRefusal()
    {
        var text = await Error($$"""{"party": {{TwoFighters}}, "enemies": [{"monster": "Glorp x3"}], "iterations": 30, "seed": 1}""");

        Assert.StartsWith(Prefix + "enemies item 1 (Glorp x3): no monster in the 2014 or 2024 SRD is named \"Glorp x3\".", text, StringComparison.Ordinal);

        // Check S-C2: the count stays out of the creature's name. The refusal says how to give a count, and its template is
        // three Glorps, not one invented "Glorp x3". Review F-S1: with no close SRD name there is no example monster call
        // (one built on "Glorp" would only be refused again).
        Assert.Contains(
            "The name carries a count: for 3 of an SRD monster, give its name or ref alone with \"count\": 3. ",
            text, StringComparison.Ordinal);
        Assert.DoesNotContain("{\"monster\": \"Glorp\"", text, StringComparison.Ordinal);
        var template = text[text.IndexOf("\"custom_monsters\": [{\"name\": \"Glorp\"", StringComparison.Ordinal)..];
        Assert.StartsWith("\"custom_monsters\": [{\"name\": \"Glorp\", \"cr\": 5, ", template, StringComparison.Ordinal);
        var run = await Simulate($$"""{"party": {{TwoFighters}}, "enemies": [{"monster": "Glorp x3"}], {{template}}, "iterations": 30, "seed": 1}""");
        Assert.StartsWith("# Fight simulation: Fighter ×2 vs Glorp ×3\n", run, StringComparison.Ordinal);
    }

    [Theory]
    // Check S-C2 (PL_4_wolves, PL_3_dire_wolves): a plural that is more than an added s is read through its singular. The
    // refusal used to offer one CR 5 creature named "4 wolves", and a model ran that.
    [InlineData("""{"party": [{"archetype": "fighter", "level": 5, "count": 2}], "enemies": [{"monster": "4 wolves"}]""",
        "Fighter ×2 vs Wolf ×4", "enemies item 1 monster \"4 wolves\" → monster \"Wolf\", count 4.")]
    [InlineData("""{"party": [{"archetype": "fighter", "level": 5, "count": 2}], "enemies": [{"monster": "3 dire wolves"}]""",
        "Fighter ×2 vs Dire Wolf ×3", "enemies item 1 monster \"3 dire wolves\" → monster \"Dire Wolf\", count 3.")]
    [InlineData("""{"party": [{"archetype": "fighter", "level": 5, "count": 2}], "enemies": [{"monster": "2 harpies"}]""",
        "Fighter ×2 vs Harpy ×2", "enemies item 1 monster \"2 harpies\" → monster \"Harpy\", count 2.")]
    [InlineData("""{"party": [{"monster": "2 Wolves"}], "enemies": [{"monster": "ogre"}]""",
        "Wolf ×2 vs Ogre", "party item 1 monster \"2 Wolves\" → monster \"Wolf\", count 2.")]
    // Review F-S1: an -es plural, a plain plural whose singular is found only as a form or a slug, and Latin -i. Each was
    // refused with an example call that was refused in turn, beside a CR 5 template for the CR 21 Lich.
    [InlineData("""{"party": [{"archetype": "fighter", "level": 5, "count": 2}], "enemies": [{"monster": "2 liches"}]""",
        "Fighter ×2 vs Lich ×2", "enemies item 1 monster \"2 liches\" → monster \"Lich\", count 2.")]
    [InlineData("""{"party": [{"archetype": "fighter", "level": 5, "count": 2}], "enemies": [{"monster": "2 vampires"}]""",
        "Fighter ×2 vs Vampire, Vampire Form ×2", "enemies item 1 monster \"2 vampires\" → monster \"Vampire, Vampire Form\", count 2.")]
    [InlineData("""{"party": [{"archetype": "fighter", "level": 5, "count": 2}], "enemies": [{"monster": "2 vampire-mists"}]""",
        "Fighter ×2 vs Vampire, Mist Form ×2", "enemies item 1 monster \"2 vampire-mists\" → monster \"Vampire, Mist Form\", count 2.")]
    [InlineData("""{"party": [{"archetype": "fighter", "level": 5, "count": 2}], "enemies": [{"monster": "3 werewolf-hybrids"}]""",
        "Fighter ×2 vs Werewolf, Hybrid Form ×3", "enemies item 1 monster \"3 werewolf-hybrids\" → monster \"Werewolf, Hybrid Form\", count 3.")]
    [InlineData("""{"party": [{"archetype": "fighter", "level": 5, "count": 2}], "edition": "2014", "enemies": [{"monster": "2 Pegasi"}]""",
        "Fighter ×2 vs Pegasus ×2", "enemies item 1 monster \"2 Pegasi\" → monster \"Pegasus\", count 2.")]
    // Review n3: a plural with no number in it but a count field was refused while "2 liches" resolved. It is read as its
    // singular, keeping the count field.
    [InlineData("""{"party": [{"archetype": "fighter", "level": 5, "count": 2}], "enemies": [{"monster": "liches", "count": 2}]""",
        "Fighter ×2 vs Lich ×2", "enemies item 1 monster \"liches\" → monster \"Lich\", count 2.")]
    [InlineData("""{"party": [{"archetype": "fighter", "level": 5, "count": 2}], "enemies": [{"monster": "vampires", "count": 2}]""",
        "Fighter ×2 vs Vampire, Vampire Form ×2", "enemies item 1 monster \"vampires\" → monster \"Vampire, Vampire Form\", count 2.")]
    [InlineData("""{"party": [{"archetype": "fighter", "level": 5, "count": 2}], "edition": "2014", "enemies": [{"monster": "Pegasi", "count": 3}]""",
        "Fighter ×2 vs Pegasus ×3", "enemies item 1 monster \"Pegasi\" → monster \"Pegasus\", count 3.")]
    [InlineData("""{"party": [{"archetype": "fighter", "level": 5, "count": 2}], "enemies": [{"monster": "2 harpies", "count": 2}]""",
        "Fighter ×2 vs Harpy ×2", "enemies item 1 monster \"2 harpies\" → monster \"Harpy\", count 2.")]
    public async Task CallTool_CountInAnIrregularPlural_IsReadAsItsCount(string sides, string title, string line)
    {
        var text = await Simulate(sides + """, "iterations": 30, "seed": 1}""");

        Assert.StartsWith($"# Fight simulation: {title}\n", text, StringComparison.Ordinal);
        Assert.Equal("### Notes\n\n- Read as: " + line, NotesOf(text));
    }

    [Theory]
    // Review P5.1: a plural with no number in it ran ONE creature with no line ("ogres" → "Fighter ×2 vs Ogre"), so a model
    // that sent "ogres" believed it had simulated several, while "liches" alone was refused. Every plural is now read as its
    // singular with one line: a count field is kept, and with none it is one, which the line says with how to ask for more.
    // A rename or another edition's stat block shares that one line.
    [InlineData("""{"party": [{"archetype": "fighter", "level": 5, "count": 2}], "enemies": [{"monster": "ogres"}]""",
        "Fighter ×2 vs Ogre", "enemies item 1 monster \"ogres\" → monster \"Ogre\", count 1 (a plural with no count is read as one; give count for more).")]
    [InlineData("""{"party": [{"archetype": "fighter", "level": 5, "count": 2}], "enemies": [{"monster": "ogres", "count": 2}]""",
        "Fighter ×2 vs Ogre ×2", "enemies item 1 monster \"ogres\" → monster \"Ogre\", count 2.")]
    [InlineData("""{"party": [{"archetype": "fighter", "level": 5, "count": 2}], "enemies": [{"monster": "liches"}]""",
        "Fighter ×2 vs Lich", "enemies item 1 monster \"liches\" → monster \"Lich\", count 1 (a plural with no count is read as one; give count for more).")]
    [InlineData("""{"party": [{"archetype": "fighter", "level": 5, "count": 2}], "edition": "2014", "enemies": [{"monster": "Pegasi"}]""",
        "Fighter ×2 vs Pegasus", "enemies item 1 monster \"Pegasi\" → monster \"Pegasus\", count 1 (a plural with no count is read as one; give count for more).")]
    [InlineData("""{"party": [{"archetype": "fighter", "level": 5, "count": 2}], "edition": "2024", "enemies": [{"monster": "goblins"}]""",
        "Fighter ×2 vs Goblin Warrior", "enemies item 1 monster \"goblins\" → 2024 Goblin Warrior, count 1 (a plural with no count is read as one; give count for more), the fight's edition.")]
    [InlineData("""{"party": [{"archetype": "fighter", "level": 5, "count": 2}], "edition": "2024", "enemies": [{"monster": "goblins", "count": 3}]""",
        "Fighter ×2 vs Goblin Warrior ×3", "enemies item 1 monster \"goblins\" → 2024 Goblin Warrior, count 3, the fight's edition.")]
    [InlineData("""{"party": [{"archetype": "fighter", "level": 5, "count": 2}], "edition": "2024", "enemies": [{"monster": "orcs"}]""",
        "Fighter ×2 vs Orc", "enemies item 1 monster \"orcs\" → the 2014 Orc stat block (the 2024 SRD has none), count 1 (a plural with no count is read as one; give count for more), in this 2024 fight.")]
    [InlineData("""{"party": [{"monster": "wolves", "count": 3}], "enemies": [{"monster": "ogre"}]""",
        "Wolf ×3 vs Ogre", "party item 1 monster \"wolves\" → monster \"Wolf\", count 3.")]
    // Review R5.1: a plural in capitals or with trailing punctuation ran one creature with no line; "PEGASI" was refused.
    [InlineData("""{"party": [{"archetype": "fighter", "level": 5, "count": 2}], "enemies": [{"monster": "OGRES"}]""",
        "Fighter ×2 vs Ogre", "enemies item 1 monster \"OGRES\" → monster \"Ogre\", count 1 (a plural with no count is read as one; give count for more).")]
    [InlineData("""{"party": [{"archetype": "fighter", "level": 5, "count": 2}], "enemies": [{"monster": "Ogres."}]""",
        "Fighter ×2 vs Ogre", "enemies item 1 monster \"Ogres.\" → monster \"Ogre\", count 1 (a plural with no count is read as one; give count for more).")]
    [InlineData("""{"party": [{"archetype": "fighter", "level": 5, "count": 2}], "enemies": [{"monster": "Trolls?"}]""",
        "Fighter ×2 vs Troll", "enemies item 1 monster \"Trolls?\" → monster \"Troll\", count 1 (a plural with no count is read as one; give count for more).",
        // Stage 2 item R3.2: one Troll is High by the budget for two level 5 fighters and comes out easier, so the solo note follows.
        "\n- One monster against a level 3-8 party: this fight is easier than its XP label (the party's turns outnumber the monster's).")]
    [InlineData("""{"party": [{"archetype": "fighter", "level": 5, "count": 2}], "edition": "2014", "enemies": [{"monster": "PEGASI"}]""",
        "Fighter ×2 vs Pegasus", "enemies item 1 monster \"PEGASI\" → monster \"Pegasus\", count 1 (a plural with no count is read as one; give count for more).")]
    [InlineData("""{"party": [{"archetype": "fighter", "level": 5, "count": 2}], "edition": "2024", "enemies": [{"monster": "GOBLINS"}]""",
        "Fighter ×2 vs Goblin Warrior", "enemies item 1 monster \"GOBLINS\" → 2024 Goblin Warrior, count 1 (a plural with no count is read as one; give count for more), the fight's edition.")]
    // Review R6.1: a plural with an article or a trailing kind word keeps its plural reading.
    [InlineData("""{"party": [{"archetype": "fighter", "level": 5, "count": 2}], "edition": "2024", "enemies": [{"monster": "the ogres"}]""",
        "Fighter ×2 vs Ogre", "enemies item 1 monster \"the ogres\" → 2024 Ogre, count 1 (a plural with no count is read as one; give count for more), the fight's edition.")]
    [InlineData("""{"party": [{"archetype": "fighter", "level": 5, "count": 2}], "edition": "2024", "enemies": [{"monster": "the liches", "count": 2}]""",
        "Fighter ×2 vs Lich ×2", "enemies item 1 monster \"the liches\" → 2024 Lich, count 2, the fight's edition.")]
    [InlineData("""{"party": [{"archetype": "fighter", "level": 5, "count": 2}], "edition": "2024", "enemies": [{"monster": "ogres stat block"}]""",
        "Fighter ×2 vs Ogre", "enemies item 1 monster \"ogres stat block\" → monster \"Ogre\", count 1 (a plural with no count is read as one; give count for more).")]
    public async Task CallTool_PluralMonsterName_IsReadAsItsSingularWithOneLine(string sides, string title, string line, string after = "")
    {
        var text = await Simulate(sides + """, "iterations": 30, "seed": 1}""");

        Assert.StartsWith($"# Fight simulation: {title}\n", text, StringComparison.Ordinal);
        Assert.Equal("### Notes\n\n- Read as: " + line + after, NotesOf(text));
    }

    [Theory]
    // Check S-C4 (G3gob2024, PL_10_Kobolds): a counted name that resolves through the 2024 rename is one line, naming the
    // stat block used, not a count line naming "goblins" and then a rename line.
    [InlineData("3 goblins", "Goblin Warrior ×3", "enemies item 1 monster \"3 goblins\" → 2024 Goblin Warrior, count 3, the fight's edition.")]
    [InlineData("10 Kobolds", "Kobold Warrior ×10", "enemies item 1 monster \"10 Kobolds\" → 2024 Kobold Warrior, count 10, the fight's edition.")]
    public async Task CallTool_CountInARenamedMonstersName_IsOneReadAsLine(string monster, string enemies, string line)
    {
        var text = await Simulate($$"""{"party": {{TwoFighters}}, "enemies": [{"monster": "{{monster}}"}], "iterations": 30, "seed": 1}""");

        Assert.StartsWith($"# Fight simulation: Fighter ×2 vs {enemies}\n", text, StringComparison.Ordinal);
        Assert.Equal("### Notes\n\n- Read as: " + line, NotesOf(text));
    }

    [Fact]
    public async Task CallTool_CountInANameFromTheEntrysOtherEdition_IsOneReadAsLine()
    {
        var text = await Simulate($$"""{"party": {{TwoFighters}}, "enemies": [{"monster": "Ogre x3", "edition": "2014"}], "iterations": 30, "seed": 1}""");

        Assert.Equal(
            "### Notes\n\n- Read as: enemies item 1 monster \"Ogre x3\" → the 2014 Ogre stat block (the entry's edition), count 3, in this 2024 fight.",
            NotesOf(text));
    }

    [Fact]
    public async Task CallTool_CountInANameOverTheRange_SaysTheCountCameFromTheName()
    {
        // Check S-C4 (Gover20): "count is 30" named a field the model never sent. The example keeps the name as sent, "Goblin",
        // which in this 2024 fight is the Goblin Warrior with its own Read as line (review F-S3: a rename is not the same name).
        var text = await Error($$"""{"party": {{TwoFighters}}, "enemies": [{"monster": "Goblin x30"}], "iterations": 30, "seed": 1}""");

        Assert.Equal(
            Prefix + "Invalid simulation: enemies item 1 (Goblin x30): monster \"Goblin x30\" carries a count of 30 in its name; count is 1 to 20, so split it " +
            "into entries of 20 or fewer, e.g. {\"monster\": \"Goblin\", \"count\": 20}.",
            text);
    }

    [Theory]
    // Check S-C1 (Q_edition2014, Q_ed2014_party, Q_entry_ed, Q_entryed_party): an edition in extra quotes is unwrapped before
    // the monsters are looked up and the fight's rules settled. Read raw, it gave a 2014 fight with 2024 stat blocks and a
    // Read as line that said 2014.
    [InlineData("""{"party": [{"archetype": "fighter", "level": 5, "count": 2}], "enemies": [{"monster": "Goblin"}], "edition": "\"2014\"", "iterations": 30, "seed": 1}""",
        "monster 2014/monster/goblin", "2014", "- Read as: edition '\"2014\"' had extra quotes; read it as 2014.")]
    [InlineData("""{"party": [{"archetype": "fighter", "level": 5}], "enemies": [{"monster": "Ogre"}], "edition": "\"2014\"", "iterations": 30, "seed": 1}""",
        "monster 2014/monster/ogre", "2014", "- Read as: edition '\"2014\"' had extra quotes; read it as 2014.")]
    [InlineData("""{"party": [{"archetype": "fighter", "level": 5, "edition": "\"2014\""}], "enemies": [{"monster": "Goblin"}], "iterations": 30, "seed": 1}""",
        "monster 2014/monster/goblin", "2014", "- Read as: party item 1 (fighter) edition '\"2014\"' had extra quotes; read it as 2014.")]
    [InlineData("""{"party": [{"archetype": "fighter", "level": 5, "count": 2}], "enemies": [{"monster": "Goblin", "edition": "\"2014\""}], "iterations": 30, "seed": 1}""",
        "monster 2014/monster/goblin", "2024",
        "- Read as: enemies item 1 monster \"Goblin\" → the 2014 Goblin stat block (the entry's edition) in this 2024 fight.\n" +
        "- Read as: enemies item 1 (Goblin) edition '\"2014\"' had extra quotes; read it as 2014.")]
    public async Task CallTool_EditionInExtraQuotes_LooksTheMonstersUpInThatEdition(string arguments, string block, string rules, string notes)
    {
        var text = await Simulate(arguments);

        Assert.Contains($" | {block} | ", text, StringComparison.Ordinal);
        Assert.Contains($"(level 5, {rules})", text, StringComparison.Ordinal);
        Assert.Equal("### Notes\n\n" + notes, NotesOf(text));
    }

    [Theory]
    // B·G15, G16: a 2024 name in a 2014 fight is the 2014 creature, with other stats; B·M10: an entry's own edition in a fight
    // of the other rules. Each ran with no sign of it.
    [InlineData("""{"monster": "Goblin Warrior"}""", "\"edition\": \"2014\", ", "Read as: enemies item 1 \"Goblin Warrior\" → 2014 Goblin, the fight's edition.")]
    [InlineData("""{"monster": "Tough"}""", "\"edition\": \"2014\", ", "Read as: enemies item 1 \"Tough\" → 2014 Thug, the fight's edition.")]
    [InlineData("""{"monster": "Ogre", "edition": "2024"}""", "\"edition\": \"2014\", ", "Read as: enemies item 1 monster \"Ogre\" → the 2024 Ogre stat block (the entry's edition) in this 2014 fight.")]
    // Review R2.2 (B·M8): an entry that gives the fight's own edition for a creature only the other edition has gets the
    // other edition's block because the fight's SRD has none, not "as the entry's edition", which the line used to say.
    [InlineData("""{"monster": "Orc", "edition": "2024"}""", "\"edition\": \"2024\", ", "Read as: enemies item 1 monster \"Orc\" → the 2014 Orc stat block (the 2024 SRD has none) in this 2024 fight.")]
    [InlineData("""{"monster": "Orc", "edition": "2024"}""", "", "Read as: enemies item 1 monster \"Orc\" → the 2014 Orc stat block (the 2024 SRD has none) in this 2024 fight.")]
    [InlineData("""{"monster": "Orc", "edition": "2014"}""", "\"edition\": \"2024\", ", "Read as: enemies item 1 monster \"Orc\" → the 2014 Orc stat block (the entry's edition) in this 2024 fight.")]
    // Stage 1 leftover (d): an entry's edition with no such creature, in a fight of the other edition, gets the fight's own
    // block. The lookup's note said "used in this 2024 fight" in a 2014 fight (and the mirror); the Read as line says it
    // right, and the note is dropped.
    [InlineData("""{"monster": "Orc", "edition": "2024"}""", "\"edition\": \"2014\", ",
        "Read as: enemies item 1 monster \"Orc\" (edition 2024) → the 2014 Orc stat block (the 2024 SRD has none), the fight's edition.")]
    [InlineData("""{"monster": "Orc x2", "edition": "2024"}""", "\"edition\": \"2014\", ",
        "Read as: enemies item 1 monster \"Orc x2\" (edition 2024) → the 2014 Orc stat block (the 2024 SRD has none), count 2, the fight's edition.")]
    [InlineData("""{"monster": "Goblin Boss", "edition": "2014"}""", "\"edition\": \"2024\", ",
        "Read as: enemies item 1 monster \"Goblin Boss\" (edition 2014) → the 2024 Goblin Boss stat block (the 2014 SRD has none), the fight's edition.")]
    public async Task CallTool_MonsterFromAnotherEditionOrUnderAnotherName_SaysHowItWasRead(string enemy, string edition, string line)
    {
        var text = await Simulate($$"""{"party": {{TwoFighters}}, "enemies": [{{enemy}}], {{edition}}"iterations": 30, "seed": 1}""");

        Assert.Equal("### Notes\n\n- " + line, NotesOf(text));
    }

    [Theory]
    // Review F-S3: a 2014 name the 2024 SRD renamed says so in a 2024 fight, as the other direction does, counted or not. The
    // rule that "Vampire" is the same creature as "Vampire, Vampire Form" took any longer name starting with the typed one
    // for the same creature, so "Goblin" ran the Goblin Warrior (10 HP to the 2014 Goblin's 7) with no line.
    [InlineData("Goblin", "Goblin Warrior")]
    [InlineData("hobgoblin", "Hobgoblin Warrior")]
    [InlineData("Kobold", "Kobold Warrior")]
    [InlineData("gnoll", "Gnoll Warrior")]
    [InlineData("Thug", "Tough")]
    public async Task CallTool_RenamedMonsterInA2024Fight_SaysHowItWasRead(string monster, string block)
    {
        var text = await Simulate($$"""{"party": {{TwoFighters}}, "enemies": [{"monster": "{{monster}}"}], "edition": "2024", "iterations": 30, "seed": 1}""");

        Assert.Equal($"### Notes\n\n- Read as: enemies item 1 \"{monster}\" → 2024 {block}, the fight's edition.", NotesOf(text));
    }

    [Fact]
    public async Task CallTool_CountInANameWithCloseSrdNames_ExampleIsTheFirstCloseRefAndRuns()
    {
        // Review F-S1: when no form of the name resolves but the SRD has close names, the count's example is built on the first
        // one's ref (the unresolved text was refused in turn), and no CR 5 template is offered beside an SRD creature.
        var refusal = await Error($$"""{"party": {{TwoFighters}}, "enemies": [{"monster": "3 Ogrse"}], "iterations": 30, "seed": 1}""");

        const string Example = "{\"monster\": \"2024/monster/ogre\", \"count\": 3}";
        Assert.Contains("Close SRD names: Ogre (`2024/monster/ogre`)", refusal, StringComparison.Ordinal);
        Assert.Contains($"The name carries a count: for 3 of an SRD monster, give its ref alone with count, e.g. {Example}. If none of the close names " +
                        "is the creature (the SRD has only some of the Monster Manual), give its stat block in custom_monsters and name it in monster.", refusal, StringComparison.Ordinal);
        Assert.DoesNotContain("runs as given", refusal, StringComparison.Ordinal);
        Assert.StartsWith("# Fight simulation: Fighter ×2 vs Ogre ×3\n", await Simulate($$"""{"party": {{TwoFighters}}, "enemies": [{{Example}}], "iterations": 30, "seed": 1}"""),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task CallTool_MonsterNameInExtraQuotes_IsUnwrappedWithAReadAsLine()
    {
        // Review merge.10: enum values were unwrapped but a monster name was not, and its refusal offered a template named
        // with the quotes.
        var text = await Simulate($$"""{"party": {{TwoFighters}}, "enemies": [{"monster": "\"vampire-vampire\""}], "iterations": 30, "seed": 1}""");

        Assert.StartsWith("# Fight simulation: Fighter ×2 vs Vampire, Vampire Form\n", text, StringComparison.Ordinal);
        Assert.StartsWith("### Notes\n\n- Read as: enemies item 1 monster '\"vampire-vampire\"' had extra quotes; read it as vampire-vampire.", NotesOf(text), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CallTool_MonsterNameInSingleQuotes_IsEchoedInThemOnce()
    {
        // Review n2: a name sent in single quotes was echoed in a second pair, ''ogre''.
        var text = await Simulate($$"""{"party": {{TwoFighters}}, "enemies": [{"monster": "'ogre'"}], "iterations": 30, "seed": 1}""");

        Assert.StartsWith("# Fight simulation: Fighter ×2 vs Ogre\n", text, StringComparison.Ordinal);
        Assert.StartsWith("### Notes\n\n- Read as: enemies item 1 monster 'ogre' had extra quotes; read it as ogre.", NotesOf(text), StringComparison.Ordinal);
    }

    [Theory]
    // Orchestrator decision on review F-S5 (P12): hp stays the maximum, but an archetype given hp below its own maximum and
    // no current_hp says how the hp was read and what to send for a wounded member; the start line stays true.
    [InlineData("""{"archetype": "fighter", "level": 5, "hp": 20}""",
        "- Read as: party item 1 (fighter) hp 20 → its hit point maximum (a level 5 fighter's own is 49); if 20 is the HP it has left now, send current_hp 20 instead of hp.")]
    [InlineData("""{"archetype": "fighter", "level": 5, "hp": 20, "count": 2}""",
        "- Read as: party item 1 (fighter) hp 20 → its hit point maximum (a level 5 fighter's own is 49); if 20 is the HP it has left now, give each wounded one " +
        "an entry of its own (count 1) with current_hp 20 instead of hp.")]
    public async Task CallTool_ArchetypeHpBelowItsOwnMaximum_SaysItIsReadAsTheMaximum(string member, string line)
    {
        var text = await Simulate($$"""{"party": [{{member}}], "enemies": [{"monster": "ogre"}], "iterations": 30, "seed": 1}""");

        Assert.Equal("### Notes\n\n" + line, NotesOf(text));
        Assert.Contains("Everyone starts at full HP with every resource, as in a fresh fight after a long rest.", text, StringComparison.Ordinal);
    }

    [Theory]
    // ...and nothing when hp is the maximum or above it, or current_hp says how it starts.
    [InlineData("""{"archetype": "fighter", "level": 5, "hp": 49}""")]
    [InlineData("""{"archetype": "fighter", "level": 5, "hp": 60}""")]
    [InlineData("""{"archetype": "fighter", "level": 5, "hp": 30, "current_hp": 20}""")]
    public async Task CallTool_ArchetypeHpAtOrAboveItsMaximumOrWithCurrentHp_HasNoHpLine(string member)
    {
        var text = await Simulate($$"""{"party": [{{member}}], "enemies": [{"monster": "ogre"}], "iterations": 30, "seed": 1}""");

        Assert.DoesNotContain("its hit point maximum (a level", text, StringComparison.Ordinal);
    }

    [Theory]
    // Review F-S2 (contract §3.1): under compare, one extra_attack repair is one line, named where the call put it. The
    // variant re-resolved the base build and printed its line again as "variant modifiers item 1"; the feature's own was
    // numbered in the merged list.
    [InlineData("""[{"kind": "extra_attack", "name": "Action Surge", "action": "action", "count": 1, "resource": {"uses": 1, "per": "short_rest"}}]""",
        """[{"kind": "extra_damage", "name": "Hex", "dice": "1d6", "type": "necrotic"}]""",
        "- Read as: party item 1 (Brute) build modifiers item 1 (extra_attack \"Action Surge\") names no attack; used its only attack, \"Greatsword\".")]
    [InlineData("[]",
        """[{"kind": "extra_damage", "name": "Hex", "dice": "1d6", "type": "necrotic"}, {"kind": "extra_attack", "name": "Action Surge", "action": "action", "count": 1, "resource": {"uses": 1, "per": "short_rest"}}]""",
        "- Read as: compare feature modifiers item 2 (extra_attack \"Action Surge\") names no attack; used its only attack, \"Greatsword\".")]
    public async Task CallTool_CompareWithAnExtraAttackRepair_GivesOneLineWhereTheCallPutIt(string modifiers, string feature, string line)
    {
        var text = await Simulate(
            $$$"""{"party": [{"build": {"name": "Brute", "level": 5, "attacks": [{"name": "Greatsword", "count": 2, "to_hit": {"total": 6}, "damage": "2d6+3", "damage_type": "slashing"}], "modifiers": {{{modifiers}}}}, "hp": 44, "ac": 16}], """ +
            """ "enemies": [{"monster": "ogre"}], "iterations": 200, "seed": 1, "compare": {"member": 1, "feature": {"name": "Hex", "modifiers": """ + feature + "}}}");

        Assert.Single(Regex.Matches(text, "Read as: "));
        Assert.Equal("### Notes\n\n" + line, NotesOf(text));
    }

    [Theory]
    // The same creature's own name in another case, and a name in the fight's own edition, say nothing. So does an SRD name
    // that is itself plural (review P5.1: only a plural that is no SRD name is read as its singular).
    [InlineData("""{"monster": "goblin warrior"}""", "2024")]
    [InlineData("""{"monster": "Swarm of Bats"}""", "2024")]
    [InlineData("""{"monster": "swarm of bats", "count": 2}""", "2014")]
    [InlineData("""{"monster": "Swarm of Wasps"}""", "2014")]
    [InlineData("""{"monster": "Goblin"}""", "2014")]
    [InlineData("""{"monster": "2014/monster/goblin"}""", "2014")]
    public async Task CallTool_MonsterAsNamed_HasNoReadAsLine(string enemy, string edition)
    {
        var text = await Simulate($$"""{"party": {{TwoFighters}}, "enemies": [{{enemy}}], "edition": "{{edition}}", "iterations": 30, "seed": 1}""");

        Assert.DoesNotContain("Read as: ", text, StringComparison.Ordinal);
    }

    [Theory]
    // Review R6.1: an SRD name that ends in s, written with an article or a trailing kind word, is no plural. "the Pegasus"
    // was read through the plural path and told the model it had sent a plural; it keeps only the line its article earns.
    [InlineData("the Pegasus", "2024", "Pegasus", "enemies item 1 \"the Pegasus\" → 2024 Pegasus, the fight's edition.")]
    [InlineData("the Swarm of Bats", "2024", "Swarm of Bats", "enemies item 1 \"the Swarm of Bats\" → 2024 Swarm of Bats, the fight's edition.")]
    [InlineData("the rhinoceros", "2014", "Rhinoceros", "enemies item 1 \"the rhinoceros\" → 2014 Rhinoceros, the fight's edition.")]
    [InlineData("an octopus", "2024", "Octopus", "enemies item 1 monster \"an octopus\" → the 2014 Octopus stat block (the 2024 SRD has none) in this 2024 fight.")]
    [InlineData("Rhinoceros monster", "2014", "Rhinoceros", "enemies item 1 \"Rhinoceros monster\" → 2014 Rhinoceros, the fight's edition.")]
    public async Task CallTool_SingularSrdNameWithAnArticle_HasNoPluralLine(string monster, string edition, string enemies, string line)
    {
        var text = await Simulate($$"""{"party": {{TwoFighters}}, "enemies": [{"monster": "{{monster}}"}], "edition": "{{edition}}", "iterations": 30, "seed": 1}""");

        Assert.StartsWith($"# Fight simulation: Fighter ×2 vs {enemies}\n", text, StringComparison.Ordinal);
        Assert.Equal("### Notes\n\n- Read as: " + line, NotesOf(text));
    }

    [Fact]
    public async Task CallTool_PrecisionWithIterations_SaysPrecisionReplacedThem()
    {
        // B·I6: iterations 500 was silently ignored for 10,000 fights.
        var text = await Simulate($$"""{"party": {{TwoFighters}}, "enemies": [{"monster": "ogre", "count": 1}], "iterations": 500, "seed": 1, "precision": 0.02}""");

        Assert.StartsWith("### Notes\n\n- Read as: precision 0.02 replaced iterations 500.", NotesOf(text), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CallTool_ValueInExtraQuotes_RunsWithAReadAsLine()
    {
        // sonnet P05: surprise "\"party\"" cost a call.
        var text = await Simulate($$"""{"party": {{TwoFighters}}, "enemies": [{"monster": "ogre"}], "iterations": 300, "seed": 1, "surprise": "\"party\""}""");

        Assert.Equal("### Notes\n\n- Read as: surprise '\"party\"' had extra quotes; read it as party.", NotesOf(text));
        Assert.Contains("the party is surprised", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CallTool_ExtraAttackNamingNoAttack_RunsWithAReadAsLine()
    {
        // haiku P05, P11: the trial's exact Brannoc.
        var text = await Simulate(
            """
            {"party": [{"name": "Brannoc", "build": {"name": "Brannoc (Fighter 4)", "level": 4, "abilities": {"str": 18, "dex": 12, "con": 14}, "attacks": [{"name": "Longsword", "count": 1, "damage": "1d8", "damage_type": "slashing", "properties": ["melee"], "to_hit": {"ability": "str", "proficient": true}}], "modifiers": [{"kind": "extra_attack", "name": "Action Surge", "action": "action", "count": 1, "resource": {"uses": 1, "per": "short_rest"}}]}, "hp": 44, "ac": 18}], "enemies": [{"monster": "ogre"}], "iterations": 300, "seed": 1}
            """);

        Assert.Equal(
            "### Notes\n\n- Read as: party item 1 (Brannoc) build modifiers item 1 (extra_attack \"Action Surge\") names no attack; used its only attack, \"Longsword\".",
            NotesOf(text));
    }

    [Fact]
    public async Task CallTool_ReadAsLines_ComeFirstAndAreNeverCut()
    {
        // Monsters from the other edition and a quoted value beside a lookup note (the vampire's forms): the Read as lines
        // are listed whole before any other note.
        var enemies = string.Join(", ", new[] { "2014/monster/ogre", "2014/monster/goblin" }.Select(r => $$"""{"monster": "{{r}}"}"""));
        var text = await Simulate(
            $$"""{"party": {{TwoFighters}}, "enemies": [{{enemies}}, {"monster": "Vampire", "edition": "2014"}], "iterations": 30, "seed": 1, "enemy_hp": "'roll'"}""");

        var notes = NotesOf(text).Split('\n').Skip(2).ToList();
        Assert.StartsWith("- Read as: ", notes[0], StringComparison.Ordinal);
        var firstOther = notes.FindIndex(n => !n.StartsWith("- Read as: ", StringComparison.Ordinal));
        Assert.True(firstOther < 0 || notes.Skip(firstOther).All(n => !n.StartsWith("- Read as: ", StringComparison.Ordinal)), string.Join("\n", notes));
        Assert.Contains("- Read as: enemy_hp 'roll' had extra quotes; read it as roll.", notes);
    }

    [Fact]
    public async Task CallTool_NonSrdMonster_RefusalsTemplateRunsAsGiven()
    {
        // B·M11 (contract 1.8), Stage 3 B5: the template is taken out of the refusal and sent back unchanged, beside the
        // entry the refusal says to keep. The old build's "attacks": [...] could not run, and models bracketed the fight or
        // gave up on it.
        var refusal = await Error($$"""{"party": {{TwoFighters}}, "enemies": [{"monster": "Mind Flayer"}], "iterations": 500, "seed": 1}""");
        var template = refusal[refusal.IndexOf("\"custom_monsters\": [{\"name\": \"Mind Flayer\"", StringComparison.Ordinal)..];

        Assert.Contains("give its stat block in custom_monsters and keep this entry's monster name. This block runs as given, sized as a typical CR 5 monster; " +
                        "change ac, hp, to_hit and damage to the creature's own and add its other actions: ", refusal, StringComparison.Ordinal);
        Assert.Contains("\"to_hit\": ", template, StringComparison.Ordinal);
        Assert.DoesNotContain("\"build\"", template, StringComparison.Ordinal);
        var text = await Simulate($$"""{"party": {{TwoFighters}}, "enemies": [{"monster": "Mind Flayer"}], {{template}}, "iterations": 200, "seed": 1}""");
        Assert.StartsWith("# Fight simulation: Fighter ×2 vs Mind Flayer\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CallTool_NonSrdMonsterWithLevelHpAndAc_IsSizedFromThem()
    {
        var refusal = await Error($$"""{"party": {{TwoFighters}}, "enemies": [{"monster": "Mind Flayer", "level": 7, "hp": 71, "ac": 15}], "iterations": 500, "seed": 1}""");

        Assert.Contains("sized as a typical CR 7 monster with this entry's own hp and ac;", refusal, StringComparison.Ordinal);
        Assert.Matches(new Regex("\"cr\": 7, \"ac\": 15, \"hp\": 71, .*\\}\\]$"), refusal);
    }

    [Theory]
    // Check S-C9 (M11_tiny): only the fields the entry gave are called its own; the other is the CR's typical value.
    [InlineData(""", "hp": 5""", "sized as a typical CR 1 monster with this entry's own hp;")]
    [InlineData(""", "ac": 18""", "sized as a typical CR 5 monster with this entry's own ac;")]
    [InlineData("", "sized as a typical CR 5 monster;")]
    public async Task CallTool_NonSrdMonster_TemplateNamesOnlyTheFieldsTheEntryGave(string fields, string expected)
    {
        var refusal = await Error($$"""{"party": {{TwoFighters}}, "enemies": [{"monster": "Mind Flayer"{{fields}}}], "iterations": 30, "seed": 1}""");

        Assert.Contains(expected, refusal, StringComparison.Ordinal);
    }

    [Theory]
    // B·W1, W2 (decision D1 A): the work-cap refusal names the count that fits; in precision mode, the round cap.
    [InlineData("""{"party": [{"archetype": "fighter", "level": 5, "count": 4}, {"archetype": "wizard", "level": 5}], "enemies": [{"monster": "goblin", "count": 6}], "iterations": 100000, "seed": 1}""",
        "this simulation is too large: 100,000 fights × 11 combatants × round cap 20 = 22,000,000, over the limit of 20,000,000. At most 90,900 fights fit: " +
        "11 combatants at round cap 20. Give iterations 90,900 or fewer, or lower the round cap (most fights end well before 20 rounds) or the number of combatants.")]
    [InlineData("""{"party": [{"archetype": "fighter", "level": 5, "count": 20}], "enemies": [{"monster": "goblin", "count": 20}], "iterations": 100000, "seed": 1}""",
        "this simulation is too large: 100,000 fights × 40 combatants × round cap 20 = 80,000,000, over the limit of 20,000,000. At most 25,000 fights fit: " +
        "40 combatants at round cap 20. Give iterations 25,000 or fewer, or lower the round cap (most fights end well before 20 rounds) or the number of combatants.")]
    [InlineData("""{"party": [{"archetype": "fighter", "level": 5, "count": 20}], "enemies": [{"monster": "goblin", "count": 20}], "precision": 0.01, "round_cap": 100, "seed": 1}""",
        "this simulation is too large: 10,000 fights × 40 combatants × round cap 100 = 40,000,000, over the limit of 20,000,000. Precision runs at least one " +
        "batch of 10,000 fights, which fits at round cap 50 or lower (40 combatants): give round_cap 50 (most fights end well before 20 rounds), or " +
        "iterations 5,000 or fewer instead of precision.")]
    public async Task CallTool_OverTheWorkCap_NamesWhatFits(string arguments, string message)
    {
        Assert.Equal(Prefix + message, await Error(arguments));
    }

    [Fact]
    public async Task CallTool_OverTheWorkCap_TheNamedCountRuns()
    {
        // The count the refusal names is one the retry can send as given.
        Assert.StartsWith("# Fight simulation: ", await Simulate(
            """{"party": [{"archetype": "fighter", "level": 1, "count": 20}], "enemies": [{"monster": "goblin", "count": 20}], "iterations": 25000, "round_cap": 20, "seed": 1}"""),
            StringComparison.Ordinal);
    }

    [Theory]
    // B·R2–R5: subclasses stay refused (D3), naming the class and how to model the features.
    [InlineData("battle master", "fighter")]
    [InlineData("fighter (battle master)", "fighter")]
    [InlineData("eldritch knight", "fighter")]
    [InlineData("bladesinger", "wizard")]
    public async Task CallTool_SubclassAsArchetype_NamesItsClass(string archetype, string named)
    {
        var text = await Error($$"""{"party": [{"archetype": "{{archetype}}", "level": 5, "count": 2}], "enemies": [{"monster": "ogre", "count": 1}], "iterations": 300, "seed": 1}""");

        Assert.StartsWith($"{Prefix}Invalid simulation: party item 1 ({archetype}): archetype \"{archetype}\" names a {named} subclass (", text, StringComparison.Ordinal);
        Assert.Contains($"\"archetype\": \"{named}\" plays a plain {named}", text, StringComparison.Ordinal);
        Assert.Contains("add \"features\"", text, StringComparison.Ordinal);
    }
}
