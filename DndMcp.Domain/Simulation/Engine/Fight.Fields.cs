using DndMcp.Domain.Features;
using DndMcp.Domain.Simulation.Archetypes;
using V = DndMcp.Domain.Features.DslValues;

namespace DndMcp.Domain.Simulation;

/// <summary>
/// Anti-magic fields (lane ANTI, Stage 2 item 2.11, S2-D5): the fight's field state, the objects (A1.5), the casters'
/// fallback weapons (A1.6), and the field engine (A2): coverage, the spell gate, ongoing tests and magic items.
///
/// <para>
/// <b>Coverage</b> (A2.1) is recomputed whenever it is asked, from flags, with no die: a <c>covers</c> field covers its
/// side (or everyone); a field anchored on X (its carrier, or its object) covers X, every creature of X's side in X's line
/// that is not dead (one at 0 HP lies where it fell, inside), and, while X is in melee contact (in the front line, or its
/// side has no standing front-liner), every such creature of the other side's front line. A creature's field state (A2.2) is full when a full field covers it or two
/// converging check fields do; else a check at the highest covering DC; else none.
/// </para>
/// <para>
/// <b>The gate</b> (A2.4, <see cref="GateSpell"/>) runs at every cast site after the cast is paid and recorded, before it
/// resolves: a fully covered caster's spell fails (its options are worth 0, so the policy never picks one), fully covered
/// targets drop out, and otherwise one d20 check with the caster's spellcasting ability at the highest DC among the fields
/// covering the caster or a remaining target. A failure leaves the slot (or the monster's use) and the action spent.
/// <b>Ongoing spells</b> (A2.5) are tested once per (instance, field), the first time the instance would affect a creature
/// that field covers; a cast check made under that field counts as its test.
/// </para>
///
/// <para>
/// <b>Neutrality.</b> Every hook returns at its first line when the setup has no fields (<see cref="FightSetup.Fields"/>
/// null): no die, no allocation, no changed branch. Objects exist only with fields, so a hook keyed on
/// <see cref="CombatantTemplate.IsObject"/> is as neutral.
/// </para>
/// </summary>
internal sealed partial class Fight
{
    /// <summary>The fight's anti-magic state, or null without fields (set once by the constructor).</summary>
    private readonly FieldRun? _fields;

    /// <summary>The fight's anti-magic state after a fight (objects, counts), for the run's tally and tests; null without fields.</summary>
    internal FieldRun? Antimagic => _fields;

    /// <summary>
    /// A spell is resolving: damage dealt now is spell damage, which an object immune to "spells" ignores
    /// (<see cref="CombatantTemplate.ImmuneToSpellDamage"/>). No spell ever reaches an object (spells never target one, and
    /// areas and target lists hold only the fight's creatures), so A2's gate leaves it alone; A3 sets it around a spell
    /// rider's damage on a weapon hit, the one way spell damage can reach an object (its stone rule).
    /// </summary>
    internal bool ResolvingSpell { get; set; }

    /// <summary>
    /// Test seam (A1): a field factor <see cref="SpellFactor"/> returns in place of the one coverage gives. Never set outside
    /// tests.
    /// </summary>
    internal Func<Creature, Creature, double>? SpellFactorOverride { get; set; }

    /// <summary>
    /// While set, the policy values every option as if no field were there (factor 1, nothing refused): the one extra
    /// valuation pass the "spells kept from being cast" tally makes (A1.7). Draws no die.
    /// </summary>
    private bool _unscaled;

    /// <summary>A reusable one-creature target list for the gate (no allocation per cast).</summary>
    private readonly List<Creature> _gateTargets = [];

    /// <summary>
    /// The constructor's hook: the fight's field state, and each creature's own (<see cref="FieldState"/>), read once from its
    /// template. Called only with fields.
    /// </summary>
    private FieldRun NewFieldRun(FieldPlan plan)
    {
        foreach (var c in _c)
        {
            c.FieldState = NewFieldState(c.T);
        }

        foreach (var traits in plan.Creatures)
        {
            _c[traits.Id].FieldState!.SetTraits(traits); // A3: ignores_fields, hits_end_concentration, absorbs_spells
        }

        return new FieldRun(plan);
    }

    /// <summary>Resets the field state for a new fight: objects at full HP, carried objects carried, counts cleared. Draws no die.</summary>
    private void ResetFields()
    {
        if (_fields is null)
        {
            return;
        }

        _fields.Reset();
        ResolvingSpell = false;
        _unscaled = false;
    }

    /// <summary>
    /// After every creature's start (A2.3): a carried field whose carrier starts down or incapacitated (a resumed fight)
    /// drops or ends now, and a carrier of a concentration field that holds no concentration starts concentrating on it, so
    /// its concentration saves, a new concentration and every other way concentration ends end the field too. Draws no die.
    /// </summary>
    private void FieldsAfterStart()
    {
        if (_fields is not { } fields)
        {
            return;
        }

        var plan = fields.Plan;
        for (var f = 0; f < plan.Fields.Length; f++)
        {
            var field = plan.Fields[f];
            if (field.Anchor != FieldAnchor.Carried)
            {
                continue;
            }

            var carrier = _c[field.Carrier];
            if (!carrier.Up || carrier.Incapacitated)
            {
                CarrierFalls(carrier);
            }
            else if (field.Concentration && !fields.Ended[f] && carrier.ConcentrationToken == 0)
            {
                StartConcentration(carrier, field.Name, 0, deactivates: false);
            }
        }
    }

    /// <summary>
    /// FP1: the creature carries a field that is still up and holds its concentration (<c>"concentration": true</c>). Draws no die.
    /// <see cref="Available"/> reads it, so a monster does not end its own field to cast a concentration spell.
    /// </summary>
    private bool HoldsConcentrationField(Creature m)
    {
        if (_fields is not { } fields)
        {
            return false;
        }

        for (var f = 0; f < fields.Plan.Fields.Length; f++)
        {
            var field = fields.Plan.Fields[f];
            if (field.Concentration && field.Anchor == FieldAnchor.Carried && field.Carrier == m.Id && !fields.Ended[f])
            {
                return true;
            }
        }

        return false;
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Coverage (A2.1, A2.2).
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>A creature's field state: full, else a check at <see cref="Dc"/> (the highest covering DC), else none; <see cref="Mask"/> the covering check fields.</summary>
    internal readonly record struct FieldStatus(bool Full, int Dc, ulong Mask)
    {
        public bool Any => Full || Dc > 0;
    }

    /// <summary>
    /// What the fields do to spells aimed at <paramref name="c"/> (and to <paramref name="c"/>'s own magic, through
    /// <see cref="OwnState"/>). Fields only; draws no die.
    /// </summary>
    internal FieldStatus StateOf(Creature c)
    {
        var fields = _fields!;
        var plan = fields.Plan;
        var full = false;
        var dc = 0;
        var converging = 0;
        var mask = 0UL;
        for (var f = 0; f < plan.Fields.Length; f++)
        {
            if (fields.Ended[f] || !Covers(f, c))
            {
                continue;
            }

            var field = plan.Fields[f];
            if (field.Kind == FieldKind.Full)
            {
                full = true;
                continue;
            }

            dc = Math.Max(dc, field.Dc);
            mask |= 1UL << f;
            if (field.Converge)
            {
                converging++;
            }
        }

        return full || converging >= 2 ? new FieldStatus(true, 0, 0) : new FieldStatus(false, dc, mask);
    }

    /// <summary>
    /// What the fields do to <paramref name="c"/>'s own spells, items and effects: its <see cref="StateOf"/>. Stage 2 seam
    /// (ANTI A3.1): a creature with <c>ignores_fields</c> has none here, while spells aimed at it still read
    /// <see cref="StateOf"/>.
    /// </summary>
    private FieldStatus OwnState(Creature c) => IgnoresFields(c) ? default : StateOf(c);

    /// <summary>
    /// A3.1 <c>ignores_fields</c>: the creature's own spells, items and effects ignore every field (its attacks stay magical,
    /// its spells need no check). False without fields (no creature has a field state then).
    /// </summary>
    private static bool IgnoresFields(Creature c) => c.FieldState is { IgnoresFields: true };

    /// <summary>Whether field <paramref name="f"/> (not ended) covers <paramref name="c"/> now (A2.1).</summary>
    private bool Covers(int f, Creature c)
    {
        var field = _fields!.Plan.Fields[f];
        if (field.Anchor == FieldAnchor.Covers)
        {
            return field.CoversSide < 0 || c.Side == field.CoversSide;
        }

        var x = AnchorOf(f);
        if (c == x)
        {
            return true;
        }

        if (c.Dead)
        {
            return false; // a creature at 0 HP still lies where it fell, inside the field (orchestrator's ruling on AT1); the dead are outside
        }

        // Its own line; and, while X is in melee contact (enemy melee can reach it, Reachable), the other side's front line.
        return c.Side == x.Side ? c.Front == x.Front : c.Front && (x.Front || !StandingFrontLine(x.Side));
    }

    /// <summary>What field <paramref name="f"/> is anchored on now: its carrier while it carries it, else its object.</summary>
    private Creature AnchorOf(int f)
    {
        var fields = _fields!;
        var field = fields.Plan.Fields[f];
        return field.Anchor == FieldAnchor.Carried && (field.Object < 0 || fields.Carried[field.Object]) ? _c[field.Carrier] : fields.Objects[field.Object];
    }

    /// <summary>P(d20 + the caster's check modifier ≥ <paramref name="dc"/>); 1 with no DC.</summary>
    private static double PassChance(Creature caster, int dc) =>
        dc <= 0 ? 1 : Math.Clamp((21.0 + caster.FieldState!.CheckModifier - dc) / 20.0, 0, 1);

    /// <summary>
    /// The field's factor on the value of a spell option of <paramref name="caster"/> aimed at <paramref name="target"/>
    /// (A2.4 "Valuation"): 0 when the gate would refuse it (the caster or the target fully covered), P(pass) at the higher
    /// of their check DCs, else 1. 1 without fields. Draws no die.
    /// </summary>
    internal double SpellFactor(Creature caster, Creature target)
    {
        if (_fields is null)
        {
            return 1;
        }

        if (SpellFactorOverride is { } seam)
        {
            return seam(caster, target);
        }

        if (_unscaled || IgnoresFields(caster))
        {
            return 1;
        }

        var own = OwnState(caster);
        var at = StateOf(target);
        return own.Full || at.Full ? 0 : PassChance(caster, Math.Max(own.Dc, at.Dc));
    }

    /// <summary>The field's factor on a spell with no target (a setup, Bless, Shield, Spiritual Weapon's cast): 0 for a fully covered caster, else its P(pass). Fields only.</summary>
    private double CasterFactor(Creature caster)
    {
        if (SpellFactorOverride is { } seam)
        {
            return seam(caster, caster);
        }

        if (_unscaled)
        {
            return 1;
        }

        var own = OwnState(caster);
        return own.Full ? 0 : PassChance(caster, own.Dc);
    }

    /// <summary>Whether <paramref name="caster"/> may cast a spell at all now: not while fully covered (A2.4 "Full"). True without fields.</summary>
    private bool SpellUsable(Creature caster) => _fields is null || _unscaled || !OwnState(caster).Full;

    /// <summary>Whether a spell or magical effect of <paramref name="source"/> can reach <paramref name="target"/>: not inside a full field. True without fields.</summary>
    private bool MagicReaches(Creature source, Creature target) => _fields is null || _unscaled || IgnoresFields(source) || !StateOf(target).Full;

    /// <summary>
    /// Leaves out of the targeting candidates the creatures a spell of <paramref name="caster"/> cannot affect (inside a
    /// full field), so a single-target spell at a covered creature is never chosen (A2.4 "Full"). Called only for spells and
    /// magical effects, after the candidates are filled; returns at once without fields. One pick follows either way, so
    /// it changes no number of draws.
    /// </summary>
    /// <param name="keepOne">Leave the candidates as they were when every one is fully covered (a turn's target, which a weapon may still use).</param>
    private void DropFullyCovered(Creature caster, bool keepOne)
    {
        if (_fields is null || _unscaled || IgnoresFields(caster))
        {
            return;
        }

        var kept = 0;
        foreach (var c in _candidates)
        {
            if (!StateOf(c).Full)
            {
                kept++;
            }
        }

        if (kept == _candidates.Count || (keepOne && kept == 0))
        {
            return;
        }

        for (var i = _candidates.Count - 1; i >= 0; i--)
        {
            if (StateOf(_candidates[i]).Full)
            {
                _candidates.RemoveAt(i);
            }
        }
    }

    /// <summary>
    /// The turn's target for a caster in a field (PcTurn): a creature its spells can reach, when it may cast. A caster that
    /// is fully covered, and every non-caster, keeps the usual pick. False without fields.
    /// </summary>
    private bool AimsSpells(Creature pc) => _fields is not null && pc.FieldState!.Caster && SpellUsable(pc);

    // ------------------------------------------------------------------------------------------------------------------
    // The gate (A2.4).
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The spell gate: every cast site calls it after it has chosen its targets and paid and recorded the cast, before it
    /// resolves. Fully covered targets drop out of <paramref name="targets"/> (the site's own list, trimmed in place); an
    /// empty list after trimming fails. A fully covered caster fails (its options are worth 0, so this happens only if a
    /// site is forced). Otherwise one d20 check with the caster's spellcasting ability at the highest DC among the fields
    /// covering the caster or a remaining target: an area spell partly inside a check field gets one check for the whole
    /// spell, and a failure fails all of it. On <see cref="SpellGate.Fails"/> the site skips resolution; what it paid and
    /// recorded stands. A passed check counts as the ongoing test of every field it was made under
    /// (<see cref="BindCastTest"/>). Order: the field gate (here, with a field), then Counterspell (A4, when the caster's
    /// opponents can counter: <see cref="Countered"/>), then each target's <c>absorbs_spells</c> (A3, with a field). With
    /// no field and no counterspeller against the caster it returns at its first line: no die, no allocation.
    /// </summary>
    /// <param name="targets">The creatures it would affect; empty for a spell with none to trim (a setup, Shield).</param>
    internal SpellGate GateSpell(Creature caster, List<Creature> targets, in SpellCastInfo cast)
    {
        if (_fields is null && !OpponentsCounter(caster) && !SpellShieldedOpponents(caster)) // the guards: no field, no counterspeller against the caster, no spell-shielded opponent (Stage 3 hook, FEAT-E)
        {
            return SpellGate.Resolves;
        }

        if (_fields is { } fields && FieldGateFails(caster, targets, cast, fields)) // A2: needs a field
        {
            return SpellGate.Fails;
        }

        if (Countered(caster, cast)) // A4: Counterspell, behind its own guard (the caster's opponents can counter)
        {
            return SpellGate.Fails;
        }

        if (_fields is not null && cast.SpellProper && AbsorbTrim(caster, targets, cast.Level) && targets.Count == 0) // A3.3: absorbs_spells, needs a field
        {
            _log?.Line("    the spell fails: its only target absorbed it");
            return SpellGate.Fails;
        }

        // Stage 3 hook (FEAT-E): spell immunity and Greater Magic Resistance drop their creatures from the cast; it fails only when it dropped a target and none is left.
        if (SpellShieldedOpponents(caster) && ShieldTrim(caster, targets, cast) && targets.Count == 0)
        {
            return SpellGate.Fails;
        }

        return SpellGate.Resolves;
    }

    /// <summary>
    /// The field part of <see cref="GateSpell"/>: a fully covered caster fails, fully covered targets drop out (an emptied
    /// list fails), then one check at the highest DC among the caster's and the remaining targets' fields. True when the
    /// spell fails here.
    /// </summary>
    private bool FieldGateFails(Creature caster, List<Creature> targets, in SpellCastInfo cast, FieldRun fields)
    {
        var state = caster.FieldState!;
        state.CastPassed = 0;
        var own = OwnState(caster);
        if (own.Full)
        {
            _log?.Line($"    a full field covers {caster.Label}: the spell has no effect");
            return true;
        }

        var dc = own.Dc;
        var mask = own.Mask;
        var given = targets.Count;
        if (!IgnoresFields(caster))
        {
            for (var i = targets.Count - 1; i >= 0; i--)
            {
                var at = StateOf(targets[i]);
                if (at.Full)
                {
                    _log?.Line($"    {targets[i].Label} is inside a full field: unaffected");
                    targets.RemoveAt(i);
                    continue;
                }

                dc = Math.Max(dc, at.Dc);
                mask |= at.Mask;
            }
        }

        if (given > 0 && targets.Count == 0)
        {
            return true;
        }

        if (dc > 0)
        {
            var face = D(20);
            var total = face + state.CheckModifier;
            var passed = total >= dc;
            _log?.Line($"    cast check{(cast.Level > 0 ? $" (level {cast.Level})" : " (cantrip)")}: d20 {face}{Signed(state.CheckModifier)} = {total} vs DC {dc} → " +
                       (passed ? "passes" : "fails: no effect, the spell is spent"));
            if (!passed)
            {
                fields.FailedChecks++;
                return true;
            }

            state.CastPassed = mask;
        }

        return false;
    }

    /// <summary>The gate on a spell with one target (a spell attack, a smite, a dart): <see cref="GateSpell"/> on a reused one-creature list.</summary>
    private SpellGate GateOne(Creature caster, Creature target, in SpellCastInfo cast)
    {
        _gateTargets.Clear();
        _gateTargets.Add(target);
        return GateSpell(caster, _gateTargets, cast);
    }

    /// <summary>The gate on a spell with no target to trim (a setup, Bless's cast is trimmed by its site, Shield, Spiritual Weapon's cast).</summary>
    private SpellGate GateSelf(Creature caster, in SpellCastInfo cast)
    {
        _gateTargets.Clear();
        return GateSpell(caster, _gateTargets, cast);
    }

    /// <summary>
    /// An ongoing instance has just started (a setup, Bless, a held concentration's first cast, Spiritual Weapon's first
    /// cast): the cast check it passed counts as its test for every field the check was made under (A2.5), and the spell is
    /// counted as cast for the result line. Returns at once without fields.
    /// </summary>
    internal void BindCastTest(Creature caster, long key, string name)
    {
        if (_fields is not { } fields)
        {
            return;
        }

        fields.Ongoing(name);
        var state = caster.FieldState!;
        for (var f = 0; state.CastPassed != 0 && f < fields.Plan.Fields.Length; f++)
        {
            if ((state.CastPassed & (1UL << f)) != 0)
            {
                state.Record(key, f, passed: true);
            }
        }

        state.CastPassed = 0;
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Ongoing spells (A2.5).
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Whether ongoing instance <paramref name="key"/> of <paramref name="caster"/>'s spell <paramref name="name"/> affects
    /// <paramref name="target"/> now. A full field covering the target suppresses it with no test, and so does one
    /// covering the caster when the effect comes from the caster each time (<paramref name="fromCaster"/>: Spirit Guardians'
    /// aura, the held Call Lightning bolt, a Magic action in 2024). Each check field covering the target is tested once for
    /// the instance, with the caster's check at that field's DC, the first time it would affect a creature that field
    /// covers: a pass lets it work there for the rest of the instance, a failure stops it there until the instance ends. No
    /// slot is lost, and the spell does not end. A stopped instance is counted for the result line. True without fields.
    /// </summary>
    /// <param name="level">The instance's spell level when it is a spell an <c>absorbs_spells</c> creature can absorb (A3.3), else −1.</param>
    internal bool OngoingWorks(Creature caster, long key, Creature target, string name, bool fromCaster, int level = -1)
    {
        if (_fields is not { } fields)
        {
            return true;
        }

        if (level >= 0 && OngoingAbsorbed(caster, key, target, level)) // A3.3: absorbed, so it never affects that creature
        {
            return false;
        }

        if (IgnoresFields(caster))
        {
            return true;
        }

        var at = StateOf(target);
        var works = !at.Full && !(fromCaster && OwnState(caster).Full);
        var state = caster.FieldState!;
        for (var f = 0; works && at.Mask != 0 && f < fields.Plan.Fields.Length; f++)
        {
            if ((at.Mask & (1UL << f)) == 0)
            {
                continue;
            }

            if (state.Tested(key, f) is not { } passed)
            {
                var dc = fields.Plan.Fields[f].Dc;
                var face = D(20);
                passed = face + state.CheckModifier >= dc;
                state.Record(key, f, passed);
                _log?.Line($"    {name} meets a DC {dc} field: d20 {face}{Signed(state.CheckModifier)} = {face + state.CheckModifier} → {(passed ? "it works there" : "suppressed there")}");
            }

            works = passed;
        }

        if (!works)
        {
            fields.OngoingSuppressed[fields.Ongoing(name)] = true;
        }

        return works;
    }

    /// <summary>
    /// <see cref="OngoingWorks"/> as a value factor, drawing nothing: 0 where it is suppressed (a full field, or a failed
    /// test), else the product of P(pass) over the check fields covering the target it has not been tested against.
    /// </summary>
    private double OngoingFactor(Creature caster, long key, Creature target, bool fromCaster, int level = -1)
    {
        if (_fields is not { } fields)
        {
            return 1;
        }

        if (level >= 0 && (AbsorbFactor(caster, target, level) == 0 || target.FieldState?.HasAbsorbed(caster.Id, key) == true)) // A3.3
        {
            return 0;
        }

        if (_unscaled || IgnoresFields(caster))
        {
            return 1;
        }

        var at = StateOf(target);
        if (at.Full || (fromCaster && OwnState(caster).Full))
        {
            return 0;
        }

        var factor = 1.0;
        for (var f = 0; at.Mask != 0 && f < fields.Plan.Fields.Length; f++)
        {
            if ((at.Mask & (1UL << f)) != 0)
            {
                factor *= caster.FieldState!.Tested(key, f) is { } passed ? (passed ? 1 : 0) : PassChance(caster, fields.Plan.Fields[f].Dc);
            }
        }

        return factor;
    }

    /// <summary>The instance key of a PC's ongoing spell: its concentration token when the spell holds it, else its plan spell (<see cref="FieldState.InstanceOf"/>).</summary>
    private static long OngoingKey(Creature pc, int number, int mark) =>
        pc.ConcentrationToken != 0 && pc.ConcentrationModifier == number ? pc.ConcentrationToken : FieldState.InstanceOf(mark);

    // ------------------------------------------------------------------------------------------------------------------
    // Anchors (A2.3).
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// <paramref name="c"/> dropped to 0 HP, died or became incapacitated: a field it carries with an object drops the object
    /// into its line, attackable from then on, and the field stays, anchored on the object; one without an object ends.
    /// Returns at once without fields. Draws no die.
    /// </summary>
    private void CarrierFalls(Creature c)
    {
        if (_fields is not { } fields)
        {
            return;
        }

        var plan = fields.Plan;
        for (var f = 0; f < plan.Fields.Length; f++)
        {
            var field = plan.Fields[f];
            if (field.Anchor != FieldAnchor.Carried || field.Carrier != c.Id || fields.CarrierDropped[f] || fields.Ended[f])
            {
                continue;
            }

            fields.CarrierDropped[f] = true;
            if (field.Object >= 0)
            {
                var obj = fields.Objects[field.Object];
                fields.Carried[field.Object] = false;
                obj.Front = c.Front;
                _log?.Line($"    {c.Label} drops {obj.Label}: it lies in the {(obj.Front ? "front" : "back")} line, and its field stays");
            }
            else
            {
                fields.Ended[f] = true;
                _log?.Line($"    {field.Name} ends with its carrier");
            }
        }
    }

    /// <summary>
    /// <paramref name="c"/>'s concentration ends (any way: a failed save, a new concentration, incapacitation): a field it
    /// carries with <c>concentration</c> ends. Returns at once without fields.
    /// </summary>
    private void FieldConcentrationEnds(Creature c)
    {
        if (_fields is not { } fields)
        {
            return;
        }

        var plan = fields.Plan;
        for (var f = 0; f < plan.Fields.Length; f++)
        {
            var field = plan.Fields[f];
            if (field.Concentration && field.Carrier == c.Id && !fields.Ended[f])
            {
                fields.Ended[f] = true;
                _log?.Line($"    {field.Name} ends with {c.Label}'s concentration");
            }
        }
    }

    // ------------------------------------------------------------------------------------------------------------------
    // The turn: notes, Antimagic Susceptibility (A2.7), "kept from casting".
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// At the start of a creature's action (TakeTurn): counts a covered spellcaster and a 2014 druid in beast form inside a
    /// full field for the notes, and returns true when a 2014 creature with Antimagic Susceptibility is fully covered, so it
    /// takes no action (A2.7). False without fields. Draws no die.
    /// </summary>
    private bool FieldIncapacitates(Creature c)
    {
        if (_fields is not { } fields)
        {
            return false;
        }

        var state = c.FieldState!;
        var own = OwnState(c);
        if (state.Caster && own.Any)
        {
            fields.CasterCovered = true;
        }

        if (own.Full && c.Form is { InForm: true } && c.T.Edition == V.Editions.E2014)
        {
            state.FormInFullField = true;
        }

        if (state.Susceptible && own.Full)
        {
            state.IncapacitatedByField = true;
            return true;
        }

        return false;
    }

    /// <summary>A 2014 creature with Antimagic Susceptibility is fully covered: it cannot react either (A2.7). False without fields.</summary>
    private bool FieldIncapacitated(Creature c) => _fields is not null && c.FieldState!.Susceptible && OwnState(c).Full;

    /// <summary>
    /// The "spells kept from being cast by the full field" tally (A1.7), once a turn for a fully covered PC caster (not in a
    /// Wild Shape form): its best Action option (when its Action is free) or its best Bonus Action option, valued once
    /// more as if no field were there (factor 1), is a spell worth more than its best non-spell option there (for the
    /// Action, the fallback weapon or a non-spell Attack action). The option it chose was not a spell: a fully covered
    /// caster is offered none. One valuation pass, no die. Fields only.
    /// </summary>
    private void CountKeptFromCasting(Creature pc, PcState state, PcTurnContext ctx, bool action)
    {
        if (_fields is not { } fields || pc.FieldState is not { Caster: true } fs || fs.KeptTurn == _turnId || ctx.Target is not { } target ||
            !OwnState(pc).Full || pc.Form is { InForm: true } || FormBlocksCasting(pc))
        {
            return;
        }

        var build = state.Build;
        var spellQueue = state.ActionQueue.Any(a => build.Attacks[a].A.IsSpell);
        var weapon = Math.Max(build.FallbackQueue.Length > 0 ? QueueValue(pc, ctx, build.FallbackQueue, LineKind.Action, target, ctx.PowerOn) : 0,
                              !spellQueue && state.ActionQueue.Length > 0 ? QueueValue(pc, ctx, state.ActionQueue, LineKind.Action, target, ctx.PowerOn) : 0);
        var bonusWeapon = 0.0;
        foreach (var a in state.BonusQueue)
        {
            if (!build.Attacks[a].A.IsSpell)
            {
                bonusWeapon += AttackValue(pc, ctx, build.Attacks[a], LineKind.BonusAction, target, ctx.PowerOn);
            }
        }

        var spell = 0.0;
        var bonusSpell = 0.0;
        _unscaled = true;
        try
        {
            if (action)
            {
                spell = pc.SlotState is not null ? BestPlanActionValue(pc, state, ctx, allowSlot: true) : 0;
                if (spellQueue)
                {
                    spell = Math.Max(spell, QueueValue(pc, ctx, state.ActionQueue, LineKind.Action, target, ctx.PowerOn));
                }

                foreach (var s in build.ActionSaves)
                {
                    if (build.SaveEffects[s].Magical && CanCast(pc, state, s))
                    {
                        spell = Math.Max(spell, SaveEffectValue(pc, build, s, SaveCastLevel(pc, build, s)));
                    }
                }
            }

            if (ctx.BonusAction)
            {
                foreach (var a in state.BonusQueue)
                {
                    if (build.Attacks[a].A.IsSpell && BonusAttackReady(pc, a))
                    {
                        bonusSpell += AttackValue(pc, ctx, build.Attacks[a], LineKind.BonusAction, target, ctx.PowerOn);
                    }
                }

                foreach (var s in build.BonusSaves)
                {
                    if (build.SaveEffects[s].Magical && CanCast(pc, state, s))
                    {
                        bonusSpell = Math.Max(bonusSpell, SaveEffectValue(pc, build, s, SaveCastLevel(pc, build, s)));
                    }
                }
            }
        }
        finally
        {
            _unscaled = false;
        }

        if ((action && spell > weapon) || (ctx.BonusAction && bonusSpell > bonusWeapon))
        {
            fs.KeptTurn = _turnId;
            fields.KeptFromCasting++;
        }
    }

    /// <summary>
    /// The same tally at a fully covered monster caster's turn: its best Action, or else its best Bonus Action, valued as if
    /// no field were there is a spell (or a routine or use that casts one). One valuation pass, no die. Fields only.
    /// </summary>
    private void CountMonsterKept(Creature m)
    {
        if (_fields is not { } fields || m.FieldState is not { Caster: true } fs || fs.KeptTurn == _turnId || !OwnState(m).Full)
        {
            return;
        }

        (MultiattackPlan? Routine, MonsterAction? Action, double Value) best;
        _unscaled = true;
        try
        {
            best = BestAction(m);
        }
        finally
        {
            _unscaled = false;
        }

        var kept = best.Value > 0 && (best.Routine is { } r ? r.Steps.Any(s => CastsSpell(s.Action)) || r.Options.Any(CastsSpell) : best.Action is { } a && CastsSpell(a));
        if (!kept && m.T.BonusActions.Length > 0)
        {
            // The Bonus Action, as MonsterTurn chooses it: the best by value among the usable non-heal ones.
            MonsterAction? bonus = null;
            var bonusValue = 0.0;
            _unscaled = true;
            try
            {
                foreach (var action in m.T.BonusActions)
                {
                    if (!action.IsHeal && Available(m, action) && ActionValue(m, action) is var v && v > bonusValue)
                    {
                        (bonus, bonusValue) = (action, v);
                    }
                }
            }
            finally
            {
                _unscaled = false;
            }

            kept = bonus is not null && CastsSpell(bonus);
        }

        if (kept)
        {
            fs.KeptTurn = _turnId;
            fields.KeptFromCasting++;
        }
    }

    private static bool CastsSpell(MonsterAction action) => action.IsSpell || (action.IsUseActions && action.Uses.Any(u => CastsSpell(u.Action)));

    // ------------------------------------------------------------------------------------------------------------------
    // Monsters (A2.4 "Monsters").
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The field's part of <c>Available</c>: a fully covered monster casts no spell and uses none of its own magical actions
    /// that are not attacks (save, auto-hit, area, condition and heal actions); a spell or magical save or auto-hit action
    /// is unavailable when every enemy is inside a full field. Magical attacks stay available (they lose only their magic,
    /// A2.6), and in a check field non-spell magical actions work. True without fields. Draws no die.
    /// </summary>
    private bool FieldAllows(Creature m, MonsterAction action)
    {
        if (_fields is null || _unscaled || action.IsUseActions || (!action.IsSpell && !action.Magical))
        {
            return true;
        }

        if ((action.IsSpell || !action.IsAttack) && OwnState(m).Full)
        {
            return false;
        }

        if (action.IsHeal || (!action.IsSpell && action.IsAttack))
        {
            return true;
        }

        foreach (var c in _c)
        {
            if (c.Side != m.Side && c.Up && MagicReaches(m, c))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The field factor on a monster action's value at one creature: a spell's <see cref="SpellFactor"/>; a magical non-spell save or auto-hit action's 0 at a fully covered creature; else 1.</summary>
    private double MonsterFactor(Creature m, MonsterAction action, Creature target)
    {
        // Stage 3 hook (FEAT-E): a spell the target is immune to, or a spell attack against Greater Magic Resistance, is worth 0.
        var shield = action.IsSpell && SpellShieldedOpponents(m) ? SpellShieldFactor(target, action.Source.SpellLevel ?? 1, action.IsAttack, action.IsAutoHit) : 1;
        if (_fields is null)
        {
            return shield;
        }

        if (action.IsSpell)
        {
            return shield * SpellFactor(m, target) * AbsorbFactor(m, target, action.Source.SpellLevel ?? 1); // A3.3: worth 0 at a creature that absorbs it
        }

        return action.Magical && !action.IsAttack && !MagicReaches(m, target) ? 0 : 1;
    }

    /// <summary>
    /// The gate at a monster's action after <c>Consume</c> paid it, before it resolves: a spell through <see cref="GateSpell"/>
    /// (with its <c>SpellLevel</c> and value); a magical non-spell effect only drops the creatures inside a full field, with
    /// no check (a check field gates spells only). True when it is stopped (nothing resolves), by a field or by an opposing
    /// archetype's Counterspell (A4). False without a field when no opponent can counter.
    /// </summary>
    private bool MonsterBlocked(Creature m, MonsterAction action, List<Creature> targets)
    {
        if (!GateNeeded(m) || (!action.IsSpell && !action.Magical)) // A4 widens it: a counterspeller against it needs the gate too
        {
            return false;
        }

        if (action.IsSpell)
        {
            var info = new SpellCastInfo(action.Source.SpellLevel ?? 1, action.IsHeal ? SpellCastKind.Heal : SpellCastKind.Damage, ActionValue(m, action), false, true, -1, action, AttackRoll: action.IsAttack); // Stage 3: a monster spell attack
            var blocked = GateSpell(m, targets, info) == SpellGate.Fails;
            if (blocked)
            {
                _log?.Line($"  {action.Name}: no effect");
            }

            return blocked;
        }

        if (_fields is null || IgnoresFields(m)) // a magical non-spell effect meets fields only
        {
            return false;
        }

        for (var i = targets.Count - 1; i >= 0; i--)
        {
            if (StateOf(targets[i]).Full)
            {
                _log?.Line($"    {targets[i].Label} is inside a full field: unaffected");
                targets.RemoveAt(i);
            }
        }

        return targets.Count == 0;
    }

    /// <summary><see cref="MonsterBlocked"/> on one target (a spell attack's first roll, a dart).</summary>
    private bool MonsterBlockedAt(Creature m, MonsterAction action, Creature target)
    {
        if (!GateNeeded(m) || (!action.IsSpell && !action.Magical))
        {
            return false;
        }

        _gateTargets.Clear();
        _gateTargets.Add(target);
        return MonsterBlocked(m, action, _gateTargets);
    }

    /// <summary>A monster's spell parry (Shield) in a check field: the gate after the parry is paid; true when it fails (the attack still hits). False without fields.</summary>
    private bool ParryFails(Creature m, MonsterAction parry)
    {
        if (_fields is null || !parry.IsSpell)
        {
            return false;
        }

        var failed = GateSelf(m, new SpellCastInfo(parry.Source.SpellLevel ?? 1, SpellCastKind.Reaction, 0, false, true, -1, parry)) == SpellGate.Fails;
        if (failed)
        {
            _log?.Line($"    {m.Label}'s {parry.Name}: no effect");
        }

        return failed;
    }

    // ------------------------------------------------------------------------------------------------------------------
    // PC cast sites (A2.4).
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>The cast info of an archetype's plan spell at a level.</summary>
    private static SpellCastInfo PlanCast(Creature pc, int mark, int level, SpellCastKind kind, double value, bool expended) =>
        new(level, kind, value, expended, true, mark, null);

    /// <summary>Whether this cast of plan spell <paramref name="mark"/> expended a spell slot (not a free use, not an arcanum that expends none).</summary>
    private static bool Expended(Creature pc, int mark, bool free)
    {
        var slots = pc.SlotState!;
        return !free && (slots.Plan.SpellPool[mark] < 0 || slots.Plan.SpellPoolExpends[mark]);
    }

    /// <summary>
    /// The gate on a funded setup's cast (Spirit Guardians, Hex, Hunter's Mark) after it is paid: true when it fails (the
    /// setup does not start; the slot and the action stay spent). False without a field when no opponent can counter. Its
    /// value is passed as 0, so Counterspell never stops a setup (AT6).
    /// </summary>
    private bool SetupFails(Creature pc, ResolvedSetupCost setup, int mark, int level, bool free)
    {
        if (!GateNeeded(pc))
        {
            return false;
        }

        var failed = GateSelf(pc, PlanCast(pc, mark, level, SpellCastKind.Setup, 0, Expended(pc, mark, free))) == SpellGate.Fails;
        if (failed)
        {
            _log?.Line($"    {setup.Source.Label}: no effect");
        }

        return failed;
    }

    /// <summary>A funded setup has started: its cast check counts as its ongoing test (Spirit Guardians' aura, Hex's dice).</summary>
    private void BindSetupTest(Creature pc, ResolvedSetupCost setup, int mark)
    {
        if (_fields is null || mark < 0)
        {
            return;
        }

        BindCastTest(pc, OngoingKey(pc, setup.Source.Number, mark), setup.Source.Label);
    }

    /// <summary>The field's factor on re-setting a funded setup (<c>WorthSettingUp</c>): its cast's P(pass); 1 for a setup no plan funds, or without fields.</summary>
    private double SetupFactor(Creature pc, int mark) => _fields is null || mark < 0 ? 1 : CasterFactor(pc);

    /// <summary>The gate on a funded heal after it is paid, with its targets: true when it fails. False without fields.</summary>
    private bool HealFails(Creature pc, ResolvedHeal heal, List<Creature> targets, int mark, int level, bool free)
    {
        if (_fields is null || mark < 0)
        {
            return false;
        }

        var failed = GateSpell(pc, targets, PlanCast(pc, mark, level, SpellCastKind.Heal, 0, Expended(pc, mark, free))) == SpellGate.Fails;
        if (failed)
        {
            _log?.Line($"  {heal.Source.Label}: no effect");
        }

        return failed;
    }

    /// <summary>Whether a funded heal is offered: not by a fully covered caster. True for a build's heal (not a spell) and without fields.</summary>
    private bool HealUsable(Creature pc, int mark) => mark < 0 || SpellUsable(pc);

    /// <summary>The gate on an archetype's Shield after it is paid: true when it fails (the attack still hits; the slot and the reaction stay spent). False without fields.</summary>
    private bool ShieldFails(Creature pc, int mark, int level, bool free)
    {
        if (_fields is null)
        {
            return false;
        }

        var failed = GateSelf(pc, PlanCast(pc, mark, level, SpellCastKind.Reaction, 0, Expended(pc, mark, free))) == SpellGate.Fails;
        if (failed)
        {
            _log?.Line($"    {pc.Label}'s {pc.SlotState!.Plan.Plan.Spells[mark].Label}: no effect");
        }

        return failed;
    }

    /// <summary>The gate on Spiritual Weapon's first cast after it is paid: true when it fails (no weapon appears; the slot stays spent). False without a field when no opponent can counter (its value is 0: never countered, AT6).</summary>
    private bool FirstUseFails(Creature pc, int mark, int level, bool free)
    {
        if (!GateNeeded(pc))
        {
            return false;
        }

        var spell = pc.SlotState!.Plan.Plan.Spells[mark];
        var failed = GateSelf(pc, PlanCast(pc, mark, level, SpellCastKind.Other, 0, Expended(pc, mark, free))) == SpellGate.Fails;
        if (failed)
        {
            _log?.Line($"  casts {spell.Label}{FundNote(pc.SlotState!, mark, free, level)}: no effect");
        }
        else
        {
            BindCastTest(pc, FieldState.InstanceOf(mark), spell.Label);
        }

        return failed;
    }

    /// <summary>Whether a 2024 smite (a funded rider that is a spell) may be cast on this hit: not by a fully covered caster, not at a fully covered target. True without fields.</summary>
    private bool RiderCastable(Creature pc, int mark, Creature target) =>
        _fields is null || mark < 0 || !pc.SlotState!.Plan.Plan.Spells[mark].IsSpell ||
        (SpellUsable(pc) && MagicReaches(pc, target) && !target.T.ImmuneToSpellDamage); // A3 (AN3): no smite spell on an object immune to spells

    /// <summary>The gate on a 2024 smite after it is paid: true when it fails (its dice are not added; the slot stays spent). False without a field when no opponent can counter (its value is 0: never countered, AT6).</summary>
    private bool SmiteFails(Creature pc, int mark, int level, bool free, Creature target)
    {
        if (!GateNeeded(pc) || !pc.SlotState!.Plan.Plan.Spells[mark].IsSpell)
        {
            return false;
        }

        var failed = GateOne(pc, target, PlanCast(pc, mark, level, SpellCastKind.Other, 0, Expended(pc, mark, free))) == SpellGate.Fails;
        if (failed)
        {
            _log?.Line($"    {pc.SlotState!.Plan.Plan.Spells[mark].Label}: no effect");
        }

        return failed;
    }

    /// <summary>
    /// A rider kept going by an ongoing spell (Hex, Hunter's Mark): whether its dice apply on this hit (<see cref="OngoingWorks"/>
    /// at the target). True for every other rider and without fields.
    /// </summary>
    private bool RiderWorks(Creature pc, PcBuild build, int r, Creature target)
    {
        if (SpellShieldedOpponents(pc) && RiderShielded(pc, build, r, target)) // Stage 3 hook (FEAT-E): Hex or Hunter's Mark against spell immunity, in no field too
        {
            return false;
        }

        if (_fields is null || pc.FieldState!.RiderSetup[r] is var k && k < 0)
        {
            return true;
        }

        if (SpellPartSpared(target))
        {
            _log?.Line($"    {build.Riders[r].Source.Label}: no damage to {target.Label} (immune to spells)");
            return false;
        }

        var setup = build.Setups[k];
        var mark = pc.SlotState!.Plan.SetupMark[k];
        return OngoingWorks(pc, OngoingKey(pc, setup.Source.Number, mark), target, build.Riders[r].Source.Label, fromCaster: false, pc.SlotState!.CastLevel[mark]);
    }

    /// <summary>A rider kept going by an ongoing spell: <see cref="OngoingFactor"/> at the target; 1 for every other rider and without fields.</summary>
    private double RiderFactor(Creature pc, PcBuild build, int r, Creature target)
    {
        if (SpellShieldedOpponents(pc) && RiderShielded(pc, build, r, target)) // Stage 3 hook (FEAT-E)
        {
            return 0;
        }

        if (_fields is null || pc.FieldState!.RiderSetup[r] is var k && k < 0)
        {
            return 1;
        }

        var mark = pc.SlotState!.Plan.SetupMark[k];
        return SpellPartSpared(target) ? 0 : OngoingFactor(pc, OngoingKey(pc, build.Setups[k].Source.Number, mark), target, fromCaster: false, pc.SlotState!.CastLevel[mark]);
    }

    /// <summary>
    /// The field's factor on Bless's value: P(pass) of its one cast check, at the highest DC among the caster's and the picked
    /// targets' fields (<see cref="_allyPick"/>, which never holds a fully covered creature); 1 without fields.
    /// </summary>
    private double BlessFactor(Creature pc)
    {
        if (_fields is null)
        {
            return 1;
        }

        var factor = CasterFactor(pc);
        foreach (var c in _allyPick)
        {
            factor = Math.Min(factor, SpellFactor(pc, c));
        }

        return factor;
    }

    /// <summary>The gate on Bless's cast with its picked targets: true when it fails (no Bless, no concentration), by a field or a Counterspell (A4). False without a field when no opponent can counter.</summary>
    private bool BlessFails(Creature pc, AllyBuff bless, int level, double value)
    {
        if (!GateNeeded(pc))
        {
            return false;
        }

        var failed = GateSpell(pc, _allyPick, new SpellCastInfo(level, SpellCastKind.Other, value, true, true, -1, null)) == SpellGate.Fails;
        if (failed)
        {
            _log?.Line($"  casts {bless.Label} (Action) ({Ordinal(level)}-level slot): no effect");
        }

        return failed;
    }

    /// <summary>Whether a Bless on <paramref name="c"/> adds its die now (<see cref="OngoingWorks"/>, tested once per field for the instance). True without fields.</summary>
    private bool BlessWorks(Creature c, AllyState buffs) =>
        _fields is null || OngoingWorks(buffs.BlessCaster!, buffs.BlessToken, c, buffs.BlessCaster!.T.Allies?.Bless?.Label ?? "Bless", fromCaster: false);

    /// <summary>
    /// A build's magical condition on hit (the trap: it counts as a spell in fields): not chosen (no use spent) by a fully
    /// covered attacker or at a fully covered target (S42), and gated by a check field when it is imposed
    /// (<see cref="ConditionWorks"/>). True for a non-magical one and without fields.
    /// </summary>
    private bool ConditionUsable(Creature pc, ResolvedConditionOnHit source, Creature target) =>
        _fields is null || !source.Magical || (SpellUsable(pc) && MagicReaches(pc, target));

    /// <summary>The gate on a build's magical condition on hit as it is imposed (a check field); true when it applies.</summary>
    private bool ConditionWorks(Creature pc, ResolvedConditionOnHit source, Creature target) =>
        _fields is null || !source.Magical || GateOne(pc, target, new SpellCastInfo(1, SpellCastKind.Other, 0, false, false, -1, null)) == SpellGate.Resolves;

    /// <summary>Whether a save effect may be cast (CanCast): a magical one that is a fresh cast not by a fully covered caster. A held bolt or a setup's aura is an ongoing spell, tested at its targets instead. True without fields.</summary>
    private bool SaveEffectUsable(Creature pc, PcBuild build, int s) =>
        _fields is null || !build.SaveEffects[s].Magical || !FreshCast(pc, build, s) || SpellUsable(pc);

    /// <summary>
    /// The field at a save effect's cast (CastSaveEffect), once its targets are chosen and it is paid: an ongoing one (a held
    /// bolt, a setup's aura) keeps only the targets it still affects (<see cref="OngoingWorks"/>); a fresh magical one (a
    /// funded cast, a cantrip, a build's magical save effect) goes through the gate, where an archetype's funded cast may be
    /// countered (A4). True when nothing resolves. False without a field when no opponent can counter, and for a
    /// non-magical save effect.
    /// </summary>
    private bool SaveEffectBlocked(Creature pc, PcBuild build, int s, List<Creature> targets, bool ongoing, int mark, int level, bool free, double value = 0)
    {
        if (!GateNeeded(pc))
        {
            return false;
        }

        var effect = build.SaveEffects[s];
        if (!effect.Magical)
        {
            return false;
        }

        if (ongoing)
        {
            if (_fields is null)
            {
                return false; // an ongoing spell is never countered: it meets fields only
            }

            var key = OngoingKey(pc, effect.Source.Number, mark);
            var absorbLevel = mark >= 0 ? level : -1; // A3.3: an archetype's plan spell (a build's save effect is never absorbed)
            for (var i = targets.Count - 1; i >= 0; i--)
            {
                if (!OngoingWorks(pc, key, targets[i], effect.Source.Label, fromCaster: true, absorbLevel) ||
                    (SpellShieldedOpponents(pc) && SpellShielded(targets[i], mark >= 0 ? level : effect.IsCantrip ? 0 : 1, false))) // Stage 3 hook (FEAT-E): an ongoing spell the target is immune to
                {
                    targets.RemoveAt(i);
                }
            }

            if (targets.Count == 0)
            {
                _log?.Line($"  {effect.Source.Label}: suppressed");
            }

            return targets.Count == 0;
        }

        var archetype = pc.SlotState is not null;
        var info = new SpellCastInfo(
            mark >= 0 ? level : effect.IsCantrip ? 0 : 1,
            SpellCastKind.Damage,
            value,
            mark >= 0 && Expended(pc, mark, free),
            archetype && (mark >= 0 || effect.IsCantrip),
            mark,
            null);
        var failed = GateSpell(pc, targets, info) == SpellGate.Fails;
        if (failed)
        {
            _log?.Line($"  casts {effect.Source.Label}: no effect");
        }

        return failed;
    }

    /// <summary>A fresh save effect that holds concentration (Call Lightning) has started: its cast check counts as its ongoing test.</summary>
    private void BindSaveTest(Creature pc, PcBuild build, int s, int mark, bool fresh)
    {
        if (_fields is null || !fresh || !build.SaveEffects[s].Concentration || !build.SaveEffects[s].Magical)
        {
            return;
        }

        BindCastTest(pc, OngoingKey(pc, build.SaveEffects[s].Source.Number, mark), build.SaveEffects[s].Source.Label);
    }

    /// <summary>
    /// An ongoing save effect (a held bolt, a setup's aura) about to pick its creatures: a creature it would have affected
    /// lies inside a full field, so it is left out (<see cref="DropFullyCovered"/>) and the spell counts as suppressed this
    /// fight (A1.7), as <see cref="OngoingWorks"/> counts it at an area's creatures. Draws no die. Fields only.
    /// </summary>
    internal void OngoingKeptOut(Creature pc, ResolvedSaveEffect effect, bool fresh)
    {
        if (_fields is not { } fields || fresh || !effect.Magical || IgnoresFields(pc))
        {
            return;
        }

        foreach (var c in _c)
        {
            if (c.Side != pc.Side && c.Up && StateOf(c).Full)
            {
                fields.OngoingSuppressed[fields.Ongoing(effect.Source.Label)] = true;
                return;
            }
        }
    }

    /// <summary>
    /// The field's factor on a 2024 smite's value at the hit (Gain): 0 where it cannot be cast, else its cast check's
    /// P(pass), and 0 while the target would absorb it at the level it would be paid (<see cref="SmiteLevel"/>; lane POLISH
    /// P10, check AX3: it read the base level, so a smite at an absorber was worth 0 at every slot level); 1 for a rider
    /// that is no spell and without fields.
    /// </summary>
    private double SmiteFactor(Creature pc, int mark, Creature target) =>
        (mark >= 0 && SpellShieldedOpponents(pc) && pc.SlotState!.Plan.Plan.Spells[mark].IsSpell
            ? SpellShieldFactor(target, SmiteLevel(pc, mark, target), false, false) // Stage 3 hook (FEAT-E): a smite spell against spell immunity
            : 1) *
        (_fields is null || mark < 0 || !pc.SlotState!.Plan.Plan.Spells[mark].IsSpell ? 1
        : target.T.ImmuneToSpellDamage ? 0 // A3 (AN3): an object immune to spells
        : SpellFactor(pc, target) * AbsorbFactor(pc, target, SmiteLevel(pc, mark, target))); // A3.3

    /// <summary>
    /// The level a smite at <paramref name="target"/> is paid at as far as an absorbing creature goes (A3.3, casters upcast
    /// past it): a free use at its base level unless the target would absorb that; else the lowest slot it may spend that
    /// the target cannot absorb, which <c>PayRider</c> keeps to (saving the free use); else its base level. Draws no die.
    /// </summary>
    private int SmiteLevel(Creature pc, int mark, Creature target)
    {
        var slots = pc.SlotState!;
        var spell = slots.Plan.Plan.Spells[mark];
        var low = Math.Max(1, spell.BaseLevel);
        if (slots.FreeLeft[mark] > 0 && !CanAbsorb(pc, target, low))
        {
            return low;
        }

        for (var level = low; level <= Math.Min(9, spell.MaxLevel); level++)
        {
            if (SlotAllowed(pc, level, spell.Use) && !CanAbsorb(pc, target, level))
            {
                return level;
            }
        }

        return low;
    }

    /// <summary>The field's factor on a save effect's share at one creature: an ongoing one's <see cref="OngoingFactor"/>, a fresh one's <see cref="SpellFactor"/>.</summary>
    /// <param name="level">The slot level it is weighed at (0: the level it would pay now, or none).</param>
    private double SaveEffectFactor(Creature pc, PcBuild build, int s, Creature target, int level = 0)
    {
        var mark = SaveMarkOf(pc, s);
        var effect = build.SaveEffects[s];

        // A3.3: an archetype's plan spell or cantrip is a spell an absorbing creature takes in (a build's save effect never is).
        var absorbLevel = pc.SlotState is null || (mark < 0 && !effect.IsCantrip) ? -1
            : mark < 0 ? 0
            : level > 0 && FreshCast(pc, build, s) ? level
            : SaveCastLevel(pc, build, s);
        return !FreshCast(pc, build, s)
            ? OngoingFactor(pc, OngoingKey(pc, effect.Source.Number, mark), target, fromCaster: true, absorbLevel)
            : SpellFactor(pc, target) * (absorbLevel >= 0 ? AbsorbFactor(pc, target, absorbLevel) : 1);
    }

    /// <summary>
    /// The field's factor on a spell attack's value at one creature: a paid Spiritual Weapon's <see cref="OngoingFactor"/>,
    /// a cast's <see cref="SpellFactor"/>. The absorb test reads the level the cast would be paid at: an unpaid plan spell
    /// attack's first use at the slot <c>PayFirstUse</c> would spend (lane POLISH P10, check AX3: it read level 1), any
    /// other spell attack at <see cref="SpellAttackLevel"/>.
    /// </summary>
    private double AttackFactor(Creature pc, PcAttack attack, Creature target) =>
        pc.SlotState is { } slots && slots.Plan.AttackMark[attack.Index] is var mark && mark >= 0
            ? slots.Paid[mark]
                ? OngoingFactor(pc, FieldState.InstanceOf(mark), target, fromCaster: false, slots.CastLevel[mark])
                : SpellFactor(pc, target) * AbsorbFactor(pc, target, FirstUseLevel(pc, mark)) // A3.3
            : SpellFactor(pc, target) * AbsorbFactor(pc, target, SpellAttackLevel(attack)); // A3.3

    /// <summary>The level an unpaid plan spell attack's first use would be paid at (<c>PayFirstUse</c>'s <see cref="CanFund"/>), else its base level.</summary>
    private int FirstUseLevel(Creature pc, int mark)
    {
        var spell = pc.SlotState!.Plan.Plan.Spells[mark];
        return CanFund(pc, mark, FundChoice(spell), out _, out var level) && level > 0 ? level : Math.Max(1, spell.BaseLevel);
    }

    /// <summary>
    /// The field at one spell attack in <c>RunQueue</c> (B40): the gate runs once where a cast's run of entries starts (a
    /// cantrip's beams are repeated entries), and a failure stops every beam of that cast; a beam at a creature inside a full
    /// field goes to one the spell can reach, or is not made. A paid Spiritual Weapon's attack is an ongoing spell, tested at
    /// its target. Returns whether the attack is made; <paramref name="target"/> may change. True without a field when no
    /// opponent can counter. A spell attack passes value 0, so Counterspell never stops one (AT6).
    /// </summary>
    /// <param name="failedRun">The queue position whose cast failed (−1: none); this run's later beams are skipped.</param>
    private bool SpellAttackGo(Creature pc, PcAttack attack, LineKind kind, int position, ref Creature target, ref int failedRun)
    {
        if (!GateNeeded(pc) || !attack.A.IsSpell)
        {
            return true;
        }

        if (pc.SlotState is { } slots && slots.Plan.AttackMark[attack.Index] is var mark && mark >= 0 && slots.Paid[mark])
        {
            if (SpellShieldedOpponents(pc) && SpellShielded(target, slots.CastLevel[mark], true)) // Stage 3 hook (FEAT-E): Spiritual Weapon against spell immunity
            {
                return false;
            }

            return OngoingWorks(pc, FieldState.InstanceOf(mark), target, attack.A.Name, fromCaster: false, slots.CastLevel[mark]);
        }

        var starts = position == 0 || _queue[position - 1] != (attack.Index, kind);
        if (!starts && failedRun >= 0)
        {
            return false;
        }

        if (!MagicReaches(pc, target))
        {
            if (PickTarget(pc, attack.Melee, magical: true) is not { } other || !MagicReaches(pc, other))
            {
                return false;
            }

            target = other;
        }

        if (!starts)
        {
            return !BeamAbsorbed(pc, target, SpellAttackLevel(attack)) && // A3.3: a later beam at a creature that absorbs it
                   !(SpellShieldedOpponents(pc) && SpellShielded(target, SpellAttackLevel(attack), true)); // Stage 3 hook (FEAT-E): and one at a creature it cannot affect
        }

        failedRun = -1;
        if (GateOne(pc, target, new SpellCastInfo(SpellAttackLevel(attack), SpellCastKind.Damage, 0, false, true, -1, null, AttackRoll: true)) == SpellGate.Fails)
        {
            _log?.Line($"  {attack.A.Name}: no effect");
            failedRun = position;
            return false;
        }

        return true;
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Magic items and magical quality (A2.6).
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Whether a PC attack's magic is lost against <paramref name="target"/>: an archetype's magic weapon (+b) or a build's
    /// <c>magical</c> attack without <c>spell</c> (a magic item) when the attacker or the target is covered (check or full:
    /// "magic items grant no bonuses inside"); the 2014 Ki-Empowered Strike only in a full field. Spell attacks keep theirs
    /// (they are gated instead). False without fields.
    /// </summary>
    internal bool AttackLosesMagic(Creature pc, PcAttack attack, Creature target)
    {
        if (_fields is null || !attack.Magical || attack.A.IsSpell || IgnoresFields(pc))
        {
            return false;
        }

        return attack.MagicalByFeature
            ? OwnState(pc).Full || StateOf(target).Full
            : OwnState(pc).Any || StateOf(target).Any;
    }

    /// <summary>The attack's <c>magical</c> argument against <paramref name="target"/> (ApplyDamage and the estimate's resistances).</summary>
    private bool AttackMagical(Creature pc, PcAttack attack, Creature target) => attack.Magical && !AttackLosesMagic(pc, attack, target);

    /// <summary>The magic weapon's bonus lost on to-hit and damage against <paramref name="target"/> (A2.6); 0 without fields.</summary>
    internal int ItemBonusLost(Creature pc, PcAttack attack, Creature target) =>
        attack.MagicItemBonus > 0 && AttackLosesMagic(pc, attack, target) ? attack.MagicItemBonus : 0;

    /// <summary>
    /// A monster action's <c>magical</c> argument against <paramref name="target"/>: a magical attack that is not a spell
    /// (Magic Weapons, or an attack the text calls magical) keeps attacking and loses only its "counts as magical" quality,
    /// only in a full field (the attacker's or the target's). Without fields, the action's own flag.
    /// </summary>
    internal bool MonsterMagical(Creature m, MonsterAction action, Creature target)
    {
        if (_fields is null || !action.Magical || action.IsSpell || IgnoresFields(m))
        {
            return action.Magical;
        }

        return !(OwnState(m).Full || StateOf(target).Full);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // The fallback weapon (A1.6).
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// A1.6: whether a caster in a field takes its fallback weapon this Action: its value (capped as the plan's options are)
    /// against the best enemy it can reach in melee is higher than <paramref name="best"/>, the best other Action option's
    /// value, which already has every spell, cantrip and save effect scaled by the field. Draws no die.
    /// </summary>
    /// <param name="cap">Cap the weapon's value at the target's HP + temp HP, as an archetype with a slot plan caps its options (S1.2).</param>
    private bool FallbackBetter(Creature pc, PcState state, PcTurnContext ctx, double best, bool cap)
    {
        if (_fields is null || state.Build.FallbackQueue.Length == 0 || ctx.Target is null)
        {
            return false;
        }

        var value = 0.0;
        foreach (var c in _c)
        {
            if (c.Up && Attackable(pc, c) && Reachable(pc, c, melee: true))
            {
                var v = QueueValue(pc, ctx, state.Build.FallbackQueue, LineKind.Action, c, ctx.PowerOn);
                value = Math.Max(value, cap ? Capped(c, v) : v);
            }
        }

        return value > best;
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Each creature's field state, read once.
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// A creature's <see cref="FieldState"/>: its check modifier (A2.4: an archetype's casting ability; a monster's spell save
    /// DC − 8 − PB, else its spell attack bonus − PB; a build's save-effect DC ability, else its spell attack's ability; else
    /// the best of Int, Wis and Cha), whether it is a caster, 2014 Antimagic Susceptibility, and which riders an ongoing
    /// spell keeps going.
    /// </summary>
    private static FieldState NewFieldState(CombatantTemplate t)
    {
        if (t.Pc is { } pc)
        {
            var build = pc.Build;
            var abilities = build.Abilities;
            int modifier;
            if (pc.Slots is { } slots)
            {
                modifier = abilities.Modifier(slots.Plan.CastingAbility);
            }
            else if (pc.SaveEffects.FirstOrDefault(e => e.Magical && e.DcAbility is not null) is { } effect)
            {
                modifier = abilities.Modifier(effect.DcAbility!);
            }
            else if (pc.Attacks.FirstOrDefault(a => a.A.IsSpell) is { } spell)
            {
                modifier = spell.A.AbilityModifier;
            }
            else
            {
                modifier = Math.Max(abilities.Modifier(V.Abilities.Int), Math.Max(abilities.Modifier(V.Abilities.Wis), abilities.Modifier(V.Abilities.Cha)));
            }

            var caster = pc.Slots is not null || pc.Attacks.Any(a => a.A.IsSpell) || pc.SaveEffects.Any(e => e.Magical);
            var riderSetup = new int[pc.Riders.Length];
            for (var r = 0; r < riderSetup.Length; r++)
            {
                riderSetup[r] = -1;
                for (var k = 0; pc.Slots is not null && k < pc.Setups.Length; k++)
                {
                    if (pc.Setups[k].Source.Number == pc.Riders[r].Source.Number && pc.Slots.SetupMark[k] >= 0)
                    {
                        riderSetup[r] = k;
                    }
                }
            }

            return new FieldState(modifier, caster, susceptible: false, riderSetup);
        }

        // Q4 (FEAT-S's note): a stat block's Counterspell reaction is a spell, so a monster with one is a caster in a field.
        var actions = t.Actions.Concat(t.BonusActions).Concat(t.LegendaryActions).Concat(t.Parries).Concat(t.Counters).ToList();
        var pb = t.StatBlock?.ProficiencyBonus ?? 2;
        var monsterModifier = actions.FirstOrDefault(a => a.IsSpell && a.Save is not null) is { } save
            ? save.Save!.Dc - 8 - pb
            : actions.FirstOrDefault(a => a.IsSpell && a.IsAttack) is { } attack
                ? attack.AttackBonus - pb
                : t.Counters.FirstOrDefault() is { } counter && (counter.CounterCheckBonus ?? (counter.CounterDc is { } counterDc ? counterDc - 8 - pb : null)) is { } counterModifier
                    ? counterModifier // Q4: a Counterspell-only caster's modifier is its Counterspell's (2014: the check bonus; 2024: its save DC less 8 and proficiency)
                : t.StatBlock is { } block
                    ? Math.Max(block.Abilities.Modifier(V.Abilities.Int), Math.Max(block.Abilities.Modifier(V.Abilities.Wis), block.Abilities.Modifier(V.Abilities.Cha)))
                    : 0;
        var susceptible = t.Edition == V.Editions.E2014 &&
                          t.StatBlock?.Traits.Any(trait => string.Equals(trait.Name, AntimagicSusceptibility, StringComparison.OrdinalIgnoreCase)) == true;
        return new FieldState(monsterModifier, actions.Any(a => a.IsSpell) || t.Counters.Length > 0, susceptible, []);
    }

    /// <summary>The 2014 trait's name (<c>5e-SRD-Monsters.json</c>: Animated Armor, Flying Sword, Rug of Smothering).</summary>
    internal const string AntimagicSusceptibility = "Antimagic Susceptibility";

    /// <summary>
    /// "An ally that can be helped" (A1.5): heals and buffs never pick an object. Objects are never in the fight's creature
    /// array, so this is a guard that holds if one ever is.
    /// </summary>
    internal static bool CanBeHelped(Creature c) => !c.T.IsObject;

    /// <summary>
    /// An object immune to "spells" takes no damage while a spell resolves (A1.5). False, at once, for anything that is
    /// not such an object.
    /// </summary>
    private bool ObjectIgnoresDamage(Creature target)
    {
        if (!target.T.ImmuneToSpellDamage || !ResolvingSpell)
        {
            return false;
        }

        if (_log is not null)
        {
            _log.Line($"    {target.Label} takes no damage (immune to spells)");
        }

        return true;
    }

    /// <summary>
    /// An object at 0 HP (A1.5, A2.3): it is destroyed, not killed (no kill is counted), its burst goes off once, and its
    /// field ends. False, at once, for a creature.
    /// </summary>
    private bool ObjectBreaks(Creature target)
    {
        if (!target.T.IsObject || _fields is not { } fields)
        {
            return false;
        }

        target.Dead = true;
        target.Down = false;
        target.Hp = 0;
        target.TempHp = 0;
        target.Dropped = true;
        var index = Array.IndexOf(fields.Objects, target);
        fields.DestroyedRound[index] = Math.Max(1, _round - _setup.StartRound + 1);
        fields.Ended[fields.Plan.ObjectField[index]] = true;
        if (_log is not null)
        {
            _log.Line($"    {target.Label} is destroyed: its field ends");
        }

        if (fields.Plan.Bursts[index] is { } burst)
        {
            ObjectBurst(target, burst);
        }

        return true;
    }

    /// <summary>
    /// An object's burst (A1.5): the death burst's one shared roll and save, on targets built here, not by the area count.
    /// While the object is in melee contact (in the front line, or its side has no standing front-liner), every standing
    /// creature of the other side's front line, or of its back line when that side has no standing front-liner; otherwise
    /// no one. Never its own side.
    /// </summary>
    private void ObjectBurst(Creature obj, TraitEffect burst)
    {
        var targets = new List<Creature>();
        if (obj.Front || !StandingFrontLine(obj.Side)) // out of contact: it still goes off, catching no one
        {
            var other = 1 - obj.Side;
            var front = StandingFrontLine(other);
            foreach (var c in _c)
            {
                if (c.Side == other && c.Up && c.Front == front)
                {
                    targets.Add(c);
                }
            }
        }

        BurstOn(obj, burst, targets, $"  {obj.Label} bursts");
    }
}

/// <summary>What a cast site tells the spell gate (A2.4) about the cast: the seam A4's Counterspell reads.</summary>
/// <param name="Level">The level it is cast at (0: a cantrip).</param>
/// <param name="Kind">What kind of spell it is, for a counter policy.</param>
/// <param name="Value">The policy's value of the cast, when the site has one (0 otherwise).</param>
/// <param name="ExpendedSlot">The cast expended a spell slot.</param>
/// <param name="SpellProper">A spell (or cantrip) the caster casts, not a magical effect that only counts as one.</param>
/// <param name="PlanIndex">The archetype's plan spell (−1: none).</param>
/// <param name="MonsterAction">The monster's action (null for a PC).</param>
/// <param name="AttackRoll">Stage 3: the cast is a spell attack (an attack roll against the target), which Greater Magic Resistance makes miss.</param>
internal readonly record struct SpellCastInfo(int Level, SpellCastKind Kind, double Value, bool ExpendedSlot, bool SpellProper, int PlanIndex, MonsterAction? MonsterAction,
                                              bool AttackRoll = false);

/// <summary>What a spell does, as the gate's callers say (A2.4).</summary>
internal enum SpellCastKind { Damage, Setup, Heal, Reaction, Counter, Other }

/// <summary>The gate's answer: the spell resolves, or it fails (what was paid and recorded stands).</summary>
internal enum SpellGate { Resolves, Fails }
