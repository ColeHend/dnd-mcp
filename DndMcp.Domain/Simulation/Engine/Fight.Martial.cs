using DndMcp.Domain.Probability;
using V = DndMcp.Domain.Features.DslValues;

namespace DndMcp.Domain.Simulation;

/// <summary>
/// Martial archetype features (Stage 2, 2.2 and C06): Reckless Attack, Brutal Strike, Uncanny Dodge, Indomitable and
/// Rage-gated resistance. Every hook returns its neutral value at once for a creature without a
/// <see cref="Creature.Martial"/> state, so builds, monsters and trait-free archetypes draw the same dice and take the same
/// branches as before. No decision here draws a die: each is made from expected values.
/// </summary>
internal sealed partial class Fight
{
    // The creatures that can leave a Brutal Strike mark (2024 barbarians from 13), found once per Fight instance: the
    // creatures never change, so an attack or a save by anyone else costs one empty loop.
    private Creature[]? _markHolders;

    private Creature[] MarkHolders => _markHolders ??= Array.FindAll(_c, c => c.Martial is { Template.BrutalEffects: > 0 });

    /// <summary>
    /// The turn's martial decisions, after the target is picked and before power attacks are chosen. It clears the marks
    /// Brutal Strike left last turn and makes the Reckless Attack decision; it only clears <c>ctx.Present</c> bits, so the
    /// random stream does not move.
    ///
    /// <para>
    /// <b>Reckless Attack</b> (2014 "reckless-attack": "advantage on melee weapon attack rolls using Strength during this
    /// turn, but attack rolls against you have advantage until your next turn"; 2024 "barbarian-reckless-attack" alike,
    /// "until the start of your next turn"). The policy goes reckless when gain ≥ cost:
    /// gain = Σ over this turn's Attack action (and Action Surge) of the attack's expected damage with Advantage minus
    /// without, against this turn's target; cost = Σ over enemies that are up, can act and can reach the barbarian of
    /// Threat × (1 − p) × w × f, where Threat is the enemy's expected damage per round, p its best attack's hit chance
    /// against the barbarian's AC, w = 1 / (party creatures it can reach) and f the barbarian's damage factor for that
    /// attack's type (½ while raging against bludgeoning, piercing, slashing). Threat × (1 − p) approximates what
    /// Advantage adds to an attacker's expected damage (expected hits rise by a factor of 2 − p); the extra critical-hit
    /// chance is left out on purpose. Inert dummies cost nothing, so against them it always goes reckless.
    /// </para>
    /// </summary>
    internal void MartialTurnStart(Creature pc, PcState state, PcTurnContext ctx)
    {
        if (pc.Martial is not { } martial)
        {
            return;
        }

        martial.Sundered = null;
        martial.Staggered = null;
        martial.BrutalPending = false;
        var source = martial.Template.RecklessSource;
        if (source < 0)
        {
            return;
        }

        var bit = 1UL << source;
        if ((ctx.Present & bit) == 0)
        {
            return;
        }

        if (ctx.Target is { } target && GoesReckless(pc, state, ctx, target, bit))
        {
            martial.RecklessTurn = _turnId;
        }
        else
        {
            ctx.Present &= ~bit;
        }
    }

    private bool GoesReckless(Creature pc, PcState state, PcTurnContext ctx, Creature target, ulong bit)
    {
        if (pc.Martial!.Template.ForceReckless is { } forced)
        {
            return forced;
        }

        var reckless = AttackActionValue(pc, state, ctx, target);
        var present = ctx.Present;
        ctx.Present = present & ~bit;
        var careful = AttackActionValue(pc, state, ctx, target);
        ctx.Present = present;
        return reckless - careful >= RecklessCost(pc);
    }

    /// <summary>E[damage] of the turn's Attack action and every Action Surge with a use left, against the target.</summary>
    private double AttackActionValue(Creature pc, PcState state, PcTurnContext ctx, Creature target)
    {
        var build = state.Build;
        var value = 0.0;
        foreach (var a in state.ActionQueue)
        {
            value += AttackValue(pc, ctx, build.Attacks[a], LineKind.Action, target, ctx.PowerOn);
        }

        foreach (var e in build.SurgeExtras)
        {
            if (state.IsActive(build.Extras[e].Source.Number) && state.CanSpend(build.ExtraSlot[e]))
            {
                value += build.Extras[e].Count * AttackValue(pc, ctx, build.Attacks[build.ExtraAttack[e]], LineKind.Surge, target, ctx.PowerOn);
            }
        }

        return value;
    }

    /// <summary>What the enemies' Advantage against the barbarian until its next turn is expected to cost it (see <see cref="MartialTurnStart"/>).</summary>
    private double RecklessCost(Creature pc)
    {
        if (_setup.Dummy)
        {
            return 0;
        }

        var cost = 0.0;
        var ac = ArmorClass(pc);
        foreach (var enemy in _c)
        {
            if (enemy.Side == pc.Side || !CanAct(enemy) || !BestAttack(enemy, ac, out var bonus, out var type, out var magical, out var ranged) ||
                !(ranged || Reachable(enemy, pc, melee: true)))
            {
                continue;
            }

            var reach = 0;
            foreach (var c in _c)
            {
                if (c.Side == pc.Side && c.Up && (ranged || Reachable(enemy, c, melee: true)))
                {
                    reach++;
                }
            }

            var p = HitChance(bonus, ac);
            cost += enemy.T.Threat * (1 - p) / Math.Max(1, reach) * Factor(pc, type, magical);
        }

        return cost;
    }

    private static double HitChance(int bonus, int ac) => Math.Clamp((21 + bonus - ac) / 20.0, 0.05, 0.95);

    /// <summary>The enemy's attack with the highest expected damage against this AC: its bonus, damage type, magic, and whether it reaches the back line.</summary>
    private static bool BestAttack(Creature enemy, int ac, out int bonus, out int type, out bool magical, out bool ranged)
    {
        (bonus, type, magical, ranged) = (0, DamageTypes.Typeless, false, false);
        var best = -1.0;
        if (enemy.T.Pc is { } build)
        {
            foreach (var attack in build.Attacks)
            {
                var value = HitChance(attack.AttackBonus, ac) * (attack.DiceMean + attack.Flat[(int)LineKind.Action]);
                if (value > best)
                {
                    (best, bonus, type, magical, ranged) = (value, attack.AttackBonus, attack.Type, attack.Magical, !attack.Melee);
                }
            }

            return best >= 0;
        }

        foreach (var action in enemy.T.Actions)
        {
            if (!action.IsAttack)
            {
                continue;
            }

            var value = HitChance(action.AttackBonus, ac) * action.MeanDamage;
            if (value > best)
            {
                (best, bonus, magical, ranged) = (value, action.AttackBonus, action.Magical, !action.Melee || action.AlsoRanged);
                type = action.Damage.Length > 0 ? action.Damage[0].Type : DamageTypes.Typeless;
            }
        }

        return best >= 0;
    }

    /// <summary>
    /// The d20 mode of a build's attack after <see cref="AttackMode"/>: <paramref name="advantage"/> and
    /// <paramref name="disadvantage"/> are the caller's own sources, <paramref name="mode"/> the resolved mode.
    ///
    /// <para>
    /// On a reckless turn, the first attack Reckless Attack covers makes the barbarian reckless
    /// (<see cref="Creature.RecklessActive"/>: attackers have Advantage until its next turn starts). No attack, no drawback.
    /// </para>
    /// <para>
    /// <b>Brutal Strike</b> (2024 "barbarian-brutal-strike": "If you use Reckless Attack, you can forgo any Advantage on one
    /// Strength-based attack roll of your choice on your turn. The chosen attack roll mustn't have Disadvantage. If the
    /// chosen attack roll hits, the target takes an extra 1d10 damage"). Eligible: a reckless turn, an attack Reckless
    /// Attack covers, no Brutal Strike yet this turn, and a roll that resolves to Advantage — any Disadvantage source would
    /// cancel it to a normal roll, so Advantage means none is present. It is used when E[a normal roll, plus the dice] is
    /// more than E[the roll with Advantage] (a tie keeps Advantage); the roll is then made with no Advantage at all.
    /// </para>
    /// </summary>
    internal D20Mode MartialModeOverride(Creature pc, PcState state, PcTurnContext ctx, PcAttack attack, Creature target, bool advantage, bool disadvantage,
                                         D20Mode mode)
    {
        if (pc.Martial is not { } martial)
        {
            return mode;
        }

        martial.BrutalPending = false;
        var t = martial.Template;
        if (martial.RecklessTurn != _turnId || ctx.IsReaction || Array.IndexOf(attack.Advantage, t.RecklessSource) < 0)
        {
            return mode;
        }

        if (!pc.RecklessActive)
        {
            pc.RecklessActive = true;
            if (_log is not null)
            {
                _log.Line("  attacks recklessly: attack rolls against it have Advantage until its next turn");
            }
        }

        if (t.BrutalDice == 0 || martial.BrutalTurn == _turnId || mode != D20Mode.Advantage || !BrutalStrikePays(pc, state, ctx, attack, target, t.BrutalDice))
        {
            return mode;
        }

        martial.BrutalTurn = _turnId;
        martial.BrutalPending = true;
        if (_log is not null)
        {
            _log.Line("  Brutal Strike: forgoes Advantage on this attack");
        }

        return D20Mode.Normal;
    }

    /// <summary>Whether a normal roll plus Brutal Strike's dice is expected to deal more than this roll with Advantage.</summary>
    private bool BrutalStrikePays(Creature pc, PcState state, PcTurnContext ctx, PcAttack attack, Creature target, int dice)
    {
        var bonus = attack.AttackBonus - PowerPenalty(state.Build, attack, ctx.PowerOn) - ExhaustionPenalty(pc);
        var ac = TargetArmorClass(target, attack);
        var autoCrit = attack.Melee && (target.Has(Cond.Paralyzed) || target.Unconscious);
        var (hitA, critA) = Odds(bonus, ac, attack.CritMin, D20Mode.Advantage, attack.A.Lucky, attack.A.ElvenAccuracy, attack.ToHitPmf, attack.OddsKey, autoCrit);
        var (hitN, critN) = Odds(bonus, ac, attack.CritMin, D20Mode.Normal, attack.A.Lucky, attack.A.ElvenAccuracy, attack.ToHitPmf, attack.OddsKey, autoCrit);
        var brutal = dice * 5.5 * Factor(target, attack.Type, attack.Magical, attack.Silvered, attack.Adamantine);
        var withAdvantage = AttackValueAt(pc, attack, LineKind.Action, target, ctx.PowerOn, hitA, critA);
        var forgone = AttackValueAt(pc, attack, LineKind.Action, target, ctx.PowerOn, hitN, critN) + ((hitN - critN) * brutal) + (critN * 2 * brutal);
        return forgone > withAdvantage;
    }

    /// <summary><see cref="AttackValue"/> at given hit and crit chances (Brutal Strike compares two d20 modes the conditions would not give).</summary>
    private double AttackValueAt(Creature pc, PcAttack attack, LineKind line, Creature target, int powerOn, double hit, double crit)
    {
        var build = pc.Pc!.Build;
        var factor = Factor(target, attack.Type, attack.Magical, attack.Silvered, attack.Adamantine);
        var flat = attack.Flat[(int)line] + PowerBonus(build, attack, powerOn);
        var normal = (attack.DiceMean + flat) * factor;
        var critical = ((2 * attack.DiceMean) + flat) * factor;
        var miss = attack.A.Mastery == V.Masteries.Graze && attack.A.AbilityModifier > 0 ? attack.A.AbilityModifier * factor : 0;
        foreach (var r in attack.Riders)
        {
            var rider = build.Riders[r];
            if ((rider.AttackActionOnly && !RiderAttackAction(line, attack, build.Rulings)) || !pc.Pc.IsActive(rider.Source.Number))
            {
                continue;
            }

            var riderFactor = Factor(target, RiderType(rider, attack), attack.Magical, attack.Silvered, attack.Adamantine);
            var mean = build.RiderDiceMean[r];
            if (rider.When == V.When.OnCrit)
            {
                critical += mean * riderFactor;
            }
            else if (rider.When == V.When.OnMiss)
            {
                miss += (mean + rider.Damage.Flat) * riderFactor;
            }
            else if (!rider.IsOptional)
            {
                normal += (mean + rider.Damage.Flat) * riderFactor;
                critical += (((rider.CritDoubles ? 2 : 1) * mean) + rider.Damage.Flat) * riderFactor;
            }
        }

        return ((hit - crit) * normal) + (crit * critical) + ((1 - hit) * miss);
    }

    /// <summary>
    /// A bonus to an attack roll by <paramref name="attacker"/> against <paramref name="target"/>: Sundering Blow (2024
    /// "barbarian-improved-brutal-strike-1": "Before the start of your next turn, the next attack roll made by another
    /// creature against the target gains a +5 bonus to the roll. An attack roll can gain only one Sundering Blow bonus").
    /// The next such roll uses up every mark on the target, and gains +5 once.
    /// </summary>
    internal int MartialAttackBonus(Creature attacker, Creature target)
    {
        var holders = MarkHolders;
        var bonus = 0;
        foreach (var holder in holders)
        {
            var martial = holder.Martial!;
            if (martial.Sundered != target || holder == attacker)
            {
                continue;
            }

            if (holder.TurnsTaken == martial.SunderedOnTurn)
            {
                bonus = 5;
            }

            martial.Sundered = null;
        }

        if (bonus > 0 && _log is not null)
        {
            _log.Line($"  Sundering Blow: +5 to this attack roll against {target.Label}");
        }

        return bonus;
    }

    /// <summary>
    /// Brutal Strike's dice and marks on the hit of the roll that forwent Advantage: +1d10 (2d10 from 17) of the weapon's
    /// type, doubled on a critical hit like any damage dice; from 13 Sundering Blow, from 17 Staggering Blow too ("you can
    /// use two different Brutal Strike effects"). Forceful Blow and Hamstring Blow move creatures on a grid the simulator
    /// does not have, so they are not used.
    /// </summary>
    internal void MartialHitDamage(Creature pc, PcState state, PcTurnContext ctx, PcAttack attack, Creature target, bool crit, int[] damage)
    {
        if (pc.Martial is not { BrutalPending: true } martial)
        {
            return;
        }

        martial.BrutalPending = false;
        var t = martial.Template;
        var count = t.BrutalDice * (crit ? 2 : 1);
        var extra = 0;
        for (var i = 0; i < count; i++)
        {
            extra += D(10);
        }

        damage[attack.Type] += extra;
        if (t.BrutalEffects >= 1)
        {
            martial.Sundered = target;
            martial.SunderedOnTurn = pc.TurnsTaken;
        }

        if (t.BrutalEffects >= 2)
        {
            martial.Staggered = target;
            martial.StaggeredOnTurn = pc.TurnsTaken;
        }

        if (_log is not null)
        {
            var effects = t.BrutalEffects switch { 1 => ", Sundering Blow", 2 => ", Sundering Blow and Staggering Blow", _ => string.Empty };
            _log.Line($"    + Brutal Strike {t.BrutalDice}d10 ({extra}){effects}");
        }
    }

    /// <summary>
    /// Whether <paramref name="target"/> halves this hit from <paramref name="attacker"/> with its reaction: Uncanny Dodge
    /// (2014 "uncanny-dodge": "when an attacker that you can see hits you with an attack, you can use your reaction to halve
    /// the attack's damage against you"; 2024 "rogue-uncanny-dodge" adds "(round down)"). The rogue has no other reaction,
    /// so it spends it on the first hit after its own turn, when it can react (not incapacitated or surprised) and see the
    /// attacker (not blinded, the attacker not invisible). The whole hit is halved, on-hit damage riders included, before
    /// resistance.
    /// </summary>
    internal bool UncannyDodge(Creature target, Creature attacker)
    {
        if (target.Martial is not { Template.UncannyDodge: true } || !target.ReactionAvailable || target.Incapacitated || target.Surprised ||
            target.Has(Cond.Blinded) || attacker.Has(Cond.Invisible))
        {
            return false;
        }

        target.ReactionAvailable = false;
        if (_log is not null)
        {
            _log.Line($"    {target.Label} uses Uncanny Dodge (reaction): the hit's damage is halved");
        }

        return true;
    }

    /// <summary>
    /// After a failed save: Indomitable (2014 "indomitable-1-use": "you can reroll a saving throw that you fail. If you do
    /// so, you must use the new roll"; 1/2/3 uses at 9/13/17; 2024 "fighter-indomitable": "reroll it with a bonus equal to
    /// your Fighter level"). It is spent when the failure matters by Legendary Resistance's default rule — from
    /// <c>SaveAgainst</c> (<paramref name="condition"/> −1), a condition that matters or damage that would drop the
    /// fighter; from a save-ends repeat, a condition that takes turns away (stunned, paralyzed, petrified, unconscious,
    /// incapacitated) — and never on a save that would fail automatically again. Death saves never come here. Returns
    /// whether the new roll succeeds.
    /// </summary>
    internal bool IndomitableReroll(Creature c, string ability, int dc, bool magical, bool imposesCondition, int[]? failDamage, bool halveOnFail, int condition,
                                    string what)
    {
        if (c.Martial is not { } martial || martial.Template.IndomitableSlot < 0 || c.Pc is not { } state)
        {
            return false;
        }

        var slot = martial.Template.IndomitableSlot;
        if (!state.CanSpend(slot) || AutoFails(c, ability))
        {
            return false;
        }

        var matters = condition < 0
            ? imposesCondition || (failDamage is not null && WouldDrop(c, failDamage, magical, halveOnFail))
            : condition is Cond.Stunned or Cond.Paralyzed or Cond.Petrified or Cond.Unconscious or Cond.Incapacitated;
        if (!matters)
        {
            return false;
        }

        state.Spend(slot);
        var success = SavingThrow(c, ability, dc, magical, out var text, martial.Template.IndomitableBonus);
        if (_log is not null)
        {
            _log.Line($"    {c.Label} uses Indomitable against {what} ({state.UsesLeft[slot]} left): {text} → {(success ? "success" : "failure")}");
        }

        return success;
    }

    /// <summary>Paralyzed, Stunned, Unconscious and Petrified fail Str and Dex saves (as <see cref="SavingThrow"/> rolls them).</summary>
    private static bool AutoFails(Creature c, string ability) =>
        CombatantTemplate.AbilityIndex(ability) <= 1 && (c.Has(Cond.Paralyzed) || c.Has(Cond.Stunned) || c.Unconscious || c.Has(Cond.Petrified));

    /// <summary>
    /// Whether <paramref name="c"/>'s save has Disadvantage: Staggering Blow (2024 "barbarian-improved-brutal-strike-1":
    /// "The target has Disadvantage on the next saving throw it makes"). Every save uses the mark up, an automatic failure
    /// too (wave 0 check F3): a paralyzed creature still makes the save it fails, so the mark does not wait for a later roll.
    /// </summary>
    internal bool MartialSaveDisadvantage(Creature c)
    {
        var holders = MarkHolders;
        var disadvantage = false;
        foreach (var holder in holders)
        {
            var martial = holder.Martial!;
            if (martial.Staggered != c)
            {
                continue;
            }

            disadvantage |= holder.TurnsTaken == martial.StaggeredOnTurn;
            martial.Staggered = null;
        }

        if (disadvantage && _log is not null)
        {
            _log.Line($"    Staggering Blow: {c.Label} has Disadvantage on this save");
        }

        return disadvantage;
    }

    /// <summary>
    /// The resistance code (<see cref="Qualifier"/>) of <paramref name="target"/> against damage type <paramref name="type"/>,
    /// for the damage and the policies' estimates alike: the template's table, or Rage's resistance while the Rage setup is
    /// up (C06). A resumed fight with Rage among its active setups resists at once, since this reads <c>Active</c>.
    /// </summary>
    internal static int ResistOf(Creature target, int type)
    {
        if (target.Martial is { Template: { RageResist: { } rage } template } && rage[type] != Qualifier.None && target.Pc!.Active[template.RageNumber])
        {
            return rage[type];
        }

        return target.T.Resist[type];
    }

    /// <summary>
    /// The creature became incapacitated or dropped to 0 HP: Rage ends (2014 "rage": "It ends early if you are knocked
    /// Unconscious"; 2024 "barbarian-rage": "if you … have the Incapacitated condition"; from 15, "barbarian-persistent-rage":
    /// only "if you have the Unconscious condition"). <c>PaySetups</c> enters it again on the barbarian's next acting turn.
    /// </summary>
    internal void MartialIncapacitated(Creature c)
    {
        if (c.Martial is not { Template.RageNumber: >= 0 } martial || c.Pc is not { } state || !state.Active[martial.Template.RageNumber])
        {
            return;
        }

        var unconscious = c.Unconscious;
        if (!unconscious && !(martial.Template.RageEndsOnIncapacitated && c.Incapacitated))
        {
            return;
        }

        state.Active[martial.Template.RageNumber] = false;
        if (_log is not null)
        {
            _log.Line($"    {c.Label}'s Rage ends ({(unconscious ? "unconscious" : "incapacitated")})");
        }
    }
}
