using DndMcp.Domain.Simulation;
using DndMcp.Domain.Simulation.Archetypes;
using Xunit;

namespace DndMcp.Tests.Simulation.Stage3;

/// <summary>
/// Stage 3 lane DEFLECT (S3-D4): the monk archetype's Deflect Attacks (2024) and Deflect Missiles (2014), hook H12.
/// Rules: 2024 <c>5e-SRD-Features.json</c> "monk-deflect-attacks" (Monk 3: "When an attack roll hits you and its damage
/// includes Bludgeoning, Piercing, or Slashing damage, you can take a Reaction to reduce the attack's total damage against
/// you. The reduction equals 1d10 plus your Dexterity modifier and Monk level.") and "monk-deflect-energy" (13: any type);
/// 2014 "deflect-missiles" (3: "a ranged weapon attack", the same reduction).
/// </summary>
public sealed class DeflectTests
{
    private static SimulationCombatant Monk(int level, string edition) =>
        new(new CombatantSpec { Archetype = "monk", Level = level, Edition = edition, Hp = 500 });

    private static SimulationCombatant Foe() =>
        SimKit.Monster(TestStatBlocks.Create("Stabber", 12, 500, "50d8", (10, 10, 10, 10, 10, 10), [TestStatBlocks.Attack("Stab", 30, "11", "piercing")],
            multiattacks: [TestStatBlocks.Multiattack(("Stab", 2))]));

    private static Fight Begin(int level, string edition, ulong seed = 1) =>
        Scripted.Begin([Monk(level, edition)], [Foe()], seed, edition);

    [Fact]
    public void TraitsAppearFromLevelThree_AndNeverBelow()
    {
        Assert.Null(MartialTraits.For("monk", 2, "2024"));
        var at3 = MartialTraits.For("monk", 3, "2024")!;
        Assert.Equal(3, at3.DeflectLevel);
        Assert.False(at3.DeflectAnyType);
        Assert.False(at3.Evasion);
        Assert.True(MartialTraits.For("monk", 13, "2024")!.DeflectAnyType);
        var old = MartialTraits.For("monk", 7, "2014")!;
        Assert.True(old.DeflectRangedWeaponOnly);
        Assert.True(old.Evasion);
        Assert.False(old.DeflectAnyType);
    }

    /// <summary>A slashing hit at level 3: the reduction (1d10 + Dex + level) comes off once, the reaction is spent, a second hit is whole.</summary>
    [Fact]
    public void Monk3_SlashingHit_IsReducedOnce_AndSpendsTheReaction()
    {
        var fight = Begin(3, "2024");
        var monk = fight.Named("Monk");
        var foe = fight.Named("Stabber");
        var dex = monk.T.DexMod;

        var first = Scripted.Damage(30);
        fight.DeflectHit(monk, foe, first, ranged: false, weapon: true);
        var removed = 30 - first[DamageTypes.Of("slashing")];
        Assert.InRange(removed, 1 + dex + 3, 10 + dex + 3);
        Assert.False(monk.ReactionAvailable);

        var second = Scripted.Damage(30);
        fight.DeflectHit(monk, foe, second, false, true);
        Assert.Equal(30, second[DamageTypes.Of("slashing")]);
    }

    /// <summary>Fire is not deflected at 3 (2024 B/P/S only) and costs no reaction; at 13 Deflect Energy takes any type.</summary>
    [Fact]
    public void Fire_IsNotDeflectedAt3_ButIsAt13()
    {
        var low = Begin(3, "2024");
        var fire = Scripted.Damage(30, "fire");
        low.DeflectHit(low.Named("Monk"), low.Named("Stabber"), fire, false, true);
        Assert.Equal(30, fire[DamageTypes.Of("fire")]);
        Assert.True(low.Named("Monk").ReactionAvailable);

        var high = Begin(13, "2024");
        var burn = Scripted.Damage(60, "fire");
        high.DeflectHit(high.Named("Monk"), high.Named("Stabber"), burn, false, true);
        Assert.True(burn[DamageTypes.Of("fire")] < 60);
        Assert.False(high.Named("Monk").ReactionAvailable);
    }

    /// <summary>The reduction comes off the qualifying types first, then the rest, floored at 0.</summary>
    [Fact]
    public void Reduction_TakesQualifyingTypesFirst_ThenTheRest_FlooredAtZero()
    {
        var fight = Begin(3, "2024");
        var hit = Scripted.Damage(1, "slashing");
        hit[DamageTypes.Of("fire")] = 100;
        fight.DeflectHit(fight.Named("Monk"), fight.Named("Stabber"), hit, false, true);
        Assert.Equal(0, hit[DamageTypes.Of("slashing")]); // the whole slashing part first
        Assert.True(hit[DamageTypes.Of("fire")] < 100); // then fire
        Assert.True(hit[DamageTypes.Of("fire")] >= 0);

        var tiny = Begin(3, "2024");
        var one = Scripted.Damage(1);
        tiny.DeflectHit(tiny.Named("Monk"), tiny.Named("Stabber"), one, false, true);
        Assert.Equal(0, one[DamageTypes.Of("slashing")]);
    }

    /// <summary>2014 Deflect Missiles: a ranged weapon attack only; a melee weapon attack and a ranged spell attack are not deflected.</summary>
    [Fact]
    public void Monk2014_DeflectsRangedWeaponOnly()
    {
        var fight = Begin(5, "2014");
        var monk = fight.Named("Monk");
        var foe = fight.Named("Stabber");

        var melee = Scripted.Damage(30, "piercing");
        fight.DeflectHit(monk, foe, melee, ranged: false, weapon: true);
        Assert.Equal(30, melee[DamageTypes.Of("piercing")]);

        var spell = Scripted.Damage(30, "fire");
        fight.DeflectHit(monk, foe, spell, ranged: true, weapon: false);
        Assert.Equal(30, spell[DamageTypes.Of("fire")]);
        Assert.True(monk.ReactionAvailable);

        // Deflect Missiles names no damage type: a fire-only ranged weapon attack (an enemy build's) is deflected, a fire spell attack is not.
        var fireArrow = Scripted.Damage(30, "fire");
        fight.DeflectHit(monk, foe, fireArrow, ranged: true, weapon: true);
        Assert.True(fireArrow[DamageTypes.Of("fire")] < 30);
        Assert.False(monk.ReactionAvailable);
        fight.StartOfTurn(monk);

        var arrow = Scripted.Damage(30, "piercing");
        fight.DeflectHit(monk, foe, arrow, ranged: true, weapon: true);
        Assert.True(arrow[DamageTypes.Of("piercing")] < 30);
        Assert.False(monk.ReactionAvailable);
    }

    /// <summary>
    /// Review R5: an archetype wizard's Fire Bolt reaches the monk through the PC attack site, which passes
    /// <c>weapon = !attack.A.IsSpell</c>, so a 2014 monk never deflects it (the 2024 monk would: a spell with an attack roll).
    /// </summary>
    [Fact]
    public void EnemyWizardFireBolt_IsNeverDeflectedByA2014Monk()
    {
        var sawBolt = false; var lastText = "";
        for (ulong seed = 1; seed <= 30; seed++)
        {
            var spec = SimKit.Spec([Monk(5, "2014")], [new(new CombatantSpec { Archetype = "wizard", Level = 1, Edition = "2014", Hp = 500 })], edition: "2014");
            var fight = Scripted.Begin(spec, seed);
            var log = new CombatLog(100_000);
            fight.Begin(seed, log);
            for (var turn = 0; turn < 4; turn++) // the two 1st-level slots go first; then it casts Fire Bolt
            {
                fight.StartOfTurn(fight.Named("Wizard"));
                fight.TakeTurn(fight.Named("Wizard"));
            }

            var text = log.Finish("");
            lastText = text; sawBolt |= text.Contains("Fire Bolt", StringComparison.Ordinal);
            Assert.DoesNotContain("Deflect", text, StringComparison.Ordinal);
        }

        Assert.True(sawBolt, lastText);
    }

    /// <summary>One direct hook call: the reduction is logged under the edition's name and the next turn restores the reaction.</summary>
    [Theory]
    [InlineData("2014", "Deflect Missiles")]
    [InlineData("2024", "Deflect Attacks")]
    public void LoggedAndPerRound(string edition, string name)
    {
        var fight = Scripted.Begin([Monk(5, edition)], [Foe()], 2, edition);
        var log = new CombatLog(100_000);
        fight.Begin(2, log);
        var monk = fight.Named("Monk");
        var foe = fight.Named("Stabber");
        var damage = Scripted.Damage(20, "bludgeoning");
        fight.DeflectHit(monk, foe, damage, ranged: true, weapon: true);
        var text = log.Finish("");
        Assert.Contains($"Monk uses {name} (reaction): -", text, StringComparison.Ordinal);
        fight.StartOfTurn(monk);
        Assert.True(monk.ReactionAvailable);
    }

    /// <summary>
    /// Neutral: a monk-free party draws the same dice as <c>stage3-w0</c> (the hash is of the serialized report, replay included,
    /// taken on that tree), so no die is drawn, and no text changes, for a creature without Deflect.
    /// </summary>
    [Fact]
    public void NoMonk_SameDiceAsTheBase()
    {
        var spec = SimKit.Spec(
            [new(new CombatantSpec { Archetype = "fighter", Level = 5, Edition = "2024" }), new(new CombatantSpec { Archetype = "rogue", Level = 5, Edition = "2024" }),
             new(new CombatantSpec { Archetype = "barbarian", Level = 5, Edition = "2024" })],
            [SimKit.Monster(TestStatBlocks.Troll)], iterations: 200, replay: 1, edition: "2024");
        var json = System.Text.Json.JsonSerializer.Serialize(Simulator.Run(spec, 3));
        Assert.DoesNotContain("Deflect", json, StringComparison.Ordinal);
        Assert.Equal("5B80B3E7CCCBF193445F761A1A9EE35E5C9931445EDF6FBA18433F5EEA2C2391", Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(json))));
    }
}
