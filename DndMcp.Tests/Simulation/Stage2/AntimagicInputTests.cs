using System.Text.Json;
using DndMcp.Domain.Simulation;
using DndMcp.Domain.Simulation.Archetypes;
using DndMcp.Tests.Srd.Combatants;
using Xunit;

namespace DndMcp.Tests.Simulation.Stage2;

/// <summary>
/// Lane ANTI, builder A1 (contract 4.3b A1.4-A1.7): the <c>antimagic</c> input as the Domain reads it, the objects a field
/// can have, the casters' fallback weapons and the result line's object figures. The refusals' wording is pinned through the
/// tool (<c>SimulateAntimagicToolTests</c>); here are the rules behind them. A2-A4 give fields their coverage, gate and
/// creature traits; what is pinned here stays true after them.
/// </summary>
public sealed class AntimagicInputTests
{
    private const string FighterBuild =
        """
        { "name": "Guard", "edition": "2024", "level": 5, "abilities": {"str": 18, "dex": 12, "con": 16},
          "attacks": [{ "name": "Greatsword", "count": 2, "damage": "2d6", "damage_type": "slashing", "properties": ["melee", "heavy", "two-handed"] }] }
        """;

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    private static AntimagicSpec Antimagic(string json) => JsonSerializer.Deserialize<AntimagicSpec>(json, Json)!;

    internal static SimulationSpec Spec(IReadOnlyList<SimulationCombatant> party, IReadOnlyList<SimulationCombatant> enemies, string? antimagic,
                                       string edition = "2024", int iterations = 200) => new()
    {
        Party = party,
        Enemies = enemies,
        Iterations = iterations,
        Edition = edition,
        Antimagic = antimagic is null ? null : Antimagic(antimagic),
    };

    private static SimulationCombatant Arch(string archetype, int level, string edition = "2024", string? name = null) =>
        new(new CombatantSpec { Name = name, Archetype = archetype, Level = level, Edition = edition });

    internal static SimulationCombatant Guard(string name, string? position = null) => SimKit.Pc(FighterBuild, hp: 60, ac: 18, name: name, position: position);

    internal static SimulationCombatant Ogre(int? count = null, int? hp = null, string? name = null) =>
        SimKit.Monster(CorrectedSrd.Shipped.StatBlock("2024", "ogre"), count: count, name: name, hp: hp);

    private const string EnemyStone =
        """{"fields": [{"name": "Set Stone", "kind": "full", "object": {"side": "enemies", "ac": 17, "hp": 45, "immune": ["spells", "poison"]}}]}""";

    private const string BurstingStone =
        """
        {"fields": [{"name": "Set Stone", "kind": "check", "dc": 15,
           "object": {"side": "enemies", "position": "front", "ac": 17, "hp": 45, "burst": {"dice": "6d6", "type": "force", "save": "dex", "dc": 15}}}]}
        """;

    // ------------------------------------------------------------------------------------------------------------------
    // Input.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>An empty input (no field, no creature trait) is accepted and compiles to nothing: the setup has no fields.</summary>
    [Fact]
    public void Prepare_EmptyAntimagic_LeavesTheSetupWithoutFields()
    {
        var setup = SimulationPreparation.Prepare(Spec([Guard("Guard")], [Ogre()], """{"fields": [], "creatures": []}""")).Setup;

        Assert.Null(setup.Fields);
    }

    /// <summary>A spec whose values come in extra quotes is rebuilt unwrapped (Stage 1's read-as rule); the rebuilt spec keeps its antimagic.</summary>
    [Fact]
    public void Prepare_ASpecRebuiltUnwrapped_KeepsItsAntimagic()
    {
        var spec = Spec([Guard("Guard")], [Ogre()], EnemyStone, edition: "\"2024\"");

        var run = SimulationPreparation.Prepare(spec);

        Assert.NotNull(run.Setup.Fields);
        Assert.Contains(run.InputNotes!, n => n.Contains("edition", StringComparison.Ordinal));
    }

    /// <summary>Names match an entry's name, else its default label (an archetype's class, a monster's name), ignoring case.</summary>
    [Fact]
    public void Prepare_NamesMatchAnEntrysNameOrItsDefaultLabel_IgnoringCase()
    {
        var spec = Spec([Arch("cleric", 5), Guard("Shield Bearer")], [Ogre()],
            """{"fields": [{"kind": "full", "carried_by": "shield bearer"}, {"kind": "full", "carried_by": "OGRE"}], "creatures": [{"name": "cleric", "ignores_fields": true}]}""");

        var setup = SimulationPreparation.Prepare(spec).Setup;

        Assert.Equal("Shield Bearer", setup.Templates[setup.Fields!.Fields[0].Carrier].Label);
        Assert.Equal("Ogre", setup.Templates[setup.Fields.Fields[1].Carrier].Label);
        Assert.Equal("Cleric", setup.Templates[setup.Fields.Creatures[0].Id].Label);
    }

    /// <summary>The input's own notes: a build's save effect left at the default "magical" counts as a spell in a field; none without a field.</summary>
    [Fact]
    public void Run_ABuildsSaveEffectLeftMagical_GetsTheNoteOnce_OnlyWithAField()
    {
        const string pyromancer =
            """
            { "name": "Pyromancer", "edition": "2024", "level": 5, "abilities": {"str": 16},
              "attacks": [{ "name": "Claw", "damage": "1d8", "damage_type": "slashing", "properties": ["melee"] }],
              "modifiers": [{ "kind": "save_effect", "name": "Fire Burst", "ability": "dex", "dc": 15, "dice": "6d6", "type": "fire", "resource": {"uses": 1, "per": "long_rest"} }] }
            """;
        var party = new[] { Guard("Guard") };
        var enemies = new[] { SimKit.Pc(pyromancer, hp: 60, ac: 15, name: "Pyromancer") };
        const string note = "Pyromancer's \"Fire Burst\" counts as a spell in fields; give it \"magical\": false if it is not a spell.";

        var withField = Simulator.Run(Spec(party, enemies, """{"fields": [{"kind": "full", "covers": "all"}]}""", iterations: 50), 1);
        var creaturesOnly = Simulator.Run(Spec(party, enemies, """{"creatures": [{"name": "Guard", "ignores_fields": true}]}""", iterations: 50), 1);

        Assert.Single(withField.RunNotes, n => n == note);
        Assert.DoesNotContain(note, creaturesOnly.RunNotes);
        Assert.Contains(creaturesOnly.RunNotes, n => n.StartsWith("Antimagic creature traits, per fight: ", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Objects.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// An object is never a combatant: a fight whose only enemy left is a stone is a party win, and nothing in the fight
    /// (targeting, initiative, areas, victory) sees it, so with A1's neutral field factor the fight is the one without it,
    /// draw for draw. The stone itself ends every fight untouched.
    /// </summary>
    [Fact]
    public void Run_AStoneIsNotAnEnemy_TheFightIsTheOneWithoutIt_AndAPartyWin()
    {
        var party = new[] { Guard("Guard"), Guard("Warden") };
        var enemies = new[] { SimKit.Monster(TestStatBlocks.Goblin) };
        for (ulong seed = 1; seed <= 20; seed++)
        {
            var plain = new Fight(SimulationPreparation.Prepare(Spec(party, enemies, null)).Setup);
            var stone = new Fight(SimulationPreparation.Prepare(Spec(party, enemies, EnemyStone)).Setup);

            var expected = plain.Run(seed);
            var outcome = stone.Run(seed);

            Assert.Equal(expected, outcome);
            Assert.Equal(SimulationValues.Outcomes.PartyWins, outcome.Outcome);
            Assert.Equal(45, stone.Antimagic!.Objects[0].Hp);
            Assert.DoesNotContain(stone.Creatures, c => c.T.IsObject);
        }
    }

    /// <summary>
    /// No area, attack, heal or buff ever reaches an object: a cleric, a wizard and a bard (heals, Bless, Inspiration,
    /// areas) with a stone on each side, against two Ogres, never name either stone in 40 fights' logs, and both stones
    /// end every fight at full HP. Both stones stand in their back lines, so neither field covers a caster of the other
    /// side and the stone rule (A3.4, the one way an attack reaches an object) never applies.
    /// </summary>
    [Fact]
    public void Run_NoAreaAttackHealOrBuff_EverReachesAnObject()
    {
        const string stones =
            """
            {"fields": [{"name": "Ward Stone", "kind": "check", "dc": 10, "object": {"side": "party", "position": "back", "ac": 10, "hp": 30}},
                        {"name": "Set Stone", "kind": "check", "dc": 10, "object": {"side": "enemies", "position": "back", "ac": 10, "hp": 30}}]}
            """;
        var spec = Spec([Arch("cleric", 5), Arch("wizard", 5), Arch("bard", 5), Guard("Guard")], [Ogre(count: 2)], stones);
        for (ulong seed = 1; seed <= 40; seed++)
        {
            var fight = new Fight(SimulationPreparation.Prepare(spec).Setup);
            var log = new CombatLog(1_000_000);
            fight.Run(seed, log);
            var text = log.Finish(string.Empty);

            Assert.DoesNotContain("Ward Stone", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Set Stone", text, StringComparison.Ordinal);
            Assert.All(fight.Antimagic!.Objects, o => Assert.Equal(30, o.Hp));
        }
    }

    /// <summary>Damage while a spell resolves is 0 to an object immune to "spells"; its damage immunities hold too; other damage hurts it.</summary>
    [Fact]
    public void ApplyDamage_AnObjectImmuneToSpells_TakesNoSpellDamage()
    {
        var fight = Scripted.Begin(Spec([Guard("Guard")], [Ogre()], EnemyStone));
        var stone = fight.Antimagic!.Objects[0];
        var guard = fight.Named("Guard");

        fight.ResolvingSpell = true;
        fight.ApplyDamage(guard, stone, Scripted.Damage(20, "fire"), magical: true, silvered: false, adamantine: false, crit: false, halve: false);
        Assert.Equal(45, stone.Hp);

        fight.ResolvingSpell = false;
        fight.ApplyDamage(guard, stone, Scripted.Damage(20, "poison"), magical: false, silvered: false, adamantine: false, crit: false, halve: false);
        Assert.Equal(45, stone.Hp);

        fight.ApplyDamage(guard, stone, Scripted.Damage(20), magical: false, silvered: false, adamantine: false, crit: false, halve: false);
        Assert.Equal(25, stone.Hp);
    }

    /// <summary>
    /// At 0 HP an object is destroyed, not killed (no kill counted), and its field ends; its burst goes off once, on every
    /// standing creature of the other side's front line and on none of its own side or the other side's back line.
    /// </summary>
    [Fact]
    public void ObjectAtZeroHp_BurstsOnce_OnTheOtherSidesFrontLineOnly()
    {
        var fight = Scripted.Begin(Spec([Guard("Guard"), Guard("Warden"), Guard("Archer", position: "back")], [Ogre(hp: 200)], BurstingStone));
        var stone = fight.Antimagic!.Objects[0];
        var guard = fight.Named("Guard");
        var warden = fight.Named("Warden");
        var archer = fight.Named("Archer");
        var ogre = fight.Named("Ogre");

        fight.ApplyDamage(guard, stone, Scripted.Damage(45), magical: false, silvered: false, adamantine: false, crit: false, halve: false);

        Assert.True(stone.Dead);
        Assert.True(fight.Antimagic.Ended[0]);
        Assert.Equal(1, fight.Antimagic.DestroyedRound[0]);
        Assert.Equal(0, guard.Kills);
        Assert.True(guard.Hp < 60 && warden.Hp < 60, $"Guard {guard.Hp}, Warden {warden.Hp}");
        Assert.Equal(60, archer.Hp);
        Assert.Equal(200, ogre.Hp);

        var hp = (guard.Hp, warden.Hp);
        fight.ApplyDamage(guard, stone, Scripted.Damage(45), magical: false, silvered: false, adamantine: false, crit: false, halve: false);
        Assert.Equal(hp, (guard.Hp, warden.Hp));
    }

    /// <summary>With no standing front-liner on the other side, the burst hits its back line.</summary>
    [Fact]
    public void ObjectAtZeroHp_TheOtherSideHasNoStandingFrontLiner_BurstsOnItsBackLine()
    {
        var fight = Scripted.Begin(Spec([Guard("Guard"), Guard("Archer", position: "back")], [Ogre(hp: 200)], BurstingStone));
        var stone = fight.Antimagic!.Objects[0];
        var guard = fight.Named("Guard");
        var archer = fight.Named("Archer");
        guard.Hp = 0;
        guard.Down = true;

        fight.ApplyDamage(archer, stone, Scripted.Damage(45), magical: false, silvered: false, adamantine: false, crit: false, halve: false);

        Assert.True(archer.Hp < 60, $"Archer {archer.Hp}");
        Assert.Equal(200, fight.Named("Ogre").Hp);
    }

    /// <summary>
    /// The result line gives each object's figure (A2 dropped the object rows): how often it was destroyed and when; the
    /// burst clause only once an object with a burst was destroyed.
    /// </summary>
    [Fact]
    public void Line_SaysHowOftenTheObjectWasDestroyed_AndInWhichRound()
    {
        var setup = SimulationPreparation.Prepare(Spec([Guard("Guard")], [Ogre(hp: 200)], BurstingStone)).Setup;
        var tally = new FieldTally(setup.Fields!);
        var fight = new Fight(setup);
        fight.Begin(1);
        var line = AntimagicReport.Line(Added(tally, fight));
        Assert.Contains("Set Stone never destroyed", line, StringComparison.Ordinal);
        Assert.DoesNotContain("bursts", line, StringComparison.Ordinal);

        fight.Begin(2);
        fight.ApplyDamage(fight.Named("Guard"), fight.Antimagic!.Objects[0], Scripted.Damage(45), magical: false, silvered: false, adamantine: false, crit: false, halve: false);

        line = AntimagicReport.Line(Added(tally, fight));
        Assert.Contains("Set Stone destroyed in 50% (mean round 1.0)", line, StringComparison.Ordinal);
        Assert.EndsWith("; bursts hit only the other side's nearest line.", line, StringComparison.Ordinal);
    }

    private static FieldTally Added(FieldTally tally, Fight fight)
    {
        tally.Add(fight);
        return tally;
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Fallback weapons.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// With any field each caster archetype gets its simple weapon (cleric Mace, druid Quarterstaff, the others a Dagger),
    /// in its own fallback queue and never in the Action queue; without a field, and for a martial, there is none.
    /// </summary>
    [Theory]
    [InlineData("cleric", "Mace", "1d6")]
    [InlineData("druid", "Quarterstaff", "1d6")]
    [InlineData("bard", "Dagger", "1d4")]
    [InlineData("wizard", "Dagger", "1d4")]
    [InlineData("sorcerer", "Dagger", "1d4")]
    [InlineData("warlock", "Dagger", "1d4")]
    public void Prepare_ACasterInAFightWithAField_GetsItsFallbackWeapon_OutsideTheActionQueue(string archetype, string weapon, string dice)
    {
        const string field = """{"fields": [{"kind": "full", "carried_by": "Ogre"}]}""";
        var with = SimulationPreparation.Prepare(Spec([Arch(archetype, 5), Arch("fighter", 5)], [Ogre()], field)).Setup;
        var without = SimulationPreparation.Prepare(Spec([Arch(archetype, 5), Arch("fighter", 5)], [Ogre()], null)).Setup;

        var build = with.Templates[0].Pc!;
        var fallback = Assert.Single(build.FallbackQueue);
        Assert.Equal(weapon, build.Attacks[fallback].A.Name);
        Assert.Equal(dice, string.Concat(build.Attacks[fallback].Dice.Select(d => $"{d.Count}d{d.Sides}")));
        Assert.DoesNotContain(fallback, build.ActionQueue);
        Assert.Empty(with.Templates[1].Pc!.FallbackQueue);
        Assert.Empty(without.Templates[0].Pc!.FallbackQueue);
        Assert.Equal(without.Templates[0].Pc!.Attacks.Length + 1, build.Attacks.Length);
    }

    /// <summary>A full field on an object in the enemies' back line: with the Ogre in front and the wizard with the party, it covers no one (A2.1).</summary>
    private const string NoOneCovered = """{"fields": [{"kind": "full", "object": {"side": "enemies", "position": "back", "ac": 10, "hp": 10}}]}""";

    /// <summary>A wizard with only its cantrip (the seam drops the slot plan), against an Ogre: every Action turn's attack lines.</summary>
    private static List<string> WizardTurns(Func<Creature, Creature, double>? factor, string antimagic = NoOneCovered)
    {
        var turns = new List<string>();
        for (ulong seed = 1; seed <= 20; seed++)
        {
            var fight = TraitKit.Begin(Spec([Arch("wizard", 5)], [Ogre(hp: 500)], antimagic), TraitKit.ForAll(ArchetypeTraits.None), seed);
            fight.SpellFactorOverride = factor;
            var wizard = fight.Named("Wizard");
            var log = new CombatLog(1_000_000);
            fight.Begin(seed, log);
            for (var round = 0; round < 3 && wizard.Up; round++)
            {
                var before = log.Finish(string.Empty).Length;
                fight.TakeTurn(wizard);
                turns.Add(log.Finish(string.Empty)[before..]);
            }
        }

        return turns;
    }

    private static int Attacks(string turn, string name) =>
        turn.Split('\n').Count(l => l.TrimStart().StartsWith(name + " (", StringComparison.Ordinal) && l.Contains(" vs ", StringComparison.Ordinal));

    /// <summary>A wizard in a fight with a field that covers no one (the factor is 1) attacks with Fire Bolt alone, never Fire Bolt and the Dagger.</summary>
    [Fact]
    public void Wizard_NotCovered_CastsFireBoltAlone()
    {
        var turns = WizardTurns(factor: null);

        Assert.All(turns, t => Assert.Equal(0, Attacks(t, "Dagger")));
        Assert.All(turns, t => Assert.Equal(1, Attacks(t, "Fire Bolt")));
    }

    /// <summary>A fully covered wizard (every spell refused: factor 0) attacks with its Dagger, once per Action, and casts nothing.</summary>
    [Fact]
    public void Wizard_FullyCovered_AttacksWithItsDagger_OncePerAction()
    {
        var turns = WizardTurns(factor: (_, _) => 0);

        Assert.All(turns, t => Assert.Equal(1, Attacks(t, "Dagger")));
        Assert.All(turns, t => Assert.Equal(0, Attacks(t, "Fire Bolt")));
    }

    /// <summary>
    /// In a check field the wizard compares P(pass) × Fire Bolt's value with the Dagger's: at 0.9 Fire Bolt (2d10 at level
    /// 5) is still worth more and it keeps casting; at 0.1 it draws the Dagger.
    /// </summary>
    [Theory]
    [InlineData(0.9, "Fire Bolt")]
    [InlineData(0.1, "Dagger")]
    public void Wizard_InACheckField_KeepsCasting_WhileItsCantripIsWorthMore(double pass, string expected)
    {
        var turns = WizardTurns((_, _) => pass, """{"fields": [{"kind": "check", "dc": 15, "object": {"side": "enemies", "position": "back", "ac": 10, "hp": 10}}]}""");

        Assert.All(turns, t => Assert.Equal(1, Attacks(t, expected)));
    }

    /// <summary>
    /// With its own traits (the slot plan's path, <c>PlanAction</c>) and a field that covers no one, a level 5 wizard and
    /// cleric never draw their weapon: their spells and cantrips are worth more, and the weapon is in no queue.
    /// </summary>
    [Fact]
    public void Casters_WithTheirSlotPlans_NotCovered_NeverDrawTheirWeapon()
    {
        var spec = Spec([Arch("wizard", 5), Arch("cleric", 5)], [Ogre(), Ogre(name: "Brute")], NoOneCovered);
        for (ulong seed = 1; seed <= 20; seed++)
        {
            var fight = new Fight(SimulationPreparation.Prepare(spec).Setup);
            var log = new CombatLog(1_000_000);
            fight.Run(seed, log);

            var text = log.Finish(string.Empty);
            Assert.DoesNotContain("  Dagger (", text, StringComparison.Ordinal);
            Assert.DoesNotContain("  Mace (", text, StringComparison.Ordinal);
        }
    }
}
