using V = DndMcp.Domain.Features.DslValues;

namespace DndMcp.Domain.Simulation;

/// <summary>
/// Stage 3 monk Deflect Attacks (2024) and Deflect Missiles (2014), hook H12. The call sites are marked
/// <c>// Stage 3 hook (DEFLECT)</c>.
/// </summary>
internal sealed partial class Fight
{
    private static readonly int Bludgeoning = DamageTypes.Of("bludgeoning");
    private static readonly int Piercing = DamageTypes.Of("piercing");
    private static readonly int Slashing = DamageTypes.Of("slashing");

    private static bool IsWeaponType(int type) => type == Bludgeoning || type == Piercing || type == Slashing;

    /// <summary>
    /// H12, before <see cref="ApplyDamage"/> at the four hit sites that pass <c>UncannyDodge</c>: a monk target may reduce the
    /// hit's damage in <paramref name="damage"/>. <paramref name="ranged"/>: the attack was made at range;
    /// <paramref name="weapon"/>: it was a weapon attack, not a spell attack.
    ///
    /// <para>
    /// 2024 "monk-deflect-attacks" (Monk 3): "When an attack roll hits you and its damage includes Bludgeoning, Piercing, or
    /// Slashing damage, you can take a Reaction to reduce the attack's total damage against you. The reduction equals 1d10
    /// plus your Dexterity modifier and Monk level." "monk-deflect-energy" (13) drops the type test. 2014 "deflect-missiles"
    /// (3): the same reduction against "a ranged weapon attack" of any damage type, so a spell attack never qualifies. The monk has no
    /// other reaction, so it spends it on the first qualifying hit after its own turn (Uncanny Dodge's rule), when it can
    /// react (not incapacitated or surprised). The reduction comes off the qualifying types first, largest first, then off
    /// the rest, floored at 0, before resistance. The 2024 redirect (a reduction to 0) and the 2014 catch-and-throw are not
    /// modelled. The d10 is drawn only when the reaction is spent.
    /// </para>
    /// </summary>
    internal void DeflectHit(Creature target, Creature attacker, int[] damage, bool ranged, bool weapon)
    {
        if (target.Martial is not { Template.DeflectLevel: > 0 } martial || !target.ReactionAvailable || target.Incapacitated || target.Surprised)
        {
            return;
        }

        var t = martial.Template;
        if (t.DeflectRangedWeaponOnly && !(ranged && weapon))
        {
            return;
        }

        // 2014 "deflect-missiles" has no damage-type condition (any ranged weapon attack); 2024 Deflect Attacks needs B/P/S until Deflect Energy.
        var anyType = t.DeflectAnyType || t.DeflectRangedWeaponOnly;
        var qualifying = 0;
        var total = 0;
        for (var i = 0; i < damage.Length; i++)
        {
            total += damage[i];
            if (anyType || IsWeaponType(i))
            {
                qualifying += damage[i];
            }
        }

        if (qualifying <= 0 || total <= 0)
        {
            return;
        }

        target.ReactionAvailable = false;
        var left = Math.Max(0, D(10) + target.T.DexMod + t.DeflectLevel);
        var reduced = 0;
        for (var pass = 0; pass < 2 && left > 0; pass++)
        {
            while (left > 0)
            {
                // Pass 0: the qualifying types, largest first; pass 1: whatever is left.
                var best = -1;
                for (var i = 0; i < damage.Length; i++)
                {
                    var eligible = pass == 0 ? anyType || IsWeaponType(i) : true;
                    if (eligible && damage[i] > 0 && (best < 0 || damage[i] > damage[best]))
                    {
                        best = i;
                    }
                }

                if (best < 0)
                {
                    break;
                }

                var take = Math.Min(left, damage[best]);
                damage[best] -= take;
                left -= take;
                reduced += take;
            }
        }

        if (_log is not null)
        {
            _log.Line($"    {target.Label} uses {(t.DeflectRangedWeaponOnly ? "Deflect Missiles" : "Deflect Attacks")} (reaction): -{reduced} damage");
        }
    }
}
