using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using DndMcp.Domain.Features;
using DndMcp.Domain.Simulation;
using Xunit;

namespace DndMcp.Tests.Simulation.Stage2;

/// <summary>
/// Lane ANTI, builder A3 (contract 4.3b A3.5): the encounter test. Five 2024 level 8 archetypes against a stone bearer and
/// six skirmishers, with two converging DC 15 check fields (one carried, one set on the enemy front line) and the bearer's
/// three creature traits. It asserts the mechanics, not a win rate: both front lines start fully covered; no spell is cast
/// into the full field (no Spirit Guardians, the bard casts at no covered creature); the martials, the bard's Dagger and
/// the cleric's Mace hit the Set Stone first; its burst hits the party's front line and the front lines drop to a DC 15
/// check; casters upcast to 4th past the bearer's absorbing, a 3rd-level or lower spell at it is absorbed; the bearer's hits
/// end concentration; its stone drops into the enemy front line, attackable; Rage and the monk's strikes work. The names
/// are the contract's neutral ones.
/// </summary>
public sealed class AntimagicEncounterTests
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    private const string BearerBuild =
        """
        {"name": "Stone Bearer", "edition": "2024", "level": 8,
         "attacks": [{"name": "Greatsword", "count": 3, "to_hit": {"total": 9}, "damage": "2d6+5", "damage_type": "slashing", "ability_to_damage": false, "properties": ["melee"]}],
         "modifiers": [{"kind": "extra_damage", "name": "Force Edge", "dice": "1d10", "type": "force"}]}
        """;

    private const string SkirmisherBuild =
        """
        {"name": "Skirmisher", "edition": "2024", "level": 5,
         "attacks": [{"name": "Shortsword", "count": 2, "to_hit": {"total": 6}, "damage": "1d6+4", "damage_type": "piercing", "ability_to_damage": false, "properties": ["melee"]}],
         "modifiers": [{"kind": "extra_damage", "name": "Flank", "dice": "2d6", "type": "piercing", "when": "first_hit_per_turn"}]}
        """;

    private const string Example =
        """
        {"fields": [
           {"name": "Worn Stone", "kind": "check", "dc": 15, "converge": true, "carried_by": "Stone Bearer",
            "object": {"ac": 17, "hp": 45, "immune": ["spells", "poison", "psychic"], "burst": {"dice": "6d6", "type": "force", "save": "dex", "dc": 15}}},
           {"name": "Set Stone", "kind": "check", "dc": 15, "converge": true,
            "object": {"side": "enemies", "position": "front", "ac": 17, "hp": 45, "immune": ["spells", "poison", "psychic"],
                       "burst": {"dice": "6d6", "type": "force", "save": "dex", "dc": 15}}}],
         "creatures": [{"name": "Stone Bearer", "ignores_fields": true, "hits_end_concentration": true, "absorbs_spells": {"max_level": 3, "temp_hp": 15}}]}
        """;

    private static readonly string[] Martials = ["Barbarian", "Monk", "Fighter"];

    private static readonly string[] PartyFront = ["Barbarian", "Monk", "Fighter", "Cleric"];

    internal static SimulationSpec Spec(int iterations = 2_000) => new()
    {
        Party = new[] { "barbarian", "monk", "fighter", "bard", "cleric" }
            .Select(a => new SimulationCombatant(new CombatantSpec { Name = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(a), Archetype = a, Level = 8 }))
            .ToList(),
        Enemies =
        [
            new(new CombatantSpec
            {
                Name = "Stone Bearer", Build = SimKit.Build(BearerBuild), Hp = 153, Ac = 17, InitiativeBonus = 6,
                Saves = new SavesSpec { Str = 9, Dex = 2, Con = 8, Int = 2, Wis = 7, Cha = 1 },
            }),
            new(new CombatantSpec { Name = "Skirmisher", Build = SimKit.Build(SkirmisherBuild), Hp = 65, Ac = 16, InitiativeBonus = 6, Count = 6 }),
        ],
        Edition = "2024",
        Iterations = iterations,
        Antimagic = JsonSerializer.Deserialize<AntimagicSpec>(Example, Json),
    };

    private static Creature Object(Fight fight, string name) => fight.Antimagic!.Objects.Single(o => o.Label == name);

    private static void Hurt(Fight fight, Creature source, Creature target, int amount) =>
        fight.ApplyDamage(source, target, Scripted.Damage(amount), magical: false, silvered: false, adamantine: false, crit: false, halve: false);

    /// <summary>Both stones anchor on the enemy front line, so both front lines start fully covered; the back-line bard is outside.</summary>
    [Fact]
    public void Encounter_BothFrontLinesStartFullyCovered()
    {
        var fight = Scripted.Begin(Spec(), 1209);

        foreach (var c in fight.Creatures.Where(c => c.Label != "Bard"))
        {
            Assert.True(fight.StateOf(c).Full, c.Label);
        }

        Assert.False(fight.StateOf(fight.Named("Bard")).Any);
        Assert.True(Object(fight, "Set Stone").Front);
        Assert.True(fight.Antimagic!.Carried[0]);
    }

    /// <summary>
    /// 200 logged fights, each read up to the line where the Set Stone is destroyed (both stones stand until then): no spell
    /// goes into the full field (no Spirit Guardians, no spell of the bard's at any enemy, no target trimmed by the gate),
    /// and every weapon attack of the martials, the cleric's Mace and the bard's Dagger goes to the Set Stone. Then its burst
    /// catches only party front-liners. Across the fights the bearer absorbs a spell, its hits end a concentration, and it
    /// drops its stone into the enemy front line.
    /// </summary>
    [Fact]
    public void Encounter_TheStoneFirst_NoSpellIntoTheFullField_ThenTheBurst()
    {
        var spec = Spec();
        var absorbed = 0;
        var ended = 0;
        var dropped = 0;
        var destroyed = 0;
        for (ulong seed = 1; seed <= 200; seed++)
        {
            var fight = new Fight(SimulationPreparation.Prepare(spec).Setup);
            var log = new CombatLog(1_000_000);
            fight.Run(seed, log);
            var lines = log.Finish(string.Empty).Split('\n');
            var end = Array.FindIndex(lines, l => l.Contains("Set Stone is destroyed", StringComparison.Ordinal));
            var before = end < 0 ? lines : lines[..end];
            var turn = string.Empty;
            var clericDead = false;
            foreach (var line in before)
            {
                if (Regex.Match(line, @"^(.+)'s turn \(") is { Success: true } m)
                {
                    turn = m.Groups[1].Value;
                    continue;
                }

                clericDead |= line.Contains("Cleric dies", StringComparison.Ordinal); // then no caster of the party is inside the Set Stone's field

                Assert.DoesNotContain("Spirit Guardians", line, StringComparison.Ordinal);
                Assert.DoesNotContain("inside a full field", line, StringComparison.Ordinal);
                Assert.DoesNotContain("a full field covers", line, StringComparison.Ordinal);
                if (turn == "Bard")
                {
                    Assert.DoesNotContain("casts", line, StringComparison.Ordinal);
                    Assert.False(line.Contains("Starry Wisp (", StringComparison.Ordinal), line);
                }

                var weapon = (Martials.Contains(turn) && Regex.IsMatch(line, @"^  \S") && line.Contains(" vs ", StringComparison.Ordinal) && line.Contains('→')) ||
                             (turn == "Cleric" && line.TrimStart().StartsWith("Mace (", StringComparison.Ordinal)) ||
                             (turn == "Bard" && line.TrimStart().StartsWith("Dagger (", StringComparison.Ordinal));
                if (weapon && !clericDead)
                {
                    Assert.True(line.Contains(" vs Set Stone:", StringComparison.Ordinal), $"seed {seed}, {turn}: {line}");
                }
            }

            if (end >= 0)
            {
                destroyed++;
                var burst = lines[(end + 1)..].TakeWhile(l => l.StartsWith("    ", StringComparison.Ordinal) || l.Contains("Set Stone burst", StringComparison.Ordinal))
                    .Select(l => Regex.Match(l, @"^\s+(.+) vs Set Stone burst: ")).Where(x => x.Success).Select(x => x.Groups[1].Value).ToList();
                Assert.NotEmpty(burst);
                Assert.All(burst, name => Assert.Contains(name, PartyFront));
            }

            var text = string.Join('\n', lines);
            absorbed += text.Contains("Stone Bearer absorbs the spell", StringComparison.Ordinal) ? 1 : 0;
            ended += text.Contains("is hit by Stone Bearer, whose hits end concentration", StringComparison.Ordinal) ? 1 : 0;
            dropped += text.Contains("Stone Bearer drops Worn Stone: it lies in the front line", StringComparison.Ordinal) ? 1 : 0;
        }

        Assert.True(destroyed > 150, $"destroyed in {destroyed} of 200");
        Assert.True(absorbed > 0);
        Assert.True(ended > 0);
        Assert.True(dropped > 0);
    }

    /// <summary>
    /// When the Set Stone falls (here at once, to the fighter's blow) it bursts once on the party's front line, its field
    /// ends, and the front lines drop to the bearer's DC 15 check; the bard is still outside.
    /// </summary>
    [Fact]
    public void Encounter_TheSetStoneFalls_ItsBurstHitsThePartyFront_AndTheFrontLinesDropToACheck()
    {
        var fight = Scripted.Begin(Spec(), 1209);
        var log = new CombatLog(1_000_000);
        fight.Begin(1209, log);

        Hurt(fight, fight.Named("Fighter"), Object(fight, "Set Stone"), 45);
        var text = log.Finish(string.Empty);

        var caught = Regex.Matches(text, @"(\w+) vs Set Stone burst: ").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(PartyFront.OrderBy(n => n), caught.OrderBy(n => n));
        Assert.True(fight.Antimagic!.Ended[1]);
        foreach (var c in fight.Creatures.Where(c => c.Label != "Bard"))
        {
            var state = fight.StateOf(c);
            Assert.False(state.Full, c.Label);
            Assert.Equal(15, state.Dc);
        }

        Assert.False(fight.StateOf(fight.Named("Bard")).Any);
    }

    /// <summary>
    /// Once only the bearer is left in the check field, with its reaction up, the bard upcasts to 4th to get past its
    /// absorbing (a 3rd-level or lower spell would be taken in).
    /// </summary>
    [Fact]
    public void Encounter_CastersUpcastTo4thPastTheBearer()
    {
        var fight = Scripted.Begin(Spec(), 1209);
        var log = new CombatLog(1_000_000);
        fight.Begin(1209, log);
        var fighter = fight.Named("Fighter");
        Hurt(fight, fighter, Object(fight, "Set Stone"), 45);
        foreach (var c in fight.Creatures.Where(c => c.Label.StartsWith("Skirmisher", StringComparison.Ordinal)))
        {
            Hurt(fight, fighter, c, 500);
        }

        var bearer = fight.Named("Stone Bearer");
        Assert.True(bearer.ReactionAvailable);
        fight.TakeTurn(fight.Named("Bard"));
        var text = log.Finish(string.Empty);

        Assert.Matches(@"casts \w+ \(4th-level slot", text);
        Assert.DoesNotMatch(@"casts \w+ \((1st|2nd|3rd)-level slot", text);
        Assert.DoesNotContain("absorbs the spell", text, StringComparison.Ordinal);
    }

    /// <summary>
    /// When the bearer drops, the Worn Stone lies in the enemy front line, still holding its field, and the stone rule sends
    /// the martials' attacks at it (its field covers the front-line cleric).
    /// </summary>
    [Fact]
    public void Encounter_TheBearerDrops_TheWornStoneLiesInTheFrontLine_Attackable()
    {
        var fight = Scripted.Begin(Spec(), 1209);
        var barbarian = fight.Named("Barbarian");
        Hurt(fight, barbarian, Object(fight, "Set Stone"), 45);
        Assert.Null(fight.StoneTarget(barbarian, melee: true));

        Hurt(fight, barbarian, fight.Named("Stone Bearer"), 500);

        var worn = Object(fight, "Worn Stone");
        Assert.False(fight.Antimagic!.Carried[0]);
        Assert.True(worn.Front);
        Assert.False(fight.Antimagic.Ended[0]);
        Assert.Same(worn, fight.StoneTarget(barbarian, melee: true));
        Assert.Equal(15, fight.StateOf(fight.Named("Cleric")).Dc);
    }

    /// <summary>Inside the full field the barbarian still rages (resistance halves a slashing hit) and the monk's strikes deal their force damage.</summary>
    [Fact]
    public void Encounter_RageAndTheMonksStrikes_WorkInTheFullField()
    {
        var fight = Scripted.Begin(Spec(), 1209);
        var log = new CombatLog(1_000_000);
        fight.Begin(1209, log);
        var barbarian = fight.Named("Barbarian");
        Assert.True(fight.StateOf(barbarian).Full);

        fight.TakeTurn(barbarian);
        var hp = barbarian.Hp;
        Hurt(fight, fight.Named("Skirmisher"), barbarian, 20);

        Assert.Contains("sets up Rage", log.Finish(string.Empty), StringComparison.Ordinal);
        Assert.Equal(hp - 10, barbarian.Hp);

        // The monk's first turn, over a few fights (one turn can miss with all four strikes).
        var strikes = 0;
        for (ulong seed = 1; seed <= 10; seed++)
        {
            var turn = new CombatLog(1_000_000);
            fight.Begin(seed, turn);
            Assert.True(fight.StateOf(fight.Named("Monk")).Full);
            fight.TakeTurn(fight.Named("Monk"));
            strikes += Regex.Matches(turn.Finish(string.Empty), @"Set Stone takes \d+ force").Count;
        }

        Assert.True(strikes > 0);
    }

    /// <summary>
    /// The run's result line (seed 1209, 2,000 fights) gives the A3 figures: the Set Stone destroyed with its mean round,
    /// the Worn Stone dropped, the spells absorbed, hits that ended concentration above 0, and the burst clause.
    /// </summary>
    [Fact]
    public void Encounter_TheResultLine_GivesTheStonesAbsorbingAndConcentration()
    {
        var report = Simulator.Run(Spec(), 1209);

        var line = Assert.Single(report.RunNotes, n => n.StartsWith("Antimagic: ", StringComparison.Ordinal));
        Assert.Matches(@"Worn Stone dropped in \d+% and (destroyed in \d+% \(mean round \d+\.\d\)|never destroyed), Set Stone ", line);
        Assert.Matches(@"Set Stone destroyed in \d+% \(mean round \d+\.\d\)", line);
        // The absorbing mean is under 0.05 since healers heal a dying ally before their setups (POLISH P4): it reads 0.0 here,
        // and that the bearer does absorb spells is pinned by Encounter_TheStoneFirst_NoSpellIntoTheFullField_ThenTheBurst.
        Assert.Matches(@"spells absorbed \d+\.\d times \(\+15 temp HP\)", line);
        Assert.Matches(@"hits ended concentration (0\.[1-9]|[1-9]\d*\.\d) times", line);
        Assert.EndsWith("; bursts hit only the other side's nearest line.", line, StringComparison.Ordinal);
    }
}
