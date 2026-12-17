using System.Text.Json;
using DndMcp.Domain.Core;
using V = DndMcp.Domain.Features.DslValues;

namespace DndMcp.Domain.Features;

/// <summary>
/// Turns a <see cref="BuildSpec"/> into <see cref="ResolvedBuild"/>s, one per level: the only way the DPR engine sees a
/// build.
///
/// <para>
/// <b>Validation happens once, for every level that will be evaluated</b>, before anything is resolved: stage 1
/// (<see cref="BuildSpecValidator"/>, level-independent), then stage 2 on the compiled build (step values covered at every
/// active level, then the per-level rules). The first stage that finds problems throws them as ONE
/// <see cref="DndInputException"/> (up to five listed); later stages would only report consequences of them. So a level
/// curve over 1–20 either fails up front or resolves all 20 levels; it never fails at level 14 after doing the work for
/// 13.
/// </para>
/// <para>
/// <b>Sugar is expanded here, edition-aware</b>, so the engine never sees a fighting style: <c>gwf</c> becomes the
/// edition's remap on two-handed or versatile melee weapon attacks (2014 reroll 1–2 once; 2024 1–2 count as 3),
/// <c>archery</c> a +2 to-hit part on ranged weapon attacks (not with to_hit.total, and not on a thrown weapon, which is
/// a melee weapon thrown: javelin, dagger, handaxe), <c>dueling</c> a +2 damage part on melee weapon attacks without
/// Two-Handed, thrown ones included (not while the build makes an offhand attack, since Dueling needs no other weapon),
/// <c>twf</c> the ability modifier on offhand attacks. A preset is expanded first (<see cref="BuildPresets"/>).
/// </para>
/// <para>
/// <b>Defaults the rules would not pick are noted, not changed</b> (contract §3.3): to_hit.ability defaults to Str and
/// ability_to_damage to true for every attack, so a ranged or finesse weapon attack with a better Dex, a spell attack,
/// and a spell attack that adds its modifier to damage by default (or twice, beside an Agonizing Blast-style bonus) each
/// get a note saying what to give instead.
/// </para>
/// </summary>
public static class BuildResolver
{
    /// <summary>The build at one level. Validates for that level only.</summary>
    /// <param name="subject">What the build is, for the error's first words: "build", "baseline", "variant".</param>
    /// <exception cref="DndInputException">The spec is not valid at that level; every problem found (up to five) is listed.</exception>
    /// <param name="use">Which engine the build is for; the simulator allows what one DPR turn cannot (see <see cref="BuildUse"/>).</param>
    public static ResolvedBuild Resolve(BuildSpec spec, int level, RulingsSpec? rulings = null, string subject = "build", BuildUse use = BuildUse.Dpr) =>
        Resolve(spec, [level], rulings, subject, use)[0];

    /// <summary>
    /// The build at each of <paramref name="levels"/> (in the order given); with no levels, at the spec's own level.
    /// Validation covers all of them first.
    /// </summary>
    /// <exception cref="DndInputException">A level outside 1–20, or the spec is not valid at some level.</exception>
    public static IReadOnlyList<ResolvedBuild> Resolve(
        BuildSpec spec, IReadOnlyList<int>? levels, RulingsSpec? rulings = null, string subject = "build", BuildUse use = BuildUse.Dpr) =>
        Resolve(spec, levels, rulings, subject, use, ItemNames.Positional);

    /// <summary>
    /// The same, naming items in messages by <paramref name="names"/>: a baseline + feature merge names each item in the
    /// list the model wrote it in (<see cref="FeatureMerge.MergeWithOrigins"/>), and its <c>Read as:</c> lines cover only
    /// the feature's items, named after <paramref name="readAsSubject"/> (default <paramref name="subject"/>): the
    /// baseline's were said when it was resolved on its own.
    /// </summary>
    internal static IReadOnlyList<ResolvedBuild> Resolve(
        BuildSpec spec, IReadOnlyList<int>? levels, RulingsSpec? rulings, string subject, BuildUse use, ItemNames names, string? readAsSubject = null)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var (filled, readAs) = WithOnlyAttackForExtraAttacks(spec, readAsSubject ?? subject, names);
        var (compiled, evaluated) = Compile(filled, levels, subject, use, names);
        var resolvedRulings = ResolvedRulings.From(rulings);
        return evaluated
            .Select(level => ResolveLevel(compiled, level, resolvedRulings))
            .Select(build => readAs.Count == 0 ? build : build with { Notes = [.. readAs, .. build.Notes], InputNotes = readAs })
            .ToList();
    }

    /// <summary>
    /// An extra_attack that names no attack, in a build with exactly one attack, makes that attack (contract Stage 1, 1.5:
    /// haiku twice wrote Action Surge without one, beside a single Longsword, and lost a call to the refusal). There is
    /// nothing else it could mean, so it is read so, and a <c>Read as: </c> line, naming the item as the refusal would,
    /// says so. Only in resolution, which balance_dpr, balance_compare and balance_simulate share (a feature merged into a
    /// one-attack build too: <see cref="FeatureMerge"/> checks it with the attack filled in); <see cref="Validate"/> (a
    /// stored sim_profile's check) still refuses, so a stored build always says what it means.
    /// </summary>
    private static (BuildSpec Spec, IReadOnlyList<string> ReadAs) WithOnlyAttackForExtraAttacks(BuildSpec spec, string subject, ItemNames names)
    {
        if (spec.Preset is not null || OnlyAttack(spec.Attacks) is not { } only || spec.Modifiers is not { Count: > 0 } modifiers ||
            !modifiers.Any(NamesNoAttack))
        {
            return (spec, []);
        }

        // One line per repair (contract Stage 1 §3.1): in a merged build, a baseline item's line came with the baseline,
        // and a second one named "variant modifiers item 1" or "feature baseline modifiers item 1" (review F-S2).
        var readAs = new List<string>();
        for (var i = 0; i < modifiers.Count; i++)
        {
            var reference = ItemRef.Of(new ModifierRef(i + 1, V.Kinds.ExtraAttack, modifiers[i]?.Name));
            if (NamesNoAttack(modifiers[i]) && !names.FromBaseline(reference))
            {
                readAs.Add($"Read as: {subject} {names.One(reference)} names no attack; used its only attack, \"{DslText.Echo(only)}\".");
            }
        }

        return (spec with { Modifiers = WithOnlyAttack(modifiers, only) }, readAs);
    }

    /// <summary>The name of the one attack in <paramref name="attacks"/>, trimmed, or null when there is not exactly one named attack.</summary>
    internal static string? OnlyAttack(IReadOnlyList<AttackSpec>? attacks) =>
        attacks is [{ Name: { } only }] && !string.IsNullOrWhiteSpace(only) ? only.Trim() : null;

    /// <summary><paramref name="modifiers"/> with every extra_attack that names no attack making <paramref name="only"/>; the rest as given.</summary>
    internal static IReadOnlyList<ModifierSpec> WithOnlyAttack(IReadOnlyList<ModifierSpec> modifiers, string only) =>
        modifiers.Select(m => NamesNoAttack(m) ? WithAttack(m, only) : m).ToList();

    private static bool NamesNoAttack(ModifierSpec? modifier) =>
        modifier is not null && V.Kinds.Set.TryMatch(modifier.Kind, out var kind) && kind == V.Kinds.ExtraAttack && string.IsNullOrWhiteSpace(modifier.Attack);

    // The modifier with attack set: a copy through its own JSON (the binding options), so every other field, step values
    // included, is exactly as given.
    private static ModifierSpec WithAttack(ModifierSpec modifier, string attack)
    {
        var json = JsonSerializer.SerializeToNode(modifier, DslJson.Options)!.AsObject();
        json["attack"] = attack;
        return json.Deserialize<ModifierSpec>(DslJson.Options)!;
    }

    /// <summary>
    /// Validates the spec for <paramref name="levels"/> (default: its own level) without resolving it: the check
    /// <c>balance_compare</c> runs on the baseline before merging a feature into it.
    /// </summary>
    /// <exception cref="DndInputException">Every problem found, up to five, in one message.</exception>
    public static void Validate(BuildSpec spec, IReadOnlyList<int>? levels = null, string subject = "build", BuildUse use = BuildUse.Dpr) =>
        Compile(spec, levels, subject, use, ItemNames.Positional);

    /// <summary>
    /// Whether the build changes with level beyond its proficiency bonus: a step value with two or more steps, a
    /// from_level/until_level, or cantrip scaling (a preset's included). The level-curve output warns when a build that
    /// does not is evaluated at many levels.
    /// </summary>
    /// <exception cref="DndInputException">The spec fails level-independent validation.</exception>
    public static bool ScalesWithLevel(BuildSpec spec) => CompileStructure(spec, "build", ItemNames.Positional).ScalesWithLevel;

    private static (CompiledBuild Build, IReadOnlyList<int> Levels) Compile(
        BuildSpec spec, IReadOnlyList<int>? levels, string subject, BuildUse use, ItemNames names)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var compiled = CompileStructure(spec, subject, names, use);
        var evaluated = levels is { Count: > 0 } ? levels : [compiled.Level];
        var outside = evaluated.Where(l => l is < DslLimits.MinLevel or > DslLimits.MaxLevel).Distinct().ToList();
        if (outside.Count > 0)
        {
            throw new DndInputException(
                $"levels: {string.Join(", ", outside.Select(DslText.Number))} {(outside.Count == 1 ? "is not a character level" : "are not character levels")}; " +
                $"levels are {DslLimits.MinLevel} to {DslLimits.MaxLevel}.");
        }

        var input = new BuildLevels(compiled, evaluated, use, names);
        DslProblems.ThrowIfAny(DslProblems.Messages(StepCoverageValidator.Instance.Validate(input)), subject);
        DslProblems.ThrowIfAny(DslProblems.Messages(BuildLevelValidator.Instance.Validate(input)), subject);
        return (compiled, evaluated);
    }

    // The refusal for a build with no attack, in a simulation: the likelier meaning is a stone (X3), which is no creature.
    private static readonly string ObjectAdvice = "; " + Simulation.CustomStatBlocks.ObjectClause("entry") + ".";

    private static CompiledBuild CompileStructure(BuildSpec spec, string subject, ItemNames names, BuildUse use = BuildUse.Dpr)
    {
        var problems = DslProblems.Messages(BuildSpecValidator.Instance.Validate(names.Attach(spec)));
        if (use == BuildUse.Simulation)
        {
            problems = [.. problems.Select(m => m.StartsWith("a build needs at least one attack", StringComparison.Ordinal) && m.EndsWith('.') ? m[..^1] + ObjectAdvice : m)];
        }

        DslProblems.ThrowIfAny(problems, subject);
        return CompiledBuild.Compile(BuildPresets.Expand(spec));
    }

    internal static ResolvedBuild ResolveLevel(CompiledBuild build, int level, ResolvedRulings rulings)
    {
        var context = new LevelContext(build, level);
        var attacks = context.Attacks.Select(context.ResolveAttack).ToList();

        return new ResolvedBuild
        {
            Name = build.Name,
            Edition = build.Edition,
            Level = level,
            ProficiencyBonus = context.ProficiencyBonus,
            Abilities = context.Abilities,
            FightingStyle = build.FightingStyle,
            Attacks = attacks,
            Riders = context.OfKind(V.Kinds.ExtraDamage).Select(context.ResolveRider).ToList(),
            ExtraAttacks = context.OfKind(V.Kinds.ExtraAttack).Select(context.ResolveExtraAttack).ToList(),
            SaveEffects = context.OfKind(V.Kinds.SaveEffect).Select(context.ResolveSaveEffect).ToList(),
            ConditionsOnHit = context.OfKind(V.Kinds.ConditionOnHit).Select(context.ResolveConditionOnHit).ToList(),
            AdvantageSources = context.OfKind(V.Kinds.Advantage)
                .Select(m => new ResolvedAdvantageSource(m.Ref, m.Mode!, m.Rate, context.Names(m)))
                .ToList(),
            PowerAttacks = context.OfKind(V.Kinds.PowerAttack)
                .Select(m => new ResolvedPowerAttack(m.Ref, m.Penalty, m.Bonus, m.Policy!, context.Names(m)))
                .ToList(),
            DamageRerolls = context.OfKind(V.Kinds.RerollDamageTakeBest)
                .Select(m => new ResolvedDamageReroll(m.Ref, m.Policy!, m.UseValue, context.Names(m)))
                .ToList(),
            Remaps = context.Remaps(),
            SetupCosts = context.Modifiers.Where(m => m.Setup is not null).Select(m => new ResolvedSetupCost(m.Ref, m.Setup!)).ToList(),
            Defensive = context.Modifiers.Where(m => V.Kinds.Defensive.Contains(m.Kind))
                .Select(m => new ResolvedDefensive(m.Ref, m.Kind, m.Amount?.At(level).Resolve(context.ProficiencyBonus, context.Abilities), m.DamageType, context.Resource(m)))
                .ToList(),
            Heals = context.OfKind(V.Kinds.Heal).Select(context.ResolveHeal).ToList(),
            Rulings = rulings,
            ScalesWithLevel = build.ScalesWithLevel,
            Notes = context.Notes(attacks),
        };
    }

    /// <summary>Everything about one build at one level that more than one resolution step reads.</summary>
    private sealed class LevelContext
    {
        private const string GwfStyleLabel = "Great Weapon Fighting (fighting style)";
        private const int FightingStyleBonus = 2;

        private readonly CompiledBuild _build;
        private readonly int _level;
        private readonly Dictionary<int, IReadOnlyList<CompiledAttack>> _filters;

        public LevelContext(CompiledBuild build, int level)
        {
            _build = build;
            _level = level;
            ProficiencyBonus = build.ProficiencyBonusAt(level);
            Abilities = build.AbilitiesAt(level);
            Attacks = build.ActiveAttacks(level);
            Modifiers = build.ActiveModifiers(level);
            _filters = Modifiers.ToDictionary(m => m.Number, m => build.AttacksFor(m, level));
        }

        public int ProficiencyBonus { get; }

        public ResolvedAbilities Abilities { get; }

        public IReadOnlyList<CompiledAttack> Attacks { get; }

        public IReadOnlyList<CompiledModifier> Modifiers { get; }

        private bool HasOffhand => Attacks.Any(a => a.Offhand);

        private int CantripMultiplier => V.Cantrips.Multiplier(_level);

        public IEnumerable<CompiledModifier> OfKind(string kind) => Modifiers.Where(m => m.Kind == kind);

        public IReadOnlyList<string> Names(CompiledModifier modifier) => _filters[modifier.Number].Select(a => a.Name).ToList();

        public ResolvedResource? Resource(CompiledModifier modifier) =>
            modifier.Resource is { } resource ? new ResolvedResource(resource.Uses.At(_level), resource.Per) : null;

        private int Amount(CompiledModifier modifier) => modifier.Amount?.At(_level).Resolve(ProficiencyBonus, Abilities) ?? 0;

        private IEnumerable<CompiledModifier> Applying(string kind, CompiledAttack attack) =>
            OfKind(kind).Where(m => _filters[m.Number].Contains(attack));

        public ResolvedAttack ResolveAttack(CompiledAttack attack)
        {
            var modifier = Abilities.Modifier(attack.Ability);
            var multiplier = attack.Cantrip is null ? 1 : CantripMultiplier;
            var damage = attack.Damage.At(_level);

            var remaps = BuildLevelValidator.GreatWeaponFightingSources(_build, attack, _level);
            var remapModifier = Applying(V.Kinds.DamageDieRemap, attack).FirstOrDefault(m => V.Remaps.IsGreatWeaponFighting(m.Remap!));
            var (weaponRemap, remapSource) = remaps.Count == 0
                ? ((string?)null, (string?)null)
                : remapModifier is not null
                    ? (remapModifier.Remap, remapModifier.Label)
                    : (V.Remaps.GreatWeaponFighting(_build.Edition), GwfStyleLabel);

            return new ResolvedAttack
            {
                Number = attack.Number,
                Name = attack.Name,
                Count = attack.Count.At(_level) * (attack.Cantrip == V.Cantrips.Beams ? multiplier : 1),
                Action = attack.Action,
                Ability = attack.Ability,
                AbilityModifier = modifier,
                ToHitParts = ToHitParts(attack, modifier),
                ToHitDice = Applying(V.Kinds.ToHit, attack)
                    .Where(m => m.Dice is not null)
                    .Select(m => new NamedDice(m.Label, m.Dice!.At(_level)))
                    .ToList(),
                CritMin = Applying(V.Kinds.CritRange, attack).Select(m => m.Min!.At(_level)).Append(20).Min(),
                Lucky = Applying(V.Kinds.Lucky, attack).Any(),
                ElvenAccuracy = Applying(V.Kinds.ElvenAccuracy, attack).Any(),
                Damage = attack.Cantrip == V.Cantrips.Dice ? damage.ScaleDice(multiplier) : damage,
                DamageType = attack.DamageType,
                DamageParts = DamageParts(attack, modifier),
                Properties = attack.Properties,
                Offhand = attack.Offhand,
                Mastery = attack.Mastery,
                MasterySaveDc = 8 + ProficiencyBonus + modifier,
                WeaponRemap = weaponRemap,
                WeaponRemapSource = remapSource,
                ElementalAdeptTypes = Applying(V.Kinds.DamageDieRemap, attack)
                    .Where(m => m.Remap == V.Remaps.ElementalAdept)
                    .Select(m => m.DamageType!)
                    .Distinct()
                    .ToList(),
                IgnoresCover = Applying(V.Kinds.IgnoreCover, attack).Any(),
                Cantrip = attack.Cantrip,
                CantripMultiplier = multiplier,
            };
        }

        private List<NamedValue> ToHitParts(CompiledAttack attack, int abilityModifier)
        {
            var parts = new List<NamedValue>();
            if (attack.ToHitTotal is { } total)
            {
                parts.Add(new NamedValue("to_hit total", total));
            }
            else
            {
                if (attack.Ability != V.Abilities.None)
                {
                    parts.Add(new NamedValue(V.Abilities.Display(attack.Ability), abilityModifier));
                }

                if (attack.Proficient)
                {
                    parts.Add(new NamedValue("proficiency", ProficiencyBonus));
                }

                if (attack.ToHitBonus != 0)
                {
                    parts.Add(new NamedValue("bonus", attack.ToHitBonus));
                }

                if (TakesArchery(attack))
                {
                    parts.Add(new NamedValue(V.FightingStyles.Display(V.FightingStyles.Archery), FightingStyleBonus));
                }
            }

            parts.AddRange(Applying(V.Kinds.ToHit, attack)
                .Where(m => m.Amount is not null)
                .Select(m => new NamedValue(m.Label, Amount(m))));
            return parts;
        }

        private List<DamagePart> DamageParts(CompiledAttack attack, int abilityModifier)
        {
            var parts = new List<DamagePart>();
            if (attack.Ability != V.Abilities.None)
            {
                var label = V.Abilities.Display(attack.Ability);
                if (attack.Offhand && _build.FightingStyle == V.FightingStyles.Twf)
                {
                    parts.Add(new DamagePart($"{label} ({V.FightingStyles.Display(V.FightingStyles.Twf)})", abilityModifier, DamagePartSources.Ability));
                }
                else if (attack.AbilityToDamage ?? !attack.Offhand)
                {
                    parts.Add(new DamagePart(label, abilityModifier, DamagePartSources.Ability));
                }
                else if (attack.Offhand && abilityModifier < 0)
                {
                    // The offhand attack adds no ability modifier "unless that modifier is negative" (both editions).
                    parts.Add(new DamagePart(label, abilityModifier, DamagePartSources.Ability));
                }
            }

            if (TakesDueling(attack))
            {
                parts.Add(new DamagePart(V.FightingStyles.Display(V.FightingStyles.Dueling), FightingStyleBonus, DamagePartSources.Dueling));
            }

            parts.AddRange(Applying(V.Kinds.BonusDamage, attack)
                .Select(m => new DamagePart(m.Label, Amount(m), DamagePartSources.BonusDamage, m.AttackActionOnly)));
            return parts;
        }

        // Archery: "ranged weapons" (a thrown weapon is a melee weapon thrown; the dart is given without thrown).
        private bool TakesArchery(CompiledAttack attack) =>
            _build.FightingStyle == V.FightingStyles.Archery && attack.IsRanged && attack.IsWeapon && !attack.IsThrownMeleeWeapon &&
            attack.ToHitTotal is null;

        // Dueling: "a melee weapon in one hand and no other weapons", thrown melee weapons included.
        private bool TakesDueling(CompiledAttack attack) =>
            _build.FightingStyle == V.FightingStyles.Dueling && attack.IsWeapon && (attack.IsMelee || attack.IsThrownMeleeWeapon) &&
            !attack.Properties.Contains(V.Properties.TwoHanded) && !HasOffhand;

        public ResolvedRider ResolveRider(CompiledModifier modifier) => new()
        {
            Source = modifier.Ref,
            Damage = (modifier.Dice?.At(_level) ?? DamageFormula.Zero).Plus(DamageFormula.Constant(Amount(modifier))),
            DamageType = modifier.DamageType,
            When = modifier.When!,
            Policy = modifier.Policy!,
            UseValue = modifier.UseValue,
            CritDoubles = modifier.CritDoubles && modifier.When is V.When.EveryHit or V.When.FirstHitPerTurn,
            AttackActionOnly = modifier.AttackActionOnly,
            ActionCost = modifier.ActionCost,
            Resource = Resource(modifier),
            Concentration = modifier.Concentration,
            Attacks = Names(modifier),
        };

        public ResolvedExtraAttack ResolveExtraAttack(CompiledModifier modifier) => new()
        {
            Source = modifier.Ref,
            Attack = modifier.Attack!,
            Count = modifier.Count!.At(_level),
            Action = modifier.Action!,
            Trigger = modifier.Trigger!,
            TriggerProbability = modifier.TriggerProbability,
            Resource = Resource(modifier),
            Concentration = modifier.Concentration,
        };

        public ResolvedSaveEffect ResolveSaveEffect(CompiledModifier modifier)
        {
            var multiplier = modifier.Cantrip ? CantripMultiplier : 1;
            var dice = modifier.Dice?.At(_level).ScaleDice(multiplier);
            var damage = dice is null && modifier.Amount is null
                ? null
                : (dice ?? DamageFormula.Zero).Plus(DamageFormula.Constant(Amount(modifier)));
            var (dc, parts) = Dc(modifier, modifier.DcAbility!);
            var elementalAdept = OfKind(V.Kinds.DamageDieRemap)
                .Where(m => m.Remap == V.Remaps.ElementalAdept && m.DamageType == modifier.DamageType)
                .Select(m => m.DamageType!)
                .Distinct()
                .ToList();

            return new ResolvedSaveEffect
            {
                Source = modifier.Ref,
                Ability = modifier.Ability!,
                Dc = dc,
                DcParts = parts,
                Damage = damage,
                DamageType = modifier.DamageType,
                OnSuccess = modifier.OnSuccess!,
                Targets = modifier.Targets ?? (modifier.Shape is { } shape ? V.Shapes.Targets(shape, modifier.Size!.Value) : 1),
                Shape = modifier.Shape,
                Size = modifier.Size,
                Magical = modifier.Magical,
                Condition = modifier.Condition,
                Duration = modifier.Duration,
                ActionCost = modifier.ActionCost!,
                Resource = Resource(modifier),
                Concentration = modifier.Concentration,
                CantripMultiplier = multiplier,
                IsCantrip = modifier.Cantrip,
                DcAbility = modifier.Dc is null ? modifier.DcAbility : null,
                ElementalAdeptTypes = elementalAdept,
            };
        }

        public ResolvedHeal ResolveHeal(CompiledModifier modifier) => new()
        {
            Source = modifier.Ref,
            Healing = (modifier.Dice?.At(_level) ?? DamageFormula.Zero).Plus(DamageFormula.Constant(Amount(modifier))),
            ActionCost = modifier.ActionCost!,
            Targets = modifier.Targets ?? 1,
            SelfOnly = modifier.SelfOnly,
            Resource = Resource(modifier),
        };

        public ResolvedConditionOnHit ResolveConditionOnHit(CompiledModifier modifier) => new()
        {
            Source = modifier.Ref,
            Condition = modifier.Condition!,
            Ability = modifier.Ability!,
            Dcs = _filters[modifier.Number]
                .Select(attack =>
                {
                    var (dc, parts) = Dc(modifier, modifier.DcAbility ?? attack.Ability);
                    return new AttackDc(attack.Name, dc, parts);
                })
                .ToList(),
            When = modifier.When!,
            Duration = modifier.Duration,
            Policy = modifier.Policy!,
            UseValue = modifier.UseValue,
            Magical = modifier.Magical,
            Resource = Resource(modifier),
            Concentration = modifier.Concentration,
        };

        // A given DC as is; otherwise 8 + proficiency bonus + the ability's modifier (+ dc_bonus).
        private (int Dc, IReadOnlyList<NamedValue> Parts) Dc(CompiledModifier modifier, string ability)
        {
            if (modifier.Dc is { } given)
            {
                return (given, [new NamedValue("given", given)]);
            }

            List<NamedValue> parts =
            [
                new("base", 8),
                new("proficiency", ProficiencyBonus),
                new(V.Abilities.Display(ability), Abilities.Modifier(ability)),
            ];
            if (modifier.DcBonus != 0)
            {
                parts.Add(new NamedValue("dc_bonus", modifier.DcBonus));
            }

            return (parts.Sum(p => p.Value), parts);
        }

        public IReadOnlyList<ResolvedRemap> Remaps()
        {
            var remaps = new List<ResolvedRemap>();
            if (_build.FightingStyle == V.FightingStyles.Gwf)
            {
                remaps.Add(new ResolvedRemap(
                    GwfStyleLabel, null, V.Remaps.GreatWeaponFighting(_build.Edition), null,
                    Attacks.Where(a => a.TakesGreatWeaponFighting).Select(a => a.Name).ToList()));
            }

            remaps.AddRange(OfKind(V.Kinds.DamageDieRemap).Select(m => new ResolvedRemap(m.Label, m.Ref, m.Remap!, m.DamageType, Names(m))));
            return remaps;
        }

        public IReadOnlyList<string> Notes(IReadOnlyList<ResolvedAttack> attacks)
        {
            var notes = new List<string>();
            var level = DslText.Number(_level);

            var mastered = attacks.Where(a => a.Mastery is not null).ToList();
            if (_build.Edition == V.Editions.E2014 && mastered.Count > 0)
            {
                notes.Add(
                    $"Weapon masteries are a 2024 rule; {string.Join(", ", mastered.Select(a => $"{a.Name}'s {a.Mastery}"))} " +
                    "is used as given on this 2014 build.");
            }

            foreach (var modifier in OfKind(V.Kinds.PowerAttack).Where(_ => _build.Edition == V.Editions.E2024))
            {
                notes.Add(
                    $"{modifier.Label}: 2024 has no -5/+10 power attack (the 2024 Great Weapon Master and Sharpshooter dropped it); " +
                    "it is used as given on this 2024 build.");
            }

            foreach (var modifier in OfKind(V.Kinds.DamageDieRemap).Where(m => V.Remaps.IsGreatWeaponFighting(m.Remap!) && m.Remap != V.Remaps.GreatWeaponFighting(_build.Edition)))
            {
                notes.Add($"{modifier.Label}: {modifier.Remap} is the other edition's Great Weapon Fighting; it is used as given on this {_build.Edition} build.");
            }

            StyleNotes(notes, level);

            foreach (var attack in Attacks.Where(a => a.PartsBesideTotal))
            {
                notes.Add($"{attack.Name}: to_hit total {DslText.Number(attack.ToHitTotal!.Value)} is the whole attack bonus; its proficient and bonus are ignored.");
            }

            foreach (var modifier in Modifiers.Where(m => ModifierFields.Takes(m.Kind, "attacks") && _filters[m.Number].Count == 0))
            {
                notes.Add($"{modifier.Label} ({modifier.Kind}) applies to no attack active at level {level}.");
            }

            foreach (var modifier in Modifiers.Where(m => V.Kinds.Defensive.Contains(m.Kind)))
            {
                notes.Add($"{modifier.Label} ({modifier.Kind}) is defensive: kept for the simulator, it does not change damage dealt.");
            }

            foreach (var modifier in OfKind(V.Kinds.Heal))
            {
                notes.Add($"{modifier.Label} (heal) is healing: kept for the simulator (balance_simulate), it does not change damage dealt.");
            }

            AbilityNotes(notes);

            foreach (var modifier in OfKind(V.Kinds.SaveEffect).Where(m => m.Condition is not null && !V.Conditions.IsMechanical(m.Condition)))
            {
                notes.Add($"{modifier.Label}: {modifier.Condition} is shown as a label; nothing here models its effect.");
            }

            foreach (var modifier in OfKind(V.Kinds.DamageDieRemap).Where(m => m.Remap == V.Remaps.ElementalAdept))
            {
                notes.Add(
                    $"{modifier.Label}: only Elemental Adept's 1-counts-as-2 is modelled; for its \"ignore resistance\" part, leave " +
                    $"{modifier.DamageType} out of the target's resistances.");
            }

            return notes;
        }

        private void StyleNotes(List<string> notes, string level)
        {
            var thrown = Attacks.Where(a => a.IsThrownMeleeWeapon).Select(a => a.Name).ToList();
            switch (_build.FightingStyle)
            {
                case V.FightingStyles.Gwf when !Attacks.Any(a => a.TakesGreatWeaponFighting):
                    notes.Add($"fighting_style gwf applies to no attack at level {level}: it needs a melee weapon attack with two-handed or versatile.");
                    break;
                case V.FightingStyles.Archery:
                    if (!Attacks.Any(TakesArchery))
                    {
                        if (Attacks.Any(a => a.IsRanged && a.IsWeapon && !a.IsThrownMeleeWeapon))
                        {
                            notes.Add("fighting_style archery is not added to attacks with to_hit total (the total is the whole bonus).");
                        }
                        else if (thrown.Count == 0)
                        {
                            notes.Add($"fighting_style archery applies to no attack at level {level}: it needs a ranged weapon attack.");
                        }
                    }

                    if (thrown.Count > 0)
                    {
                        notes.Add(
                            $"fighting_style archery is not added to {string.Join(", ", thrown)}: a thrown weapon is taken to be a melee " +
                            "weapon, and Archery is for ranged weapons. A dart is a ranged weapon: leave out thrown to give it Archery.");
                    }

                    break;
                case V.FightingStyles.Dueling when HasOffhand:
                    notes.Add("fighting_style dueling is not applied: Dueling needs no other weapon, and this build makes an offhand attack.");
                    break;
                case V.FightingStyles.Dueling when !Attacks.Any(TakesDueling):
                    notes.Add($"fighting_style dueling applies to no attack at level {level}: it needs a melee weapon (thrown ones included) without two-handed.");
                    break;
                case V.FightingStyles.Dueling:
                    notes.Add("Dueling's +2 assumes the weapon is held in one hand and no other weapon is wielded.");
                    var thrownDueling = Attacks.Where(a => a.IsThrownMeleeWeapon && TakesDueling(a)).Select(a => a.Name).ToList();
                    if (thrownDueling.Count > 0)
                    {
                        notes.Add(
                            $"Dueling's +2 is added to thrown {string.Join(", ", thrownDueling)}: a thrown melee weapon is still a melee weapon " +
                            "(a dart is a ranged weapon: leave out thrown if it should not take Dueling).");
                    }

                    break;
                case V.FightingStyles.Twf when !HasOffhand:
                    notes.Add($"fighting_style twf changes nothing at level {level}: no attack is offhand.");
                    break;
            }
        }

        /// <summary>
        /// Attacks whose ability defaults the rules would not pick (contract §3.3 keeps the defaults; these say what to give
        /// instead): a ranged or finesse weapon on the default Str while Dex is higher; a spell attack on the default Str
        /// while a casting ability is higher; a spell attack that adds its modifier to damage only by default, or adds it
        /// twice beside a bonus_damage of the same ability (Eldritch Blast with Agonizing Blast).
        /// </summary>
        private void AbilityNotes(List<string> notes)
        {
            var str = Abilities.Modifier(V.Abilities.Str);
            var dex = Abilities.Modifier(V.Abilities.Dex);
            foreach (var attack in Attacks)
            {
                var finesse = attack.Properties.Contains(V.Properties.Finesse);
                if (!attack.AbilityGiven && attack.IsWeapon && dex > str)
                {
                    if (finesse)
                    {
                        notes.Add(
                            $"{attack.Name} is a finesse weapon but uses Str {Signed(str)} (the default) while Dex is {Signed(dex)}; Finesse " +
                            "may use Dex for attack and damage: give to_hit {\"ability\": \"dex\"}.");
                    }
                    else if (attack.IsRanged && !attack.Properties.Contains(V.Properties.Thrown))
                    {
                        notes.Add(
                            $"{attack.Name} is a ranged weapon attack but uses Str {Signed(str)} (the default) while Dex is {Signed(dex)}; ranged " +
                            "weapon attacks use Dex: give to_hit {\"ability\": \"dex\"}.");
                    }
                }

                if (!attack.IsSpell)
                {
                    continue;
                }

                if (!attack.AbilityGiven && new[] { V.Abilities.Int, V.Abilities.Wis, V.Abilities.Cha }.Any(a => Abilities.Modifier(a) > str))
                {
                    notes.Add(
                        $"{attack.Name} is a spell attack but uses Str (the default); a spell attack uses the spellcasting ability: give " +
                        "to_hit ability int, wis or cha.");
                }

                var modifier = Abilities.Modifier(attack.Ability);
                var addsAbility = attack.Ability != V.Abilities.None && (attack.AbilityToDamage ?? !attack.Offhand) && !attack.Offhand && modifier != 0;
                if (!addsAbility)
                {
                    continue;
                }

                var display = V.Abilities.Display(attack.Ability);
                if (attack.AbilityToDamage is null)
                {
                    notes.Add(
                        $"{attack.Name}: a spell attack, so {display} {Signed(modifier)} is added to its damage only because ability_to_damage " +
                        "defaults to true. Most spell attacks add no modifier (Fire Bolt, Eldritch Blast): give ability_to_damage false; " +
                        "Spiritual Weapon does add it.");
                }

                foreach (var bonus in Applying(V.Kinds.BonusDamage, attack).Where(m => m.Amount?.At(_level).Reference == attack.Ability))
                {
                    notes.Add(
                        $"{attack.Name} adds {display} twice: its own modifier (ability_to_damage) and {bonus.Label}. Give ability_to_damage " +
                        "false.");
                }
            }
        }

        private static string Signed(int value) => value >= 0 ? $"+{DslText.Number(value)}" : DslText.Number(value);
    }
}
