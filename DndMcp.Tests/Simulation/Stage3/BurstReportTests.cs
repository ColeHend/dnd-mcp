using DndMcp.Domain.Simulation;
using DndMcp.Tests.Simulation.Stage2;
using DndMcp.Tests.Srd.Combatants;
using Xunit;
using K = DndMcp.Domain.Simulation.StatBlockValues;

namespace DndMcp.Tests.Simulation.Stage3;

/// <summary>
/// Stage 3 item 3.4, lane BURST: a burst's own figures. The result used to say the Set Stone was destroyed in 100% of fights
/// and nothing about what its 6d6 did, which is the figure a game master needs to judge the stone. Each burst's source counts
/// who it caught, the HP it removed, who it dropped or killed and which concentrations it ended, from the targets' state
/// before and after, drawing no die; the totals are integer sums, so the text does not depend on the threads.
/// A death burst follows the 2024 Magma Mephit's "Death Burst" (5e-SRD-Monsters.json); Evasion is the 2024 feature (5e-SRD-Features.json).
/// </summary>
public sealed class BurstReportTests
{
    private const string Warlock =
        """
        { "name": "Warlock", "edition": "2024", "level": 5, "abilities": {"cha": 18, "con": 10},
          "attacks": [{ "name": "Eldritch Blast", "to_hit": {"ability": "cha"}, "damage": "1d10", "damage_type": "force", "ability_to_damage": false, "properties": ["ranged", "spell"], "cantrip": "beams" }],
          "modifiers": [{ "kind": "extra_damage", "name": "Hex", "dice": "1d6", "type": "necrotic", "concentration": true, "setup": "bonus_action" }] }
        """;

    private static string Stone(string dice, string position = "front") =>
        "{\"fields\": [{\"name\": \"Set Stone\", \"kind\": \"check\", \"dc\": 15, \"object\": {\"side\": \"enemies\", \"position\": \"" + position +
        "\", \"ac\": 17, \"hp\": 45, \"burst\": {\"dice\": \"" + dice + "\", \"type\": \"force\", \"save\": \"dex\", \"dc\": 30}}}]}";

    private static SimulationSpec Spec(IReadOnlyList<SimulationCombatant> party, IReadOnlyList<SimulationCombatant> enemies, string antimagic, int iterations = 200) =>
        AntimagicInputTests.Spec(party, enemies, antimagic, iterations: iterations);

    private static void Break(Fight fight, Creature by) =>
        fight.ApplyDamage(by, fight.Antimagic!.Objects[0], Scripted.Damage(45), magical: false, silvered: false, adamantine: false, crit: false, halve: false);

    private static SimulationCombatant Monk() => new(new CombatantSpec { Name = "Monk", Archetype = "monk", Level = 8, Edition = "2024" });

    /// <summary>
    /// The burst counts who it caught and the HP it removed after the save, Evasion and temporary HP (the table's "effective"
    /// column): a monk's Evasion halves a failed save; a guard's temporary HP are counted as removed; a creature at 1 HP drops.
    /// </summary>
    [Fact]
    public void ObjectBurst_CountsCaught_HpRemoved_AndDrops()
    {
        var fight = Scripted.Begin(Spec([AntimagicInputTests.Guard("Guard"), Monk(), AntimagicInputTests.Guard("Frail")], [AntimagicInputTests.Ogre(hp: 200)], Stone("6d6")));
        var guard = fight.Named("Guard");
        var monk = fight.Named("Monk");
        var frail = fight.Named("Frail");
        guard.Hp = guard.MaxHp = 500;
        guard.TempHp = 10;
        frail.Hp = 1;

        Break(fight, guard);

        var stone = fight.Antimagic!.Objects[0];
        Assert.Equal(1, stone.BurstsSet);
        Assert.Equal(3, stone.BurstCaught);
        Assert.Equal(1, stone.BurstDropped);
        Assert.Equal(0, stone.BurstKilled);
        Assert.Equal(0, stone.BurstConcentration);
        Assert.Equal(guard.TakenEffective + monk.TakenEffective + frail.TakenEffective, stone.BurstRemoved);
        Assert.Equal(0, guard.TempHp);
        Assert.Equal(500 - guard.Hp + 10, guard.TakenEffective); // the temporary HP count as removed
        Assert.Equal(guard.TakenEffective / 2, monk.TakenEffective); // Evasion: half on a failed save
        Assert.Equal(1, frail.TakenEffective);
    }

    /// <summary>
    /// A kill is by massive damage (an object's burst catches only creatures that are up): a creature with a low maximum and
    /// few HP left. A creature concentrating when it is hit and not after (the save at DC 35 cannot be made) counts as ended.
    /// </summary>
    [Fact]
    public void ObjectBurst_CountsKills_AndConcentrationsEnded()
    {
        var fight = Scripted.Begin(Spec([AntimagicInputTests.Guard("Guard"), AntimagicInputTests.Guard("Fragile"), SimKit.Pc(Warlock, hp: 500, ac: 12, name: "Warlock", position: "front")],
            [AntimagicInputTests.Ogre(hp: 200)], Stone("20d6")));
        var guard = fight.Named("Guard");
        var fragile = fight.Named("Fragile");
        var warlock = fight.Named("Warlock");
        guard.Hp = guard.MaxHp = 500;
        fragile.Hp = 1;
        fragile.MaxHp = 5;
        fight.TakeTurn(warlock);
        Assert.NotEqual(0, warlock.ConcentrationToken);

        Break(fight, guard);

        var stone = fight.Antimagic!.Objects[0];
        Assert.Equal(3, stone.BurstCaught);
        Assert.True(fragile.Dead);
        Assert.Equal(1, stone.BurstKilled);
        Assert.Equal(1, stone.BurstDropped); // the kill is a drop too; the warlock and the guard (500 HP each) are not
        Assert.Equal(1, stone.BurstConcentration);
        Assert.Equal(0, warlock.ConcentrationToken);
    }

    /// <summary>The group in the result line, from one fight: per-burst means, one decimal for caught and removed, two for the rest.</summary>
    [Fact]
    public void Line_GivesTheBurstsFigures_FromAOneFightTally()
    {
        var setup = SimulationPreparation.Prepare(Spec([AntimagicInputTests.Guard("Guard"), AntimagicInputTests.Guard("Frail")], [AntimagicInputTests.Ogre(hp: 200)], Stone("6d6"))).Setup;
        var tally = new FieldTally(setup.Fields!);
        var fight = new Fight(setup);
        fight.Begin(1);
        fight.Named("Guard").Hp = fight.Named("Guard").MaxHp = 500;
        fight.Named("Frail").Hp = 1;
        Break(fight, fight.Named("Guard"));
        tally.Add(fight);

        var removed = fight.Named("Guard").TakenEffective + 1;
        var line = AntimagicReport.Line(tally);

        Assert.Contains($"; Set Stone's burst, each time: 2.0 of the party caught, {removed}.0 HP removed in all, 1.00 dropped to 0 HP.", line, StringComparison.Ordinal);
        Assert.DoesNotContain("killed", line, StringComparison.Ordinal);
        Assert.DoesNotContain("concentrations ended", line, StringComparison.Ordinal);
    }

    /// <summary>
    /// An object on the back line while its front line stands is out of melee contact: it is destroyed, its burst counts as
    /// gone off with no one caught, the group says so, and the replay says it catches no one.
    /// </summary>
    [Fact]
    public void ObjectBurst_OutOfContact_GoesOffAndCatchesNoOne()
    {
        var spec = Spec([AntimagicInputTests.Guard("Guard")], [AntimagicInputTests.Ogre(hp: 200)], Stone("6d6", "back"));
        var setup = SimulationPreparation.Prepare(spec).Setup;
        var tally = new FieldTally(setup.Fields!);
        var fight = new Fight(setup);
        var log = new CombatLog();
        fight.Begin(1, log);
        Break(fight, fight.Named("Guard"));
        tally.Add(fight);

        var stone = fight.Antimagic!.Objects[0];
        Assert.Equal(1, stone.BurstsSet);
        Assert.Equal(0, stone.BurstCaught);
        Assert.Equal(60, fight.Named("Guard").Hp);
        Assert.Contains("Set Stone's burst caught no one", AntimagicReport.Line(tally), StringComparison.Ordinal);
        Assert.Contains("\n  Set Stone bursts: it catches no one", log.Finish(string.Empty), StringComparison.Ordinal);
    }

    /// <summary>
    /// A Magmin-like block (DC 30, so every save fails) dies beside a downed, dying PC its area also catches (the area adds the
    /// downed while there is room): the note gives the figures per burst and the kill of the dying one.
    /// </summary>
    [Fact]
    public void DeathBurst_NoteCountsWhatItDid_IncludingTheKillOfADyingPc()
    {
        var magmin = TestStatBlocks.Create("Magmin", 14, 9, "2d6+2", (7, 15, 12, 8, 11, 10), [TestStatBlocks.Attack("Touch", 4, "2d6", "fire")],
            traits: [new StatBlockTrait
            {
                Name = "Death Burst",
                Kind = K.TraitKinds.DeathBurst,
                Damage = [TestStatBlocks.Roll("2d6", "fire")],
                Save = new SaveSpec("dex", 30, K.OnSuccess.Half),
                Area = new AreaSpec(K.Shapes.Sphere, 10),
                Text = "When the magmin dies, it explodes.",
            }]);
        var spec = SimKit.Spec([SimKit.Pc(SimKit.Fighter2024, hp: 500, ac: 18, name: "Fighter"), SimKit.Pc(SimKit.Fighter2024, hp: 500, ac: 18, name: "Dying")], [SimKit.Monster(magmin)]);
        var prepared = SimulationPreparation.Prepare(spec);
        var fight = new Fight(prepared.Setup);
        fight.Begin(1);
        var dying = fight.Named("Dying");
        dying.Hp = 0;
        dying.Down = true;
        dying.DeathFailures = 2; // one more failure kills it
        fight.ApplyDamage(fight.Named("Fighter"), fight.Named("Magmin"), Scripted.Damage(20), false, false, false, false, false);
        Assert.True(fight.Named("Magmin").Dead);
        var magminCreature = fight.Named("Magmin");
        Assert.Equal(1, magminCreature.BurstsSet);
        Assert.Equal(2, magminCreature.BurstCaught);
        Assert.True(dying.Dead);
        Assert.Equal(1, magminCreature.BurstKilled);
        Assert.Equal(0, magminCreature.BurstDropped); // it was already down

        // Whole-run note, text pinned on a plain run (nobody dying): one burst a fight, each party member caught.
        var report = Simulator.Run(SimKit.Spec([SimKit.Pc(SimKit.Fighter2024, hp: 500, ac: 18, name: "Fighter", count: 2)], [SimKit.Monster(magmin)], iterations: 50), 5);
        var note = Assert.Single(report.RunNotes, n => n.StartsWith("Magmin's Death Burst", StringComparison.Ordinal));
        Assert.Matches(@"^Magmin's Death Burst went off 1\.0 times a fight; each time: \d\.\d of the party caught, \d+\.\d HP removed in all, 0\.00 dropped to 0 HP\.$", note);
    }

    /// <summary>A death burst with no other copies in the entry says so: "(N creatures)"; the burst name is the trait's own.</summary>
    [Fact]
    public void DeathBurst_Note_NamesTheCopies_AndTheTraitsName()
    {
        var throes = TestStatBlocks.Create("Cinder", 14, 3, "1d4", (7, 15, 12, 8, 11, 10), [TestStatBlocks.Attack("Touch", 4, "1d4", "fire")],
            traits: [new StatBlockTrait
            {
                Name = "Death Throes",
                Kind = K.TraitKinds.DeathBurst,
                Damage = [TestStatBlocks.Roll("1d6", "fire")],
                Save = new SaveSpec("dex", 30, K.OnSuccess.Half),
                Area = new AreaSpec(K.Shapes.Sphere, 10),
                Text = "When it dies, it explodes.",
            }]);
        var report = Simulator.Run(SimKit.Spec([SimKit.Pc(SimKit.Fighter2024, hp: 500, ac: 18, name: "Fighter", count: 2)], [SimKit.Monster(throes, count: 3)], iterations: 50), 5);

        var note = Assert.Single(report.RunNotes, n => n.StartsWith("Cinder's Death Throes", StringComparison.Ordinal));
        Assert.Contains(" times a fight (3 creatures); each time: ", note, StringComparison.Ordinal);
    }

    /// <summary>A death-burst monster that never dies (a stone-faced sandbag party that cannot hurt it) never goes off.</summary>
    [Fact]
    public void DeathBurst_Note_SaysItNeverWentOff()
    {
        var magmin = TestStatBlocks.Create("Magmin", 14, 100000, "1d4", (7, 15, 12, 8, 11, 10), [TestStatBlocks.Attack("Touch", 4, "1d4", "fire")],
            traits: [new StatBlockTrait
            {
                Name = "Death Burst",
                Kind = K.TraitKinds.DeathBurst,
                Damage = [TestStatBlocks.Roll("2d6", "fire")],
                Save = new SaveSpec("dex", 30, K.OnSuccess.Half),
                Area = new AreaSpec(K.Shapes.Sphere, 10),
                Text = "When the magmin dies, it explodes.",
            }]);
        var report = Simulator.Run(SimKit.Spec([SimKit.Pc(SimKit.Fighter2024, hp: 500, ac: 18, name: "Fighter")], [SimKit.Monster(magmin)], iterations: 20), 5);

        Assert.Contains("Magmin's Death Burst never went off.", report.RunNotes);
    }

    /// <summary>A death on the seed of a resumed fight (while it is being set up) counts nothing: the burst belongs to the fight's own turns.</summary>
    [Fact]
    public void Seeding_CountsNoBurst()
    {
        var spec = Spec([AntimagicInputTests.Guard("Guard")], [AntimagicInputTests.Ogre(hp: 200)], Stone("6d6"));
        var fight = Scripted.Begin(spec);
        // Before the fight's own turns nothing has gone off: a fresh creature array starts every counter at zero.
        Assert.All(fight.Antimagic!.Objects, o => Assert.Equal(0, o.BurstsSet));
        Assert.All(fight.Creatures, c => Assert.Equal(0, c.BurstsSet));
    }

    /// <summary>The encounter's notes are the same at one thread and at eight: the tallies are integer sums.</summary>
    [Fact]
    public void Encounter_RunNotes_DoNotDependOnTheThreads()
    {
        var one = Simulator.Run(AntimagicEncounterTests.Spec(300), 1209, maxThreads: 1);
        var eight = Simulator.Run(AntimagicEncounterTests.Spec(300), 1209, maxThreads: 8);

        Assert.Equal(one.RunNotes, eight.RunNotes);
        Assert.Contains(one.RunNotes, n => n.Contains("Set Stone's burst, each time: ", StringComparison.Ordinal));
    }

    /// <summary>Neutrality: a run with no burst source prints no new note and no object line in its replay.</summary>
    [Fact]
    public void NoBurstSource_PrintsNothingNew()
    {
        var report = Simulator.Run(SimKit.Spec([SimKit.Pc(SimKit.Fighter2024, hp: 44, ac: 18, name: "Fighter")], [SimKit.Monster(TestStatBlocks.Ogre)], iterations: 100, replay: 1), 3);

        Assert.DoesNotContain(report.RunNotes, n => n.Contains("burst", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain("object)", report.ReplayLog!, StringComparison.Ordinal);
    }
}
