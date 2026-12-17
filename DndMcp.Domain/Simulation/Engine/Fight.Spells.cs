using DndMcp.Domain.Simulation.Archetypes;

namespace DndMcp.Domain.Simulation;

/// <summary>
/// The spells-per-turn rule for archetype casters (Stage 2, 2.5, C01), by the fight's edition.
///
/// <para>
/// <b>2024</b> (SRD 5.2.1, Spells › Casting Spells › "One Spell with a Spell Slot per Turn": "On a turn, you can expend
/// only one spell slot to cast a spell." CC-BY-4.0; this chapter is not in this server's <c>content/</c>): a cast that
/// would expend a spell slot is refused when one was already expended this turn. Cantrips, Mystic Arcanum casts and free
/// uses expend no slot and stay legal.
/// </para>
/// <para>
/// <b>2014</b> (<c>2014 5e-SRD-Rules.json</c> "casting-time", Bonus Action: "A spell cast with a bonus action is especially
/// swift. You must use a bonus action on your turn to cast the spell, provided that you haven't already taken a bonus
/// action this turn. You can't cast another spell during the same turn, except for a cantrip with a casting time of 1
/// action."): after a bonus-action spell only an Action cantrip may follow, and a bonus-action spell is refused when any
/// spell other than an Action cantrip was already cast this turn.
/// </para>
/// <para>
/// <b>Reaction spells</b> (Shield) are neither checked nor counted, in either edition. The engine casts Shield only against
/// an attack, and the one attack that can reach a caster under its own turn id is a legendary action: <see cref="AfterTurn"/>
/// runs legendary actions before <c>_turnId</c> moves on. In 2024 that is still the right answer, because a legendary
/// action comes "only after another creature's turn ends", so the Shield is not cast on the caster's turn; counting it by
/// <c>_turnId</c> would wrongly refuse it. In 2014 a legendary action comes at the end of the caster's turn, still inside it,
/// so a reaction spell after a bonus-action spell there breaks the rule and the engine allows it. That gap is unused: no
/// plan pairs a bonus-action spell with a reaction spell. One reaction a round limits the rest.
/// </para>
/// <para>
/// <b>Which casts count</b>: those from a <see cref="PlanSpell"/> with <see cref="PlanSpell.IsSpell"/> (plan damage spells,
/// funded setups and heals, Shield, Spiritual Weapon's first-use cast, Bless through <see cref="AllyBuff.Spell"/>). The
/// 2014 Divine Smite (<c>IsSpell = false</c>) is a feature, not a spell. Plan spells are never cantrips. DSL cantrips with
/// the Action are spells with no slot, and they neither need the check nor block anything under either rule, so they are
/// not recorded. Builds and monsters have no <see cref="Creature.SlotState"/>: every cast is allowed and nothing is
/// recorded, so they see exactly the random stream and choices they saw before.
/// </para>
/// <para>
/// The turn state lives in <see cref="PcSlotState"/>, keyed by the fight's turn counter (<c>_turnId</c>), so it clears
/// itself when the next turn starts. The check draws no die.
/// </para>
/// </summary>
internal sealed partial class Fight
{
    /// <summary>
    /// Whether <paramref name="c"/> may cast <paramref name="spell"/> now under the fight's edition's spells-per-turn rule
    /// (C01). <paramref name="expendsSlot"/>: this cast would expend a spell slot (not a free use, not an arcanum cast).
    /// Callers ask before they choose or pay, and call <see cref="SpellCast"/> once the cast is made. Always true for a
    /// creature with no slot plan, for a spell-like feature (<see cref="PlanSpell.IsSpell"/> false) and for a reaction spell.
    /// Draws no die.
    /// </summary>
    internal bool SpellAllowed(Creature c, PlanSpell spell, bool expendsSlot)
    {
        if (c.SlotState is not { } slots || !spell.IsSpell || IsReaction(spell) || slots.SpellTurn != _turnId)
        {
            return true;
        }

        if (_setup.Is2024)
        {
            return !(expendsSlot && slots.SlotSpent);
        }

        // After a bonus-action spell only an Action cantrip may follow, and a plan spell is never a cantrip.
        if (slots.BonusSpell)
        {
            return false;
        }

        return spell.CastingTime != CastTime.BonusAction || !slots.OtherSpell;
    }

    /// <summary>
    /// Records that <paramref name="c"/> cast <paramref name="spell"/> this turn (C01); <paramref name="expendedSlot"/>: the
    /// cast expended a spell slot. Nothing for a creature with no slot plan, for a spell-like feature, or for a reaction
    /// spell.
    /// </summary>
    internal void SpellCast(Creature c, PlanSpell spell, bool expendedSlot)
    {
        if (c.SlotState is not { } slots || !spell.IsSpell || IsReaction(spell))
        {
            return;
        }

        if (slots.SpellTurn != _turnId)
        {
            slots.SpellTurn = _turnId;
            slots.SlotSpent = false;
            slots.BonusSpell = false;
            slots.OtherSpell = false;
        }

        if (_setup.Is2024)
        {
            slots.SlotSpent |= expendedSlot;
            return;
        }

        slots.OtherSpell = true;
        slots.BonusSpell |= spell.CastingTime == CastTime.BonusAction;
    }

    /// <summary>
    /// Forgets that <paramref name="c"/> expended a spell slot on <paramref name="spell"/> this turn (lane ANTI A4: a cast the
    /// 2024 Counterspell stopped, whose slot was given back), so the 2024 rule lets it spend a slot again this turn. The flag
    /// was clear before that cast, or <see cref="SpellAllowed"/> would have refused it. Only the 2024 record: the 2014
    /// Counterspell gives nothing back, and its rule counts the spell as cast. Nothing for a creature with no slot plan, a
    /// spell-like feature or a reaction spell, which were never recorded.
    /// </summary>
    internal void ClearRecordedCast(Creature c, PlanSpell spell)
    {
        if (c.SlotState is not { } slots || !spell.IsSpell || IsReaction(spell) || !_setup.Is2024 || slots.SpellTurn != _turnId)
        {
            return;
        }

        slots.SlotSpent = false;
    }

    /// <summary>A reaction spell (Shield): neither edition's rule counts it (the class comment says why).</summary>
    private static bool IsReaction(PlanSpell spell) => spell.CastingTime == CastTime.Reaction || spell.Use == SpellUse.Shield;
}
