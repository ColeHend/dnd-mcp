using DndMcp.Domain.Simulation.Archetypes;

namespace DndMcp.Domain.Simulation;

/// <summary>
/// Wild Shape for the druid archetype (Stage 2, 2.4; the forms and the rules text are in <see cref="WildShapeForms"/>).
/// Only a creature with a <see cref="FormState"/> (a druid archetype with its traits) ever reaches the bodies below, so
/// every other creature sees the neutral result, draws no die and allocates nothing.
///
/// <para>
/// <b>Entering</b> (<see cref="TryEnterForm"/>, and for 2024 after the Action in <see cref="FormBonusAction"/>) is a
/// value rule over two turns (<see cref="ShouldEnterForm"/>). <b>In form</b> the druid is a front-liner with the beast's
/// AC and Str/Dex/Con saves (its own <see cref="Creature.Front"/>, <see cref="Creature.Ac"/> and
/// <see cref="Creature.Saves"/>; the shared template is never written), casts nothing (<see cref="FormBlocksCasting"/>),
/// and its Action is the beast's attacks or the bolt of a concentration spell it already holds. 2014: "Transforming
/// doesn't break your concentration on a spell you've already cast, however, or prevent you from taking actions that
/// are part of a spell, such as call lightning, that you've already cast"; 2024: "shapeshifting doesn't break your
/// Concentration or otherwise interfere with a spell you've already cast". <b>It ends</b> when the 2014 beast's hit
/// points (temporary hit points here) are gone or the druid falls unconscious, and in 2024 when the druid is
/// incapacitated (a drop to 0 HP included). Healing in a 2014 form goes to the druid's own hit points, not the beast's:
/// a small understatement.
/// </para>
/// </summary>
internal sealed partial class Fight
{
    /// <summary>
    /// Enters Wild Shape when it pays (<see cref="ShouldEnterForm"/>), after the heals and before the escape check: 2014
    /// spends the Action, 2024 the Bonus Action. The decision draws no die and reads no <c>ctx.Target</c> (it runs before
    /// the turn's target is picked).
    /// </summary>
    internal void TryEnterForm(Creature pc, PcState state, PcTurnContext ctx, ref bool action)
    {
        if (pc.Form is not { InForm: false, UsesLeft: > 0 } form)
        {
            return;
        }

        var template = form.Template;
        if (template.CostsAction ? !action : !ctx.BonusAction)
        {
            return; // the cost is spent: for 2014, ShouldEnterForm(e2014: true, actionSpent: true, …) is false anyway
        }

        if (!WorthEntering(pc, state, ctx, template, actionSpent: !action))
        {
            return;
        }

        if (template.CostsAction)
        {
            action = false;
        }
        else
        {
            ctx.BonusAction = false;
        }

        EnterForm(pc, form);
    }

    /// <summary>
    /// The turn's Action in form (true: the Action was the form's, so <c>PcAction</c> stops): the beast's attacks against
    /// a melee target it picks itself, or the held concentration spell's bolt when that is expected to deal more.
    /// </summary>
    internal bool FormAction(Creature pc, PcState state, PcTurnContext ctx)
    {
        if (pc.Form is not { InForm: true } form)
        {
            return false;
        }

        // ctx.Target was picked for the druid's ranged cantrip; the beast bites a creature it can reach. Under focus_fire
        // this draws no die.
        var target = PickTarget(pc, melee: true);
        var routine = target is null ? 0 : RoutineValue(pc, form.Template, target);
        var bolt = HeldBolt(pc, state, out var boltValue);
        if (bolt >= 0 && boltValue > routine)
        {
            CastSaveEffect(pc, state, bolt);
            return true;
        }

        if (target is not null)
        {
            RunFormRoutine(pc, form, target);
        }

        return true;
    }

    /// <summary>
    /// A Bonus Action with the form in mind (true ends <c>PcBonusAction</c>). In form: a beast has no Bonus Action of its
    /// own and casts nothing, so nothing else takes it. Out of form, 2024: the Action went first (the first Call Lightning,
    /// a slot spell), and Wild Shape, a Bonus Action, can still follow it on the same turn, by the same rule with this
    /// turn's Action spent.
    /// </summary>
    internal bool FormBonusAction(Creature pc, PcState state, PcTurnContext ctx)
    {
        if (pc.Form is not { } form)
        {
            return false;
        }

        if (form.InForm)
        {
            return true;
        }

        if (form.Template.CostsAction || form.UsesLeft <= 0 || !WorthEntering(pc, state, ctx, form.Template, actionSpent: true))
        {
            return false;
        }

        ctx.BonusAction = false;
        EnterForm(pc, form);
        return true;
    }

    /// <summary>Whether the creature is in a form that cannot cast (no setups, heals or save effects).</summary>
    internal static bool FormBlocksCasting(Creature pc) => pc.Form is { InForm: true };

    /// <summary>Damage was just absorbed by temporary hit points: a 2014 form ends when the beast's hit points are gone.</summary>
    internal void FormAfterAbsorb(Creature c)
    {
        if (c.Form is { InForm: true } form && form.Template.Plan.HpAsTempHp && c.TempHp <= 0)
        {
            ExitForm(c, form, "the beast's hit points are gone");
        }
    }

    /// <summary>The creature became incapacitated or dropped to 0 HP: 2014 reverts when unconscious, 2024 when incapacitated.</summary>
    internal void FormIncapacitated(Creature c)
    {
        if (c.Form is not { InForm: true } form)
        {
            return;
        }

        var plan = form.Template.Plan;
        if (plan.EndsOnIncapacitated ? c.Incapacitated : c.Unconscious)
        {
            ExitForm(c, form, plan.EndsOnIncapacitated ? "incapacitated" : "unconscious");
        }
    }

    /// <summary>
    /// The entry rule (W2), one horizon on both sides: this turn and the druid's next turn.
    ///
    /// <para>
    /// <b>F</b> = one Action in form: the larger of the routine's expected damage and the held bolt.
    /// <b>D</b> = the best Action out of form without a slot (the cantrip, the held bolt, an at-will save effect).
    /// <b>P(allowSlot)</b> = the best plan Action (<c>BestPlanActionValue</c>), with or without a slot.
    /// </para>
    /// <para>
    /// V_alt = A_this + A_next, where A_this = 0 when this turn's Action is already spent (a setup took it), else
    /// max(D, P(true)); and A_next = max(D, P(false)) when A_this came from a slot option (the Action was unspent and
    /// P(true) &gt; D), else max(D, P(true)). A_next counts no slot after a slot turn because entering keeps that slot for
    /// later: the form gives up one slot turn, not two. (At 2014 level 4 against two Ogres, counting a second Thunderwave
    /// would make V_alt about 40.5 and the druid would never enter while it has slots.) The asymmetry is on purpose.
    /// </para>
    /// <para>
    /// V_form, 2014 = F + Buffer (the entry spends this turn's Action, so only next turn's form Action counts; with the
    /// Action spent it cannot enter). 2024 = F × (1 if this turn's Action is unspent, else 0) + F + Buffer (the entry is a
    /// Bonus Action). Buffer = min(BufferHp, 2 × Share), the damage the form's extra hit points absorb over the two turns.
    /// Enter when V_form ≥ V_alt. The Buffer counts in both editions: the 2014 beast's hit points ("you assume the beast's
    /// hit points") are the main value of a 2014 Wild Shape, and without them a 2014 druid never enters while it has a
    /// slot or a cantrip; in 2024 they are the druid level ("Temporary Hit Points equal to your Druid level").
    /// </para>
    /// </summary>
    internal static bool ShouldEnterForm(bool e2014, bool actionSpent, double f, double d, double pSlot, double pNoSlot, double buffer)
    {
        if (e2014 && actionSpent)
        {
            return false;
        }

        var aThisFromSlot = !actionSpent && pSlot > d;
        var aThis = actionSpent ? 0 : Math.Max(d, pSlot);
        var aNext = aThisFromSlot ? Math.Max(d, pNoSlot) : Math.Max(d, pSlot);
        var vForm = e2014 ? f + buffer : (actionSpent ? 0 : f) + f + buffer;
        return vForm >= aThis + aNext;
    }

    /// <summary>Whether entering now pays (<see cref="ShouldEnterForm"/> on <see cref="EntryInputs"/>); never with no enemy up.</summary>
    private bool WorthEntering(Creature pc, PcState state, PcTurnContext ctx, FormTemplate template, bool actionSpent) =>
        EntryInputs(pc, state, ctx, template) is { } i &&
        ShouldEnterForm(template.CostsAction, actionSpent, i.F, i.D, i.PSlot, i.PNoSlot, i.Buffer);

    /// <summary>
    /// Gathers <see cref="ShouldEnterForm"/>'s inputs, or null when no enemy is up. No die, no <c>ctx.Target</c>: every
    /// value is an expectation against the best creature the option can reach.
    /// <list type="bullet">
    /// <item>BufferHp is what the entry grants (the 2014 beast's hit points, the 2024 druid level) above the temporary hit
    /// points it already has (they never stack).</item>
    /// <item>Share = Σ <see cref="CombatantTemplate.Threat"/> of the up enemies (their expected damage per round) ÷ the
    /// up front-liners on the druid's side, the druid in form counted: entering puts it on the front line, where every
    /// enemy melee attack can reach it (<c>target.Front</c> in <see cref="Reachable"/>), and it draws its share.</item>
    /// </list>
    /// </summary>
    internal FormEntryInputs? EntryInputs(Creature pc, PcState state, PcTurnContext ctx, FormTemplate template)
    {
        var threat = 0.0;
        var enemies = false;
        var front = 1;
        foreach (var c in _c)
        {
            if (!c.Up)
            {
                continue;
            }

            if (c.Side != pc.Side)
            {
                enemies = true;
                threat += c.T.Threat;
            }
            else if (c != pc && c.Front)
            {
                front++;
            }
        }

        if (!enemies)
        {
            return null;
        }

        var share = threat / front;
        var buffer = Math.Min(Math.Max(0, template.Plan.TempHp - pc.TempHp), 2 * share);
        HeldBolt(pc, state, out var bolt);
        var f = Math.Max(BestRoutineValue(pc, template), bolt);
        var d = Math.Max(bolt, BestDslActionValue(pc, state, ctx));
        // P values the plan's options for next turn as well as this one. When the 2024 Bonus-Action entry is weighed after
        // this turn's Action spent a slot, SpellAllowed would still see this turn's one-slot lock (SpellTurn == the turn)
        // and refuse every slot, so A_next would fall to the cantrip and the druid would enter after any slot turn. Next
        // turn has no lock, so it is lifted while P is read and always put back. At turn start nothing is locked yet, so
        // this changes nothing there. No die is drawn.
        var slots = pc.SlotState;
        var heldTurn = slots?.SpellTurn ?? -1;
        double pSlot;
        double pNoSlot;
        try
        {
            if (slots is not null)
            {
                slots.SpellTurn = -1;
            }

            pSlot = BestPlanActionValue(pc, state, ctx, allowSlot: true);
            pNoSlot = BestPlanActionValue(pc, state, ctx, allowSlot: false);
        }
        finally
        {
            if (slots is not null)
            {
                slots.SpellTurn = heldTurn;
            }
        }

        return new FormEntryInputs(f, d, pSlot, pNoSlot, share, buffer);
    }

    /// <summary>
    /// The form routine's expected damage against the best up enemy it can reach in melee (<see cref="Reachable"/> with
    /// melee: the set <c>PickTarget(pc, melee: true)</c> picks from). Reach depends on the target's line, not the druid's:
    /// while an enemy front-liner stands, the form reaches only enemy front-liners.
    /// </summary>
    private double BestRoutineValue(Creature pc, FormTemplate template)
    {
        var best = 0.0;
        foreach (var c in _c)
        {
            if (c.Up && Attackable(pc, c) && Reachable(pc, c, melee: true))
            {
                best = Math.Max(best, RoutineValue(pc, template, c));
            }
        }

        return best;
    }

    /// <summary>
    /// The best Action out of form that spends nothing: the Attack action's attacks (the cantrip) against the best
    /// creature they reach, or an at-will save effect it can cast now (no uses; the held bolt among them).
    /// </summary>
    private double BestDslActionValue(Creature pc, PcState state, PcTurnContext ctx)
    {
        var build = state.Build;
        var best = 0.0;
        if (state.ActionQueue.Length > 0)
        {
            var melee = FirstAttackIsMelee(state);
            foreach (var c in _c)
            {
                if (c.Up && Attackable(pc, c) && Reachable(pc, c, melee))
                {
                    best = Math.Max(best, QueueValue(pc, ctx, state.ActionQueue, LineKind.Action, c, ctx.PowerOn));
                }
            }
        }

        foreach (var s in build.ActionSaves)
        {
            if (build.SaveSlot[s] < 0 && CanCast(pc, state, s))
            {
                best = Math.Max(best, SaveEffectValue(pc, build, s, SaveCastLevel(pc, build, s)));
            }
        }

        return best;
    }

    /// <summary>
    /// The damaging Action save effect whose concentration the creature holds (Call Lightning: "each later turn the Action
    /// calls another bolt"), the best by expected value, or −1; <paramref name="value"/> is its expected total (0 if none).
    /// </summary>
    private int HeldBolt(Creature pc, PcState state, out double value)
    {
        value = 0;
        var best = -1;
        if (pc.ConcentrationToken == 0)
        {
            return best;
        }

        var build = state.Build;
        foreach (var s in build.ActionSaves)
        {
            var effect = build.SaveEffects[s];
            if (!effect.Concentration || pc.ConcentrationModifier != effect.Source.Number || build.SaveDamage[s] is null ||
                !state.CanSpend(build.SaveSlot[s]) || !state.IsActive(effect.Source.Number))
            {
                continue;
            }

            var v = SaveEffectValue(pc, build, s, SaveCastLevel(pc, build, s));
            if (v > value)
            {
                (best, value) = (s, v);
            }
        }

        return best;
    }

    /// <summary>E[damage] of the form's whole routine against one creature: each attack's hit and crit odds, every damage part, the target's resistances.</summary>
    private double RoutineValue(Creature pc, FormTemplate template, Creature target)
    {
        var mode = AttackMode(pc, target, melee: true, advantage: false, disadvantage: false, out var autoCrit, consume: false);
        var ac = ArmorClass(target);
        var value = 0.0;
        foreach (var attack in template.Attacks)
        {
            var (hit, crit) = Odds(attack.ToHit - ExhaustionPenalty(pc), ac, 20, mode, false, false, null, 0, autoCrit);
            var normal = 0.0;
            var critical = 0.0;
            foreach (var part in attack.Damage)
            {
                var factor = Factor(target, part.Type, magical: false);
                normal += part.Mean * factor;
                critical += ((2 * part.DiceMean) + part.Flat) * factor;
            }

            value += attack.Count * (((hit - crit) * normal) + (crit * critical));
        }

        return value;
    }

    /// <summary>The form's attacks in order, each its count times, staying on a target while it can still be hit.</summary>
    private void RunFormRoutine(Creature pc, FormState form, Creature first)
    {
        var target = first;
        foreach (var attack in form.Template.Attacks)
        {
            for (var i = 0; i < attack.Count; i++)
            {
                // A retaliating creature's burn can end the form or drop the druid in the middle of the routine.
                if (!form.InForm || !CanStillAct(pc))
                {
                    return;
                }

                if (!((Attackable(pc, target) || (_setup.Dummy && !target.Dead)) && Reachable(pc, target, melee: true)))
                {
                    if (PickTarget(pc, melee: true) is not { } next)
                    {
                        return;
                    }

                    target = next;
                }

                RollFormAttack(pc, form.Template, attack, _fields is not null && StoneTarget(pc, melee: true) is { } stone ? stone : target); // Stage 2 hook (ANTI): the stone rule
            }
        }
    }

    /// <summary>
    /// One attack of the form, rolled as <c>MakeAttack</c> rolls a build's: the conditions' Advantage and Disadvantage,
    /// the Stage 2 attack hooks (Sundering Blow, Bless, Bardic Inspiration on a miss), the parry, then every damage part
    /// (dice doubled on a crit; natural weapons are not magical) and the rider, then the target's retaliation.
    /// </summary>
    private void RollFormAttack(Creature pc, FormTemplate template, FormAttackRoll attack, Creature target)
    {
        var mode = AttackMode(pc, target, melee: true, advantage: false, disadvantage: false, out var autoCrit);
        var bonus = attack.ToHit - ExhaustionPenalty(pc) +
                    MartialAttackBonus(pc, target) + // Stage 2 hook (MARTIAL): Sundering Blow
                    AllyAttackBonus(pc); // Stage 2 hook (ALLY): Bless
        var face = RollD20(mode, false, false, out var faces);
        var ac = ArmorClass(target);
        var critFace = face >= 20;
        if (!critFace && face != 1 && face + bonus < ac)
        {
            bonus += AllyRescueAttack(pc, face + bonus, ac); // Stage 2 hook (ALLY): Bardic Inspiration on a miss
        }

        var hit = critFace || (face != 1 && face + bonus >= ac);
        if (hit && !critFace && Parried(target, true, face + bonus, ac))
        {
            hit = false;
        }

        var crit = hit && (critFace || autoCrit);
        if (_log is not null)
        {
            _log.Line($"  {attack.Name} ({template.Name} form) vs {target.Label}: d20 {faces}{Signed(bonus)} = {face + bonus} vs AC {ac} → {(crit ? "critical hit" : hit ? "hit" : "miss")}");
        }

        if (!hit)
        {
            return;
        }

        var damage = _hit;
        RollParts(attack.Damage, damage, crit);
        DeflectHit(target, pc, damage, false, true); // Stage 3 hook (DEFLECT): a monk's Deflect Attacks reduces the hit (a form's natural weapon, in melee)
        ApplyDamage(pc, target, damage, false, false, false, crit,
                    UncannyDodge(target, pc)); // Stage 2 hook (MARTIAL): Uncanny Dodge halves the hit

        if (attack.Condition == Cond.Prone && !target.Dead && !target.Down && !target.Has(Cond.Prone) && !target.T.ImmuneTo(Cond.Prone) &&
            FitsSize(target, attack.MaxSize) &&
            (attack.SaveDc <= 0 || !SaveAgainst(target, attack.SaveAbility!, attack.SaveDc, false, true, null, false, attack.Name)))
        {
            AddCondition(pc, target, ProneTemplate, 0);
        }

        Retaliate(pc, target, melee: true);
    }

    /// <summary>
    /// Takes the form: a use spent, the temporary hit points granted (never stacked), the front line, the beast's AC and
    /// Str/Dex/Con saves. Internal so the rules tests can put a druid in form directly.
    /// </summary>
    internal void EnterForm(Creature pc, FormState form)
    {
        var template = form.Template;
        var plan = template.Plan;
        form.InForm = true;
        if (form.UsesLeft != WildShapeForms.Unlimited)
        {
            form.UsesLeft--;
        }

        form.EntriesThisFight++;
        if (form.FirstEntryRound == 0)
        {
            form.FirstEntryRound = Math.Max(1, _round);
        }

        GainTempHp(pc, plan.TempHp);
        pc.Front = true;
        pc.Ac = plan.Form.Ac;
        Array.Copy(template.Saves, pc.Saves, template.Saves.Length);
        if (_log is not null)
        {
            _log.Line($"  Wild Shape ({(template.CostsAction ? "Action" : "Bonus Action")}): {template.Name} form, AC {pc.Ac}, {pc.TempHp} temporary HP");
        }
    }

    /// <summary>Leaves the form: the druid's own front line, AC and Str/Dex/Con saves again; a 2014 beast's remaining hit points go with it.</summary>
    private void ExitForm(Creature c, FormState form, string why)
    {
        form.InForm = false;
        c.Front = c.T.Front;
        c.Ac = c.T.ArmorClass;
        Array.Copy(c.T.Saves, c.Saves, form.Template.Saves.Length);
        if (form.Template.Plan.HpAsTempHp)
        {
            c.TempHp = 0;
        }

        if (_log is not null)
        {
            _log.Line($"    {c.Label} leaves its {form.Template.Name} form ({why})");
        }
    }
}

/// <summary>
/// The inputs of <see cref="Fight.ShouldEnterForm"/> on one turn (expected damage values): F, D, P(true), P(false), the
/// druid's Share of the enemies' expected damage per round, and the Buffer.
/// </summary>
internal readonly record struct FormEntryInputs(double F, double D, double PSlot, double PNoSlot, double Share, double Buffer);
