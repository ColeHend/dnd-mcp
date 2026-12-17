namespace DndMcp.Domain.Simulation;

/// <summary>
/// Stage 3 monster spells (FEAT-S): save Advantage (H9) and Power Word Stun's condition (H10, H13). Lane VOCAB placed the
/// calls; these are the filled hooks. A creature or action with none of these features takes the old path: every hook
/// reads a flag and returns, draws no die and allocates nothing.
/// </summary>
internal sealed partial class Fight
{
    /// <summary>
    /// H9, at each monster save site and the two valuation calls of <see cref="SavingThrowFail"/>: the target has Advantage
    /// on this save when the spell says so (<see cref="SaveSpec.Advantage"/>: Charm Person and Dominate, "with Advantage if
    /// you or your allies are fighting it", which a fight always is). Only the save that starts the effect carries it: the
    /// repeated saves of a condition (Fear's, Dominate's on damage) are built from the ability and DC alone.
    /// </summary>
    internal bool SaveWithAdvantage(Creature target, SaveSpec save) => save.Advantage == true;

    /// <summary>
    /// H10, <c>MonsterAutoHit</c> before the slay rule: Power Word Stun ("If the target has 150 hit points or fewer, it is
    /// stunned. Otherwise, the spell has no effect"). A target at or below the action's threshold gets its condition (the
    /// save that ends it is the condition's own, at the end of each of the target's turns); one above it is not affected.
    /// True: handled, so nothing else (a slay, damage) runs. False for an action with no threshold.
    /// </summary>
    internal bool AutoHitCondition(Creature attacker, Creature target, MonsterAction action)
    {
        if (action.ConditionAtOrBelowHp is not { } limit || action.Condition is null)
        {
            return false;
        }

        if (target.Hp > limit)
        {
            _log?.Line($"    {target.Label} has more than {limit} hit points: {action.Name} has no effect");
            return true;
        }

        AddCondition(attacker, target, action.Condition, ConcentrationTokenFor(attacker, action));
        return true;
    }

    /// <summary>
    /// H13, <c>AutoHitValue</c>: what Power Word Stun's condition is worth on this target, added to the action's value: the
    /// condition's own value while the target has at most the threshold in hit points (its whole threat for Stunned), else 0.
    /// An immune target, or one already holding the condition, is worth 0 by <see cref="ConditionsValue"/>. Draws no die.
    /// </summary>
    internal double AutoHitConditionValue(Creature attacker, MonsterAction action, Creature target) =>
        action.ConditionAtOrBelowHp is { } limit && action.Condition is not null && target.Hp <= limit
            ? TurnCostValue(target, action.Condition)
            : 0;

    /// <summary>
    /// Q3 (FEAT-S check FS3): what a condition that costs its holder turns is worth: the holder's threat for each turn it is
    /// expected to lose (<see cref="ExpectedTurnsLost"/>). Used only for the Stage 3 turn-costing conditions (Fear, Dominate,
    /// Command, and Power Word Stun's Stunned); every other condition keeps <see cref="ConditionValue"/>. Nothing when the
    /// holder is immune to the condition, or already holds it (a lost-turn condition: already loses its turns). Draws no die.
    /// </summary>
    private double TurnCostValue(Creature target, ConditionTemplate template)
    {
        if (template.Condition < 0 || target.T.ImmuneTo(template.Condition) ||
            (template.LosesTurns ? target.TurnsLost > 0 : target.Has(template.Condition)))
        {
            return 0;
        }

        return Math.Max(1, target.T.Threat) * ExpectedTurnsLost(target, template);
    }

    /// <summary>
    /// How many turns the condition is expected to cost, at most the rounds left in the fight: a condition that ends at the
    /// end of the holder's next turn (Command) costs exactly one; a timed one its rounds, and Dominate (10 rounds, a save on each damage taken) the same geometric count as a save once a round; one that
    /// repeats its save at the end of each of the holder's turns (Fear, Power Word Stun) 1 / (1 - P(fail that save)), the
    /// mean of the geometric count, capped by its round cap when it has one; any other lasts the rest of the fight.
    /// </summary>
    private double ExpectedTurnsLost(Creature target, ConditionTemplate template)
    {
        double left = Math.Max(1, _setup.RoundCap - (_round - _setup.StartRound));
        switch (template.Duration)
        {
            case DurationKind.UntilEndOfTargetTurn or DurationKind.UntilStartOfTargetTurn or DurationKind.UntilEndOfSourceTurn or DurationKind.UntilStartOfSourceTurn:
                return 1;
            case DurationKind.Rounds when template.SaveOnDamage && template.SaveAbility is { } damageAbility:
                // FP2: Dominate's save is on each damage taken, not at the end of a turn. Approximated as one repeat per round
                // (about one damaging hit on the holder a round): the same geometric length as a save at the end of each turn,
                // at most its rounds.
                var damageFail = SavingThrowFail(target, damageAbility, template.SaveDc, template.SaveMagical);
                var damageLength = damageFail >= 1 ? left : 1 / (1 - damageFail);
                return Math.Min(Math.Min(left, damageLength), Math.Max(1, template.Rounds));
            case DurationKind.Rounds:
                return Math.Min(left, Math.Max(1, template.Rounds));
            case DurationKind.SaveEnds when template.SaveAbility is { } ability:
                var fail = SavingThrowFail(target, ability, template.SaveDc, template.SaveMagical);
                var length = fail >= 1 ? left : 1 / (1 - fail);
                return Math.Min(Math.Min(left, length), template.Rounds > 0 ? template.Rounds : left);
            default:
                return left;
        }
    }

    /// <summary>Test seam: a monster uses one of its actions now (<c>Execute</c>: the cost, the gate, the effect), whatever its policies would pick this turn.</summary>
    internal void ExecuteForTest(Creature m, MonsterAction action) => Execute(m, action);
}
