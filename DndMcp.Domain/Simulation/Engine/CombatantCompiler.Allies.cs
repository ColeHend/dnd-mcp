using System.Globalization;
using DndMcp.Domain.Simulation.Archetypes;

namespace DndMcp.Domain.Simulation;

internal static partial class CombatantCompiler
{
    /// <summary>
    /// Stage 2 (ALLY, 2.3): gives a buffing archetype its <see cref="AllyTemplate"/> and the Bardic Inspiration resource.
    /// <see cref="FromBuild"/> calls it only when the traits are not empty; no buffs change nothing.
    ///
    /// <para>
    /// Bardic Inspiration's uses become a <see cref="PcResource"/> appended last, so every earlier resource keeps its index
    /// and "resources used" and a resumed fight's <c>uses_left</c> name it like any other resource. Bless spends a spell
    /// slot through the slot plan (S2-D2), so it has no resource of its own.
    /// </para>
    /// </summary>
    private static void AttachAllies(CombatantTemplate template, IReadOnlyList<AllyBuff> buffs)
    {
        if (buffs.Count == 0)
        {
            return;
        }

        AllyBuff? bless = null;
        AllyBuff? inspiration = null;
        AllyBuff? aura = null;
        foreach (var buff in buffs)
        {
            switch (buff.Kind)
            {
                case AllyBuffKind.Bless when buff.Spell is not null:
                    bless ??= buff;
                    break;
                case AllyBuffKind.Inspiration when buff.Uses > 0:
                    inspiration ??= buff;
                    break;
                case AllyBuffKind.Aura when buff.Amount > 0:
                    aura ??= buff;
                    break;
            }
        }

        var inspirationSlot = -1;
        if (inspiration is not null && template.Pc is { } pc)
        {
            pc.Resources = [.. pc.Resources, new PcResource(inspiration.Label, inspiration.Uses)];
            inspirationSlot = pc.Resources.Length - 1;
        }
        else
        {
            inspiration = null;
        }

        var (blessCount, blessSides) = Die(bless?.Dice);
        var (_, inspirationSides) = Die(inspiration?.Dice);
        if (blessSides == 0)
        {
            bless = null;
        }

        if (bless is null && inspiration is null && aura is null)
        {
            return;
        }

        template.Allies = new AllyTemplate
        {
            Bless = bless,
            BlessCount = blessCount,
            BlessSides = blessSides,
            Inspiration = inspiration,
            InspirationSides = inspirationSides,
            InspirationSlot = inspirationSlot,
            AuraAmount = aura?.Amount ?? 0,
            AuraWholeParty = aura?.WholeParty ?? false,
            AuraEndsOnIncapacitated = aura?.EndsOnIncapacitated ?? false,
        };
    }

    /// <summary>"1d4" → (1, 4); anything else (0, 0).</summary>
    private static (int Count, int Sides) Die(string? dice)
    {
        if (dice is null)
        {
            return (0, 0);
        }

        var d = dice.IndexOf('d', StringComparison.Ordinal);
        if (d < 0 ||
            !int.TryParse(dice.AsSpan(0, d), NumberStyles.None, CultureInfo.InvariantCulture, out var count) ||
            !int.TryParse(dice.AsSpan(d + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var sides) ||
            count < 1 || sides < 2)
        {
            return (0, 0);
        }

        return (count, sides);
    }
}
