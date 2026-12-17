using System.Globalization;
using DndMcp.Domain.Simulation.Archetypes;
using V = DndMcp.Domain.Features.DslValues;

namespace DndMcp.Domain.Simulation;

/// <summary>
/// Buffs on allies (Stage 2, 2.3): the cleric archetype's Bless, the bard's Bardic Inspiration and the paladin's Aura of
/// Protection (<see cref="AllyBuffs"/> has the rules text). Only archetypes carry an <see cref="AllyTemplate"/>, so only
/// they give buffs; any same-side creature can receive one.
///
/// <para>
/// <b>No die is drawn by a decision.</b> Whether to cast Bless, whom to bless, whom to inspire and when to spend a held
/// die are decided from expected values and the roll already made. A die is rolled only for a buff that applies: Bless's
/// d4 on a blessed creature's attack roll or save, an Inspiration die that can turn a failure. A fight with no buffing
/// archetype (every build and monster fight) therefore sees exactly the random stream it saw before.
/// </para>
/// <para>
/// <b>The estimators ignore buffs.</b> Hit and save odds used to rank choices (<c>EstimateOdds</c>, <c>SavingThrowFail</c>,
/// the plan estimator) leave out Bless, Inspiration and the aura. They only rank one option against another, and a buff
/// moves every option of the same creature alike.
/// </para>
/// <para>
/// <b>Death saves stay unbuffed</b>: they are a bare d20 (<c>DeathSaves.Step</c>) and never reach <see cref="SavingThrow"/>,
/// the one place <see cref="AllySaveBonus"/> and <see cref="AllyRescueSave"/> are called.
/// </para>
/// </summary>
internal sealed partial class Fight
{
    /// <summary>
    /// Bless's value per round, as a share of the blessed creatures' expected attack-roll damage per round
    /// (<see cref="AttackRollThreat"/>). +1d4 on a d20 attack roll is +2.5 on average, about 12.5 percentage points of hit
    /// chance; for an attack that hits about 60% of the time that is about 20% more damage. The bonus on saves is not
    /// counted.
    /// </summary>
    internal const double BlessShareOfThreat = 0.2;

    private readonly List<Creature> _allyPick = [];

    /// <summary>The creatures with an Aura of Protection, found once per <see cref="Fight"/> (its creatures never change).</summary>
    private Creature[]? _auras;

    // Bless's target order (lane POLISH P5): the higher attack-roll damage per round first, ties to the lower id. Made once.
    private Comparison<Creature>? _byAttackRollThenId;

    // ------------------------------------------------------------------------------------------------------------------
    // Bless.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Casts Bless with the Action before the turn's setups are paid (6.4), when all of these hold:
    /// <list type="bullet">
    /// <item>the creature has Bless, its Action is free, it is not in a Wild Shape form, and it holds no concentration (so a
    /// Bless that is up is not cast again, and a lost one is re-cast);</item>
    /// <item>it holds no concentration first-use spell either (2024 Spiritual Weapon, "Concentration, up to 1 minute");</item>
    /// <item>a slot may pay for it (<see cref="TrySpendSlot"/>: the lowest the reserve allows, S2-D2) and the spells-per-turn
    /// rule allows it (<see cref="SpellAllowed"/>, C01);</item>
    /// <item>its value, <see cref="BlessShareOfThreat"/> × Σ the targets' attack-roll damage per round (<see cref="AttackRollThreat"/>),
    /// passes <c>WorthSettingUp</c>'s two-turn rule: twice the value is at least the best Action it would replace (a
    /// cantrip, an at-will save effect, a plan spell);</item>
    /// <item>when a Spiritual Weapon first cast is also due this turn (unpaid, payable, and the Bonus Action free), Bless's
    /// value per round is higher than the weapon's. Both are slot spells, so C01 lets only one of them be cast this turn in
    /// either edition (2024: one slot a turn; 2014: no bonus-action spell after an Action spell). Otherwise Bless waits and
    /// the weapon is cast with the Bonus Action.</item>
    /// </list>
    /// The targets are the up same-side creatures (the caster too) that no Bless covers now with the highest attack-roll
    /// damage per round, as Bardic Inspiration ranks its targets (lane POLISH P5, check AL8: <c>Threat</c> also counts save
    /// spells, which Bless does not help): 3, plus one per slot level above 1st. A fight resumed while the cleric concentrates on Bless binds that concentration to
    /// targets first (<see cref="BindResumedBless"/>). Nothing here draws a die.
    /// </summary>
    internal void AllySetups(Creature pc, PcState state, PcTurnContext ctx, ref bool action)
    {
        if (pc.T.Allies?.Bless is { } resumed && pc.ConcentrationToken != 0 && pc.ConcentrationModifier == 0 &&
            string.Equals(pc.ConcentrationLabel, resumed.Label, StringComparison.OrdinalIgnoreCase) && !CarriesBless(pc))
        {
            BindResumedBless(pc, resumed);
        }

        if (!action || pc.T.Allies?.Bless is not { Spell: { } spell } bless || pc.ConcentrationToken != 0 || FormBlocksCasting(pc) ||
            HoldsConcentrationFirstUse(pc) ||
            !SpellUsable(pc)) // Stage 2 hook (ANTI): no spell from inside a full field
        {
            return;
        }

        var level = AllowedSlot(pc, spell.BaseLevel, spell.MaxLevel, SlotChoice.Lowest, spell.Use);
        if (level == 0 || !SpellAllowed(pc, spell, expendsSlot: true))
        {
            return;
        }

        var count = bless.Targets + ((level - spell.BaseLevel) * spell.UpcastTargets);
        var value = PickBlessTargets(pc, bless, count) * BlessFactor(pc); // Stage 2 hook (ANTI): the cast check's odds
        if (value <= 0)
        {
            return;
        }

        var alternative = Math.Max(BestDslActionValue(pc, state, ctx), BestPlanActionValue(pc, state, ctx, allowSlot: true));
        if (2 * value < alternative)
        {
            return;
        }

        if (FirstUseDue(pc, state, ctx, out var weapon) && value <= weapon)
        {
            return;
        }

        TrySpendSlot(pc, level, level, SlotChoice.Lowest, spell.Use, out _);
        SpellCast(pc, spell, expendedSlot: true);
        action = false;
        if (BlessFails(pc, bless, level, value)) // Stage 2 hook (ANTI): the cast check; the slot and the action stay spent
        {
            return;
        }

        var token = StartConcentration(pc, bless.Label, 0, deactivates: false);
        BindCastTest(pc, token, bless.Label); // Stage 2 hook (ANTI): its cast check is its first ongoing test
        var template = pc.T.Allies!;
        foreach (var target in _allyPick)
        {
            var buffs = target.Allies!;
            buffs.BlessCaster = pc;
            buffs.BlessToken = token;
            buffs.BlessCount = template.BlessCount;
            buffs.BlessSides = template.BlessSides;
        }

        if (_log is not null)
        {
            _log.Line($"  casts {bless.Label} (Action) ({Ordinal(level)}-level slot) on {string.Join(", ", _allyPick.Select(c => c.Label))}");
        }
    }

    /// <summary>Some creature carries <paramref name="pc"/>'s current concentration token as its Bless.</summary>
    private bool CarriesBless(Creature pc)
    {
        foreach (var c in _c)
        {
            if (c.Allies is { } buffs && buffs.BlessCaster == pc && buffs.BlessToken == pc.ConcentrationToken)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// A fight resumed while the cleric concentrates on Bless (the live state names the concentration, not its targets):
    /// on the cleric's turn its concentration is bound to the targets Bless would pick now, at the base target count, with
    /// no slot and no Action spent, so the resumed fight keeps the Bless the live fight has. Draws no die.
    /// </summary>
    private void BindResumedBless(Creature pc, AllyBuff bless)
    {
        PickBlessTargets(pc, bless, bless.Targets);
        var template = pc.T.Allies!;
        foreach (var target in _allyPick)
        {
            (target.Allies!.BlessCaster, target.Allies.BlessToken, target.Allies.BlessCount, target.Allies.BlessSides) =
                (pc, pc.ConcentrationToken, template.BlessCount, template.BlessSides);
        }

        if (_log is not null && _allyPick.Count > 0)
        {
            _log.Line($"  keeps {bless.Label} from the live fight on {string.Join(", ", _allyPick.Select(c => c.Label))}");
        }
    }

    /// <summary>
    /// Fills <see cref="_allyPick"/> with up to <paramref name="count"/> Bless targets, by <see cref="AttackRollThreat"/>
    /// (ties: the lower id), and returns Bless's value per round on them. A creature a Bless covers now gains nothing from a
    /// second one, so it is not picked.
    /// </summary>
    private double PickBlessTargets(Creature pc, AllyBuff bless, int count)
    {
        _allyPick.Clear();
        foreach (var c in _c)
        {
            if (c.Side == pc.Side && c.Up && (bless.IncludesSelf || c != pc) && c.Allies is { Blessed: false } && CanBeHelped(c) && // Stage 2 hook (ANTI): never an object
                MagicReaches(pc, c)) // Stage 2 hook (ANTI): a spell never reaches into a full field
            {
                _allyPick.Add(c);
            }
        }

        InspirationRanks();
        _allyPick.Sort(_byAttackRollThenId ??= (a, b) =>
            AttackRollThreat(b).CompareTo(AttackRollThreat(a)) is var byValue && byValue != 0 ? byValue : a.Id.CompareTo(b.Id));
        if (_allyPick.Count > count)
        {
            _allyPick.RemoveRange(count, _allyPick.Count - count);
        }

        var threat = 0.0;
        foreach (var c in _allyPick)
        {
            threat += AttackRollThreat(c);
        }

        return BlessShareOfThreat * threat;
    }

    /// <summary>
    /// A creature's expected attack-roll damage per round as Bardic Inspiration ranks it (<see cref="AttackRollValue"/>, the
    /// form's attacks while in a Wild Shape form): the part of its damage Bless's d4 on attack rolls helps. Call
    /// <see cref="InspirationRanks"/> first.
    /// </summary>
    private double AttackRollThreat(Creature c) => c.Form is { InForm: true } ? _formRollValue![c.Id] : _rollValue![c.Id];

    /// <summary>
    /// Whether an unpaid first-use cast (Spiritual Weapon) could be cast with this turn's Bonus Action, and its value per
    /// round against the best enemy it reaches (<paramref name="value"/>, 0 when none is due). Draws no die.
    /// </summary>
    private bool FirstUseDue(Creature pc, PcState state, PcTurnContext ctx, out double value)
    {
        value = 0;
        if (pc.SlotState is not { } slots || !ctx.BonusAction)
        {
            return false;
        }

        var due = false;
        var build = state.Build;
        foreach (var a in state.BonusQueue)
        {
            var mark = slots.Plan.AttackMark[a];
            if (mark < 0 || slots.Paid[mark] || !BonusAttackReady(pc, a))
            {
                continue;
            }

            due = true;
            var attack = build.Attacks[a];
            foreach (var c in _c)
            {
                if (c.Up && Attackable(pc, c) && Reachable(pc, c, attack.Melee))
                {
                    var attackValue = AttackValue(pc, ctx, attack, LineKind.BonusAction, c, ctx.PowerOn);
                    if (SpellShieldedOpponents(pc)) // Stage 3 hook (FEAT-E): the weapon is worth 0 against a creature that spell immunity covers
                    {
                        attackValue *= SpellShieldFactor(c, FirstUseLevel(pc, mark), true, false);
                    }

                    value = Math.Max(value, attackValue);
                }
            }
        }

        return due;
    }

    /// <summary>
    /// The creature has paid a first-use cast that needs Concentration (2024 Spiritual Weapon): the engine runs the weapon
    /// without a concentration token, so this is what stands for holding it.
    /// </summary>
    private static bool HoldsConcentrationFirstUse(Creature pc)
    {
        if (pc.SlotState is not { } slots)
        {
            return false;
        }

        var spells = slots.Plan.Plan.Spells;
        for (var i = 0; i < spells.Count; i++)
        {
            if (slots.Paid[i] && spells[i].Concentration)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Stage 2 hook (ALLY), in <c>BonusAttackReady</c> and <c>PayFirstUse</c>: a first-use cast of plan spell
    /// <paramref name="mark"/> that needs Concentration (2024 Spiritual Weapon) waits while the caster concentrates on
    /// something else (Bless). A caster concentrates on one spell at a time. False for every spell without Concentration,
    /// so it changes nothing for the 2014 weapon, a build or a monster. Draws no die.
    /// </summary>
    internal static bool AllyBlocksFirstUse(Creature pc, int mark) =>
        pc.ConcentrationToken != 0 && pc.SlotState is { } slots && slots.Plan.Plan.Spells[mark].Concentration;

    // ------------------------------------------------------------------------------------------------------------------
    // The rolls.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>Bless's d4 on an attack roll by a blessed creature (in <c>MakeAttack</c>, <c>MonsterAttack</c>, the form roll and a plan spell attack); 0, and no die, otherwise.</summary>
    internal int AllyAttackBonus(Creature attacker) =>
        attacker.Allies is { Blessed: true } buffs && BlessWorks(attacker, buffs) ? BlessRoll(buffs) : 0; // Stage 2 hook (ANTI): Bless suppressed in a field

    /// <summary>
    /// After a missed attack roll (not a natural 1): a held Bardic Inspiration die is rolled when its maximum could turn
    /// <paramref name="total"/> into <paramref name="needed"/>, and spent either way; returns what it adds (0, and no die,
    /// otherwise). 2024 "bard-bardic-inspiration": "when the creature fails a D20 Test, the creature can roll the Bardic
    /// Inspiration die and add the number rolled to the d20". 2014 lets the holder decide before it knows whether the roll
    /// failed; it is modelled the same way, as if it knew.
    /// </summary>
    internal int AllyRescueAttack(Creature attacker, int total, int needed) => Inspire(attacker, total, needed);

    /// <summary>
    /// A bonus to a saving throw by <paramref name="c"/> (in <c>SavingThrow</c>, concentration saves included): Bless's d4
    /// while it is blessed, plus the best Aura of Protection that covers it.
    /// </summary>
    internal int AllySaveBonus(Creature c)
    {
        var bonus = c.Allies is { Blessed: true } buffs && BlessWorks(c, buffs) ? BlessRoll(buffs) : 0; // Stage 2 hook (ANTI): Bless suppressed in a field
        return bonus + AuraBonus(c);
    }

    /// <summary>After a failed save: a held Bardic Inspiration die, by the rule of <see cref="AllyRescueAttack"/>.</summary>
    internal int AllyRescueSave(Creature c, int total, int dc) => Inspire(c, total, dc);

    private int BlessRoll(AllyState buffs)
    {
        var roll = 0;
        for (var i = 0; i < buffs.BlessCount; i++)
        {
            roll += D(buffs.BlessSides);
        }

        return roll;
    }

    private int Inspire(Creature c, int total, int needed)
    {
        if (c.Allies is not { InspirationSides: > 0 and var sides } buffs || total + sides < needed)
        {
            return 0;
        }

        buffs.InspirationSides = 0;
        var roll = D(sides);
        if (_log is not null)
        {
            _log.Line(string.Create(CultureInfo.InvariantCulture, $"    {c.Label} rolls Bardic Inspiration (d{sides}): +{roll}"));
        }

        return roll;
    }

    /// <summary>
    /// The best single Aura of Protection that covers <paramref name="c"/> (2024: "a creature can benefit from only one Aura
    /// of Protection at a time"). An aura covers the same-side creatures in its paladin's own line (front or back) through
    /// level 17, and every same-side creature from 18 (S2-D4). It is inactive while its paladin is unconscious (2014) or
    /// incapacitated (2024). A creature with an aura of its own takes no other: its own is already in its save bonuses
    /// (the paladin archetype's <c>SaveBonus</c>), a stated simplification even beside a stronger aura.
    /// </summary>
    private int AuraBonus(Creature c)
    {
        var auras = _auras ??= _c.Where(x => x.T.Allies is { AuraAmount: > 0 }).ToArray();
        if (auras.Length == 0 || c.T.Allies is { AuraAmount: > 0 })
        {
            return 0;
        }

        var best = 0;
        foreach (var paladin in auras)
        {
            var aura = paladin.T.Allies!;
            if (paladin.Side != c.Side || paladin.Dead || (aura.AuraEndsOnIncapacitated ? paladin.Incapacitated : paladin.Unconscious) ||
                (!aura.AuraWholeParty && paladin.Front != c.Front))
            {
                continue;
            }

            best = Math.Max(best, aura.AuraAmount);
        }

        return best;
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Bardic Inspiration.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// With the Bonus Action the turn left unused (no Bonus Action option was worth anything), a bard with uses left gives
    /// an Inspiration die to the ally <see cref="InspirationTarget"/> picks. Draws no die.
    /// </summary>
    internal void AllyBonusAction(Creature pc, PcState state, PcTurnContext ctx)
    {
        if (!ctx.BonusAction || pc.T.Allies is not { Inspiration: { } inspiration, InspirationSlot: >= 0 and var slot } template ||
            !state.CanSpend(slot))
        {
            return;
        }

        if (InspirationTarget(pc) is not { } best)
        {
            return;
        }

        state.Spend(slot);
        ctx.BonusAction = false;
        best.Allies!.InspirationSides = template.InspirationSides;
        if (_log is not null)
        {
            _log.Line(string.Create(CultureInfo.InvariantCulture, $"  {inspiration.Label} (Bonus Action) to {best.Label} (d{template.InspirationSides})"));
        }
    }

    // Per creature (by id), found once per Fight (its creatures never change): the expected damage per round of the attack
    // rolls its own turns make, out of a Wild Shape form and in one, and its chance to fail the likeliest save the other
    // side forces. Bardic Inspiration's target rule reads them.
    private double[]? _rollValue;
    private double[]? _formRollValue;
    private double[]? _saveFail;

    /// <summary>
    /// Whom the bard inspires (coordinator ruling after the ALLY check, replacing the contract's "highest Threat"): an up
    /// same-side creature, not the bard, holding no die, and
    /// <list type="number">
    /// <item>among those whose own turns make attack rolls, the one with the highest expected attack-roll damage per round
    /// (<see cref="AttackRollValue"/>): a die is rolled only on a failed d20 test, so a holder that never rolls keeps it
    /// unused;</item>
    /// <item>when none makes attack rolls, the one most likely to fail a save the other side forces
    /// (<see cref="LikeliestSaveFail"/>);</item>
    /// <item>none, when no candidate makes an attack roll or faces a forced save: the use is kept.</item>
    /// </list>
    /// Ties go to the lower id. Everything is read from the templates and the creature's form; no die is drawn.
    /// </summary>
    private Creature? InspirationTarget(Creature pc)
    {
        InspirationRanks();
        Creature? attacker = null;
        Creature? saver = null;
        var attackValue = 0.0;
        var failChance = 0.0;
        foreach (var c in _c)
        {
            if (c == pc || c.Side != pc.Side || !c.Up || c.Allies is not { InspirationSides: 0 } || !CanBeHelped(c)) // Stage 2 hook (ANTI): never an object
            {
                continue;
            }

            var value = AttackRollThreat(c);
            if (value > attackValue)
            {
                (attacker, attackValue) = (c, value);
            }

            if (_saveFail![c.Id] > failChance)
            {
                (saver, failChance) = (c, _saveFail[c.Id]);
            }
        }

        return attacker ?? saver;
    }

    private void InspirationRanks()
    {
        if (_rollValue is not null)
        {
            return;
        }

        var rolls = new double[_c.Length];
        var formRolls = new double[_c.Length];
        var fails = new double[_c.Length];
        foreach (var c in _c)
        {
            var opponents = _c.Where(o => o.Side != c.Side && o.T.Start is not { Placeholder: true }).ToArray();
            if (opponents.Length == 0)
            {
                continue;
            }

            var ac = (int)Math.Round(opponents.Average(o => o.T.ArmorClass));
            rolls[c.Id] = AttackRollValue(c.T, ac, opponents.Length);
            formRolls[c.Id] = c.T.Form is { } form ? form.Attacks.Sum(a => a.Count * HitAt(a.ToHit, ac) * a.Damage.Sum(p => p.Mean)) : 0;
            fails[c.Id] = opponents.Max(o => LikeliestSaveFail(c.T, o.T));
        }

        (_formRollValue, _saveFail, _rollValue) = (formRolls, fails, rolls);
    }

    /// <summary>The save index of an ability key (the order of <see cref="Creature.Saves"/>), −1 for anything else.</summary>
    private static int IndexOfAbility(string ability)
    {
        var all = V.Abilities.All;
        for (var i = 0; i < all.Count; i++)
        {
            if (string.Equals(all[i], ability, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>The hit chance of d20 + <paramref name="bonus"/> against <paramref name="ac"/>, at normal odds (5%-95%), as <c>Threat</c> estimates it.</summary>
    private static double HitAt(int bonus, int ac) => Math.Clamp((21 + bonus - ac) / 20.0, 0.05, 0.95);

    /// <summary>
    /// The expected damage per round of the attack rolls a creature's own turns make, against an opponent of AC
    /// <paramref name="ac"/>, estimated as <c>Threat</c> is but counting only attack rolls:
    /// <list type="bullet">
    /// <item>a build: its Bonus Action attacks, plus its Action's attacks (DSL attacks and plan spells delivered by attack
    /// roll) when they are worth at least its best Action option without an attack roll (a save effect, a save or auto-hit
    /// plan spell); a Fireball caster's Fire Bolt therefore does not count;</item>
    /// <item>a monster: its best attack option (a multiattack's attack steps, or one attack action) when it is worth at least
    /// its best option without one.</item>
    /// </list>
    /// 0 for a creature that makes no attack roll on its turn.
    /// </summary>
    private static double AttackRollValue(CombatantTemplate t, int ac, int opponents)
    {
        if (t.Pc is { } pc)
        {
            var attacks = pc.ActionQueue.Sum(a => HitAt(pc.Attacks[a].AttackBonus, ac) * (pc.Attacks[a].DiceMean + pc.Attacks[a].Flat[(int)LineKind.Action]));
            var others = pc.ActionSaves.Select(s => pc.SaveDamage[s]?.Mean * Math.Min(pc.SaveEffects[s].Targets, opponents) * 0.6 ?? 0).DefaultIfEmpty(0).Max();
            if (pc.Slots is { } plan)
            {
                foreach (var i in plan.DamageSpells)
                {
                    var spell = plan.Plan.Spells[i];
                    if (plan.Levels[i] is not { } levels || spell.BaseLevel is < 0 or > 9 || levels[spell.BaseLevel] is not { } at)
                    {
                        continue;
                    }

                    var mean = at.Parts.Sum(p => p.Mean) * at.Count;
                    if (spell.Delivery == SpellDelivery.Attack)
                    {
                        attacks = Math.Max(attacks, HitAt(plan.SpellAttack, ac) * mean);
                    }
                    else
                    {
                        others = Math.Max(others, mean * Math.Min(at.Targets, opponents) * (spell.Delivery == SpellDelivery.Save ? 0.6 : 1));
                    }
                }
            }

            var bonus = pc.BonusQueue.Sum(a => HitAt(pc.Attacks[a].AttackBonus, ac) * (pc.Attacks[a].DiceMean + pc.Attacks[a].Flat[(int)LineKind.Action]));
            return (attacks > 0 && attacks >= others ? attacks : 0) + bonus;
        }

        double AttackMean(MonsterAction a) => a.IsAttack ? a.AttackRolls * HitAt(a.AttackBonus, ac) * a.MeanDamage : 0;
        double OtherMean(MonsterAction a) => a.IsSave ? a.MeanDamage * 0.6 * Math.Min(opponents, a.AreaCount > 0 ? a.AreaCount : a.Targets)
            : a.IsAutoHit ? a.MeanDamage * a.Targets : 0;
        var attack = 0.0;
        var other = 0.0;
        foreach (var routine in t.Multiattacks)
        {
            attack = Math.Max(attack, routine.Steps.Sum(s => s.Count * AttackMean(s.Action)) +
                                      (routine.Choose * routine.Options.Select(AttackMean).DefaultIfEmpty(0).Max()));
            other = Math.Max(other, routine.Steps.Sum(s => s.Count * OtherMean(s.Action)));
        }

        foreach (var a in t.Actions)
        {
            attack = Math.Max(attack, AttackMean(a));
            other = Math.Max(other, OtherMean(a));
        }

        return attack > 0 && attack >= other ? attack : 0;
    }

    /// <summary>
    /// The chance <paramref name="t"/> fails the likeliest save <paramref name="enemy"/> can force: d20 + its save bonus
    /// below the DC, over every save in the enemy's actions, recharge and limited actions, legendary actions and save traits
    /// (a build's save effects and save plan spells). 0 when the enemy forces none.
    /// </summary>
    private static double LikeliestSaveFail(CombatantTemplate t, CombatantTemplate enemy)
    {
        var worst = 0.0;
        void Consider(string? ability, int dc)
        {
            var index = ability is null ? -1 : IndexOfAbility(ability);
            if (index >= 0 && dc > 0)
            {
                worst = Math.Max(worst, Math.Clamp((dc - t.Saves[index] - 1) / 20.0, 0, 1));
            }
        }

        foreach (var a in enemy.Actions.Concat(enemy.Limited).Concat(enemy.LegendaryActions).Concat(enemy.Multiattacks.SelectMany(m => m.Steps.Select(s => s.Action).Concat(m.Options))))
        {
            Consider(a.Save?.Ability, a.Save?.Dc ?? 0);
        }

        foreach (var trait in new[] { enemy.Aura, enemy.Retaliation, enemy.DeathBurst })
        {
            Consider(trait?.Save?.Ability, trait?.Save?.Dc ?? 0);
        }

        if (enemy.Pc is { } pc)
        {
            foreach (var effect in pc.SaveEffects)
            {
                Consider(effect.Ability, effect.Dc);
            }

            if (pc.Slots is { } plan)
            {
                foreach (var i in plan.DamageSpells)
                {
                    if (plan.Plan.Spells[i].Delivery == SpellDelivery.Save)
                    {
                        Consider(plan.Plan.Spells[i].SaveAbility ?? "dex", plan.SpellDc);
                    }
                }
            }
        }

        return worst;
    }
}
