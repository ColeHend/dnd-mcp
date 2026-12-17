using DndMcp.Domain.Simulation.Archetypes;

namespace DndMcp.Domain.Simulation;

internal static partial class CombatantCompiler
{
    /// <summary>
    /// Stage 2 (MARTIAL): gives a martial archetype its <see cref="MartialTemplate"/>, Evasion, the Indomitable resource and
    /// the Rage-gated resistances. <see cref="FromBuild"/> calls it only when the traits are not empty; null martial traits
    /// change nothing.
    ///
    /// <para>
    /// Rage's three resistances stay plain DSL <c>resistance</c> modifiers in the archetype (the closed form never reads
    /// them), so <see cref="FromBuild"/> wrote them into the always-on table. Here they move to a table that
    /// <c>Fight.ResistOf</c> reads only while the Rage setup is <c>Active</c> (C06): "While active, your Rage follows the
    /// rules below. Damage Resistance …" (2024 "barbarian-rage"; 2014 "rage": "While raging"). A build's own
    /// <c>resistance</c> never comes here and stays always on.
    /// </para>
    /// </summary>
    private static void AttachMartial(CombatantTemplate template, MartialTraits? martial)
    {
        if (martial is null || template.Pc is not { } pc)
        {
            return;
        }

        var recklessSource = martial.RecklessSource is { } reckless
            ? Array.FindIndex(pc.Advantage, a => string.Equals(a.Source.Name, reckless, StringComparison.Ordinal))
            : -1;

        var indomitableSlot = -1;
        if (martial.IndomitableUses > 0)
        {
            // Appended last, so every earlier resource keeps its index; "resources used" and a resumed fight's uses_left
            // then name it like any other resource.
            pc.Resources = [.. pc.Resources, new PcResource(MartialTraits.Indomitable, martial.IndomitableUses)];
            indomitableSlot = pc.Resources.Length - 1;
        }

        if (martial.Evasion)
        {
            template.Evasion = true;
        }

        var rageNumber = -1;
        int[]? rageResist = null;
        if (martial.Rage is { } rage &&
            Array.Find(pc.Setups, s => string.Equals(s.Source.Name, rage.Setup, StringComparison.Ordinal)) is { } setup)
        {
            rageNumber = setup.Source.Number;
            rageResist = new int[DamageTypes.Count];
            foreach (var name in rage.Types)
            {
                var type = DamageTypes.Of(name);
                if (type != DamageTypes.Typeless && template.Resist[type] != Qualifier.None)
                {
                    rageResist[type] = template.Resist[type];
                    template.Resist[type] = Qualifier.None;
                }
            }
        }

        template.Martial = new MartialTemplate
        {
            RecklessSource = recklessSource,
            ForceReckless = martial.ForceReckless,
            BrutalDice = martial.BrutalStrikeDice,
            BrutalEffects = martial.BrutalEffects,
            UncannyDodge = martial.UncannyDodge,
            DeflectLevel = martial.DeflectLevel,
            DeflectAnyType = martial.DeflectAnyType,
            DeflectRangedWeaponOnly = martial.DeflectRangedWeaponOnly,
            IndomitableSlot = indomitableSlot,
            IndomitableBonus = martial.IndomitableBonus,
            RageNumber = rageNumber,
            RageResist = rageResist,
            RageEndsOnIncapacitated = martial.Rage?.EndsOnIncapacitated ?? false,
        };
    }
}
