using System.Globalization;
using System.Text.RegularExpressions;
using DndMcp.Domain.Core;
using DndMcp.Domain.Features;
using K = DndMcp.Domain.Simulation.StatBlockValues;
using V = DndMcp.Domain.Features.DslValues;

namespace DndMcp.Domain.Simulation;

// Actions, riders, conditions and multiattack routines of a custom block (BA1, BA4).
public static partial class CustomStatBlocks
{
    private const string EndsSave = "save";
    private const string EndsEscape = "escape";
    private const string EndsRounds = "rounds";
    private const string EndsStartOfTurn = "start_of_turn";
    private const string EndsEndOfTurn = "end_of_turn";
    private const string EndsFight = "fight";

    // "save_ends" is the community's word for save; "never", "permanent" and "until_cured" end only with the fight (X2). The
    // aliases are matched like any value (case, spaces and separators ignored) and each one read prints a "Read as:" line.
    private static readonly DslValueSet EndsValues = new("ends value", [EndsSave, EndsEscape, EndsRounds, EndsStartOfTurn, EndsEndOfTurn, EndsFight],
        new Dictionary<string, string>
        {
            ["save_ends"] = EndsSave,
            ["until_save"] = EndsSave,
            ["never"] = EndsFight,
            ["permanent"] = EndsFight,
            ["until_cured"] = EndsFight,
        });
    private static readonly DslValueSet Ranges = new("range", ["melee", "ranged", "both"]);
    private static readonly DslValueSet Slots = new("slot", [K.ActionSlots.Action, K.ActionSlots.BonusAction]);

    private const string KindToHit = "to_hit";
    private const string KindSave = "save";
    private const string KindHeal = "heal";
    private const string KindParry = "parry";
    private const string KindUse = "use";

    private static readonly string[] AttackOrSave = [KindToHit, KindSave];
    private static readonly string[] AnyButParry = [KindToHit, KindSave, KindHeal, KindUse];

    /// <summary>The action kinds each optional action field works with (BA4's "does not apply" refusals).</summary>
    private static readonly IReadOnlyDictionary<string, string[]> FieldKinds = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["damage"] = AttackOrSave,
        ["damage_type"] = AttackOrSave,
        ["riders"] = AttackOrSave,
        ["range"] = [KindToHit],
        ["charge"] = [KindToHit],
        ["drain"] = [KindToHit],
        ["area"] = [KindSave],
        ["targets"] = [KindSave],
        ["condition"] = AttackOrSave,
        ["magical"] = [KindToHit, KindSave, KindHeal],
        ["spell_level"] = [KindToHit, KindSave, KindHeal],
        ["slot"] = AnyButParry,
        ["recharge"] = AnyButParry,
        ["per_day"] = AnyButParry,
        ["legendary_cost"] = AnyButParry,
    };

    /// <summary>The fields a same-named action may give to edit the base's action instead of replacing it.</summary>
    private static readonly HashSet<string> EditFields = new(StringComparer.Ordinal)
    {
        "damage", "damage_type", "recharge", "per_day", "legendary_cost", "magical", "range", "area", "targets", "spell_level",
    };

    private sealed class ActionLists
    {
        public List<StatBlockAction> Actions { get; } = [];
        public List<StatBlockAction> Bonus { get; } = [];
        public List<StatBlockAction> Reactions { get; } = [];
        public List<StatBlockAction> Spells { get; } = [];
        public List<StatBlockAction> Legendary { get; } = [];
        public List<MultiattackRoutine> Multiattacks { get; } = [];

        /// <summary>Names of base actions a given action replaced: their warnings go.</summary>
        public HashSet<string> Replaced { get; } = new(StringComparer.OrdinalIgnoreCase);

        public IEnumerable<List<StatBlockAction>> All => [Actions, Bonus, Reactions, Spells, Legendary];
    }

    private static ActionLists BuildActions(Item it, CustomStatBlockSpec s, StatBlock? b, HashSet<string> removed, List<NormalizationWarning> warnings,
        int legendaryUses, bool legendaryGiven)
    {
        var r = new ActionLists();
        if (b is not null)
        {
            r.Actions.AddRange(b.Actions.Where(a => !removed.Contains(a.Name)));
            r.Bonus.AddRange(b.BonusActions.Where(a => !removed.Contains(a.Name)));
            r.Reactions.AddRange(b.Reactions.Where(a => !removed.Contains(a.Name)));
            r.Spells.AddRange(b.Spells.Where(a => !removed.Contains(a.Name)));
            r.Legendary.AddRange((b.Legendary?.Actions ?? []).Where(a => !removed.Contains(a.Name)));
        }

        var specs = s.Actions ?? [];
        var known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var existing in r.All.SelectMany(l => l))
        {
            known[existing.Name] = existing.Name;
        }

        var named = new string?[specs.Length];
        for (var k = 0; k < specs.Length; k++)
        {
            var actionName = specs[k]?.Name?.Trim() ?? string.Empty;
            if (actionName.Length == 0 || !DslText.IsOneLine(actionName, DslLimits.MaxBuildNameLength))
            {
                it.Add($"actions item {DslText.Number(k + 1)}: give the action a name (one line of at most {DslText.Number(DslLimits.MaxBuildNameLength)} characters).");
                continue;
            }

            var first = Array.FindIndex(named, n => string.Equals(n, actionName, StringComparison.OrdinalIgnoreCase));
            if (first >= 0)
            {
                it.Add($"actions items {DslText.Number(first + 1)} and {DslText.Number(k + 1)} are both named \"{DslText.Echo(named[first])}\"; give each action its own name.");
                continue;
            }

            named[k] = actionName;
            known[actionName] = actionName;
        }

        for (var k = 0; k < specs.Length; k++)
        {
            if (named[k] is not { } actionName)
            {
                continue;
            }

            var a = specs[k];
            var path = $"actions item {DslText.Number(k + 1)} ({DslText.Echo(actionName)})";
            var kinds = new List<string>();
            if (a.ToHit is not null) { kinds.Add(KindToHit); }
            if (a.Save is not null) { kinds.Add(KindSave); }
            if (a.Heal is not null) { kinds.Add(KindHeal); }
            if (a.Parry is not null) { kinds.Add(KindParry); }
            if (a.Use is not null) { kinds.Add(KindUse); }

            var current = r.All.Select(l => (List: l, Index: l.FindIndex(x => string.Equals(x.Name, actionName, StringComparison.OrdinalIgnoreCase)))).FirstOrDefault(x => x.Index >= 0);
            var given = GivenFields(a).ToList();
            if (kinds.Count == 0 && current.List is not null && given.Count > 0)
            {
                var edited = Edit(it, path, a, current.List[current.Index], current.List == r.Legendary, given);
                if (edited is not null)
                {
                    current.List[current.Index] = edited;
                }

                continue;
            }

            if (kinds.Count != 1)
            {
                it.Add($"{path}: give exactly one of to_hit, save, heal, parry or use.");
                continue;
            }

            var kind = kinds[0];
            var refused = false;
            foreach (var field in given)
            {
                if (FieldKinds.TryGetValue(field, out var allowed) && !allowed.Contains(kind))
                {
                    it.Add($"{path}: {field} only works on an action with {Or(allowed)}.");
                    refused = true;
                }
            }

            if (a.Recharge is not null && a.PerDay is not null)
            {
                it.Add($"{path}: give recharge or per_day, not both.");
                refused = true;
            }

            if (a.Slot is not null && a.LegendaryCost is not null)
            {
                it.Add($"{path}: give slot or legendary_cost, not both (a legendary action is used on another creature's turn).");
                refused = true;
            }

            if (a.Area is not null && a.Targets is not null)
            {
                it.Add($"{path}: give area or targets, not both.");
                refused = true;
            }

            if (refused)
            {
                continue;
            }

            var built = BuildAction(it, path, actionName, a, kind, known, warnings);
            if (built is null)
            {
                continue;
            }

            var destination = built.Slot switch
            {
                K.ActionSlots.BonusAction => r.Bonus,
                K.ActionSlots.Reaction => r.Reactions,
                K.ActionSlots.Legendary => r.Legendary,
                _ => r.Actions,
            };
            if (current.List is not null)
            {
                r.Replaced.Add(actionName);
                if (current.List == destination)
                {
                    destination[current.Index] = built;
                    continue;
                }

                current.List.RemoveAt(current.Index);
            }

            destination.Add(built);
        }

        // legendary_cost and legendary_actions go together (BA4).
        var withCost = specs.Select((a, k) => (a, k)).Where(x => x.a?.LegendaryCost is not null && named[x.k] is not null).ToList();
        if (legendaryUses == 0 && !legendaryGiven)
        {
            foreach (var (a, k) in withCost)
            {
                it.Add($"actions item {DslText.Number(k + 1)} ({DslText.Echo(named[k])}) legendary_cost needs legendary_actions on the block (uses per round, e.g. 3).");
            }
        }
        else if (legendaryGiven && r.Legendary.Count == 0)
        {
            it.Colon($"legendary_actions {DslText.Number(legendaryUses)} needs at least one action with legendary_cost.");
        }

        // A charge's follow-up runs only as an attack (to_hit) in the action or bonus_action slot.
        foreach (var owner in r.All.SelectMany(l => l))
        {
            foreach (var followUp in owner.OnHit.Where(e => e.Charge == true && e.FollowUp is not null).Select(e => e.FollowUp!).Distinct())
            {
                var target = r.Actions.Concat(r.Bonus).FirstOrDefault(x => string.Equals(x.Name, followUp, StringComparison.OrdinalIgnoreCase));
                if (target is not { Kind: K.ActionKinds.Attack })
                {
                    it.Add($"actions {owner.Name} charge follow_up \"{DslText.Echo(followUp)}\" must be an attack (to_hit) in the action or bonus_action slot, not a legendary action, reaction or heal.");
                }
            }
        }

        Multiattack(it, s, b, removed, r, known);
        return r;
    }

    private static IEnumerable<string> GivenFields(CustomActionSpec a)
    {
        if (a.Damage is not null) { yield return "damage"; }
        if (a.DamageType is not null) { yield return "damage_type"; }
        if (a.Riders is not null) { yield return "riders"; }
        if (a.Range is not null) { yield return "range"; }
        if (a.Charge is not null) { yield return "charge"; }
        if (a.Drain is not null) { yield return "drain"; }
        if (a.Area is not null) { yield return "area"; }
        if (a.Targets is not null) { yield return "targets"; }
        if (a.Condition is not null) { yield return "condition"; }
        if (a.Magical is not null) { yield return "magical"; }
        if (a.SpellLevel is not null) { yield return "spell_level"; }
        if (a.Slot is not null) { yield return "slot"; }
        if (a.Recharge is not null) { yield return "recharge"; }
        if (a.PerDay is not null) { yield return "per_day"; }
        if (a.LegendaryCost is not null) { yield return "legendary_cost"; }
    }

    private static string Or(IReadOnlyList<string> words) =>
        words.Count == 1 ? words[0] : string.Join(", ", words.Take(words.Count - 1)) + " or " + words[^1];

    // ---- one action -------------------------------------------------------------------------------------------------

    private static StatBlockAction? BuildAction(Item it, string path, string name, CustomActionSpec a, string kind, Dictionary<string, string> known,
        List<NormalizationWarning> warnings)
    {
        var slot = K.ActionSlots.Action;
        if (a.Slot is not null && Pick(it, $"{path} slot", Slots, a.Slot) is { } slotGiven)
        {
            slot = slotGiven;
        }

        var legendaryCost = 1;
        if (a.LegendaryCost is { } cost && InRange(it, $"{path} legendary_cost", cost, 1, 3))
        {
            (slot, legendaryCost) = (K.ActionSlots.Legendary, cost);
        }

        var usage = UsageOf(it, path, a);
        var failedBefore = it.Failed;
        StatBlockAction? action;
        switch (kind)
        {
            case KindToHit:
                action = BuildAttack(it, path, name, a, known, warnings);
                break;
            case KindSave:
                action = BuildSaveAction(it, path, name, a, warnings);
                break;
            case KindHeal:
                try
                {
                    action = new StatBlockAction
                    {
                        Name = name, Kind = K.ActionKinds.Heal, Slot = slot, Healing = DamageFormula.ParseDamage(a.Heal, "heal"), Text = $"{name}: it regains {a.Heal!.Trim()} hit points.",
                    };
                }
                catch (DndInputException e)
                {
                    it.Add($"{path} heal \"{DslText.Echo(a.Heal)}\": {e.Message}");
                    action = null;
                }

                break;
            case KindParry:
                action = a.Parry is { } bonus && InRange(it, $"{path} parry", bonus, 1, 10)
                    ? new StatBlockAction
                    {
                        Name = name, Kind = K.ActionKinds.Parry, Slot = K.ActionSlots.Reaction, AcBonus = bonus,
                        Text = $"{name}: it adds {DslText.Number(bonus)} to its AC against one melee attack that would hit it.",
                    }
                    : null;
                break;
            default:
                if (a.Use is { } target && known.TryGetValue(target.Trim(), out var used) && !string.Equals(used, name, StringComparison.OrdinalIgnoreCase))
                {
                    action = new StatBlockAction
                    {
                        Name = name, Kind = K.ActionKinds.UseActions, Slot = slot, Uses = [new ActionUse(used, 1)], Text = $"{name}: it uses {used}.",
                    };
                }
                else
                {
                    it.Add(Unknown($"{path} use", a.Use ?? string.Empty, known.Values, name));
                    action = null;
                }

                break;
        }

        if (action is null || it.Failed && !failedBefore)
        {
            return null;
        }

        return action with { Slot = action.Kind == K.ActionKinds.Parry ? K.ActionSlots.Reaction : slot, LegendaryCost = legendaryCost, Usage = usage };
    }

    private static UsageSpec UsageOf(Item it, string path, CustomActionSpec a)
    {
        if (a.PerDay is { } perDay)
        {
            return InRange(it, $"{path} per_day", perDay, 1, 10) ? new UsageSpec(K.UsageKinds.PerDay, Uses: perDay) : UsageSpec.AtWill;
        }

        if (a.Recharge is not null)
        {
            if (RechargeMin(a.Recharge) is { } min)
            {
                return new UsageSpec(K.UsageKinds.Recharge, RechargeMin: min);
            }

            it.Add($"{path} recharge \"{DslText.Echo(a.Recharge)}\" is not a recharge; give \"5-6\", \"6\" or \"4-6\".");
        }

        return UsageSpec.AtWill;
    }

    /// <summary>"5-6", "6", "4-6" (an en dash too): the lowest d6 roll that recharges it.</summary>
    private static int? RechargeMin(string text)
    {
        var m = Regex.Match(text.Trim().Replace('–', '-').Replace('—', '-'), @"^([2-6])(?:\s*-\s*6)?$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
        return m.Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : null;
    }

    private static string Unknown(string path, string value, IEnumerable<string> names, string self)
    {
        var candidates = names.Where(n => !string.Equals(n, self, StringComparison.OrdinalIgnoreCase)).ToList();
        var near = SimulationInput.Nearest(candidates, SimulationInput.Key(value));
        return $"{path} names \"{DslText.Echo(value)}\", which is not one of its actions" + (near is null ? string.Empty : $" (did you mean \"{near}\"?)") +
               $"; its actions are {(candidates.Count == 0 ? "none" : string.Join(", ", candidates))}.";
    }

    private static StatBlockAction? BuildAttack(Item it, string path, string name, CustomActionSpec a, Dictionary<string, string> known, List<NormalizationWarning> warnings)
    {
        if (!InRange(it, $"{path} to_hit", a.ToHit!.Value, -5, 20))
        {
            return null;
        }

        var range = "melee";
        if (a.Range is not null && Pick(it, $"{path} range", Ranges, a.Range) is { } rangeGiven)
        {
            range = rangeGiven;
        }

        var damage = Damage(it, path, a.Damage, a.DamageType);
        var onHit = new List<ActionEffect>();
        if (a.Condition is not null && BuildCondition(it, $"{path} condition", a.Condition, null, name, warnings) is { } condition)
        {
            onHit.Add(new ActionEffect { Kind = K.EffectKinds.Condition, Condition = condition });
        }

        for (var r = 0; r < (a.Riders?.Length ?? 0); r++)
        {
            var rider = a.Riders![r];
            if (rider is null)
            {
                it.Add($"{path} riders item {DslText.Number(r + 1)}: give damage with damage_type, a save, or a condition.");
                continue;
            }

            AddRider(it, $"{path} riders item {DslText.Number(r + 1)}", rider.Damage, rider.DamageType, rider.Save, rider.Condition, charge: false, null, name, onHit, warnings);
        }

        if (a.Charge is { } charge)
        {
            var followUp = (string?)null;
            if (charge.FollowUp is not null)
            {
                if (known.TryGetValue(charge.FollowUp.Trim(), out var resolved) && !string.Equals(resolved, name, StringComparison.OrdinalIgnoreCase))
                {
                    followUp = resolved;
                }
                else
                {
                    it.Add(Unknown($"{path} charge follow_up", charge.FollowUp, known.Values, name));
                }
            }

            AddRider(it, $"{path} charge", charge.Damage, charge.DamageType, charge.Save, charge.Condition, charge: true, followUp, name, onHit, warnings);
        }

        if (a.Drain is { } drain)
        {
            SaveSpec? save = drain.Save is null ? null : BuildSave(it, $"{path} drain save", drain.Save, hasDamage: false);
            string? type = null;
            if (drain.DamageType is not null)
            {
                type = Pick(it, $"{path} drain damage_type", V.DamageTypes.Set, drain.DamageType);
            }

            onHit.Add(new ActionEffect
            {
                Kind = K.EffectKinds.MaxHpReduction, Save = save, DrainType = type, HealsSource = drain.HealsSelf == true ? true : null,
            });
        }

        var spell = SpellFlags(it, path, a);
        return new StatBlockAction
        {
            Name = name,
            Kind = K.ActionKinds.Attack,
            Slot = K.ActionSlots.Action,
            AttackBonus = a.ToHit,
            Range = range == "ranged" ? K.AttackRanges.Ranged : K.AttackRanges.Melee,
            AlsoRanged = range == "both",
            Damage = damage is null ? [] : [damage],
            OnHit = onHit,
            IsSpell = spell.IsSpell,
            SpellLevel = spell.Level,
            Magical = spell.IsSpell || a.Magical == true,
            Text = $"{name}: {(range == "ranged" ? "ranged" : "melee")} attack, {Signed(a.ToHit.Value)} to hit{(damage is null ? string.Empty : $", {damage.Dice.Text} {damage.DamageType} damage")}.",
        };
    }

    private static StatBlockAction? BuildSaveAction(Item it, string path, string name, CustomActionSpec a, List<NormalizationWarning> warnings)
    {
        var damage = Damage(it, path, a.Damage, a.DamageType);
        // A second damage type (the 2024 vampire's Bite, the salamander's Constrict): a damage-only rider joins the damage rolls and
        // takes the save's on_success with them. Anything else on a save action's rider is a different shape.
        var damageRolls = new List<DamageRoll>();
        if (damage is not null)
        {
            damageRolls.Add(damage);
        }

        for (var r = 0; r < (a.Riders?.Length ?? 0); r++)
        {
            var rider = a.Riders![r];
            var riderPath = $"{path} riders item {DslText.Number(r + 1)}";
            if (rider is null || rider.Damage is null || rider.Save is not null || rider.Condition is not null)
            {
                it.Add($"{riderPath}: on a save action a rider adds a second damage type: give damage with damage_type only (put a condition in the action's own condition).");
            }
            else if (Damage(it, riderPath, rider.Damage, rider.DamageType) is { } extra)
            {
                damageRolls.Add(extra);
            }
        }

        var save = BuildSave(it, $"{path} save", a.Save!, hasDamage: damageRolls.Count > 0);
        AreaSpec? area = null;
        if (a.Area is { } areaSpec)
        {
            var shape = areaSpec.Shape is null ? null : Pick(it, $"{path} area shape", Shapes, areaSpec.Shape);
            if (areaSpec.Shape is null || areaSpec.Size is null)
            {
                it.Add($"{path} area needs shape and size, e.g. {{\"shape\": \"cone\", \"size\": 30}}.");
            }
            else if (shape is not null && InRange(it, $"{path} area size", areaSpec.Size.Value, 5, 300))
            {
                area = new AreaSpec(shape, areaSpec.Size.Value);
            }
        }

        var targets = 1;
        if (a.Targets is { } count && InRange(it, $"{path} targets", count, 1, 20))
        {
            targets = count;
        }

        ConditionEffect? condition = null;
        if (a.Condition is not null)
        {
            condition = BuildCondition(it, $"{path} condition", a.Condition, save, name, warnings);
        }

        var spell = SpellFlags(it, path, a);
        if (save is null)
        {
            return null;
        }

        return new StatBlockAction
        {
            Name = name,
            Kind = K.ActionKinds.Save,
            Slot = K.ActionSlots.Action,
            Save = save,
            Damage = damageRolls,
            Area = area,
            Targets = targets,
            Condition = condition,
            IsSpell = spell.IsSpell,
            SpellLevel = spell.Level,
            Magical = spell.IsSpell || a.Magical == true,
            Text = $"{name}: DC {DslText.Number(save.Dc)} {save.Ability} saving throw{(damage is null ? string.Empty : $", {damage.Dice.Text} {damage.DamageType} damage")}{(area is null ? string.Empty : $" in a {DslText.Number(area.Size)}-foot {area.Shape}")}.",
        };
    }

    private static (bool IsSpell, int? Level) SpellFlags(Item it, string path, CustomActionSpec a) =>
        a.SpellLevel is { } level && InRange(it, $"{path} spell_level", level, 0, 9) ? (true, level) : (false, null);

    private static string Signed(int value) => value >= 0 ? "+" + DslText.Number(value) : DslText.Number(value);

    private static DamageRoll? Damage(Item it, string path, string? dice, string? type)
    {
        if (dice is null)
        {
            if (type is not null)
            {
                it.Add($"{path}: damage_type \"{DslText.Echo(type)}\" needs damage (dice such as \"2d6+3\").");
            }

            return null;
        }

        string? canonical = null;
        if (type is null)
        {
            it.Add($"{path}: damage needs damage_type; give {Or(V.DamageTypes.Set.Values)}.");
        }
        else
        {
            canonical = Pick(it, $"{path} damage_type", V.DamageTypes.Set, type);
        }

        try
        {
            var formula = DamageFormula.ParseDamage(dice, "damage");
            return canonical is null ? null : new DamageRoll(formula, canonical);
        }
        catch (DndInputException e)
        {
            it.Add($"{path} damage \"{DslText.Echo(dice)}\": {e.Message}");
            return null;
        }
    }

    private static SaveSpec? BuildSave(Item it, string path, CustomSaveSpec s, bool hasDamage)
    {
        var ability = Pick(it, $"{path} ability", V.Abilities.Set, s.Ability);
        var ok = ability is not null;
        if (s.Dc is not { } dc)
        {
            it.Add($"{path} needs dc (1-30), e.g. {{\"ability\": \"dex\", \"dc\": 15}}.");
            ok = false;
        }
        else
        {
            ok &= InRange(it, $"{path} dc", dc, 1, 30);
        }

        var onSuccess = hasDamage ? K.OnSuccess.Half : K.OnSuccess.None;
        if (s.OnSuccess is not null)
        {
            if (Pick(it, $"{path} on_success", V.OnSuccess.Set, s.OnSuccess) is { } chosen)
            {
                onSuccess = chosen;
            }
            else
            {
                ok = false;
            }
        }

        return ok ? new SaveSpec(ability!, s.Dc!.Value, onSuccess) : null;
    }

    /// <summary>
    /// The condition an action or rider imposes. <c>ends</c> defaults to "save" when a save is in play, else "rounds" when
    /// rounds are given, else "fight". A condition the engine gives no effect (deafened) is kept with an approximated warning.
    /// </summary>
    private static string? PickEnds(Item it, string path, string? value)
    {
        var picked = Pick(it, path, EndsValues, value);
        if (picked is not null && !DslValueSet.Key(picked).Equals(DslValueSet.Key(value ?? string.Empty), StringComparison.Ordinal))
        {
            it.ReadAs($"{path} \"{DslText.Echo(value!.Trim())}\" is not an ends value; read it as \"{picked}\".");
        }

        return picked;
    }

    private static ConditionEffect? BuildCondition(Item it, string path, CustomConditionSpec c, SaveSpec? save, string actionName, List<NormalizationWarning> warnings)
    {
        var name = Pick(it, $"{path} name", ConditionNames, c.Name);
        var ends = c.Ends is null ? c.EscapeDc is not null ? EndsEscape : save is not null ? EndsSave : c.Rounds is not null ? EndsRounds : EndsFight : PickEnds(it, $"{path} ends", c.Ends);
        if (name is null || ends is null)
        {
            return null;
        }

        int? rounds = null;
        int? escapeDc = null;
        var ok = true;
        if (c.Rounds is { } roundsGiven)
        {
            ok &= InRange(it, $"{path} rounds", roundsGiven, 1, 100);
            rounds = roundsGiven;
            if (ends is not (EndsSave or EndsRounds))
            {
                it.Add($"{path} rounds works with ends \"save\" (a cap) or \"rounds\".");
                ok = false;
            }
        }

        if (c.EscapeDc is { } escapeGiven)
        {
            ok &= InRange(it, $"{path} escape_dc", escapeGiven, 1, 30);
            escapeDc = escapeGiven;
            if (ends != EndsEscape)
            {
                it.Add($"{path} escape_dc works with ends \"escape\".");
                ok = false;
            }
        }

        if (ends == EndsRounds && rounds is null)
        {
            it.Add($"{path} ends \"rounds\" needs rounds (1-100).");
            ok = false;
        }

        if (ends == EndsEscape && escapeDc is null)
        {
            it.Add($"{path} ends \"escape\" needs escape_dc (1-30), e.g. {{\"name\": \"grappled\", \"ends\": \"escape\", \"escape_dc\": 15}}.");
            ok = false;
        }

        if (ends == EndsSave && save is null)
        {
            it.Add($"{path} ends \"save\" needs a save on the same action or rider; give one, or use ends \"rounds\", \"escape\" or \"fight\".");
            ok = false;
        }

        if (!ok)
        {
            return null;
        }

        if (!K.Conditions.Mechanical.Contains(name))
        {
            warnings.Add(new NormalizationWarning(K.WarningCodes.Approximated, actionName, $"The {name} condition has no effect in the simulator."));
        }

        return new ConditionEffect
        {
            Condition = name,
            // Every Prone lasts until the target stands, whatever is said here (the engine compiles it so); store what is true.
            Duration = name == K.Conditions.Prone ? K.Durations.UntilStands : ends switch
            {
                EndsSave => K.Durations.SaveEnds,
                EndsEscape => K.Durations.UntilEscape,
                EndsRounds => K.Durations.Rounds,
                EndsStartOfTurn => K.Durations.UntilStartOfSourceTurn,
                EndsEndOfTurn => K.Durations.UntilEndOfSourceTurn,
                _ => K.Durations.Fight,
            },
            Rounds = rounds,
            EscapeDc = escapeDc,
            SaveEnds = ends == EndsSave && name != K.Conditions.Prone ? save! with { OnSuccess = K.OnSuccess.None } : null,
            EndsOnDamage = c.EndsOnDamage == true ? true : null,
        };
    }

    /// <summary>
    /// A rider on a hit. A rider (<paramref name="charge"/> false) is damage with a type, a save (with damage on a failure
    /// and/or a condition), or a condition. A charge applies on the creature's first turn only: its damage always lands, its
    /// condition behind the save when there is one; the follow-up goes on the last effect.
    /// </summary>
    private static void AddRider(Item it, string path, string? damage, string? damageType, CustomSaveSpec? save, CustomConditionSpec? condition, bool charge,
        string? followUp, string actionName, List<ActionEffect> into, List<NormalizationWarning> warnings)
    {
        const string Shape = ": give damage with damage_type, a save, or a condition.";
        var before = it.Failed;
        var roll = damage is null ? null : Damage(it, path, damage, damageType);
        var savedSpec = save is null ? null : BuildSave(it, $"{path} save", save, hasDamage: !charge && damage is not null);
        var effect = condition is null ? null : BuildCondition(it, $"{path} condition", condition, savedSpec, actionName, warnings);
        if (it.Failed && !before || damage is not null && roll is null || save is not null && savedSpec is null || condition is not null && effect is null)
        {
            return;
        }

        var made = new List<ActionEffect>();
        if (charge)
        {
            if (roll is not null)
            {
                made.Add(new ActionEffect { Kind = K.EffectKinds.Damage, Damage = [roll] });
            }

            if (savedSpec is not null && effect is null)
            {
                it.Add($"{path}: a save needs a condition it imposes; give condition, e.g. {{\"name\": \"prone\"}}.");
                return;
            }

            if (effect is not null)
            {
                made.Add(savedSpec is not null
                    ? new ActionEffect { Kind = K.EffectKinds.Save, Save = savedSpec, Condition = effect }
                    : new ActionEffect { Kind = K.EffectKinds.Condition, Condition = effect });
            }

            if (made.Count == 0)
            {
                it.Add($"{path}{Shape}");
                return;
            }

            if (followUp is not null && !made.Any(e => e.Condition?.Condition == K.Conditions.Prone))
            {
                it.Add($"{path} follow_up needs the charge to knock the target prone; give condition {{\"name\": \"prone\"}}.");
                return;
            }

            for (var i = 0; i < made.Count; i++)
            {
                made[i] = made[i] with { Charge = true, FollowUp = i == made.Count - 1 ? followUp : null };
            }
        }
        else if (savedSpec is not null)
        {
            if (roll is null && effect is null)
            {
                it.Add($"{path}{Shape}");
                return;
            }

            made.Add(new ActionEffect { Kind = K.EffectKinds.Save, Save = savedSpec, Damage = roll is null ? [] : [roll], Condition = effect });
        }
        else if (roll is not null && effect is null)
        {
            made.Add(new ActionEffect { Kind = K.EffectKinds.Damage, Damage = [roll] });
        }
        else if (effect is not null && roll is null)
        {
            made.Add(new ActionEffect { Kind = K.EffectKinds.Condition, Condition = effect });
        }
        else
        {
            it.Add($"{path}{Shape}");
            return;
        }

        into.AddRange(made);
    }

    // ---- editing a base action (S18) -------------------------------------------------------------------------------

    private static StatBlockAction? Edit(Item it, string path, CustomActionSpec a, StatBlockAction baseAction, bool legendary, List<string> given)
    {
        var refused = false;
        foreach (var field in given.Where(f => !EditFields.Contains(f)))
        {
            it.Add($"{path}: {field} needs the whole action: also give exactly one of to_hit, save, heal, parry or use to replace {baseAction.Name}.");
            refused = true;
        }

        if (a.Recharge is not null && a.PerDay is not null)
        {
            it.Add($"{path}: give recharge or per_day, not both.");
            refused = true;
        }

        if (a.LegendaryCost is not null && !legendary)
        {
            it.Add($"{path}: legendary_cost needs the whole action: {baseAction.Name} is not a legendary action of its base.");
            refused = true;
        }

        var edited = baseAction;
        if (a.Damage is not null || a.DamageType is not null)
        {
            var first = baseAction.Damage.FirstOrDefault();
            if (a.Damage is null && first is null || a.DamageType is null && first is null)
            {
                it.Add($"{path}: {baseAction.Name} has no damage to change; give both damage and damage_type.");
                refused = true;
            }
            else
            {
                var roll = Damage(it, path, a.Damage ?? first!.Dice.Text, a.DamageType ?? first!.DamageType);
                if (roll is null)
                {
                    refused = true;
                }
                else
                {
                    edited = edited with { Damage = [roll, .. baseAction.Damage.Skip(1)] };
                }
            }
        }

        if (a.PerDay is not null || a.Recharge is not null)
        {
            var usage = UsageOf(it, path, a);
            edited = edited with { Usage = usage };
        }

        if (a.LegendaryCost is { } cost)
        {
            if (InRange(it, $"{path} legendary_cost", cost, 1, 3))
            {
                edited = edited with { LegendaryCost = cost };
            }
            else
            {
                refused = true;
            }
        }

        if (a.Magical is { } magical)
        {
            edited = edited with { Magical = magical || edited.IsSpell };
        }

        if (a.SpellLevel is not null)
        {
            var spell = SpellFlags(it, path, a);
            if (spell.IsSpell)
            {
                edited = edited with { IsSpell = true, SpellLevel = spell.Level, Magical = true };
            }
            else
            {
                refused = true;
            }
        }

        if (a.Range is not null)
        {
            if (Pick(it, $"{path} range", Ranges, a.Range) is { } range)
            {
                edited = edited with { Range = range == "ranged" ? K.AttackRanges.Ranged : K.AttackRanges.Melee, AlsoRanged = range == "both" };
            }
            else
            {
                refused = true;
            }
        }

        if (a.Area is { } areaSpec)
        {
            var shape = areaSpec.Shape is null ? null : Pick(it, $"{path} area shape", Shapes, areaSpec.Shape);
            if (shape is not null && areaSpec.Size is { } size && InRange(it, $"{path} area size", size, 5, 300))
            {
                edited = edited with { Area = new AreaSpec(shape, size) };
            }
            else
            {
                if (areaSpec.Shape is null || areaSpec.Size is null)
                {
                    it.Add($"{path} area needs shape and size, e.g. {{\"shape\": \"cone\", \"size\": 30}}.");
                }

                refused = true;
            }
        }

        if (a.Targets is { } targets)
        {
            if (InRange(it, $"{path} targets", targets, 1, 20))
            {
                edited = edited with { Targets = targets };
            }
            else
            {
                refused = true;
            }
        }

        return refused ? null : edited;
    }

    // ---- multiattack ------------------------------------------------------------------------------------------------

    private static void Multiattack(Item it, CustomStatBlockSpec s, StatBlock? b, HashSet<string> removed, ActionLists r, Dictionary<string, string> known)
    {
        if (s.Multiattack is null)
        {
            if (removed.Contains("Multiattack"))
            {
                return;
            }

            // The base's routines stay, without steps that name a removed action.
            foreach (var routine in b?.Multiattacks ?? [])
            {
                var steps = routine.Steps.Where(u => !removed.Contains(u.ActionName)).ToList();
                var options = routine.Options.Where(u => !removed.Contains(u.ActionName)).ToList();
                if (steps.Count > 0 || routine.Choose > 0 && options.Count > 0)
                {
                    r.Multiattacks.Add(routine with { Steps = steps, Options = options });
                }
            }

            return;
        }

        for (var m = 0; m < s.Multiattack.Length; m++)
        {
            var path = $"multiattack item {DslText.Number(m + 1)}";
            var routine = s.Multiattack[m];
            if (routine is null || routine.Count == 0)
            {
                it.Add($"{path} is empty; give action names and counts, e.g. {{\"Claw\": 3}}.");
                continue;
            }

            var steps = new List<ActionUse>();
            foreach (var (nameGiven, count) in routine)
            {
                if (!known.TryGetValue(nameGiven.Trim(), out var resolved))
                {
                    it.Add(Unknown(path, nameGiven, known.Values, string.Empty));
                }
                else if (InRange(it, $"{path} {resolved} count", count, 1, 10))
                {
                    steps.Add(new ActionUse(resolved, count));
                }
            }

            r.Multiattacks.Add(new MultiattackRoutine { Label = m == 0 ? "Multiattack" : $"Multiattack (option {DslText.Number(m + 1)})", Steps = steps });
        }
    }
}
