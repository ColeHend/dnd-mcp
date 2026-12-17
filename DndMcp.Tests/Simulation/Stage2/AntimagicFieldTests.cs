using System.Text.Json;
using DndMcp.Domain.Simulation;
using DndMcp.Domain.Simulation.Archetypes;
using DndMcp.Tests.Srd.Combatants;
using Xunit;

namespace DndMcp.Tests.Simulation.Stage2;

/// <summary>
/// Lane ANTI, builder A2 (contract 4.3b A2.1-A2.7): the field engine. Coverage and field state, the spell gate (check and
/// full, PC and monster sites), ongoing spells tested once per field, anchors that move or end, magic items and magical
/// quality, and 2014 Antimagic Susceptibility. The rate of the cast check is <see cref="AntimagicStatisticalTests"/>'.
/// </summary>
public sealed class AntimagicFieldTests
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    private const string FighterBuild =
        """
        { "name": "Guard", "edition": "2024", "level": 5, "abilities": {"str": 18, "dex": 12, "con": 16},
          "attacks": [{ "name": "Greatsword", "count": 2, "damage": "2d6", "damage_type": "slashing", "properties": ["melee", "heavy", "two-handed"] }] }
        """;

    private const string SaveBuild =
        """
        { "name": "Hexer", "edition": "2024", "level": 5, "abilities": {"cha": 18},
          "attacks": [{ "name": "Club", "damage": "1d4", "damage_type": "bludgeoning", "properties": ["melee"] }],
          "modifiers": [{ "kind": "save_effect", "name": "Word of Pain", "ability": "wis", "dc": 15, "dice": "6d8", "type": "psychic" }] }
        """;

    internal static SimulationSpec Spec(IReadOnlyList<SimulationCombatant> party, IReadOnlyList<SimulationCombatant> enemies, string? antimagic,
                                        string edition = "2024", int iterations = 200) => new()
    {
        Party = party,
        Enemies = enemies,
        Iterations = iterations,
        Edition = edition,
        Antimagic = antimagic is null ? null : JsonSerializer.Deserialize<AntimagicSpec>(antimagic, Json),
    };

    internal static SimulationCombatant Arch(string archetype, int level, string edition = "2024", string? name = null, string? position = null) =>
        new(new CombatantSpec { Name = name, Archetype = archetype, Level = level, Edition = edition, Position = position });

    private static SimulationCombatant Guard(string name, string? position = null) => SimKit.Pc(FighterBuild, hp: 60, ac: 18, name: name, position: position);

    private static SimulationCombatant Monster(string edition, string index, string? name = null, string? position = null, int? hp = null) =>
        new(new CombatantSpec { Name = name, Monster = CorrectedSrd.Shipped.StatBlock(edition, index).Name, Position = position, Hp = hp },
            CorrectedSrd.Shipped.StatBlock(edition, index));

    private static SimulationCombatant Ogre(string? name = null, string? position = null, int? hp = null) => Monster("2024", "ogre", name, position, hp);

    private static List<string> Turn(Fight fight, Creature c)
    {
        var log = new CombatLog(1_000_000);
        var seed = fight.PeekNextDraw();
        fight.Begin(seed, log);
        fight.TakeTurn(c);
        return [.. log.Finish(string.Empty).Split('\n')];
    }

    private static string Logged(Fight fight, Action act, ulong seed)
    {
        var log = new CombatLog(1_000_000);
        fight.Begin(seed, log);
        act();
        return log.Finish(string.Empty);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // A2.1, A2.2 coverage and field state.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// A field carried by a front-liner covers it, its own line and the other side's front line (melee contact), never
    /// either back line.
    /// </summary>
    [Fact]
    public void Coverage_ACarriedField_CoversItsLineAndTheOtherFrontLine()
    {
        var fight = Scripted.Begin(Spec([Guard("Guard"), Guard("Archer", "back")], [Ogre("Carrier"), Ogre("Brute"), Ogre("Shaman", "back")],
            """{"fields": [{"kind": "full", "carried_by": "Carrier"}]}"""));

        Assert.True(fight.StateOf(fight.Named("Carrier")).Full);
        Assert.True(fight.StateOf(fight.Named("Brute")).Full);
        Assert.True(fight.StateOf(fight.Named("Guard")).Full);
        Assert.False(fight.StateOf(fight.Named("Archer")).Any);
        Assert.False(fight.StateOf(fight.Named("Shaman")).Any);
    }

    /// <summary>
    /// A back-line carrier covers its own back line only, until its side's front line falls: then enemy melee can reach it
    /// (melee contact) and the other side's front line is covered too; a dead creature is not covered.
    /// </summary>
    [Fact]
    public void Coverage_ABackLineAnchor_ReachesTheOtherFrontLine_OnceItsFrontLineFalls()
    {
        var fight = Scripted.Begin(Spec([Guard("Guard")], [Ogre("Brute"), Ogre("Carrier", "back")],
            """{"fields": [{"kind": "check", "dc": 15, "carried_by": "Carrier"}]}"""));
        var guard = fight.Named("Guard");
        var brute = fight.Named("Brute");
        Assert.Equal(15, fight.StateOf(fight.Named("Carrier")).Dc);
        Assert.False(fight.StateOf(guard).Any);
        Assert.False(fight.StateOf(brute).Any);

        fight.ApplyDamage(guard, brute, Scripted.Damage(500), magical: false, silvered: false, adamantine: false, crit: false, halve: false);

        Assert.Equal(15, fight.StateOf(guard).Dc);
        Assert.False(fight.StateOf(brute).Any);
    }

    [Theory]
    [InlineData("all", true, true)]
    [InlineData("party", true, false)]
    [InlineData("enemies", false, true)]
    public void Coverage_Covers_TakesItsSide(string covers, bool party, bool enemies)
    {
        var fight = Scripted.Begin(Spec([Guard("Guard", "back")], [Ogre(position: "back")], $$"""{"fields": [{"kind": "full", "covers": "{{covers}}"}]}"""));

        Assert.Equal(party, fight.StateOf(fight.Named("Guard")).Full);
        Assert.Equal(enemies, fight.StateOf(fight.Named("Ogre")).Full);
    }

    /// <summary>Two converging check fields make a full field where both cover; one gives its DC; a non-converging pair gives the higher DC; full wins over check.</summary>
    [Theory]
    [InlineData("""[{"kind": "check", "dc": 12, "converge": true, "covers": "all"}, {"kind": "check", "dc": 15, "converge": true, "covers": "all"}]""", true, 0)]
    [InlineData("""[{"kind": "check", "dc": 12, "converge": true, "covers": "all"}, {"kind": "check", "dc": 15, "converge": true, "covers": "enemies"}]""", false, 12)]
    [InlineData("""[{"kind": "check", "dc": 12, "covers": "all"}, {"kind": "check", "dc": 15, "covers": "all"}]""", false, 15)]
    [InlineData("""[{"kind": "check", "dc": 12, "covers": "all"}, {"kind": "full", "covers": "all"}]""", true, 0)]
    public void FieldState_ConvergingChecksMakeFull_ElseTheHighestDc(string fields, bool full, int dc)
    {
        var fight = Scripted.Begin(Spec([Guard("Guard")], [Ogre()], $$"""{"fields": {{fields}}}"""));

        var state = fight.StateOf(fight.Named("Guard"));
        Assert.Equal(full, state.Full);
        Assert.Equal(dc, state.Dc);
    }

    /// <summary>The field factor: 0 for a covered caster or a covered target in full; P(d20 + mod ≥ DC) in check; 1 elsewhere.</summary>
    [Fact]
    public void SpellFactor_IsZeroInFull_AndThePassChanceInCheck()
    {
        var fight = Scripted.Begin(Spec([Arch("cleric", 8, name: "Cleric", position: "back"), Guard("Guard")], [Ogre("Carrier"), Ogre("Shaman", "back")],
            """{"fields": [{"kind": "full", "carried_by": "Carrier"}, {"kind": "check", "dc": 15, "covers": "party"}]}"""));
        var cleric = fight.Named("Cleric");

        Assert.Equal(0, fight.SpellFactor(cleric, fight.Named("Carrier")));
        Assert.Equal(0.55, fight.SpellFactor(cleric, fight.Named("Shaman")), 10); // the cleric is in the DC 15 check: Wis +5 passes on 10+
        Assert.Equal(0, fight.SpellFactor(fight.Named("Guard"), fight.Named("Shaman")));
    }

    /// <summary>
    /// A creature at 0 HP still lies inside the field that covered its place (AT1): only the dead leave it. A field's
    /// coverage of the other front line still needs a standing front-liner on its own side to be out of contact.
    /// </summary>
    [Fact]
    public void Coverage_ADownedCreature_StaysInsideItsField()
    {
        var fight = Scripted.Begin(Spec([Guard("Guard")], [Ogre("Carrier")], """{"fields": [{"kind": "full", "carried_by": "Carrier"}]}"""));
        var guard = fight.Named("Guard");
        guard.Hp = 0;
        guard.Down = true;

        Assert.True(fight.StateOf(guard).Full);
    }

    /// <summary>A downed front-liner inside a full field is not offered a healing spell; the bard outside heals no one (and with no field it does).</summary>
    [Fact]
    public void Heal_ADownedAllyInAFullField_IsNotHealed()
    {
        var lines = DownedGuardTurn("""{"fields": [{"kind": "full", "carried_by": "Carrier"}]}""", out var guard, out _);

        Assert.DoesNotContain(lines, l => l.Contains("regains", StringComparison.Ordinal));
        Assert.Equal(0, guard.Hp);

        var open = DownedGuardTurn("""{"fields": [{"kind": "full", "covers": "enemies"}]}""", out var healed, out _);
        Assert.Contains(open, l => l.Contains("regains", StringComparison.Ordinal));
        Assert.True(healed.Hp > 0);
    }

    /// <summary>A downed front-liner inside a check field gets its heal only through the DC check: at DC 30 it fails, and the slot is spent.</summary>
    [Fact]
    public void Heal_ADownedAllyInACheckField_TakesTheCheck()
    {
        var lines = DownedGuardTurn("""{"fields": [{"kind": "check", "dc": 30, "carried_by": "Carrier"}]}""", out var guard, out var fight);

        Assert.True(lines.Any(l => l.Contains("cast check", StringComparison.Ordinal) && l.Contains("vs DC 30", StringComparison.Ordinal)), string.Join("\n", lines));
        Assert.DoesNotContain(lines, l => l.Contains("regains", StringComparison.Ordinal));
        Assert.Equal(0, guard.Hp);
        Assert.Equal(1, fight.Antimagic!.FailedChecks);
    }

    /// <summary>A back-line bard (outside every field) on its turn while the Guard lies at 0 HP in the front line, inside the carrier's field.</summary>
    private static List<string> DownedGuardTurn(string antimagic, out Creature guard, out Fight fight)
    {
        fight = Scripted.Begin(Spec([Arch("bard", 8, name: "Bard", position: "back"), Guard("Guard")], [Ogre("Carrier", hp: 500)], antimagic));
        var log = new CombatLog(1_000_000);
        fight.Begin(3, log);
        guard = fight.Named("Guard");
        guard.Hp = 0;
        guard.Down = true;
        Assert.False(fight.StateOf(fight.Named("Bard")).Any);
        fight.TakeTurn(fight.Named("Bard"));
        return [.. log.Finish(string.Empty).Split('\n')];
    }

    // ------------------------------------------------------------------------------------------------------------------
    // A2.4 the gate: check.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// A failed check (DC 30: the cleric's +5 never reaches it) has no effect, and the slot and the Action stay spent. The
    /// seam values the spell at 1 so the policy still casts it.
    /// </summary>
    [Fact]
    public void Check_AFailedCheck_SpendsTheSlotAndTheAction_AndDoesNothing()
    {
        var fight = Scripted.Begin(Spec([Arch("cleric", 8, name: "Cleric")], [Ogre(hp: 500)], """{"fields": [{"kind": "check", "dc": 30, "covers": "all"}]}"""));
        fight.SpellFactorOverride = (_, _) => 1;
        var cleric = fight.Named("Cleric");
        var ogre = fight.Named("Ogre");
        var slots = Enumerable.Range(1, 4).Sum(l => fight.SlotsLeft(cleric, l));

        var lines = Turn(fight, cleric);

        Assert.Contains(lines, l => l.Contains("cast check", StringComparison.Ordinal) && l.Contains("fails", StringComparison.Ordinal));
        Assert.True(Enumerable.Range(1, 4).Sum(l => fight.SlotsLeft(cleric, l)) < slots);
        Assert.Equal(500, ogre.Hp);
        Assert.True(fight.Antimagic!.FailedChecks >= 1);
        Assert.DoesNotContain(lines, l => l.Contains("Mace (", StringComparison.Ordinal));
    }

    /// <summary>A cantrip is checked too: a wizard with only Fire Bolt, in a DC 30 field, makes no attack roll and one failed check a turn.</summary>
    [Fact]
    public void Check_ACantripIsChecked()
    {
        var fight = TraitKit.Begin(Spec([Arch("wizard", 5)], [Ogre(hp: 500)], """{"fields": [{"kind": "check", "dc": 30, "covers": "all"}]}"""),
            TraitKit.ForAll(ArchetypeTraits.None));
        fight.SpellFactorOverride = (_, _) => 1;

        var lines = Turn(fight, fight.Named("Wizard"));

        Assert.Single(lines, l => l.Contains("cast check (cantrip)", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.TrimStart().StartsWith("Fire Bolt (", StringComparison.Ordinal));
        Assert.Equal(1, fight.Antimagic!.FailedChecks);
    }

    /// <summary>A spell from outside at a creature in a check field is checked at that field's DC; the caster's own state is none.</summary>
    [Fact]
    public void Check_ASpellFromOutsideAtACoveredTarget_IsChecked()
    {
        var fight = TraitKit.Begin(Spec([Arch("wizard", 5, position: "back")], [Ogre("Carrier", hp: 500)], """{"fields": [{"kind": "check", "dc": 30, "carried_by": "Carrier"}]}"""),
            TraitKit.ForAll(ArchetypeTraits.None));
        fight.SpellFactorOverride = (_, _) => 1;
        var wizard = fight.Named("Wizard");
        Assert.False(fight.StateOf(wizard).Any);

        var lines = Turn(fight, wizard);

        Assert.Single(lines, l => l.Contains("vs DC 30", StringComparison.Ordinal));
        Assert.Equal(500, fight.Named("Carrier").Hp);
    }

    /// <summary>
    /// An area spell partly inside a check field gets one check for the whole spell: a failure fails all of it (the list
    /// stays whole, nothing resolves), a pass lets every target in; a creature inside a full field drops out with no die.
    /// </summary>
    [Fact]
    public void Gate_AnAreaPartlyInside_OneCheck_AllOrNothing()
    {
        var fight = Scripted.Begin(Spec([Arch("wizard", 5, name: "Wizard", position: "back")], [Ogre("Carrier"), Ogre("Shaman", "back")],
            """{"fields": [{"kind": "check", "dc": 30, "carried_by": "Carrier"}]}"""));
        var wizard = fight.Named("Wizard");
        var targets = new List<Creature> { fight.Named("Carrier"), fight.Named("Shaman") };
        var info = new SpellCastInfo(3, SpellCastKind.Damage, 0, true, true, -1, null);

        Assert.Equal(SpellGate.Fails, fight.GateSpell(wizard, targets, info));
        Assert.Equal(2, targets.Count);
        Assert.Equal(1, fight.Antimagic!.FailedChecks);

        var full = Scripted.Begin(Spec([Arch("wizard", 5, name: "Wizard", position: "back")], [Ogre("Carrier"), Ogre("Shaman", "back")],
            """{"fields": [{"kind": "full", "carried_by": "Carrier"}]}"""));
        var inside = new List<Creature> { full.Named("Carrier"), full.Named("Shaman") };
        var draw = full.PeekNextDraw();
        Assert.Equal(SpellGate.Resolves, full.GateSpell(full.Named("Wizard"), inside, info));
        Assert.Equal([full.Named("Shaman")], inside);
        Assert.Equal(draw, full.PeekNextDraw());
    }

    /// <summary>A 2014 level 5 warlock's two Eldritch Blast beams make one check: at DC 30 neither beam is rolled; at DC 1 both are, after one check.</summary>
    [Theory]
    [InlineData(30, 0)]
    [InlineData(1, 2)]
    public void Check_TwoBeams_OneCheck(int dc, int beams)
    {
        var fight = TraitKit.Begin(Spec([Arch("warlock", 5, edition: "2014")], [Ogre(hp: 500)], $$"""{"fields": [{"kind": "check", "dc": {{dc}}, "covers": "all"}]}""", edition: "2014"),
            TraitKit.ForAll(ArchetypeTraits.None));
        fight.SpellFactorOverride = (_, _) => 1;

        var lines = Turn(fight, fight.Named("Warlock"));

        Assert.Single(lines, l => l.Contains("cast check", StringComparison.Ordinal));
        Assert.Equal(beams, lines.Count(l => l.TrimStart().StartsWith("Eldritch Blast (", StringComparison.Ordinal)));
    }

    // ------------------------------------------------------------------------------------------------------------------
    // A2.4 the gate: full.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>A fully covered wizard casts nothing: its Fire Bolt queue is worth 0, it attacks with its Dagger, and Shield is not offered.</summary>
    [Fact]
    public void Full_AWizardCastsNothing_NoShield_AndTakesItsDagger()
    {
        var fight = Scripted.Begin(Spec([Arch("wizard", 5, name: "Wizard"), Guard("Guard")], [Ogre(hp: 500)], """{"fields": [{"kind": "full", "covers": "party"}]}"""));
        var wizard = fight.Named("Wizard");
        var slots = fight.SlotsLeft(wizard, 1);

        var lines = Turn(fight, wizard);

        Assert.DoesNotContain(lines, l => l.Contains("casts", StringComparison.Ordinal) || l.Contains("Fire Bolt (", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.TrimStart().StartsWith("Dagger (", StringComparison.Ordinal));
        Assert.False(fight.Parried(wizard, melee: true, total: 15, ac: 13));
        Assert.Equal(slots, fight.SlotsLeft(wizard, 1));
    }

    /// <summary>A fully covered 2024 Lich falls back to its non-spell actions: no spell, no magical gaze, ever.</summary>
    [Fact]
    public void Full_TheLich_FallsBackToNonSpellActions()
    {
        var spec = Spec([Guard("Guard"), Guard("Archer", "back")], [Monster("2024", "lich")], """{"fields": [{"kind": "full", "covers": "enemies"}]}""");
        var fight = Scripted.Begin(spec);
        var lich = fight.Named("Lich");
        var refused = lich.T.Actions.Concat(lich.T.LegendaryActions).Where(a => a.IsSpell || (a.Magical && !a.IsAttack)).Select(a => a.Name).ToList();
        Assert.NotEmpty(refused);

        for (ulong seed = 1; seed <= 10; seed++)
        {
            var log = new CombatLog(1_000_000);
            new Fight(SimulationPreparation.Prepare(spec).Setup).Run(seed, log);
            var text = log.Finish(string.Empty);
            Assert.All(refused, name => Assert.DoesNotContain($"  {name} ", text, StringComparison.Ordinal));
            Assert.Contains("Eldritch Burst", text, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// A fully covered 2014 Mummy never uses Dreadful Glare (a magical non-spell save, S42/S50) even at an uncovered
    /// back-liner, and still makes its Rotting Fist attack. Its Glare compiles as a Magical save action.
    /// </summary>
    [Fact]
    public void Full_TheMummy_NoDreadfulGlare_StillItsRottingFist()
    {
        var spec = Spec([Guard("Guard"), Guard("Archer", "back")], [Monster("2014", "mummy")], """{"fields": [{"kind": "full", "carried_by": "Mummy"}]}""", edition: "2014");
        var mummy = Scripted.Begin(spec).Named("Mummy");
        var glare = Assert.Single(mummy.T.Actions, a => a.Name == "Dreadful Glare");
        Assert.True(glare.Magical && glare.IsSave && !glare.IsSpell);

        var fist = 0;
        for (ulong seed = 1; seed <= 10; seed++)
        {
            var log = new CombatLog(1_000_000);
            new Fight(SimulationPreparation.Prepare(spec).Setup).Run(seed, log);
            var text = log.Finish(string.Empty);
            Assert.DoesNotContain("Dreadful Glare", text, StringComparison.Ordinal);
            fist += text.Split('\n').Count(l => l.TrimStart().StartsWith("Rotting Fist vs", StringComparison.Ordinal));
        }

        Assert.True(fist > 0);
    }

    /// <summary>A monster's magical non-spell save does not affect a creature inside a full field: the Mummy outside glares only at the uncovered.</summary>
    [Fact]
    public void Full_AMonstersMagicalSave_SkipsTheCovered()
    {
        var spec = Spec([Guard("Guard"), Guard("Archer", "back")], [Monster("2014", "mummy", position: "back")],
            """{"fields": [{"kind": "full", "covers": "party"}]}""", edition: "2014");
        for (ulong seed = 1; seed <= 10; seed++)
        {
            var log = new CombatLog(1_000_000);
            new Fight(SimulationPreparation.Prepare(spec).Setup).Run(seed, log);
            Assert.DoesNotContain("Dreadful Glare (DC", log.Finish(string.Empty), StringComparison.Ordinal);
        }
    }

    /// <summary>A fully covered build does not use its save effect (magical by default, the trap); outside a field it does.</summary>
    [Fact]
    public void Full_ABuildsDefaultMagicalSaveEffect_IsNotUsed()
    {
        var hexer = SimKit.Pc(SaveBuild, hp: 40, ac: 14, name: "Hexer");
        var covered = Scripted.Begin(Spec([hexer], [Ogre(hp: 500)], """{"fields": [{"kind": "full", "covers": "party"}]}"""));
        var open = Scripted.Begin(Spec([hexer], [Ogre(hp: 500)], """{"fields": [{"kind": "full", "covers": "enemies"}, {"kind": "check", "dc": 1, "covers": "party"}]}"""));

        Assert.DoesNotContain(Turn(covered, covered.Named("Hexer")), l => l.Contains("Word of Pain", StringComparison.Ordinal));
        Assert.Contains(Turn(open, open.Named("Hexer")), l => l.Contains("Club (", StringComparison.Ordinal));
        var free = Scripted.Begin(Spec([hexer], [Ogre(hp: 500)], """{"fields": [{"kind": "check", "dc": 1, "covers": "all"}]}"""));
        Assert.Contains(Turn(free, free.Named("Hexer")), l => l.Contains("casts Word of Pain", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------------------------------------------------------
    // A2.5 ongoing spells.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// An ongoing instance is tested once per field: a failure (DC 30) suppresses it there with no second die; a creature
    /// of another field is tested again; a full field suppresses it with no die; a cast check made under a field counts
    /// as its test.
    /// </summary>
    [Fact]
    public void Ongoing_TestedOncePerField_AFailureSuppressesOnlyThatField()
    {
        var fight = Scripted.Begin(Spec([Arch("cleric", 8, name: "Cleric", position: "back")], [Ogre("Front"), Ogre("Back", "back"), Ogre("Walled", "back")],
            """{"fields": [{"kind": "check", "dc": 30, "carried_by": "Front"}, {"kind": "check", "dc": 1, "carried_by": "Back"}]}"""));
        var cleric = fight.Named("Cleric");
        var front = fight.Named("Front");
        var back = fight.Named("Back");

        Assert.False(fight.OngoingWorks(cleric, 77, front, "Spirit Guardians", fromCaster: true));
        var draw = fight.PeekNextDraw();
        Assert.False(fight.OngoingWorks(cleric, 77, front, "Spirit Guardians", fromCaster: true));
        Assert.Equal(draw, fight.PeekNextDraw());

        Assert.True(fight.OngoingWorks(cleric, 77, back, "Spirit Guardians", fromCaster: true)); // the second field: tested, and passed
        Assert.NotEqual(draw, fight.PeekNextDraw());
        draw = fight.PeekNextDraw();
        Assert.True(fight.OngoingWorks(cleric, 77, back, "Spirit Guardians", fromCaster: true));
        Assert.Equal(draw, fight.PeekNextDraw());

        // A new instance whose cast check passed under the DC 30 field (CastPassed): that check was its test.
        cleric.FieldState!.CastPassed = 1;
        fight.BindCastTest(cleric, 78, "Spirit Guardians");
        Assert.True(fight.OngoingWorks(cleric, 78, front, "Spirit Guardians", fromCaster: true));
        Assert.Equal(draw, fight.PeekNextDraw());
        Assert.Equal(["Spirit Guardians"], fight.Antimagic!.OngoingNames);
        Assert.True(fight.Antimagic.OngoingSuppressed[0]);
    }

    /// <summary>A full field suppresses an ongoing spell with no test; from a fully covered caster, an aura works nowhere.</summary>
    [Fact]
    public void Ongoing_AFullField_SuppressesWithNoTest()
    {
        var fight = Scripted.Begin(Spec([Arch("cleric", 8, name: "Cleric"), Guard("Archer", "back")], [Ogre("Carrier"), Ogre("Back", "back")],
            """{"fields": [{"kind": "full", "carried_by": "Carrier"}]}"""));
        var cleric = fight.Named("Cleric");
        var draw = fight.PeekNextDraw();

        Assert.False(fight.OngoingWorks(cleric, 5, fight.Named("Carrier"), "Spirit Guardians", fromCaster: true));
        Assert.False(fight.OngoingWorks(cleric, 5, fight.Named("Back"), "Spirit Guardians", fromCaster: true)); // the caster is covered
        Assert.True(fight.OngoingWorks(cleric, 6, fight.Named("Archer"), "Bless", fromCaster: false)); // Bless on an uncovered ally
        Assert.Equal(draw, fight.PeekNextDraw());
    }

    /// <summary>Bless follows the same rule: on a creature in a failed check field its die is not rolled; the result line names it as suppressed.</summary>
    [Fact]
    public void Ongoing_Bless_IsSuppressedInAFailedField()
    {
        var fight = Scripted.Begin(Spec([Arch("cleric", 8, name: "Cleric", position: "back"), Guard("Guard")], [Ogre(hp: 500)],
            """{"fields": [{"kind": "check", "dc": 30, "covers": "party"}]}"""));
        var cleric = fight.Named("Cleric");
        var guard = fight.Named("Guard");
        cleric.ConcentrationToken = 99;
        guard.Allies!.BlessCaster = cleric;
        guard.Allies.BlessToken = 99;
        guard.Allies.BlessCount = 1;
        guard.Allies.BlessSides = 4;

        Assert.Equal(0, fight.AllyAttackBonus(guard));
        var draw = fight.PeekNextDraw();
        Assert.Equal(0, fight.AllyAttackBonus(guard));
        Assert.Equal(draw, fight.PeekNextDraw());
        Assert.True(Assert.Single(fight.Antimagic!.OngoingSuppressed));
    }

    /// <summary>The cleric's Spirit Guardians in a run: cast under a DC 30 field it fails (slot and Action spent) and never sets up.</summary>
    [Fact]
    public void Ongoing_SpiritGuardians_AFailedCastNeverSetsUp()
    {
        var fight = Scripted.Begin(Spec([Arch("cleric", 8, name: "Cleric")], [Ogre(hp: 500)], """{"fields": [{"kind": "check", "dc": 30, "covers": "party"}]}"""));
        fight.SpellFactorOverride = (_, _) => 1;
        var cleric = fight.Named("Cleric");

        var lines = Turn(fight, cleric);

        Assert.Contains(lines, l => l.Contains("Spirit Guardians: no effect", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("casts Spirit Guardians", StringComparison.Ordinal));
        Assert.Equal(500, fight.Named("Ogre").Hp);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // A2.3 anchors.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>A carried field moves with its carrier's line.</summary>
    [Fact]
    public void Anchor_ACarriedField_MovesWithItsCarrier()
    {
        var fight = Scripted.Begin(Spec([Guard("Guard"), Guard("Archer", "back")], [Ogre("Brute"), Ogre("Carrier", "back")],
            """{"fields": [{"kind": "full", "carried_by": "Carrier"}]}"""));
        var carrier = fight.Named("Carrier");
        Assert.False(fight.StateOf(fight.Named("Brute")).Any);

        carrier.Front = true;

        Assert.True(fight.StateOf(fight.Named("Brute")).Full);
        Assert.True(fight.StateOf(fight.Named("Guard")).Full);
    }

    /// <summary>
    /// The object drops into its carrier's line when the carrier drops or is incapacitated, carried (not attackable)
    /// until then, and its field stays, anchored on the object; without an object the field ends.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Anchor_TheObjectDrops_WhenItsCarrierDrops(bool drop)
    {
        var fight = Scripted.Begin(Spec([Guard("Guard")], [Ogre("Carrier"), Ogre("Brute")],
            """{"fields": [{"name": "Worn", "kind": "full", "carried_by": "Carrier", "object": {"ac": 17, "hp": 45}}, {"kind": "full", "carried_by": "Brute"}]}"""));
        var guard = fight.Named("Guard");
        var carrier = fight.Named("Carrier");
        Assert.True(fight.Antimagic!.Carried[0]);

        if (drop)
        {
            fight.ApplyDamage(guard, carrier, Scripted.Damage(500), magical: false, silvered: false, adamantine: false, crit: false, halve: false);
        }
        else
        {
            fight.AddCondition(guard, carrier, StunnedTemplate, 0);
        }

        Assert.False(fight.Antimagic.Carried[0]);
        Assert.True(fight.Antimagic.CarrierDropped[0]);
        Assert.False(fight.Antimagic.Ended[0]);
        Assert.True(fight.Antimagic.Objects[0].Front);
        Assert.True(fight.StateOf(guard).Full);

        fight.ApplyDamage(guard, fight.Named("Brute"), Scripted.Damage(500), magical: false, silvered: false, adamantine: false, crit: false, halve: false);
        Assert.True(fight.Antimagic.Ended[1]);
    }

    private static readonly ConditionTemplate StunnedTemplate = new() { Condition = Cond.Stunned, Duration = DurationKind.Rounds, Rounds = 10 };

    /// <summary>A concentration field starts with its carrier's concentration and ends with it (here: a new concentration).</summary>
    [Fact]
    public void Anchor_AConcentrationField_EndsWithConcentration()
    {
        var fight = Scripted.Begin(Spec([Guard("Guard")], [Ogre("Carrier")], """{"fields": [{"kind": "full", "carried_by": "Carrier", "concentration": true}]}"""));
        var carrier = fight.Named("Carrier");
        Assert.NotEqual(0, carrier.ConcentrationToken);
        Assert.False(fight.Antimagic!.Ended[0]);

        fight.StartConcentration(carrier, "something else", 0, deactivates: false);

        Assert.True(fight.Antimagic.Ended[0]);
        Assert.False(fight.StateOf(fight.Named("Guard")).Any);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // A2.6 magic items and magical quality.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// A level 11 fighter's +1 weapon loses its +1 and its magic in a check field (attacker or target covered); outside
    /// it keeps both. The marker exists only in a fight with a field.
    /// </summary>
    [Fact]
    public void Items_APlusOneWeapon_LosesItsBonusAndMagic_InACheckField()
    {
        var spec = Spec([Arch("fighter", 11, name: "Fighter"), Arch("fighter", 11, name: "Outside", position: "back")], [Ogre("Carrier"), Ogre("Shaman", "back")],
            """{"fields": [{"kind": "check", "dc": 15, "carried_by": "Carrier"}]}""");
        var fight = Scripted.Begin(spec);
        var fighter = fight.Named("Fighter");
        var outside = fight.Named("Outside");
        var weapon = fighter.T.Pc!.Attacks.First(a => a.MagicItemBonus > 0);
        Assert.StartsWith("+1 ", weapon.A.Name, StringComparison.Ordinal);
        Assert.Equal(1, weapon.MagicItemBonus);

        Assert.True(fight.AttackLosesMagic(fighter, weapon, fight.Named("Shaman")));
        Assert.Equal(1, fight.ItemBonusLost(fighter, weapon, fight.Named("Shaman")));
        var outsideWeapon = outside.T.Pc!.Attacks.First(a => a.MagicItemBonus > 0);
        Assert.True(fight.AttackLosesMagic(outside, outsideWeapon, fight.Named("Carrier")));
        Assert.False(fight.AttackLosesMagic(outside, outsideWeapon, fight.Named("Shaman")));

        var without = Scripted.Begin(Spec([Arch("fighter", 11, name: "Fighter")], [Ogre()], null));
        Assert.All(without.Named("Fighter").T.Pc!.Attacks, a => Assert.Equal(0, a.MagicItemBonus));
    }

    /// <summary>The 2014 monk's Ki-Empowered Strike keeps its magic in a check field and loses it in a full one; the 2024 Empowered Strike has no marker.</summary>
    [Fact]
    public void Items_KiEmpoweredStrike_KeepsItsMagicInCheck_LosesItInFull()
    {
        var check = Scripted.Begin(Spec([Arch("monk", 6, edition: "2014", name: "Monk")], [Ogre()], """{"fields": [{"kind": "check", "dc": 15, "covers": "all"}]}""", edition: "2014"));
        var full = Scripted.Begin(Spec([Arch("monk", 6, edition: "2014", name: "Monk")], [Ogre()], """{"fields": [{"kind": "full", "covers": "all"}]}""", edition: "2014"));
        var strike = check.Named("Monk").T.Pc!.Attacks.Single(a => a.A.Name == MartialArchetypes.KiEmpoweredStrike);
        Assert.True(strike.MagicalByFeature && strike.Magical && strike.MagicItemBonus == 0);

        Assert.False(check.AttackLosesMagic(check.Named("Monk"), strike, check.Named("Ogre")));
        var fullStrike = full.Named("Monk").T.Pc!.Attacks.Single(a => a.A.Name == MartialArchetypes.KiEmpoweredStrike);
        Assert.True(full.AttackLosesMagic(full.Named("Monk"), fullStrike, full.Named("Ogre")));

        var e2024 = Scripted.Begin(Spec([Arch("monk", 6, name: "Monk")], [Ogre()], """{"fields": [{"kind": "full", "covers": "all"}]}"""));
        Assert.All(e2024.Named("Monk").T.Pc!.Attacks, a => Assert.False(a.MagicalByFeature));
    }

    /// <summary>
    /// A 2014 Flesh Golem (Magic Weapons) against a Wight (resistant to nonmagical bludgeoning not silvered): in a check
    /// field the Slam stays magical and the resistance does not apply; in a full field it applies. The Slam keeps
    /// attacking in both (S45, S50).
    /// </summary>
    [Theory]
    [InlineData("""{"kind": "check", "dc": 15, "covers": "all"}""", 20)]
    [InlineData("""{"kind": "full", "covers": "all"}""", 10)]
    public void Items_TheFleshGolemsSlam_LosesItsMagicOnlyInFull_AndKeepsAttacking(string field, int taken)
    {
        var spec = Spec([Monster("2014", "wight", name: "Wight", hp: 500)], [Monster("2014", "flesh-golem", name: "Golem")],
            $$"""{"fields": [{{field}}]}""", edition: "2014");
        var fight = Scripted.Begin(spec);
        var golem = fight.Named("Golem");
        var wight = fight.Named("Wight");
        var slam = Assert.Single(golem.T.Actions, a => a.Name == "Slam");

        var magical = fight.MonsterMagical(golem, slam, wight);
        fight.ApplyDamage(golem, wight, Scripted.Damage(20, "bludgeoning"), magical, silvered: false, adamantine: false, crit: false, halve: false);

        Assert.Equal(500 - taken, wight.Hp);
        Assert.Contains(Turn(fight, golem), l => l.TrimStart().StartsWith("Slam vs", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------------------------------------------------------
    // A2.7 Antimagic Susceptibility, and the notes.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>A fully covered 2014 Animated Armor takes no action and the note names it once; the 2024 one fights on.</summary>
    [Fact]
    public void Susceptibility_The2014AnimatedArmor_DoesNothingInFull_The2024OneFightsOn()
    {
        const string field = """{"fields": [{"kind": "full", "covers": "enemies"}]}""";
        var e2014 = Scripted.Begin(Spec([Guard("Guard")], [Monster("2014", "animated-armor", name: "Armor")], field, edition: "2014"));
        var e2024 = Scripted.Begin(Spec([Guard("Guard")], [Monster("2024", "animated-armor", name: "Armor")], field));

        Assert.DoesNotContain(Turn(e2014, e2014.Named("Armor")), l => l.Contains("Slam", StringComparison.Ordinal));
        Assert.Contains(Turn(e2024, e2024.Named("Armor")), l => l.Contains("Slam", StringComparison.Ordinal));

        var report = Simulator.Run(Spec([Guard("Guard")], [Monster("2014", "animated-armor")], field, edition: "2014", iterations: 50), 1);
        Assert.Single(report.RunNotes, n => n == "Animated Armor is incapacitated in the full field (Antimagic Susceptibility).");
        Assert.Contains("No spellcaster was ever inside a field.", report.RunNotes);
    }

    /// <summary>A fully covered 2014 druid in beast form stays in form, and the note prints once.</summary>
    [Fact]
    public void Notes_A2014DruidInFormInAFullField_GetsTheNoteOnce()
    {
        var report = Simulator.Run(Spec([Arch("druid", 8, edition: "2014", name: "Druid")], [Ogre(hp: 300)], """{"fields": [{"kind": "full", "covers": "all"}]}""",
            edition: "2014", iterations: 50), 1);

        Assert.Single(report.RunNotes, n => n == "A 2014 druid stays in beast form inside the full field (a table may rule Wild Shape ends there).");
        Assert.DoesNotContain("No spellcaster was ever inside a field.", report.RunNotes);
    }

    /// <summary>
    /// The result line names each ongoing spell's suppression. A back-line cleric outside every field sets Spirit Guardians
    /// up with no check; its aura then meets the carrier's DC 30 field, fails its test and is suppressed there, in every
    /// fight it is cast.
    /// </summary>
    [Fact]
    public void Line_NamesTheSuppressedOngoingSpells()
    {
        var report = Simulator.Run(Spec([Arch("cleric", 8, name: "Cleric", position: "back")], [Ogre("Carrier"), Ogre("Brute")],
            """{"fields": [{"kind": "check", "dc": 30, "carried_by": "Carrier"}]}""", iterations: 200), 1);
        var line = Assert.Single(report.RunNotes, n => n.StartsWith("Antimagic: ", StringComparison.Ordinal));

        Assert.Matches(@"failed their check, (Bless and )?Spirit Guardians( and [A-Za-z' ]+)* suppressed in (\d+% and )*\d+%", line);
        Assert.DoesNotMatch(@"Spirit Guardians suppressed in 0%", line);
        Assert.DoesNotContain("(slot spent)", line, StringComparison.Ordinal);
        Assert.EndsWith(" Rage, monk strikes and non-magical build features are untouched.", line, StringComparison.Ordinal);
    }

    /// <summary>Without fields no creature gets a field state, and the gate resolves with no die.</summary>
    [Fact]
    public void NoFields_NoFieldState_TheGateResolves()
    {
        var fight = Scripted.Begin(Spec([Arch("cleric", 8, name: "Cleric")], [Ogre()], null));
        var cleric = fight.Named("Cleric");
        var draw = fight.PeekNextDraw();

        Assert.All(fight.Creatures, c => Assert.Null(c.FieldState));
        Assert.Equal(SpellGate.Resolves, fight.GateSpell(cleric, [fight.Named("Ogre")], new SpellCastInfo(1, SpellCastKind.Damage, 0, true, true, -1, null)));
        Assert.Equal(1, fight.SpellFactor(cleric, fight.Named("Ogre")));
        Assert.Equal(draw, fight.PeekNextDraw());
    }
}
