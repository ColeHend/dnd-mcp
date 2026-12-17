using DndMcp.Domain.Features;
using DndMcp.Domain.Simulation.Archetypes;

namespace DndMcp.Domain.Simulation;

internal static partial class CombatantCompiler
{
    /// <summary>
    /// Stage 2 hook (FORM): gives the druid archetype its FormTemplate (Wild Shape). <see cref="FromBuild"/> calls it
    /// only when the traits are not empty. Only a build can take a form (the template keeps its own AC, saves and front
    /// line; the fight's creature copies change while it is in form).
    /// </summary>
    private static void AttachForm(CombatantTemplate template, WildShapePlan? wildShape)
    {
        if (wildShape is null || template.Pc is null)
        {
            return;
        }

        var form = wildShape.Form;
        template.Form = new FormTemplate
        {
            Plan = wildShape,
            Saves = [form.StrSave, form.DexSave, form.ConSave],
            Attacks = form.Attacks.Select(CompileFormAttack).ToArray(),
        };
    }

    private static FormAttackRoll CompileFormAttack(FormAttack attack)
    {
        var condition = Cond.Of(attack.Condition);
        if (attack.Condition is not null && condition != Cond.Prone)
        {
            // The engine imposes a form's rider with Prone's own duration (until it stands); another condition needs its own.
            throw new InvalidOperationException($"Wild Shape attack {attack.Name}: only a Prone rider is supported, not {attack.Condition}.");
        }

        return new FormAttackRoll
        {
            Name = attack.Name,
            ToHit = attack.ToHit,
            Count = attack.Count,
            Damage = attack.Damage.Select(d =>
            {
                var formula = DamageFormula.ParseDamage(d.Dice, $"wild shape {attack.Name}");
                return new RollPart(formula.Dice, formula.Flat, DamageTypes.Of(d.Type));
            }).ToArray(),
            Condition = condition,
            SaveAbility = attack.SaveAbility,
            SaveDc = attack.SaveDc,
            MaxSize = attack.MaxSize,
        };
    }
}
