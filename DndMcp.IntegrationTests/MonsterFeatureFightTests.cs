using DndMcp.IntegrationTests.Infrastructure;
using Xunit;

namespace DndMcp.IntegrationTests;

/// <summary>
/// Stage 3 lane FEAT-PIN: one seeded SRD fight per monster feature through <c>balance_simulate</c>, asserting the replay
/// line the feature writes. The engine tests build their blocks by hand, so only these catch a break between the normalizer
/// and the engine. Every call has a fixed seed and iteration count, so the fight a replay number names never changes (a
/// change to the dice a fight draws moves these numbers: pick the next replay that shows the line).
///
/// <para>
/// Rules (each edition's <c>5e-SRD-Monsters.json</c> and <c>5e-SRD-Spells.json</c>): 2024 "vampire-spawn" Bite ("The target's
/// Hit Point maximum decreases by an amount equal to the Necrotic damage taken"), 2024 "succubus" Draining Kiss ("Success: Half
/// damage. Failure or Success: The target's Hit Point maximum decreases by an amount equal to the damage taken") and Dominate
/// Person ("Each time the target takes damage, it makes a new Wisdom saving throw"), 2024 "vampire-vampire" Charm Person
/// ("Charmed ... until you or your allies damage it").
/// </para>
/// </summary>
public sealed class MonsterFeatureFightTests : IClassFixture<McpServerHarness>
{
    private readonly McpServerHarness _server;

    public MonsterFeatureFightTests(McpServerHarness server)
    {
        _server = server;
    }

    private Task<string> Fight(string monster, int count, int fighters, int iterations, int replay, string edition = "2024", string? more = null) =>
        SimulateToolTests.SimulateAsync(_server,
            $$"""{"party": [{"archetype": "fighter", "level": 9, "edition": "{{edition}}", "count": {{fighters}}}], "enemies": [{"monster": "{{monster}}", "count": {{count}}}{{more}}], "iterations": {{iterations}}, "seed": 5, "replay": {{replay}}, "edition": "{{edition}}"}""");

    /// <summary>Q1: the vampire spawn's Bite is a save action; the target's maximum drops by the necrotic damage it took.</summary>
    [Fact]
    public async Task VampireSpawnBite_LowersTheMaximumByTheNecroticDamage()
    {
        var party = """[{"archetype": "fighter", "level": 5, "edition": "2024", "count": 3}]""";
        var text = await SimulateToolTests.SimulateAsync(_server,
            $$"""{"party": {{party}}, "enemies": [{"monster": "Vampire Spawn", "count": 2}], "iterations": 20, "seed": 5, "replay": 2, "edition": "2024"}""");

        Assert.Contains("Fighter takes 21 (14 necrotic + 7 piercing) → HP 21/49", text, StringComparison.Ordinal);
        Assert.Contains("Fighter's hit point maximum drops by 14 to 35", text, StringComparison.Ordinal);
    }

    /// <summary>Q1: a succubus's Draining Kiss drains half when the save succeeds and half damage is taken.</summary>
    [Fact]
    public async Task SuccubusDrainingKiss_ASavedKissStillDrainsTheHalfItDealt()
    {
        var party = """[{"archetype": "fighter", "level": 5, "edition": "2024", "count": 3}]""";
        var text = await SimulateToolTests.SimulateAsync(_server,
            $$"""{"party": {{party}}, "enemies": [{"monster": "Succubus", "count": 2}], "iterations": 20, "seed": 5, "replay": 4, "edition": "2024"}""");

        Assert.Contains("Fighter 3 vs Draining Kiss: con save d20 13+6 = 19 vs DC 15 → success", text, StringComparison.Ordinal);
        Assert.Contains("Fighter 3 takes 10 psychic → HP 15/49, charmed", text, StringComparison.Ordinal);
        Assert.Contains("Fighter 3's hit point maximum drops by 10 to 39", text, StringComparison.Ordinal);
    }

    /// <summary>Q5 (FEAT-S check FS5): Charm Person ends when the charmed creature takes damage.</summary>
    [Fact]
    public async Task CharmPerson_EndsWhenTheCharmedCreatureTakesDamage()
    {
        var text = await Fight("Vampire", 1, 3, 30, 4, more: """, {"monster": "Ogre", "count": 2}""");

        Assert.Contains("Charm Person (DC 17 wis) on Fighter", text, StringComparison.Ordinal);
        Assert.Contains("Fighter is charmed (for the fight)", text, StringComparison.Ordinal);
        Assert.Contains("Fighter is no longer charmed (it took damage)", text, StringComparison.Ordinal);
    }

    /// <summary>Q5 (FEAT-S check FS5): a dominated creature makes a new Wisdom save each time it takes damage, and the save can end it.</summary>
    [Fact]
    public async Task DominatePerson_SavesEachTimeItsHolderTakesDamage_AndTheSaveEndsIt()
    {
        var text = await Fight("Succubus", 1, 3, 40, 6, more: """, {"monster": "Ogre", "count": 2}""");

        Assert.Contains("Dominate Person (DC 15 wis) on Fighter 3", text, StringComparison.Ordinal);
        Assert.Contains("Fighter 3 saves against charmed on taking damage: wis save d20 15+1 = 16 vs DC 15 → ends it", text, StringComparison.Ordinal);
    }

    private Task<string> Raw(string party, string enemies, int iterations, int replay, string edition) =>
        SimulateToolTests.SimulateAsync(_server,
            $$"""{"party": {{party}}, "enemies": {{enemies}}, "iterations": {{iterations}}, "seed": 5, "replay": {{replay}}, "edition": "{{edition}}"}""");

    private static string Archetype(string name, int level, string edition, int count) =>
        $$"""{"archetype": "{{name}}", "level": {{level}}, "edition": "{{edition}}", "count": {{count}}}""";

    private static string Monster(string name, int count) => $$"""{"monster": "{{name}}", "count": {{count}}}""";

    // ------------------------------------------------------------------------------------------------------------------
    // P1: one seeded SRD fight per F-item (review B22), through the normalizer and the engine.

    /// <summary>
    /// F1, 2014 "iron-golem" Fire Absorption ("Whenever the golem is subjected to fire damage, it takes no damage and
    /// instead regains a number of hit points equal to the fire damage dealt"). A fire-using ally (the 2014 fire elemental's
    /// touch) fights beside a level 11 fighter (+1 weapon); the golem heals on each fire hit.
    /// </summary>
    [Fact]
    public async Task IronGolem2014_AbsorbsFire_AndHealsByIt()
    {
        var text = await Raw($"[{Archetype("fighter", 11, "2014", 1)}, {Monster("Fire Elemental", 1)}]", $"[{Monster("Iron Golem", 1)}]", 20, 1, "2014");

        Assert.Contains("Iron Golem absorbs 4 fire: regains 4 HP → HP 175/210", text, StringComparison.Ordinal);
    }

    /// <summary>
    /// F2, 2014 "rakshasa" Limited Magic Immunity ("It can't be affected or detected by spells of 6th level or lower unless it
    /// wishes to be"). The archetype wizard's Fire Bolt (a spell of level 0) reaches it with no effect. The engine never casts
    /// a 1st-level Magic Missile at it, because it values that cast at 0 (H7), so the cantrip is the spell the log shows.
    /// </summary>
    [Fact]
    public async Task Rakshasa2014_IsNotAffectedByALowLevelSpell()
    {
        var text = await Raw($"[{Archetype("wizard", 1, "2014", 4)}]", $"[{Monster("Rakshasa", 1)}]", 20, 1, "2014");

        Assert.Contains("    Rakshasa is not affected by the spell\n  Fire Bolt: no effect", text, StringComparison.Ordinal);
    }

    /// <summary>
    /// F3, 2014 "boar" Charge ("If the boar moves at least 20 feet straight toward a target and then hits it with a tusk attack
    /// on the same turn, the target takes an extra 3 (1d6) slashing damage. If the target is a creature, it must succeed on a
    /// DC 11 Strength saving throw or be knocked prone"): the rider's save is rolled on the boar's first hit, and only then.
    /// </summary>
    [Fact]
    public async Task Boar2014_ChargeRider_RollsItsSaveOnTheFirstTurn()
    {
        var text = await Raw($"[{Archetype("fighter", 1, "2014", 2)}]", $"[{Monster("Boar", 2)}]", 20, 1, "2014");

        var round2 = text.IndexOf("Round 2\nFighter's turn", StringComparison.Ordinal);
        var save = text.IndexOf("Fighter 2 vs Tusk: str save d20 16+5 = 21 vs DC 11 → success", StringComparison.Ordinal);
        Assert.InRange(save, 1, round2 - 1);
        Assert.Contains("Fighter 2 takes 7 slashing → HP 5/12", text, StringComparison.Ordinal);
    }

    /// <summary>
    /// F5, 2024 "allosaurus" Pounce ("If the allosaurus moves 30+ feet straight toward a target and hits it with a Claw attack
    /// on the same turn, the target has the Prone condition. If the target is Prone, the allosaurus can make one Bite attack
    /// against it as a Bonus Action"): the follow-up Bite on the prone fighter.
    /// </summary>
    [Fact]
    public async Task Allosaurus2024_Pounce_FollowsUpWithABiteOnThePronePc()
    {
        var text = await Raw($"[{Archetype("fighter", 1, "2024", 3)}]", $"[{Monster("Allosaurus", 1)}]", 20, 1, "2024");

        Assert.Contains("    Fighter is prone (until it stands)\n  Bite at the prone Fighter (part of the action)\n  Bite vs Fighter:", text, StringComparison.Ordinal);
    }

    /// <summary>
    /// F7, 2014 "specter" Life Drain ("The target must succeed on a DC 10 Constitution saving throw or its hit point maximum
    /// is reduced by an amount equal to the damage taken"): the failed save lowers the maximum by the necrotic damage.
    /// </summary>
    [Fact]
    public async Task Specter2014_LifeDrain_LowersTheMaximumHitPoints()
    {
        var text = await Raw($"[{Archetype("fighter", 3, "2014", 3)}]", $"[{Monster("Specter", 2)}]", 20, 2, "2014");

        Assert.Contains("Fighter vs its hit point maximum drain: con save d20 1+4 = 5 vs DC 10 → failure\n    Fighter's hit point maximum drops by 7 to 21", text, StringComparison.Ordinal);
    }

    /// <summary>
    /// F4 (with S1's lost turn), 2024 "adult-red-dragon" Commanding Presence casts Command; "Grovel" ends the target's turn.
    /// The Commanded PC's turn is logged as a lost turn, never as incapacitated.
    /// </summary>
    [Fact]
    public async Task AdultRedDragon2024_CommandedPc_LosesItsTurn()
    {
        var text = await Raw($"[{Archetype("fighter", 9, "2024", 3)}]", $"[{Monster("Adult Red Dragon", 1)}]", 20, 1, "2024");

        Assert.Contains("Command (DC 20 wis) on Fighter 3, Fighter 2\n", text, StringComparison.Ordinal);
        Assert.Contains("    Fighter 3 loses its turns (until the end of its next turn)\n", text, StringComparison.Ordinal);
        Assert.Contains("Fighter 3's turn (HP 94/94, prone)\n  loses its turn: no action\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("incapacitated: no action", text, StringComparison.Ordinal);
    }

    /// <summary>
    /// F6, 2014 "mage" Counterspell ("You attempt to interrupt a creature in the process of casting a spell"): a party wizard's
    /// Fireball is countered by the monster's reaction.
    /// </summary>
    [Fact]
    public async Task Mage2014_CountersAPartyFireball()
    {
        var text = await Raw($"[{Archetype("wizard", 5, "2014", 3)}]", $"[{Monster("Mage", 1)}]", 20, 1, "2014");

        Assert.Contains("    Mage casts Counterspell (reaction) at Wizard's level 3 spell\n    the spell is countered: no effect\n  casts Fireball (3rd-level slot): no effect", text, StringComparison.Ordinal);
    }
}
