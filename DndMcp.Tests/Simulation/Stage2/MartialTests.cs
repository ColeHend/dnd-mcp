using DndMcp.Domain.Probability;
using DndMcp.Domain.Simulation;
using DndMcp.Domain.Simulation.Archetypes;
using Xunit;

namespace DndMcp.Tests.Simulation.Stage2;

/// <summary>
/// Stage 2 lane MARTIAL (2.2 and C06), scripted: the martial archetypes' features as the SRD writes them, each driven one
/// turn or one hook at a time. Reckless Attack, Brutal Strike, Uncanny Dodge, Evasion, Indomitable and Rage's resistance
/// are archetype traits (S2-D3), so a build or a monster never gets them; the last tests pin that.
/// Rules: 2014 and 2024 <c>5e-SRD-Features.json</c> ("reckless-attack", "barbarian-reckless-attack",
/// "barbarian-brutal-strike", "barbarian-improved-brutal-strike-1"/"-2", "uncanny-dodge", "rogue-uncanny-dodge",
/// "rogue-evasion", "monk-evasion", "indomitable-1-use", "fighter-indomitable", "rage", "barbarian-rage",
/// "barbarian-persistent-rage").
/// </summary>
public sealed class MartialTests
{
    // A target that never dies and is hit by anything but a natural 1, with a feeble attack.
    private static readonly SimulationCombatant Dummy = SimKit.Monster(TestStatBlocks.Sandbag("Target", hp: 50_000, ac: 1));

    private static SimulationCombatant Archetype(string name, int level, string edition, int? hp = null, string? label = null) =>
        new(new CombatantSpec { Name = label, Archetype = name, Level = level, Edition = edition, Hp = hp });

    /// <summary>The catalogue's martial traits at that level, with Reckless Attack's decision fixed (or left to the policy: null).</summary>
    private static Func<SimulationCombatant, Domain.Features.ResolvedBuild, ArchetypeTraits?> Barbarian(int level, string edition, bool? reckless) =>
        TraitKit.ForAll(new ArchetypeTraits { Martial = MartialTraits.For("barbarian", level, edition)! with { ForceReckless = reckless } });

    private static (Fight Fight, CombatLog Log) Logged(SimulationSpec spec, ulong seed = 1)
    {
        var fight = new Fight(SimulationPreparation.Prepare(spec).Setup);
        var log = new CombatLog(100_000);
        fight.Begin(seed, log);
        return (fight, log);
    }

    private static string Turn(Fight fight, CombatLog log, Creature c)
    {
        var before = log.Finish("");
        fight.TakeTurn(c);
        return log.Finish("")[before.Length..];
    }

    private static int RecklessBit(Creature pc) => pc.Martial!.Template.RecklessSource;

    // ------------------------------------------------------------------------------------------------------------------
    // Reckless Attack.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// 2014 "reckless-attack": "advantage on melee weapon attack rolls using Strength during this turn, but attack rolls
    /// against you have advantage until your next turn" (2024 alike, "until the start of your next turn").
    /// </summary>
    [Theory]
    [InlineData("2014")]
    [InlineData("2024")]
    public void Reckless_AdvantageOnItsAttacks_AttackersHaveAdvantageUntilItsNextTurnStarts(string edition)
    {
        var spec = TraitKit.Spec([Archetype("barbarian", 5, edition)], [Dummy], Barbarian(5, edition, reckless: true), edition: edition);
        var (fight, log) = Logged(spec);
        var barbarian = fight.Named("Barbarian");
        var target = fight.Named("Target");

        var turn = Turn(fight, log, barbarian);

        Assert.Contains("attacks recklessly", turn, StringComparison.Ordinal);
        Assert.Equal(2, turn.Split('\n').Count(l => l.Contains("Greataxe (attack) vs Target: d20 adv ", StringComparison.Ordinal)));
        Assert.True(barbarian.RecklessActive);
        Assert.Equal(D20Mode.Advantage, fight.AttackMode(target, barbarian, melee: true, false, false, out _, consume: false));

        fight.StartOfTurn(barbarian);
        Assert.False(barbarian.RecklessActive);
        Assert.Equal(D20Mode.Normal, fight.AttackMode(target, barbarian, melee: true, false, false, out _, consume: false));
    }

    /// <summary>The decision alone costs nothing: only an attack Reckless Attack covers makes the barbarian reckless.</summary>
    [Fact]
    public void Reckless_NoAttackMade_NoDrawback()
    {
        var fight = TraitKit.Begin([Archetype("barbarian", 5, "2024")], [Dummy], Barbarian(5, "2024", reckless: true));
        var barbarian = fight.Named("Barbarian");
        var state = barbarian.Pc!;
        var ctx = state.Turn;
        ctx.Begin(reaction: false);
        ctx.Present = ulong.MaxValue;
        ctx.Target = fight.Named("Target");

        fight.MartialTurnStart(barbarian, state, ctx);

        Assert.NotEqual(0UL, ctx.Present & (1UL << RecklessBit(barbarian))); // the turn would be reckless …
        Assert.False(barbarian.RecklessActive); // … but nothing was attacked, so nobody gains Advantage against it
    }

    /// <summary>
    /// The policy: gain (what Advantage adds to this turn's attacks) against cost (what the enemies' Advantage adds to
    /// their damage on the barbarian). Against an AC 1 target its +7 attacks already hit on anything but a 1, so Advantage
    /// adds little, while a brute with a big, inaccurate swing gains much from Advantage: it stays careful.
    /// </summary>
    [Fact]
    public void Reckless_Policy_OffAgainstADeadlyInaccurateAttacker_WhenTheGainIsSmall()
    {
        var brute = TestStatBlocks.Create("Brute", 1, 50_000, "1d4", (10, 10, 10, 10, 10, 10), [TestStatBlocks.Attack("Maul", 0, "10d10", "bludgeoning")]);
        var spec = TraitKit.Spec([Archetype("barbarian", 5, "2014", hp: 5_000)], [SimKit.Monster(brute)], Barbarian(5, "2014", reckless: null), edition: "2014");
        var (fight, log) = Logged(spec);
        var barbarian = fight.Named("Barbarian");

        var turn = Turn(fight, log, barbarian);

        Assert.DoesNotContain("recklessly", turn, StringComparison.Ordinal);
        Assert.DoesNotContain("adv", turn, StringComparison.Ordinal);
        Assert.False(barbarian.RecklessActive);
    }

    /// <summary>Against the closed form's inert dummies the cost is 0, so the policy always goes reckless (and matches the closed form).</summary>
    [Fact]
    public void Reckless_Policy_OnAgainstDummies()
    {
        var member = ArchetypeCatalog.Build("barbarian", 5, "2024");
        var build = Archetypes.ArchetypeTestKit.Resolve(member);
        var target = Domain.Features.TargetResolver.Resolve(SimKit.Target("""{ "ac": 15 }"""), 5);
        var fight = new Fight(DummyDpr.Setup(build, target, 3, ArchetypeCatalog.Traits("barbarian", 5, "2024")));
        var log = new CombatLog(100_000);
        fight.Begin(1, log);

        for (var round = 0; round < 3; round++)
        {
            Assert.Contains("attacks recklessly", Turn(fight, log, fight.Creatures[0]), StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// A policy decision never draws a die (contract 3.2): the policy's fight and one with the same decision forced roll
    /// the same dice, turn after turn — careful against the brute, reckless against dummies.
    /// </summary>
    [Fact]
    public void Reckless_Decision_DrawsNoDie()
    {
        var brute = TestStatBlocks.Create("Brute", 1, 50_000, "1d4", (10, 10, 10, 10, 10, 10), [TestStatBlocks.Attack("Maul", 0, "10d10", "bludgeoning")]);
        string Run(bool? reckless, StatBlock enemy)
        {
            var spec = TraitKit.Spec([Archetype("barbarian", 5, "2014", hp: 5_000)], [SimKit.Monster(enemy)], Barbarian(5, "2014", reckless), edition: "2014");
            var (fight, log) = Logged(spec, seed: 11);
            for (var round = 0; round < 4; round++)
            {
                fight.TakeTurn(fight.Named("Barbarian"));
                fight.TakeTurn(fight.Named(enemy.Name));
            }

            return log.Finish("");
        }

        Assert.Equal(Run(false, brute), Run(null, brute));
        var target = TestStatBlocks.Sandbag("Target", hp: 50_000, ac: 15);
        var reckless = Run(null, target);
        Assert.Contains("attacks recklessly", reckless, StringComparison.Ordinal);
        Assert.Equal(Run(true, target), reckless);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Brutal Strike (2024 "barbarian-brutal-strike": "forgo any Advantage on one Strength-based attack roll of your choice
    // on your turn. The chosen attack roll mustn't have Disadvantage. If the chosen attack roll hits, the target takes an
    // extra 1d10 damage"; 17: "increases to 2d10").
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>Against AC 1 a normal roll hits almost as often as one with Advantage, so the dice pay: the first attack forgoes Advantage, once a turn.</summary>
    [Theory]
    [InlineData(9, "1d10")]
    [InlineData(17, "2d10")]
    public void BrutalStrike_FirstAttackForgoesAdvantage_OncePerTurn_DiceOnAHit(int level, string dice)
    {
        var spec = TraitKit.Spec([Archetype("barbarian", level, "2024")], [Dummy], Barbarian(level, "2024", reckless: true), edition: "2024");
        var (fight, log) = Logged(spec, seed: 3);
        var barbarian = fight.Named("Barbarian");

        for (var round = 0; round < 3; round++)
        {
            var lines = Turn(fight, log, barbarian).Split('\n');
            var forgo = Array.FindIndex(lines, l => l.Contains("Brutal Strike: forgoes Advantage", StringComparison.Ordinal));
            Assert.True(forgo >= 0);
            Assert.Single(lines, l => l.Contains("Brutal Strike: forgoes Advantage", StringComparison.Ordinal));

            // The very next line is that attack, rolled without Advantage; the turn's other attack keeps it.
            Assert.Contains("Greataxe (attack) vs Target: d20 ", lines[forgo + 1], StringComparison.Ordinal);
            Assert.DoesNotContain("adv", lines[forgo + 1], StringComparison.Ordinal);
            Assert.Single(lines, l => l.Contains("Greataxe (attack) vs Target: d20 adv ", StringComparison.Ordinal));
            if (lines[forgo + 1].Contains("hit", StringComparison.Ordinal))
            {
                Assert.Contains($"+ Brutal Strike {dice}", lines[forgo + 2], StringComparison.Ordinal);
            }
        }
    }

    /// <summary>The dice are the weapon's type, rolled once (twice on a critical hit, like any damage dice), and only on the roll that forwent Advantage.</summary>
    [Theory]
    [InlineData(false, 1, 10)]
    [InlineData(true, 2, 20)]
    public void BrutalStrike_HitDamage_WeaponTypeDice_DoubledOnACrit(bool crit, int min, int max)
    {
        var fight = TraitKit.Begin([Archetype("barbarian", 9, "2024")], [Dummy], Barbarian(9, "2024", reckless: true));
        var (barbarian, target, state, ctx, attack) = ReadyToStrike(fight);
        Assert.Equal(D20Mode.Normal, fight.MartialModeOverride(barbarian, state, ctx, attack, target, true, false, D20Mode.Advantage));

        var damage = new int[DamageTypes.Count];
        fight.MartialHitDamage(barbarian, state, ctx, attack, target, crit, damage);

        Assert.InRange(damage[DamageTypes.Of("slashing")], min, max);
        Assert.Equal(damage[DamageTypes.Of("slashing")], damage.Sum());

        var again = new int[DamageTypes.Count];
        fight.MartialHitDamage(barbarian, state, ctx, attack, target, crit, again);
        Assert.Equal(0, again.Sum()); // the next hit is an ordinary one
    }

    /// <summary>"The chosen attack roll mustn't have Disadvantage": a poisoned barbarian's reckless roll is a normal one, and it keeps it that way.</summary>
    [Fact]
    public void BrutalStrike_RefusedUnderDisadvantage()
    {
        var spec = TraitKit.Spec([Archetype("barbarian", 9, "2024")], [Dummy], Barbarian(9, "2024", reckless: true), edition: "2024");
        var (fight, log) = Logged(spec);
        var barbarian = fight.Named("Barbarian");
        fight.AddCondition(null, barbarian, new ConditionTemplate { Condition = Cond.Poisoned, Duration = DurationKind.Fight }, 0);

        var turn = Turn(fight, log, barbarian);

        Assert.Contains("attacks recklessly", turn, StringComparison.Ordinal);
        Assert.DoesNotContain("Brutal Strike", turn, StringComparison.Ordinal);
        var (_, target, state, ctx, attack) = ReadyToStrike(fight);
        Assert.Equal(D20Mode.Normal, fight.MartialModeOverride(barbarian, state, ctx, attack, target, true, true, D20Mode.Normal));
        Assert.False(barbarian.Martial!.BrutalPending);
    }

    /// <summary>Not on a careful turn: Brutal Strike needs Reckless Attack.</summary>
    [Fact]
    public void BrutalStrike_NotOnACarefulTurn()
    {
        var spec = TraitKit.Spec([Archetype("barbarian", 9, "2024")], [Dummy], Barbarian(9, "2024", reckless: false), edition: "2024");
        var (fight, log) = Logged(spec);

        var turn = Turn(fight, log, fight.Named("Barbarian"));

        Assert.DoesNotContain("Brutal Strike", turn, StringComparison.Ordinal);
        Assert.DoesNotContain("recklessly", turn, StringComparison.Ordinal);
    }

    /// <summary>
    /// Sundering Blow (from 13): "Before the start of your next turn, the next attack roll made by another creature against
    /// the target gains a +5 bonus to the roll." The barbarian's own attacks leave it; the next ally's roll uses it up; it
    /// is gone once the barbarian's next turn starts.
    /// </summary>
    [Fact]
    public void BrutalStrike_Sundering_UsedByTheNextAttackOfAnotherCreature_UntilTheBarbariansNextTurn()
    {
        var fight = TraitKit.Begin([Archetype("barbarian", 13, "2024"), SimKit.Pc(SimKit.Fighter2024, hp: 60, ac: 18, name: "Fighter")], [Dummy],
            (combatant, _) => combatant.Spec.Archetype is null ? null : new ArchetypeTraits { Martial = MartialTraits.For("barbarian", 13, "2024")! with { ForceReckless = true } });
        var fighter = fight.Named("Fighter");
        var (barbarian, target, _, _, _) = Strike(fight);

        Assert.Same(target, barbarian.Martial!.Sundered);
        Assert.Null(barbarian.Martial.Staggered); // one effect at 13
        Assert.Equal(0, fight.MartialAttackBonus(barbarian, target));
        Assert.Equal(0, fight.MartialAttackBonus(fighter, barbarian));
        Assert.Equal(5, fight.MartialAttackBonus(fighter, target));
        Assert.Equal(0, fight.MartialAttackBonus(fighter, target));

        fight.TakeTurn(fighter); // a later turn, so the barbarian may strike again
        Strike(fight);
        fight.StartOfTurn(barbarian);
        barbarian.TurnsTaken++; // its next turn has started
        Assert.Equal(0, fight.MartialAttackBonus(fighter, target));
    }

    /// <summary>Staggering Blow (with Sundering from 17): "The target has Disadvantage on the next saving throw it makes."</summary>
    [Fact]
    public void BrutalStrike_Staggering_UsedByTheNextSave()
    {
        var fight = TraitKit.Begin([Archetype("barbarian", 17, "2024")], [Dummy], Barbarian(17, "2024", reckless: true));
        var (barbarian, target, _, _, _) = Strike(fight);

        Assert.Same(target, barbarian.Martial!.Sundered);
        Assert.Same(target, barbarian.Martial.Staggered);
        Assert.False(fight.MartialSaveDisadvantage(barbarian));
        Assert.True(fight.MartialSaveDisadvantage(target));
        Assert.False(fight.MartialSaveDisadvantage(target));
    }

    /// <summary>
    /// Wave 0 check F3, decided: a save that fails automatically (Str or Dex while stunned) is still "the next saving throw
    /// it makes", so it uses the mark up rather than leaving it for a later roll.
    /// </summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void BrutalStrike_Staggering_AnAutomaticFailureUsesTheMarkToo(bool stunned, bool disadvantageLogged)
    {
        var spec = TraitKit.Spec([Archetype("barbarian", 17, "2024")], [Dummy], Barbarian(17, "2024", reckless: true), edition: "2024");
        var (fight, log) = Logged(spec);
        var (barbarian, target, _, _, _) = Strike(fight);
        fight.AddCondition(null, target, new ConditionTemplate { Condition = Cond.Restrained, Duration = DurationKind.SaveEnds, SaveAbility = "dex", SaveDc = 40 }, 0);
        if (stunned)
        {
            fight.AddCondition(null, target, new ConditionTemplate { Condition = Cond.Stunned, Duration = DurationKind.Fight }, 0);
        }

        var before = log.Finish("").Length;
        fight.EndOfTurn(target); // the repeated Dex save against the restraint

        Assert.Null(barbarian.Martial!.Staggered);
        Assert.Equal(disadvantageLogged, log.Finish("")[before..].Contains("dex save d20 dis ", StringComparison.Ordinal));
        Assert.False(fight.MartialSaveDisadvantage(target));
    }

    /// <summary>A reckless barbarian 2024 at 9 with its first greataxe ready, the turn's Reckless Attack decided.</summary>
    private static (Creature Barbarian, Creature Target, PcState State, PcTurnContext Ctx, PcAttack Attack) ReadyToStrike(Fight fight)
    {
        var barbarian = fight.Named("Barbarian");
        var target = fight.Named("Target");
        var state = barbarian.Pc!;
        var ctx = state.Turn;
        ctx.Begin(reaction: false);
        ctx.Present = ulong.MaxValue;
        ctx.Target = target;
        fight.MartialTurnStart(barbarian, state, ctx);
        return (barbarian, target, state, ctx, state.Build.Attacks[state.ActionQueue[0]]);
    }

    /// <summary>A Brutal Strike that hits: the forgone roll, then its hit's dice and marks.</summary>
    private static (Creature Barbarian, Creature Target, PcState State, PcTurnContext Ctx, PcAttack Attack) Strike(Fight fight)
    {
        var ready = ReadyToStrike(fight);
        Assert.Equal(D20Mode.Normal, fight.MartialModeOverride(ready.Barbarian, ready.State, ready.Ctx, ready.Attack, ready.Target, true, false, D20Mode.Advantage));
        fight.MartialHitDamage(ready.Barbarian, ready.State, ready.Ctx, ready.Attack, ready.Target, false, new int[DamageTypes.Count]);
        return ready;
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Uncanny Dodge (2014 "uncanny-dodge": "when an attacker that you can see hits you with an attack, you can use your
    // reaction to halve the attack's damage against you"; 2024 "rogue-uncanny-dodge" adds "(round down)").
    // ------------------------------------------------------------------------------------------------------------------

    private static StatBlock Stabber(string damage = "11") =>
        TestStatBlocks.Create("Stabber", 12, 500, "50d8", (10, 10, 10, 10, 10, 10), [TestStatBlocks.Attack("Stab", 30, damage, "piercing")],
            multiattacks: [TestStatBlocks.Multiattack(("Stab", 2))]);

    /// <summary>Two hits of 11 in one turn: the first halved and floored (5), the second whole; the reaction comes back at its own turn.</summary>
    [Theory]
    [InlineData("2014")]
    [InlineData("2024")]
    public void UncannyDodge_FirstHitHalvedAndFloored_SecondNot(string edition)
    {
        var spec = SimKit.Spec([Archetype("rogue", 5, edition, hp: 500)], [SimKit.Monster(Stabber())], edition: edition);
        var (fight, log) = Logged(spec, seed: 2);
        var rogue = fight.Named("Rogue");

        var turn = Turn(fight, log, fight.Named("Stabber"));

        Assert.Equal(2, turn.Split('\n').Count(l => l.Contains("Stab vs Rogue", StringComparison.Ordinal) && l.Contains("→ hit", StringComparison.Ordinal)));
        Assert.Single(turn.Split('\n'), l => l.Contains("Rogue uses Uncanny Dodge", StringComparison.Ordinal));
        Assert.Equal(5 + 11, rogue.TakenRaw);
        Assert.False(rogue.ReactionAvailable);

        fight.StartOfTurn(rogue);
        Assert.True(fight.UncannyDodge(rogue, fight.Named("Stabber")));
    }

    /// <summary>Not at 4; refused when it cannot see the attacker (blinded, or the attacker invisible), when surprised and when stunned.</summary>
    [Fact]
    public void UncannyDodge_RefusedWhenItCannotSeeOrReact()
    {
        Fight Fresh(int level = 5) => Scripted.Begin([Archetype("rogue", level, "2024", hp: 500)], [SimKit.Monster(Stabber())]);
        ConditionTemplate Lasting(int condition) => new() { Condition = condition, Duration = DurationKind.Fight };

        var low = Fresh(4);
        Assert.False(low.UncannyDodge(low.Named("Rogue"), low.Named("Stabber")));

        var blinded = Fresh();
        blinded.AddCondition(null, blinded.Named("Rogue"), Lasting(Cond.Blinded), 0);
        Assert.False(blinded.UncannyDodge(blinded.Named("Rogue"), blinded.Named("Stabber")));

        var unseen = Fresh();
        unseen.AddCondition(null, unseen.Named("Stabber"), Lasting(Cond.Invisible), 0);
        Assert.False(unseen.UncannyDodge(unseen.Named("Rogue"), unseen.Named("Stabber")));

        var surprised = Fresh();
        surprised.Named("Rogue").Surprised = true;
        Assert.False(surprised.UncannyDodge(surprised.Named("Rogue"), surprised.Named("Stabber")));

        var stunned = Fresh();
        stunned.AddCondition(null, stunned.Named("Rogue"), Lasting(Cond.Stunned), 0);
        Assert.False(stunned.UncannyDodge(stunned.Named("Rogue"), stunned.Named("Stabber")));
        Assert.True(stunned.Named("Rogue").ReactionAvailable); // nothing spent

        var able = Fresh();
        Assert.True(able.UncannyDodge(able.Named("Rogue"), able.Named("Stabber")));
        Assert.False(able.UncannyDodge(able.Named("Rogue"), able.Named("Stabber"))); // one reaction
    }

    /// <summary>An enemy build's hit is an attack like a monster's: the rogue halves it too.</summary>
    [Fact]
    public void UncannyDodge_WorksAgainstABuildAttacker()
    {
        var spec = SimKit.Spec([Archetype("rogue", 5, "2024", hp: 500)], [SimKit.Pc(SimKit.Fighter2024, hp: 60, ac: 18, name: "Fighter")]);
        var (fight, log) = Logged(spec, seed: 4);
        var rogue = fight.Named("Rogue");

        var turn = Turn(fight, log, fight.Named("Fighter"));

        Assert.Contains("Rogue uses Uncanny Dodge", turn, StringComparison.Ordinal);
        Assert.False(rogue.ReactionAvailable);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Evasion (2014 "rogue-evasion"/"monk-evasion"; 2024 alike, not while Incapacitated).
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>At 7, not at 6: a failed DC 40 Dex save against 20 fire takes half (10) with Evasion, all (20) without.</summary>
    [Theory]
    [InlineData("rogue", 7, true)]
    [InlineData("rogue", 6, false)]
    [InlineData("monk", 7, true)]
    [InlineData("monk", 6, false)]
    public void Evasion_FromLevel7(string name, int level, bool evades)
    {
        var flame = TestStatBlocks.Create("Caster", 12, 500, "50d8", (10, 10, 10, 10, 10, 10), [TestStatBlocks.SaveAction("Flame Wave", "dex", 40, "20", "fire")]);
        var fight = Scripted.Begin([Archetype(name, level, "2024", hp: 500)], [SimKit.Monster(flame)]);
        var member = fight.Creatures.Single(c => c.Side == 0);

        fight.TakeTurn(fight.Named("Caster"));

        Assert.Equal(evades, member.T.Evasion);
        Assert.Equal(evades ? 10 : 20, member.TakenRaw);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Indomitable (2014 "indomitable-1-use": "reroll a saving throw that you fail. If you do so, you must use the new
    // roll", twice from 13, three times from 17; 2024 "fighter-indomitable": "with a bonus equal to your Fighter level").
    // ------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(8, 0)]
    [InlineData(9, 1)]
    [InlineData(13, 2)]
    [InlineData(17, 3)]
    public void Indomitable_UsesAtLevels(int level, int uses)
    {
        var fight = Scripted.Begin([Archetype("fighter", level, "2024")], [Dummy]);
        var fighter = fight.Named("Fighter");
        var resources = fighter.Pc!.Build.Resources;

        Assert.Equal(uses, resources.Where(r => r.Label == "Indomitable").Select(r => r.Uses).SingleOrDefault());
        for (var i = 0; i < uses; i++)
        {
            Assert.False(fight.IndomitableReroll(fighter, "wis", 99, false, true, null, false, -1, "a test")); // spent, and the new roll fails
        }

        Assert.False(fight.IndomitableReroll(fighter, "wis", 1, false, true, null, false, -1, "a test")); // none left: no reroll
        if (uses > 0)
        {
            Assert.Equal(uses, fighter.Pc.Used[^1]);
        }
    }

    /// <summary>The reroll replaces the failure: it succeeds against DC 1, and a failed reroll stands (no second reroll from the same use).</summary>
    [Fact]
    public void Indomitable_RerollsOnce_TheNewRollIsUsed()
    {
        var fight = Scripted.Begin([Archetype("fighter", 13, "2014")], [Dummy]);
        var fighter = fight.Named("Fighter");
        var slot = fighter.Martial!.Template.IndomitableSlot;

        Assert.True(fight.IndomitableReroll(fighter, "wis", 1, false, true, null, false, -1, "a test"));
        Assert.Equal(1, fighter.Pc!.UsesLeft[slot]);
        Assert.False(fight.IndomitableReroll(fighter, "wis", 99, false, true, null, false, -1, "a test"));
        Assert.Equal(0, fighter.Pc.UsesLeft[slot]);
    }

    /// <summary>2024 adds the fighter level to the reroll; 2014 adds nothing.</summary>
    [Theory]
    [InlineData("2014", 0)]
    [InlineData("2024", 9)]
    public void Indomitable_2024AddsTheFighterLevel(string edition, int bonus)
    {
        var spec = SimKit.Spec([Archetype("fighter", 9, edition)], [Dummy], edition: edition);
        var (fight, log) = Logged(spec);
        var fighter = fight.Named("Fighter");
        var wis = fighter.Saves[CombatantTemplate.AbilityIndex("wis")];

        fight.IndomitableReroll(fighter, "wis", 99, false, true, null, false, -1, "a test");

        var line = log.Finish("").Split('\n').Single(l => l.Contains("uses Indomitable", StringComparison.Ordinal));
        Assert.Contains($"{(wis + bonus).ToString("+0;-0;+0", System.Globalization.CultureInfo.InvariantCulture)} = ", line, StringComparison.Ordinal);
    }

    /// <summary>
    /// Kept for a failure that matters (Legendary Resistance's default rule): not for a save that imposes nothing and
    /// whose damage would not drop the fighter, not for a repeat against a condition that leaves its turns (frightened),
    /// and not for a save that fails automatically again (a stunned fighter's Dex save).
    /// </summary>
    [Fact]
    public void Indomitable_NotSpentOnAHarmlessSave()
    {
        var fight = Scripted.Begin([Archetype("fighter", 9, "2024")], [Dummy]);
        var fighter = fight.Named("Fighter");
        var slot = fighter.Martial!.Template.IndomitableSlot;

        Assert.False(fight.IndomitableReroll(fighter, "con", 1, false, false, null, false, -1, "a test"));
        Assert.False(fight.IndomitableReroll(fighter, "con", 1, false, false, Scripted.Damage(5), false, -1, "a test"));
        Assert.False(fight.IndomitableReroll(fighter, "wis", 1, false, false, null, false, Cond.Frightened, "frightened"));
        fight.AddCondition(null, fighter, new ConditionTemplate { Condition = Cond.Stunned, Duration = DurationKind.Fight }, 0);
        Assert.False(fight.IndomitableReroll(fighter, "dex", 1, false, true, null, false, -1, "a test"));
        Assert.Equal(1, fighter.Pc!.UsesLeft[slot]);

        Assert.True(fight.IndomitableReroll(fighter, "con", 1, false, false, Scripted.Damage(5_000), false, -1, "a test")); // it would drop
        Assert.Equal(0, fighter.Pc.UsesLeft[slot]);
    }

    /// <summary>The save to end a stun is one that matters: a failed repeat is rerolled at the end of its turn.</summary>
    [Fact]
    public void Indomitable_RerollsAFailedRepeatAgainstStunned()
    {
        var spec = SimKit.Spec([Archetype("fighter", 9, "2014")], [Dummy], edition: "2014");
        var (fight, log) = Logged(spec);
        var fighter = fight.Named("Fighter");
        fight.AddCondition(null, fighter, new ConditionTemplate { Condition = Cond.Stunned, Duration = DurationKind.SaveEnds, SaveAbility = "con", SaveDc = 99 }, 0);

        fight.EndOfTurn(fighter);

        Assert.Contains("Fighter uses Indomitable against stunned (0 left)", log.Finish(""), StringComparison.Ordinal);
        Assert.True(fighter.Has(Cond.Stunned));
    }

    // ------------------------------------------------------------------------------------------------------------------
    // C06: Rage's resistance follows Rage (2014 "rage": "While raging … You have Resistance to bludgeoning, piercing, and
    // slashing damage … It ends early if you are knocked Unconscious"; 2024 "barbarian-rage": "While active … ends early
    // if you … have the Incapacitated condition"; 2024 "barbarian-persistent-rage", 15: "Your Rage ends early if you have
    // the Unconscious condition (not just the Incapacitated condition)").
    // ------------------------------------------------------------------------------------------------------------------

    private static int RageNumber(Creature barbarian) => barbarian.Martial!.Template.RageNumber;

    [Theory]
    [InlineData("2014")]
    [InlineData("2024")]
    public void Rage_FullDamageBeforeItsFirstTurn_HalfOnceRaging(string edition)
    {
        var fight = Scripted.Begin([Archetype("barbarian", 3, edition, hp: 500)], [Dummy], edition: edition);
        var barbarian = fight.Named("Barbarian");

        fight.ApplyDamage(null, barbarian, Scripted.Damage(11), false, false, false, false, false);
        Assert.Equal(11, barbarian.TakenRaw);
        Assert.Equal(Qualifier.None, Fight.ResistOf(barbarian, DamageTypes.Of("slashing")));

        fight.TakeTurn(barbarian); // enters Rage with the Bonus Action
        Assert.True(barbarian.Pc!.Active[RageNumber(barbarian)]);
        fight.ApplyDamage(null, barbarian, Scripted.Damage(11), false, false, false, false, false);
        Assert.Equal(11 + 5, barbarian.TakenRaw);
        fight.ApplyDamage(null, barbarian, Scripted.Damage(11, "fire"), false, false, false, false, false);
        Assert.Equal(11 + 5 + 11, barbarian.TakenRaw); // only bludgeoning, piercing and slashing
    }

    /// <summary>Knocked out, Rage ends: healed, it takes full damage until its next turn enters Rage again.</summary>
    [Theory]
    [InlineData("2014")]
    [InlineData("2024")]
    public void Rage_EndsAtZeroHp_FullDamageAfterTheHeal_UntilItRagesAgain(string edition)
    {
        var fight = Scripted.Begin([Archetype("barbarian", 3, edition, hp: 40)], [Dummy], edition: edition);
        var barbarian = fight.Named("Barbarian");
        fight.TakeTurn(barbarian);
        Assert.True(barbarian.Pc!.Active[RageNumber(barbarian)]);

        fight.ApplyDamage(null, barbarian, Scripted.Damage(100), false, false, false, false, false); // 50 after resistance: down, not dead
        Assert.True(barbarian.Down);
        Assert.False(barbarian.Pc.Active[RageNumber(barbarian)]);

        fight.Heal(barbarian, barbarian, 30, "a potion");
        var taken = barbarian.TakenRaw;
        fight.ApplyDamage(null, barbarian, Scripted.Damage(10), false, false, false, false, false);
        Assert.Equal(taken + 10, barbarian.TakenRaw);

        fight.TakeTurn(barbarian);
        Assert.True(barbarian.Pc.Active[RageNumber(barbarian)]);
        fight.ApplyDamage(null, barbarian, Scripted.Damage(10), false, false, false, false, false);
        Assert.Equal(taken + 10 + 5, barbarian.TakenRaw);
    }

    /// <summary>Stunned (incapacitated, not unconscious): 2024 below 15 loses Rage; 2024 at 15 (Persistent Rage) and 2014 keep it.</summary>
    [Theory]
    [InlineData("2024", 14, false)]
    [InlineData("2024", 15, true)]
    [InlineData("2014", 14, true)]
    [InlineData("2014", 15, true)]
    public void Rage_Stunned_Ends2024Below15Only(string edition, int level, bool keeps)
    {
        var fight = Scripted.Begin([Archetype("barbarian", level, edition, hp: 500)], [Dummy], edition: edition);
        var barbarian = fight.Named("Barbarian");
        fight.TakeTurn(barbarian);
        Assert.True(barbarian.Pc!.Active[RageNumber(barbarian)]);

        fight.AddCondition(null, barbarian, new ConditionTemplate { Condition = Cond.Stunned, Duration = DurationKind.Fight }, 0);

        Assert.Equal(keeps, barbarian.Pc.Active[RageNumber(barbarian)]);
        var taken = barbarian.TakenRaw;
        fight.ApplyDamage(null, barbarian, Scripted.Damage(10), false, false, false, false, false);
        Assert.Equal(taken + (keeps ? 5 : 10), barbarian.TakenRaw);
    }

    /// <summary>A resumed fight whose barbarian is already raging resists from the first blow, before any turn.</summary>
    [Fact]
    public void Rage_ResumedWithRageActive_ResistsAtOnce()
    {
        var barbarian = Archetype("barbarian", 5, "2024") with { Start = new CombatantStart { ActiveSetups = ["rage"], HasActed = true } };
        var spec = SimKit.Spec([barbarian], [Dummy]);
        var fight = Scripted.Begin(new SimulationSpec { Party = spec.Party, Enemies = spec.Enemies, Iterations = spec.Iterations });
        var raging = fight.Named("Barbarian");

        fight.ApplyDamage(null, raging, Scripted.Damage(10), false, false, false, false, false);

        Assert.Equal(5, raging.TakenRaw);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Builds keep their DSL (S2-D3).
    // ------------------------------------------------------------------------------------------------------------------

    private const string RagingBuild = """
        { "name": "Rager", "edition": "2024", "level": 5, "abilities": {"str": 18, "con": 16},
          "attacks": [{ "name": "Greataxe", "count": 2, "damage": "1d12", "damage_type": "slashing", "properties": ["melee", "heavy", "two-handed"] }],
          "modifiers": [{ "kind": "bonus_damage", "name": "Rage", "amount": 2, "setup": "bonus_action" },
                        { "kind": "resistance", "name": "Rage (slashing)", "type": "slashing" },
                        { "kind": "advantage", "name": "Reckless Attack", "attacks": ["Greataxe"] }] }
        """;

    /// <summary>
    /// A build that writes Rage and Reckless Attack itself gets no martial state: its resistance is on from the start (as
    /// written), its Advantage is the DSL's rate, and its attacks never give enemies Advantage.
    /// </summary>
    [Fact]
    public void Build_WithRageAndRecklessModifiers_KeepsItsDsl()
    {
        var spec = SimKit.Spec([SimKit.Pc(RagingBuild, hp: 500, ac: 15, name: "Rager")], [Dummy]);
        var (fight, log) = Logged(spec);
        var rager = fight.Named("Rager");

        Assert.Null(rager.Martial);
        fight.ApplyDamage(null, rager, Scripted.Damage(10), false, false, false, false, false);
        Assert.Equal(5, rager.TakenRaw);

        var turn = Turn(fight, log, rager);
        Assert.Contains("d20 adv", turn, StringComparison.Ordinal);
        Assert.DoesNotContain("recklessly", turn, StringComparison.Ordinal);
        Assert.False(rager.RecklessActive);
    }

    /// <summary>The catalogue: which archetypes get which martial traits, and when (the class tables).</summary>
    [Fact]
    public void Traits_FollowTheClassTables()
    {
        Assert.Null(MartialTraits.For("barbarian", 1, "2014")!.RecklessSource);
        Assert.Equal("Reckless Attack", MartialTraits.For("barbarian", 2, "2014")!.RecklessSource);
        Assert.Equal((0, 0), Brutal(MartialTraits.For("barbarian", 20, "2014")!));
        Assert.Equal((0, 0), Brutal(MartialTraits.For("barbarian", 8, "2024")!));
        Assert.Equal((1, 0), Brutal(MartialTraits.For("barbarian", 9, "2024")!));
        Assert.Equal((1, 1), Brutal(MartialTraits.For("barbarian", 13, "2024")!));
        Assert.Equal((2, 2), Brutal(MartialTraits.For("barbarian", 17, "2024")!));
        Assert.True(MartialTraits.For("barbarian", 1, "2024")!.Rage!.Value.EndsOnIncapacitated);
        Assert.True(MartialTraits.For("barbarian", 14, "2024")!.Rage!.Value.EndsOnIncapacitated);
        Assert.False(MartialTraits.For("barbarian", 15, "2024")!.Rage!.Value.EndsOnIncapacitated);
        Assert.False(MartialTraits.For("barbarian", 1, "2014")!.Rage!.Value.EndsOnIncapacitated);
        Assert.Null(MartialTraits.For("rogue", 4, "2024"));
        Assert.Equal((true, false), (MartialTraits.For("rogue", 5, "2014")!.UncannyDodge, MartialTraits.For("rogue", 5, "2014")!.Evasion));
        Assert.True(MartialTraits.For("rogue", 7, "2024")!.Evasion);
        // Stage 3 (DEFLECT): the monk has Deflect from 3, so only levels 1-2 have no martial traits.
        Assert.Null(MartialTraits.For("monk", 2, "2014"));
        Assert.False(MartialTraits.For("monk", 6, "2014")!.Evasion);
        Assert.True(MartialTraits.For("monk", 7, "2014")!.Evasion);
        Assert.Null(MartialTraits.For("fighter", 8, "2024"));
        Assert.Equal((3, 17), (MartialTraits.For("fighter", 17, "2024")!.IndomitableUses, MartialTraits.For("fighter", 17, "2024")!.IndomitableBonus));
        Assert.Equal((2, 0), (MartialTraits.For("fighter", 13, "2014")!.IndomitableUses, MartialTraits.For("fighter", 13, "2014")!.IndomitableBonus));
        foreach (var other in new[] { "paladin", "ranger", "cleric", "druid", "wizard", "sorcerer", "warlock", "bard" })
        {
            Assert.All(Enumerable.Range(1, 20), level => Assert.Null(MartialTraits.For(other, level, "2024")));
        }

        static (int, int) Brutal(MartialTraits t) => (t.BrutalStrikeDice, t.BrutalEffects);
    }
}
