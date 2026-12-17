using DndMcp.Domain.Encounters;
using DndMcp.Domain.Features;
using DndMcp.Domain.Simulation;
using DndMcp.Formatting.Srd;
using Xunit;
using K = DndMcp.Domain.Simulation.StatBlockValues;

namespace DndMcp.IntegrationTests;

/// <summary>
/// Stage 3 lane VOCAB, item V7: the combatant view (<c>rules_get format "combatant"</c>) prints the new stat block members in
/// the exact words the contract fixes, so a model reading a custom or later SRD block sees what the simulator does. No SRD
/// block uses the members yet, so no existing view changes; these blocks are built by hand.
/// </summary>
public sealed class CombatantViewVocabularyTests
{
    private static StatBlock Block(string edition, IReadOnlyList<StatBlockTrait> traits, IReadOnlyList<StatBlockAction> actions, IReadOnlyList<StatBlockAction>? reactions = null) => new()
    {
        Ref = $"{edition}/monster/test",
        Name = "Test",
        Edition = edition,
        Size = "Medium",
        CreatureType = "construct",
        ChallengeRating = ChallengeRating.Parse("5"),
        Xp = 1800,
        ProficiencyBonus = 3,
        ArmorClass = 15,
        HitPoints = 100,
        HitDice = DamageFormula.ParseDamage("10d10", "hit dice"),
        Abilities = new ResolvedAbilities(10, 10, 10, 10, 10, 10),
        SaveBonuses = DslValues.Abilities.All.ToDictionary(a => a, _ => 0),
        InitiativeBonus = 0,
        Speeds = new Dictionary<string, int> { ["walk"] = 30 },
        Resistances = [],
        Immunities = [],
        Vulnerabilities = [],
        ConditionImmunities = [],
        Traits = traits,
        Actions = actions,
        BonusActions = [],
        Reactions = reactions ?? [],
        Spells = [],
        SpellSlots = new Dictionary<int, int>(),
        Multiattacks = [],
        Notes = [],
        Warnings = [],
    };

    private static StatBlockTrait Trait(string kind, int? amount = null, params string[] types) =>
        new() { Name = kind, Kind = kind, Amount = amount, DamageTypes = types, Text = kind };

    private static StatBlockAction Attack(params ActionEffect[] onHit) => new()
    {
        Name = "Slam",
        Kind = K.ActionKinds.Attack,
        Slot = K.ActionSlots.Action,
        AttackBonus = 7,
        Range = K.AttackRanges.Melee,
        Damage = [new DamageRoll(DamageFormula.ParseDamage("2d6+4", "damage"), "bludgeoning")],
        OnHit = onHit,
        Text = "Slam",
    };

    [Fact]
    public void NewTraits_PrintTheirFixedWords()
    {
        var text = CombatantMarkdown.Body(Block("2014",
            [
                Trait(K.TraitKinds.AbsorbDamage, null, "fire", "lightning"),
                Trait(K.TraitKinds.SpellImmunity, 6),
                Trait(K.TraitKinds.GreaterMagicResistance),
                Trait(K.TraitKinds.Charge),
            ],
            [Attack()]));
        Assert.Contains("Fire and lightning damage heals it instead of harming it.", text);
        Assert.Contains("Spells of level 6 or lower do not affect it.", text);
        Assert.Contains("It succeeds on every save against a spell or magical effect, and spell attack rolls miss it.", text);
        Assert.Contains("Its charge rider is on its attack: applied on its first turn only.", text);
    }

    [Fact]
    public void NewRiders_PrintTheirFixedWords()
    {
        var text = CombatantMarkdown.Body(Block("2014", [],
            [
                Attack(
                    new ActionEffect { Kind = K.EffectKinds.Damage, Charge = true, Damage = [new DamageRoll(DamageFormula.ParseDamage("2d6", "damage"), "piercing")] },
                    new ActionEffect { Kind = K.EffectKinds.MaxHpReduction, DrainType = "necrotic", Save = new SaveSpec("con", 14, K.OnSuccess.None), HealsSource = true },
                    new ActionEffect { Kind = K.EffectKinds.MaxHpReduction }),
            ]));
        Assert.Contains("on a charge (first turn only): plus 2d6 piercing", text);
        Assert.Contains("its hit point maximum drops by the necrotic damage taken unless it succeeds on a DC 14 Con save; the attacker regains as many HP", text);
        Assert.Contains("its hit point maximum drops by the damage taken.", text);
    }

    [Fact]
    public void NewConditionAndSaveWords_AreAppended()
    {
        var condition = new ConditionEffect
        {
            Condition = "charmed",
            Duration = K.Durations.Fight,
            EndsOnDamage = true,
            LosesTurns = true,
            SaveOnDamage = true,
        };
        var text = CombatantMarkdown.Body(Block("2024", [],
            [
                new StatBlockAction
                {
                    Name = "Dominate",
                    Kind = K.ActionKinds.Save,
                    Slot = K.ActionSlots.Action,
                    Save = new SaveSpec("wis", 15, K.OnSuccess.None) { Advantage = true },
                    Condition = condition,
                    Text = "Dominate",
                },
            ]));
        Assert.Contains("Wis save DC 15 (with Advantage)", text);
        Assert.Contains("charmed (for the rest of the fight) (ends if it takes damage) (it loses its turns) (a new save each time it takes damage)", text);
    }

    [Theory]
    [InlineData("2014", "Counterspell (reaction): stops a spell; 2014: level 3 or lower outright, higher on a check at +5 against DC 10 + its level.")]
    [InlineData("2024", "Counterspell (reaction): stops a spell; 2024: the caster makes a Con save against DC 15.")]
    public void Counter_PrintsOnlyTheClauseOfItsEdition(string edition, string expected)
    {
        var counter = new StatBlockAction
        {
            Name = "Counterspell",
            Kind = K.ActionKinds.Counter,
            Slot = K.ActionSlots.Reaction,
            CounterDc = 15,
            CounterCheckBonus = 5,
            Text = "Counterspell",
        };
        var text = CombatantMarkdown.Body(Block(edition, [], [Attack()], [counter]));
        Assert.Contains(expected, text);
        Assert.DoesNotContain(edition == "2014" ? "2024:" : "2014:", text);
    }
}
