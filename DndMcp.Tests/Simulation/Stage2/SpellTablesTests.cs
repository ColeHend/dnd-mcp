using System.Text.Json;
using System.Text.RegularExpressions;
using DndMcp.Domain.Simulation;
using DndMcp.Domain.Simulation.Archetypes;
using DndMcp.Repository.Srd;
using DndMcp.Tests.Srd.Combatants;
using Xunit;

namespace DndMcp.Tests.Simulation.Stage2;

/// <summary>
/// Stage 2 lane SPELLS (contract P1-P4): the per-class, per-edition spell tables are pinned to <c>content/</c>. Every
/// number in <see cref="SpellTables"/> is written out in code (the Domain cannot read content at run time), and these
/// tests re-read the rules data and fail on any difference: a 2014 value is the record's field with
/// <c>overrides/spells.2014.json</c> applied; a 2024 spell in <c>overrides/spells.2024.json</c> takes its whole profile
/// from the override (the record only cross-checks dice and upcast where it has them); the 2024 spells missing from the
/// overrides must have their description contain the dice, save, area and upcast words the table hard-codes. Nothing
/// is wired into fights yet.
/// </summary>
public sealed class SpellTablesTests
{
    private static readonly string[] Editions = ["2014", "2024"];

    private static readonly string[] Casters = ["wizard", "sorcerer", "warlock", "cleric", "druid", "bard"];

    private static readonly string[] NonCasters = ["fighter", "barbarian", "paladin", "ranger", "rogue", "monk"];

    // ---- content readers ----

    private static JsonElement Record(string edition, string index)
    {
        var doc = CorrectedSrd.Shipped.Get(edition, SrdKinds.Spell, index);
        Assert.True(doc is not null, $"{edition} 5e-SRD-Spells.json has no \"{index}\".");
        return JsonDocument.Parse(doc!.Json).RootElement;
    }

    private static bool HasRecord(string edition, string index) => CorrectedSrd.Shipped.Get(edition, SrdKinds.Spell, index) is not null;

    private static JsonElement? Override(string edition, string index)
    {
        var path = Path.Combine(CorrectedSrd.DefaultContentRoot, "overrides", $"spells.{edition}.json");
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        return doc.RootElement.TryGetProperty(index, out var entry) ? entry.Clone() : null;
    }

    private static string Description(JsonElement record, string edition) =>
        edition == "2024"
            ? record.GetProperty("description").GetString()!
            : string.Join(' ', record.GetProperty("desc").EnumerateArray().Select(e => e.GetString()));

    private static string HigherLevel(JsonElement record, string edition)
    {
        if (!record.TryGetProperty("higher_level", out var h) || h.ValueKind == JsonValueKind.Null)
        {
            return "";
        }

        return edition == "2024" ? h.GetString()! : string.Join(' ', h.EnumerateArray().Select(e => e.GetString()));
    }

    private static string IndexOf(PlanSpell spell) => Regex.Replace(spell.Label.ToLowerInvariant(), "[^a-z]+", "-").Trim('-');

    private static string Dnd(string dice) => dice.Replace("+", " + ", StringComparison.Ordinal);

    private static string Cap(string s) => char.ToUpperInvariant(s[0]) + s[1..];

    private static string AbilityWord(string key) => key switch
    {
        "str" => "Strength", "dex" => "Dexterity", "con" => "Constitution", "int" => "Intelligence", "wis" => "Wisdom", _ => "Charisma",
    };

    public static IEnumerable<object[]> Defined() =>
        Editions.SelectMany(e => SpellTables.Indexes(e).Select(i => new object[] { e, i }));

    // ---- P2/P4: every table entry against content ----

    [Theory]
    [MemberData(nameof(Defined))]
    public void Entry_MatchesTheRulesData(string edition, string index)
    {
        var spell = SpellTables.Of(index, edition)!;
        var record = Record(edition, index);
        var ov = Override(edition, index);

        Assert.Equal(record.GetProperty("name").GetString(), spell.Label);
        Assert.Equal(record.GetProperty("level").GetInt32(), spell.BaseLevel);
        Assert.False(spell.Concentration);
        Assert.False(record.GetProperty("concentration").GetBoolean(), $"{edition} {index} is a concentration spell; the tables hold none.");

        if (spell.Use == SpellUse.Shield)
        {
            Assert.Equal(5, spell.AcBonus);
            Assert.Equal(ov!.Value.GetProperty("ac_bonus").GetInt32(), spell.AcBonus);
            Assert.Equal(CastTime.Reaction, spell.CastingTime);
            Assert.Empty(spell.Damage);
            return;
        }

        if (edition == "2014")
        {
            Check2014(spell, record, ov);
        }
        else if (ov is { } entry)
        {
            Check2024Override(spell, record, entry);
        }
        else
        {
            Check2024Description(spell, record, index);
        }
    }

    private static void Check2014(PlanSpell spell, JsonElement record, JsonElement? ov)
    {
        // The 2014 override's fields win over the record's (area for Flame Strike and Disintegrate; Magic Missile's darts).
        if (ov is { } o && o.TryGetProperty("kind", out var kind) && kind.GetString() == "auto_hit")
        {
            CheckDarts(spell, o);
            return;
        }

        var tables = record.GetProperty("damage").EnumerateArray().ToList();
        Assert.Equal(tables.Count, spell.Damage.Count);
        for (var i = 0; i < tables.Count; i++)
        {
            var part = spell.Damage[i];
            Assert.Equal(tables[i].GetProperty("damage_type").GetProperty("index").GetString(), part.Type);
            var byLevel = tables[i].GetProperty("damage_at_slot_level");
            Assert.Equal(byLevel.GetProperty(spell.BaseLevel.ToString()).GetString()!.Replace(" ", ""), part.Dice);
            // Each slot level the record lists: the table's dice there (an "A OR B" entry is the part's own choice).
            foreach (var slot in byLevel.EnumerateObject())
            {
                var level = int.Parse(slot.Name);
                var (count, sides, flat) = PlanSpellMath.Dice(spell, part, level);
                var mine = $"{count}d{sides}" + (flat > 0 ? $"+{flat}" : "");
                var options = slot.Value.GetString()!.Replace(" ", "").Split("OR");
                Assert.Contains(mine, options);
            }
        }

        var isAttack = record.TryGetProperty("attack_type", out _);
        var dc = record.TryGetProperty("dc", out var dcElement) ? dcElement : (JsonElement?)null;
        if (dc is { } d)
        {
            Assert.Equal(SpellDelivery.Save, spell.Delivery);
            Assert.Equal(d.GetProperty("dc_type").GetProperty("index").GetString(), spell.SaveAbility);
            var success = d.GetProperty("dc_success").GetString();
            Assert.Equal(success == "half", spell.HalfOnSuccess);
            Assert.Contains(success, new[] { "half", "none" });
        }
        else
        {
            Assert.True(isAttack, $"{spell.Label} has neither a dc nor an attack type.");
            Assert.Equal(SpellDelivery.Attack, spell.Delivery);
        }

        // Targets: the record's area through the DMG count, unless the override replaces it (Flame Strike) or says no area
        // (Disintegrate), or the record has no area (single target; Chain Lightning's four bolts are in the text below).
        if (ov is { } ov2 && ov2.TryGetProperty("area", out var area))
        {
            Assert.Equal(Area(area.GetProperty("shape").GetString()!, area.GetProperty("size").GetInt32()), spell.Targets);
        }
        else if (ov is { } ov3 && ov3.TryGetProperty("no_area", out var none) && none.GetBoolean())
        {
            Assert.Equal(1, spell.Targets);
        }
        else if (record.TryGetProperty("area_of_effect", out var aoe))
        {
            Assert.Equal(Area(aoe.GetProperty("type").GetString()!, aoe.GetProperty("size").GetInt32()), spell.Targets);
        }
        else if (spell.Label == "Chain Lightning")
        {
            Assert.Equal(4, spell.Targets); // "Three bolts then leap from that target to as many as three other targets" (desc)
            Assert.Contains("as many as three other targets", Description(record, "2014"), StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(1, spell.Targets);
        }

        // The upcast, from the record's higher_level text.
        var higher = HigherLevel(record, "2014");
        var upcastDice = spell.Damage.Where(p => p.UpcastDice is not null).Select(p => p.UpcastDice!).ToList();
        if (spell.Label == "Chain Lightning")
        {
            Assert.Empty(upcastDice);
            Assert.Equal(1, spell.UpcastTargets);
            Assert.Contains("one additional bolt", higher, StringComparison.Ordinal);
            return;
        }

        var written = Regex.Matches(higher, @"\b(\d+d\d+)\b").Select(m => m.Groups[1].Value).ToList();
        if (written.Count == 0)
        {
            Assert.Empty(upcastDice); // Finger of Death, Fire Storm, Sunburst, Meteor Swarm: no upcast.
        }
        else
        {
            // One upcast part, adding the dice the text names (Ice Storm: the bludgeoning part; Flame Strike: one of the two,
            // taken as radiant: the text says "your choice").
            Assert.Equal(written.Distinct(), upcastDice.Distinct());
            if (spell.Damage.Count > 1)
            {
                Assert.Single(upcastDice);
                var withUpcast = spell.Damage.Single(p => p.UpcastDice is not null).Type;
                Assert.Equal(spell.Label == "Flame Strike" ? "radiant" : "bludgeoning", withUpcast);
            }
        }
    }

    private static int Area(string shape, int size) => CombatantCompiler.AreaCount(new AreaSpec(shape, size));

    private static void CheckDarts(PlanSpell spell, JsonElement ov)
    {
        Assert.Equal(SpellDelivery.AutoHit, spell.Delivery);
        var dart = ov.GetProperty("damage").EnumerateArray().Single();
        Assert.Equal(dart.GetProperty("dice").GetString(), spell.Damage.Single().Dice);
        Assert.Equal(dart.GetProperty("type").GetString(), spell.Damage.Single().Type);
        Assert.Equal(ov.GetProperty("targets").GetInt32(), spell.Targets);
        Assert.Equal(ov.GetProperty("targets").GetInt32(), spell.Count); // three darts
        Assert.Equal(ov.GetProperty("upcast_targets").GetInt32(), spell.UpcastTargets);
        Assert.Equal(1, spell.UpcastCount); // "one more dart for each slot level above 1st"
    }

    private static void Check2024Override(PlanSpell spell, JsonElement record, JsonElement ov)
    {
        var kind = ov.GetProperty("kind").GetString();
        if (kind == "auto_hit")
        {
            CheckDarts(spell, ov);
            return;
        }

        var damage = ov.GetProperty("damage").EnumerateArray().ToList();
        Assert.Equal(damage.Count, spell.Damage.Count);
        for (var i = 0; i < damage.Count; i++)
        {
            Assert.Equal(damage[i].GetProperty("dice").GetString(), spell.Damage[i].Dice);
            Assert.Equal(damage[i].GetProperty("type").GetString(), spell.Damage[i].Type);
        }

        // The override's upcast list names each part that grows and by how much.
        var upcast = ov.TryGetProperty("upcast", out var up) ? up.EnumerateArray().ToList() : [];
        foreach (var part in spell.Damage)
        {
            var step = upcast.FirstOrDefault(u => u.GetProperty("type").GetString() == part.Type);
            Assert.Equal(step.ValueKind == JsonValueKind.Undefined ? null : step.GetProperty("dice").GetString(), part.UpcastDice);
        }

        if (kind == "attack")
        {
            Assert.Equal(SpellDelivery.Attack, spell.Delivery);
        }
        else
        {
            Assert.Equal(SpellDelivery.Save, spell.Delivery);
            Assert.Equal(ov.GetProperty("save").GetString(), spell.SaveAbility);
            Assert.Equal(ov.GetProperty("on_success").GetString() == "half", spell.HalfOnSuccess);
        }

        var targets = ov.TryGetProperty("area", out var area) ? Area(area.GetProperty("shape").GetString()!, area.GetProperty("size").GetInt32())
            : ov.TryGetProperty("targets", out var t) ? t.GetInt32() : 1;
        Assert.Equal(targets, spell.Targets);
        Assert.Equal(ov.TryGetProperty("upcast_targets", out var ut) ? ut.GetInt32() : 0, spell.UpcastTargets);

        // The record agrees where it has the numbers: its base damage (for its one type) and its upcast sentence.
        if (record.TryGetProperty("damage", out var rd) && rd.ValueKind == JsonValueKind.Object && rd.TryGetProperty("damage_at_slot_level", out var table))
        {
            var type = rd.GetProperty("damage_type").GetProperty("index").GetString();
            var part = spell.Damage.First(p => p.Type == type);
            Assert.Equal(table.GetProperty(spell.BaseLevel.ToString()).GetString(), part.Dice);
        }

        var higher = HigherLevel(record, "2024");
        foreach (var m in Regex.Matches(higher, @"\b(\d+d\d+)\b").Select(m => m.Groups[1].Value))
        {
            Assert.Contains(spell.Damage, p => p.UpcastDice == m);
        }
    }

    /// <summary>
    /// A 2024 spell missing from the overrides: what the table hard-codes must be in the record or its description.
    /// </summary>
    private static void Check2024Description(PlanSpell spell, JsonElement record, string index)
    {
        var text = Description(record, "2024") + " " + HigherLevel(record, "2024");
        Assert.Equal(SpellDelivery.Save, spell.Delivery);

        // Dice: the description writes every part ("10d6 + 40 Force damage"; Meteor Swarm's two parts).
        foreach (var part in spell.Damage)
        {
            Assert.Contains($"{Dnd(part.Dice)} {Cap(part.Type)} damage", text, StringComparison.Ordinal);
        }

        Assert.Contains($"{AbilityWord(spell.SaveAbility!)} saving throw", text, StringComparison.Ordinal);

        // The success clause.
        if (spell.HalfOnSuccess)
        {
            Assert.Contains("half as much damage", text, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains("On a failed save", text, StringComparison.Ordinal);
            Assert.DoesNotContain("half as much", text, StringComparison.Ordinal);
        }

        // The record's own dice and upcast, where it has them.
        if (record.TryGetProperty("damage", out var rd) && rd.ValueKind == JsonValueKind.Object && rd.TryGetProperty("damage_at_slot_level", out var table))
        {
            var type = rd.GetProperty("damage_type").GetProperty("index").GetString();
            Assert.Equal(table.GetProperty(spell.BaseLevel.ToString()).GetString(), spell.Damage.First(p => p.Type == type).Dice);
        }

        var higher = HigherLevel(record, "2024");
        var written = Regex.Matches(higher, @"\b(\d+d\d+)\b").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(written.Count == 0 ? [] : written.Distinct().ToList(), spell.Damage.Where(p => p.UpcastDice is not null).Select(p => p.UpcastDice!).Distinct().ToList());
        if (written.Count > 0)
        {
            Assert.Contains($"for each spell slot level above {spell.BaseLevel}", higher, StringComparison.Ordinal);
        }

        // The area, as the description writes it.
        var area = index switch
        {
            "burning-hands" => "15-foot Cone",
            "freezing-sphere" or "circle-of-death" or "sunburst" => "60-foot-radius Sphere",
            "meteor-swarm" => "40-foot-radius Sphere",
            "fire-storm" => "ten 10-foot Cubes",
            _ => null,
        };
        if (area is not null)
        {
            Assert.Contains(area, text, StringComparison.Ordinal);
        }

        var expectedTargets = index switch
        {
            "burning-hands" => 2, "freezing-sphere" or "circle-of-death" or "sunburst" => 12, "meteor-swarm" => 8, "fire-storm" => 20, _ => 1,
        };
        Assert.Equal(expectedTargets, spell.Targets);
        if (area is null)
        {
            Assert.Contains(index, new[] { "blight", "disintegrate", "befuddlement", "dissonant-whispers" });
        }
    }

    // ---- P4: the 2024 overridden spells whose records lack dice or upcast, each against its description (contract P2 table) ----

    public static IEnumerable<object[]> RecordLacks() =>
    [
        ["thunderwave", new[] { "2d8 Thunder damage", "Constitution saving throw", "half as much damage", "15-foot Cube", "increases by 1d8 for each spell slot level above 1" }],
        ["shatter", new[] { "3d8 Thunder damage", "Constitution saving throw", "half as much damage", "10-foot-radius Sphere", "increases by 1d8 for each spell slot level above 2" }],
        ["finger-of-death", new[] { "7d8 + 30 Necrotic damage", "Constitution saving throw", "half as much damage" }],
        ["flame-strike", new[] { "5d6 Fire damage and 5d6 Radiant damage", "Dexterity saving throw", "10-foot-radius" }],
        ["ice-storm", new[] { "2d10 Bludgeoning damage and 4d6 Cold damage", "20-foot-radius", "The Bludgeoning damage increases by 1d10" }],
        ["magic-missile", new[] { "three glowing darts", "1d4 + 1 Force damage", "one more dart for each spell slot level above 1" }],
    ];

    [Theory]
    [MemberData(nameof(RecordLacks))]
    public void Entry2024_RecordLacksDice_DescriptionHasTheWords(string index, string[] phrases)
    {
        var record = Record("2024", index);
        var text = Description(record, "2024") + " " + HigherLevel(record, "2024");
        Assert.All(phrases, p => Assert.Contains(p, text, StringComparison.Ordinal));
        Assert.True(Override("2024", index) is not null, $"{index} must be in the 2024 override.");
    }

    [Fact]
    public void Entry2024_ThunderwaveShatterFingerOfDeath_ExplicitRows()
    {
        // The override's upcast, since the records' higher_level is null (2024 Thunderwave and Shatter) or their damage is null.
        var thunderwave = SpellTables.Of("thunderwave", "2024")!;
        Assert.Equal((3, 8, 0), PlanSpellMath.Dice(thunderwave, thunderwave.Damage.Single(), 2));
        var shatter = SpellTables.Of("shatter", "2024")!;
        Assert.Equal((4, 8, 0), PlanSpellMath.Dice(shatter, shatter.Damage.Single(), 3));
        var finger = SpellTables.Of("finger-of-death", "2024")!;
        var part = Assert.Single(finger.Damage);
        Assert.Equal((7, 8, 30), PlanSpellMath.Dice(finger, part, 7));
        Assert.Equal((7, 8, 30), PlanSpellMath.Dice(finger, part, 9)); // no Higher-Level clause
        Assert.Equal("necrotic", part.Type);
        Assert.Equal("con", finger.SaveAbility);
        Assert.True(finger.HalfOnSuccess);
        Assert.Equal(1, finger.Targets);
    }

    [Fact]
    public void Entry_DisintegrateBothEditions_NothingOnASuccess()
    {
        foreach (var edition in Editions)
        {
            var spell = SpellTables.Of("disintegrate", edition)!;
            Assert.False(spell.HalfOnSuccess);
            Assert.Equal("dex", spell.SaveAbility);
            Assert.Equal(1, spell.Targets); // the 2014 record's 10-foot cube is the object clause; the override says no area
            var part = Assert.Single(spell.Damage);
            Assert.Equal((10, 6, 40), PlanSpellMath.Dice(spell, part, 6));
            Assert.Equal((13, 6, 40), PlanSpellMath.Dice(spell, part, 7)); // +3d6 per level
        }
    }

    [Fact]
    public void Entry_Particulars()
    {
        foreach (var edition in Editions)
        {
            var chain = SpellTables.Of("chain-lightning", edition)!;
            Assert.Equal(4, chain.Targets);
            Assert.Equal(5, PlanSpellMath.Targets(chain, 7));
            Assert.Equal(2, SpellTables.Of("flame-strike", edition)!.Targets); // 10-foot radius, not the 40-foot height
            Assert.Equal(2, SpellTables.Of("flame-strike", edition)!.Damage.Count);
            Assert.Equal(2, SpellTables.Of("ice-storm", edition)!.Damage.Count);
            Assert.Equal(2, SpellTables.Of("meteor-swarm", edition)!.Damage.Count);
            Assert.Equal(20, SpellTables.Of("fire-storm", edition)!.Targets);
            Assert.Equal(12, SpellTables.Of("sunburst", edition)!.Targets);
            Assert.All(SpellTables.Indexes(edition).Select(i => SpellTables.Of(i, edition)!), s => Assert.False(s.Concentration));
        }

        // Guiding Bolt, both editions, and 2014 Inflict Wounds are spell attacks; 2024 Inflict Wounds is a Constitution save.
        Assert.Equal(SpellDelivery.Attack, SpellTables.Of("guiding-bolt", "2014")!.Delivery);
        Assert.Equal(SpellDelivery.Attack, SpellTables.Of("guiding-bolt", "2024")!.Delivery);
        Assert.Equal(SpellDelivery.Attack, SpellTables.Of("inflict-wounds", "2014")!.Delivery);
        Assert.Equal(SpellDelivery.Save, SpellTables.Of("inflict-wounds", "2024")!.Delivery);

        // 2014 Flame Strike's upcast goes to the radiant part; 2024's goes to both.
        Assert.Equal([null, "1d6"], SpellTables.Of("flame-strike", "2014")!.Damage.Select(p => p.UpcastDice));
        Assert.Equal(["1d6", "1d6"], SpellTables.Of("flame-strike", "2024")!.Damage.Select(p => p.UpcastDice));
        Assert.Equal(["1d8", null], SpellTables.Of("ice-storm", "2014")!.Damage.Select(p => p.UpcastDice));
        Assert.Equal(["1d10", null], SpellTables.Of("ice-storm", "2024")!.Damage.Select(p => p.UpcastDice));
    }

    [Fact]
    public void Entry_EditionOnlySpells_AreNotInTheOtherEdition()
    {
        // Not in the 2014 SRD: Befuddlement, Dissonant Whispers. 2014 Freezing Sphere is wizard only, and both exist as records.
        foreach (var index in new[] { "befuddlement", "dissonant-whispers" })
        {
            Assert.False(HasRecord("2014", index));
            Assert.Null(SpellTables.Of(index, "2014"));
            Assert.NotNull(SpellTables.Of(index, "2024"));
        }

        Assert.True(HasRecord("2014", "freezing-sphere"));
        Assert.NotNull(SpellTables.Of("freezing-sphere", "2014"));
        Assert.True(HasRecord("2024", "freezing-sphere"));
    }

    [Fact]
    public void Tables_HoldNoHarmOrMoonbeamOrConcentrationSpell()
    {
        foreach (var edition in Editions)
        {
            var all = SpellTables.Indexes(edition).ToList();
            Assert.DoesNotContain("harm", all);
            Assert.DoesNotContain("moonbeam", all);
            Assert.DoesNotContain("call-lightning", all);
            Assert.DoesNotContain("spirit-guardians", all);
            Assert.DoesNotContain("sunbeam", all);
            Assert.DoesNotContain("scorching-ray", all); // the contract's wizard 2nd-level list is Shatter only
        }
    }

    // ---- P1: who knows what, and from which level ----

    private static IEnumerable<string> Labels(string archetype, int level, string edition) =>
        SpellTables.For(archetype, level, edition).Select(s => s.Label);

    public static IEnumerable<object[]> EveryArchetypeEditionLevel() =>
        Casters.Concat(NonCasters).SelectMany(a => Editions.SelectMany(e => Enumerable.Range(1, 20).Select(l => new object[] { a, e, l })));

    [Theory]
    [MemberData(nameof(EveryArchetypeEditionLevel))]
    public void For_NeverAboveTheCastersSlots_AndEveryNameIsOnTheClassList(string archetype, string edition, int level)
    {
        var spells = SpellTables.For(archetype, level, edition);
        var maxSlot = SpellTables.MaxSlotLevel(archetype, level);
        var arcanum = SpellTables.ArcanumLevel(archetype, level);
        foreach (var spell in spells)
        {
            var index = IndexOf(spell);
            var record = Record(edition, index); // exists in that edition's spell file
            Assert.Equal(spell.Label, record.GetProperty("name").GetString());
            if (spell.Pool is { } pool)
            {
                Assert.Equal("warlock", archetype);
                Assert.Equal($"arcanum:{spell.BaseLevel}", pool);
                Assert.Equal(spell.BaseLevel, spell.MaxLevel);
                Assert.True(spell.BaseLevel <= arcanum, $"{spell.Label} arcanum at level {level}");
            }
            else
            {
                Assert.True(spell.BaseLevel <= maxSlot, $"{archetype} {edition} {level}: {spell.Label} is above slot level {maxSlot}");
                Assert.Null(spell.Pool);
            }

            var classes = record.GetProperty("classes").EnumerateArray().Select(c => c.GetProperty("index").GetString()).ToList();
            var onList = classes.Contains(archetype);
            var viaSecrets = archetype == "bard" && level >= 10;
            Assert.True(onList || viaSecrets, $"{archetype} {edition} {level}: {spell.Label} is not on the {archetype} list ({string.Join(",", classes)}).");
        }

        if (NonCasters.Contains(archetype))
        {
            Assert.Empty(spells);
        }

        Assert.Equal(spells.Select(s => s.Label).Distinct().Count(), spells.Count);
        Assert.Equal(spells.Select(s => s.BaseLevel).Order(), spells.Select(s => s.BaseLevel)); // table order is by slot level
    }

    [Fact]
    public void For_UnknownArchetypeEditionOrLevel_IsEmpty()
    {
        Assert.Empty(SpellTables.For("artificer", 10, "2024"));
        Assert.Empty(SpellTables.For("wizard", 10, "2020"));
        Assert.Empty(SpellTables.For("wizard", 0, "2024"));
        Assert.Equal(Labels("wizard", 20, "2024"), Labels("wizard", 25, "2024"));
    }

    [Fact]
    public void For_SlotAndArcanumLevels_MatchTheClassTables()
    {
        // 5e-SRD-Levels.json, both editions: the highest spell slot level per class level, and when Mystic Arcanum starts.
        foreach (var edition in Editions)
        {
            var path = Path.Combine(CorrectedSrd.DefaultContentRoot, "5e-database", "v7.0.0", edition, "5e-SRD-Levels.json");
            using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
            var rows = doc.RootElement.EnumerateArray().Where(l => !l.TryGetProperty("subclass", out _)).ToList();
            foreach (var archetype in Casters)
            {
                var own = rows.Where(l => l.GetProperty("class").GetProperty("index").GetString() == archetype).ToList();
                Assert.Equal(20, own.Count);
                foreach (var row in own)
                {
                    var level = row.GetProperty("level").GetInt32();
                    var highest = row.GetProperty("spellcasting").EnumerateObject()
                        .Where(p => p.Name.StartsWith("spell_slots_level_", StringComparison.Ordinal) && p.Value.GetInt32() > 0)
                        .Select(p => int.Parse(p.Name[^1..]))
                        .DefaultIfEmpty(0).Max();
                    Assert.Equal(highest, SpellTables.MaxSlotLevel(archetype, level));
                }
            }

            var warlock = rows.Where(l => l.GetProperty("class").GetProperty("index").GetString() == "warlock").ToList();
            foreach (var row in warlock)
            {
                var level = row.GetProperty("level").GetInt32();
                var arcana = row.GetProperty("features").EnumerateArray()
                    .Select(f => f.GetProperty("index").GetString()!).Where(i => i.Contains("arcanum", StringComparison.Ordinal)).ToList();
                // A level that grants an arcanum spell is the first level its table gives.
                var expected = SpellTables.ArcanumLevel("warlock", level);
                var previous = SpellTables.ArcanumLevel("warlock", level - 1);
                Assert.Equal(arcana.Count > 0, expected > previous);
            }
        }
    }

    [Fact]
    public void For_Wizard_ClassTable()
    {
        // Contract P1: Burning Hands, Thunderwave, Magic Missile and Shield at 1; Shatter at 3; Fireball and Lightning Bolt at 5;
        // Blight 7; Cone of Cold 9; Chain Lightning and Disintegrate at 11 with 2014 Freezing Sphere or 2024 Circle of Death;
        // Finger of Death 13; Sunburst at 15 (2024 adds Befuddlement); Meteor Swarm at 17.
        Assert.Equal(["Burning Hands", "Thunderwave", "Magic Missile", "Shield"], Labels("wizard", 1, "2014"));
        Assert.Equal(["Burning Hands", "Thunderwave", "Magic Missile", "Shield"], Labels("wizard", 2, "2024"));
        Assert.Contains("Shatter", Labels("wizard", 3, "2014"));
        Assert.DoesNotContain("Shatter", Labels("wizard", 2, "2014"));
        Assert.Equal(["Fireball", "Lightning Bolt"], Labels("wizard", 5, "2024").Where(l => l is "Fireball" or "Lightning Bolt"));
        Assert.DoesNotContain("Fireball", Labels("wizard", 4, "2014"));
        Assert.Contains("Blight", Labels("wizard", 7, "2024"));
        Assert.Contains("Cone of Cold", Labels("wizard", 9, "2014"));
        Assert.Equal(["Chain Lightning", "Disintegrate", "Freezing Sphere"], Labels("wizard", 11, "2014").Where(l => l is "Chain Lightning" or "Disintegrate" or "Freezing Sphere" or "Circle of Death"));
        Assert.Equal(["Chain Lightning", "Disintegrate", "Circle of Death"], Labels("wizard", 11, "2024").Where(l => l is "Chain Lightning" or "Disintegrate" or "Freezing Sphere" or "Circle of Death"));
        Assert.Contains("Finger of Death", Labels("wizard", 13, "2014"));
        Assert.Contains("Sunburst", Labels("wizard", 15, "2014"));
        Assert.DoesNotContain("Befuddlement", Labels("wizard", 20, "2014"));
        Assert.Contains("Befuddlement", Labels("wizard", 15, "2024"));
        Assert.DoesNotContain("Befuddlement", Labels("wizard", 14, "2024"));
        Assert.Contains("Meteor Swarm", Labels("wizard", 17, "2014"));
        Assert.DoesNotContain("Meteor Swarm", Labels("wizard", 16, "2024"));
        Assert.DoesNotContain("Fire Storm", Labels("wizard", 20, "2024"));
        Assert.DoesNotContain("Scorching Ray", Labels("wizard", 20, "2024"));
    }

    [Fact]
    public void For_Sorcerer_DiffersFromTheWizardAsContractP1Says()
    {
        // 2014: no Freezing Sphere, Circle of Death at 6th. 2024: Freezing Sphere is on the list. Fire Storm at 7th in both.
        // No Befuddlement.
        Assert.DoesNotContain("Freezing Sphere", Labels("sorcerer", 20, "2014"));
        Assert.Contains("Circle of Death", Labels("sorcerer", 11, "2014"));
        Assert.Contains("Freezing Sphere", Labels("sorcerer", 11, "2024"));
        Assert.Contains("Circle of Death", Labels("sorcerer", 11, "2024"));
        foreach (var edition in Editions)
        {
            Assert.Contains("Fire Storm", Labels("sorcerer", 13, edition));
            Assert.DoesNotContain("Fire Storm", Labels("sorcerer", 12, edition));
            Assert.DoesNotContain("Befuddlement", Labels("sorcerer", 20, edition));
            Assert.Contains("Shield", Labels("sorcerer", 1, edition));
        }
    }

    [Fact]
    public void For_Warlock_PactSlotsAndArcanum()
    {
        // 2014 Shatter at pact 2nd (level 3); Blight from pact 4th (level 7); Circle of Death arcanum:6 at 11, Finger of Death
        // arcanum:7 at 13, 2024 Befuddlement arcanum:8 at 15; nothing at 9th.
        Assert.Empty(SpellTables.For("warlock", 2, "2014"));
        Assert.Equal(["Shatter"], Labels("warlock", 3, "2014"));
        Assert.DoesNotContain(SpellTables.For("warlock", 20, "2024"), s => s.Label == "Shatter"); // not on the 2024 warlock list
        Assert.Empty(SpellTables.For("warlock", 6, "2024"));
        Assert.Equal(["Blight"], Labels("warlock", 7, "2024"));
        Assert.Equal(["Shatter", "Blight"], Labels("warlock", 10, "2014"));

        var at11 = SpellTables.For("warlock", 11, "2014").Single(s => s.Pool is not null);
        Assert.Equal(("Circle of Death", "arcanum:6", 6), (at11.Label, at11.Pool, at11.MaxLevel));
        Assert.Equal(6, at11.BaseLevel);
        Assert.Equal((8, 6), (PlanSpellMath.Dice(at11, at11.Damage.Single(), 6).Count, PlanSpellMath.Dice(at11, at11.Damage.Single(), 6).Sides));

        var arcana13 = SpellTables.For("warlock", 13, "2024").Where(s => s.Pool is not null).Select(s => (s.Label, s.Pool)).ToList();
        Assert.Equal([("Circle of Death", "arcanum:6"), ("Finger of Death", "arcanum:7")], arcana13);
        Assert.DoesNotContain(SpellTables.For("warlock", 14, "2014"), s => s.Pool == "arcanum:8");
        Assert.Equal([("Circle of Death", "arcanum:6"), ("Finger of Death", "arcanum:7"), ("Befuddlement", "arcanum:8")],
            SpellTables.For("warlock", 15, "2024").Where(s => s.Pool is not null).Select(s => (s.Label, s.Pool)));
        Assert.Equal(2, SpellTables.For("warlock", 20, "2014").Count(s => s.Pool is not null));
        Assert.DoesNotContain(SpellTables.For("warlock", 20, "2024"), s => s.BaseLevel == 9);
        Assert.DoesNotContain(SpellTables.For("warlock", 20, "2024"), s => s.Label == "Weird");
    }

    [Fact]
    public void For_Cleric_Druid_Bard_ClassTables()
    {
        Assert.Equal(["Guiding Bolt", "Inflict Wounds"], Labels("cleric", 1, "2014"));
        Assert.Equal(["Guiding Bolt", "Inflict Wounds"], Labels("cleric", 4, "2024"));
        Assert.Equal(["Guiding Bolt", "Inflict Wounds", "Flame Strike"], Labels("cleric", 9, "2014"));
        Assert.Equal(["Guiding Bolt", "Inflict Wounds", "Flame Strike", "Fire Storm"], Labels("cleric", 13, "2014"));
        Assert.Equal(["Guiding Bolt", "Inflict Wounds", "Flame Strike", "Fire Storm", "Sunburst"], Labels("cleric", 20, "2024"));
        Assert.DoesNotContain("Sunburst", Labels("cleric", 20, "2014"));
        Assert.DoesNotContain("Harm", Labels("cleric", 20, "2024"));

        Assert.Equal(["Thunderwave"], Labels("druid", 1, "2014"));
        Assert.Equal(["Thunderwave", "Blight", "Ice Storm"], Labels("druid", 7, "2024"));
        Assert.Contains("Cone of Cold", Labels("druid", 9, "2024"));
        Assert.DoesNotContain("Cone of Cold", Labels("druid", 20, "2014"));
        Assert.Contains("Fire Storm", Labels("druid", 13, "2014"));
        Assert.Contains("Sunburst", Labels("druid", 15, "2014"));
        Assert.DoesNotContain("Befuddlement", Labels("druid", 20, "2014"));
        Assert.Equal(["Sunburst", "Befuddlement"], Labels("druid", 15, "2024").Where(l => l is "Sunburst" or "Befuddlement"));
        Assert.DoesNotContain("Moonbeam", Labels("druid", 20, "2024"));

        Assert.Equal(["Thunderwave"], Labels("bard", 1, "2014"));
        Assert.Equal(["Thunderwave", "Dissonant Whispers"], Labels("bard", 1, "2024"));
        Assert.Equal(["Thunderwave", "Shatter"], Labels("bard", 3, "2014"));
        Assert.Equal(["Thunderwave", "Dissonant Whispers", "Shatter"], Labels("bard", 9, "2024"));
        Assert.Equal(["Thunderwave", "Shatter"], Labels("bard", 9, "2014"));
    }

    [Fact]
    public void For_BardMagicalSecrets_2014Picks_2024WizardDamageOptions()
    {
        // 2014: Fireball and Cone of Cold at 10, Disintegrate and Finger of Death at 14, Meteor Swarm and Sunburst at 18.
        Assert.Equal(["Thunderwave", "Shatter", "Fireball", "Cone of Cold"], Labels("bard", 10, "2014"));
        Assert.Equal(["Thunderwave", "Shatter", "Fireball", "Cone of Cold", "Disintegrate", "Finger of Death"], Labels("bard", 14, "2014"));
        Assert.DoesNotContain("Meteor Swarm", Labels("bard", 17, "2014"));
        Assert.Equal(["Thunderwave", "Shatter", "Fireball", "Cone of Cold", "Disintegrate", "Finger of Death", "Sunburst", "Meteor Swarm"], Labels("bard", 18, "2014"));

        // 2024: from 10, the 2024 wizard's damage options of castable levels (Shield is not a damage option).
        Assert.DoesNotContain("Fireball", Labels("bard", 9, "2024"));
        var at10 = Labels("bard", 10, "2024").ToList();
        Assert.Equal(["Thunderwave", "Dissonant Whispers", "Burning Hands", "Magic Missile", "Shatter", "Fireball", "Lightning Bolt", "Blight", "Cone of Cold"], at10);
        Assert.DoesNotContain("Shield", Labels("bard", 20, "2024"));
        Assert.Contains("Meteor Swarm", Labels("bard", 17, "2024"));
        Assert.Contains("Befuddlement", Labels("bard", 15, "2024"));
        Assert.Equal(1, Labels("bard", 20, "2024").Count(l => l == "Befuddlement"));
        Assert.DoesNotContain("Freezing Sphere", Labels("bard", 20, "2024")); // not on the 2024 wizard table
    }

    [Fact]
    public void For_PaladinRangerAndMartials_HaveNoDamageOptions()
    {
        foreach (var archetype in NonCasters)
        {
            foreach (var edition in Editions)
            {
                Assert.Empty(SpellTables.For(archetype, 20, edition));
            }
        }
    }

    [Fact]
    public void For_ShieldIsWizardAndSorcererOnly_FromFirstLevel()
    {
        foreach (var edition in Editions)
        {
            foreach (var archetype in Casters)
            {
                var shield = SpellTables.For(archetype, 20, edition).Where(s => s.Use == SpellUse.Shield).ToList();
                Assert.Equal(archetype is "wizard" or "sorcerer" ? 1 : 0, shield.Count);
            }

            var spell = SpellTables.For("wizard", 1, edition).Single(s => s.Use == SpellUse.Shield);
            Assert.Equal((1, 5, CastTime.Reaction), (spell.BaseLevel, spell.AcBonus, spell.CastingTime));
        }
    }
}
