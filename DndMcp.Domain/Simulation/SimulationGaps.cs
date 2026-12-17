using System.Text.RegularExpressions;

namespace DndMcp.Domain.Simulation;

/// <summary>
/// Which of a monster's warnings are major gaps (Stage 2 item 2.7, U-CAL §2.7.1): a feature the simulator skips that can
/// change who wins, so the enemy fights weaker than its stat block. The caveat that names them
/// (<see cref="SimulationCaveats"/>) reads only this.
///
/// <para>
/// <b>A classifier over the warning text</b>, not a flag on <see cref="NormalizationWarning"/>: a flag would touch the
/// normalizer's sites and the serialized warnings, which the srd goldens hash. The vendored SRD text is frozen and the
/// normalizer's phrases are fixed, so the patterns below are stable, and <c>SimulationGapsTests</c> pins the per-CR-band
/// counts over every SRD monster: a change of normalizer wording fails there, not silently here.
/// </para>
/// <para>
/// <b>The kinds are lane E's strict set</b> (simplan E §3): a skipped swallow or engulf (not one simulated as its conditions
/// and damage for the rest of the fight); absorb-to-heal; petrification and death
/// glares; a feature at 0 hit points (mist form, Consume Life); summons; a caster with no spell modelled; a legendary action
/// that casts or channels and is skipped; a dropped multiattack or legendary step; fail-by-5 tiers; reactions other than
/// Parry; ongoing damage tied to no condition; a curse that stops healing (the hit point maximum drain itself is simulated); charge and pounce riders; slowing riders; imposed
/// Disadvantage or penalties; contact damage that is only partly simulated. Out, as lane E has it: spells the simulator does
/// not cast (one per "Spells not cast" list, and the legendary actions that only cast such a spell; Animate Dead inside a
/// lich's list is a spell not cast, not a summons), shapechange, ally buffs, fear auras and escalating saves.
/// </para>
/// </summary>
internal static partial class SimulationGaps
{
    /// <summary>The kinds, most consequential first: a monster's caveat names its first.</summary>
    public static class Kinds
    {
        public const string Swallow = "swallow";
        public const string Absorb = "absorb";
        public const string Petrify = "petrify";
        public const string AtZeroHp = "at_zero_hp";
        public const string Summons = "summons";
        public const string NoSpell = "no_spell";
        public const string LegendaryAction = "legendary_action";
        public const string DroppedStep = "dropped_step";
        public const string FailBy5 = "fail_by_5";
        public const string Reaction = "reaction";
        public const string OngoingDamage = "ongoing_damage";
        public const string HpDrain = "hp_drain";
        public const string Charge = "charge";
        public const string Slow = "slow";
        public const string Disadvantage = "disadvantage";
        public const string ContactDamage = "contact_damage";

        /// <summary>A feature a <c>custom_monsters</c> block lists as not modelled (Stage 3): the caller declared the gap.</summary>
        public const string Declared = "declared";

        public static readonly IReadOnlyList<string> Order =
        [
            Swallow, Absorb, Petrify, AtZeroHp, Summons, NoSpell, LegendaryAction, DroppedStep, FailBy5, Reaction, OngoingDamage,
            HpDrain, Charge, Slow, Disadvantage, ContactDamage, Declared,
        ];
    }

    /// <summary>One major gap: its kind and the feature as the caveat names it ("swallow", "fire heals it").</summary>
    public sealed record Gap(string Kind, string Feature);

    // The normalizer's sentences for a spell it does not cast (MonsterReading.Spells.cs, MonsterReading.Routines.cs).
    private const string SpellsNotCast = "Spells not cast by the simulator";

    /// <summary>The block's major gaps, one per kind, most consequential first; empty when it has none.</summary>
    public static IReadOnlyList<Gap> Classify(StatBlock block)
    {
        ArgumentNullException.ThrowIfNull(block);
        return Classify(block.Warnings, block.Spells.Count > 0);
    }

    /// <param name="warnings">One stat block's warnings (<see cref="StatBlock.Warnings"/>, or a report's <see cref="StatBlockWarnings"/>).</param>
    /// <param name="castsSpells">
    /// The block casts at least one spell (<see cref="StatBlock.Spells"/>). A Spellcasting whose every combat spell is in the
    /// "Spells not cast" list leaves a caster fighting with its weapons alone (2024 Glabrezu: its Multiattack's spell step is
    /// dropped too); the warning text cannot tell that from a caster that casts some of its spells.
    /// </param>
    public static IReadOnlyList<Gap> Classify(IReadOnlyList<NormalizationWarning> warnings, bool castsSpells)
    {
        ArgumentNullException.ThrowIfNull(warnings);
        var found = new Dictionary<string, Gap>(StringComparer.Ordinal);
        foreach (var warning in warnings)
        {
            foreach (var gap in Of(warning))
            {
                found.TryAdd(gap.Kind, gap);
            }
        }

        if (!castsSpells && warnings.Any(w => w.Where.Contains("Spellcasting", StringComparison.Ordinal) && w.Message.StartsWith(SpellsNotCast, StringComparison.Ordinal)))
        {
            found.TryAdd(Kinds.NoSpell, new Gap(Kinds.NoSpell, "spellcasting"));
        }

        return Kinds.Order.Where(found.ContainsKey).Select(k => found[k]).ToList();
    }

    private static IEnumerable<Gap> Of(NormalizationWarning warning)
    {
        var where = warning.Where;
        var message = warning.Message;
        if (warning.Code == StatBlockValues.WarningCodes.NotModelled && message.StartsWith(CustomStatBlocks.DeclaredPrefix, StringComparison.Ordinal))
        {
            // Declared by the caller (BA3): named by its trait ("trait Extract Brain"), whatever words its text holds.
            yield return new Gap(Kinds.Declared, where.StartsWith("trait ", StringComparison.Ordinal) ? where["trait ".Length..] : where);
            yield break;
        }

        if (message.StartsWith(SpellsNotCast, StringComparison.Ordinal) ||
            message.Contains("which the simulator does not cast", StringComparison.Ordinal) ||
            message.Contains("casts only spells the simulator does not cast", StringComparison.Ordinal))
        {
            yield break;
        }

        var text = where + ": " + message;
        if (text.Contains("swallow", StringComparison.OrdinalIgnoreCase) && warning.Code == StatBlockValues.WarningCodes.NotModelled &&
            !message.Contains("escape from the corpse", StringComparison.Ordinal))
        {
            // A skipped swallow (2014's behir, remorhaz, tarrasque, kraken; both editions' giant frog and toad). A swallow the
            // simulator runs as its conditions and damage for the rest of the fight (both editions' purple worm, the 2024
            // behir, kraken, remorhaz and tarrasque: "approximated") is out (lane POLISH P7, check RE4): it skips only total
            // cover, regurgitation and the escape from the corpse once the swallower dies, which leave the swallowed creature
            // inside longer, so the enemy does not fight weaker than written. That corpse line alone is not a gap either.
            yield return new Gap(Kinds.Swallow, "swallow");
        }
        else if (warning.Code == StatBlockValues.WarningCodes.NotModelled &&
                 (where.EndsWith("Engulf", StringComparison.Ordinal) || message.Contains("engulfing", StringComparison.Ordinal)))
        {
            // Not a gelatinous cube's engulf, which is simulated (its approximations are about its area and movement). The 2014
            // darkmantle's Crush "attaches by engulfing the target's head, and the target is also blinded and unable to breathe"
            // is skipped (lane POLISH P9, check RE3).
            yield return new Gap(Kinds.Swallow, "engulf");
        }

        if (AbsorbRegex().Match(message) is { Success: true } absorb)
        {
            yield return new Gap(Kinds.Absorb, $"{absorb.Groups["type"].Value} heals it");
        }

        if (text.Contains("Death Glare", StringComparison.Ordinal))
        {
            yield return new Gap(Kinds.Petrify, "Death Glare");
        }
        else if (text.Contains("petrif", StringComparison.OrdinalIgnoreCase))
        {
            yield return new Gap(Kinds.Petrify, "petrification");
        }

        if (message.Contains("turns to mist", StringComparison.Ordinal))
        {
            yield return new Gap(Kinds.AtZeroHp, "mist form");
        }
        else if (where.EndsWith("Consume Life", StringComparison.Ordinal))
        {
            // Kills a creature at 0 hit points (both editions' will-o'-wisp).
            yield return new Gap(Kinds.AtZeroHp, "Consume Life");
        }

        if (where.EndsWith("Animate Chains", StringComparison.Ordinal) || message.Contains("illusory duplicates", StringComparison.Ordinal) ||
            message.Contains("magically calls", StringComparison.Ordinal))
        {
            yield return new Gap(Kinds.Summons, "summons");
        }

        const string legendary = "legendary action ";
        if (where.StartsWith(legendary, StringComparison.Ordinal) && warning.Code == StatBlockValues.WarningCodes.NotModelled &&
            (where.EndsWith("Cast a Spell", StringComparison.Ordinal) || where.EndsWith("Channel Negative Energy", StringComparison.Ordinal)))
        {
            yield return new Gap(Kinds.LegendaryAction, "legendary " + where[legendary.Length..]);
        }

        if (warning.Code == StatBlockValues.WarningCodes.UnresolvedReference)
        {
            yield return new Gap(Kinds.DroppedStep, "a dropped step");
        }

        if (FailBy5Regex().IsMatch(message))
        {
            yield return new Gap(Kinds.FailBy5, "failing a save by 5");
        }

        if (message.StartsWith("Reactions other than Parry", StringComparison.Ordinal))
        {
            const string reaction = "reaction ";
            yield return new Gap(Kinds.Reaction, where.StartsWith(reaction, StringComparison.Ordinal) ? ReactionFeature(where[reaction.Length..], message) : "a reaction");
        }

        if (OngoingRegex().IsMatch(message))
        {
            yield return new Gap(Kinds.OngoingDamage, "ongoing damage");
        }

        if (message.Contains("hit point maximum", StringComparison.OrdinalIgnoreCase) && NoHealRegex().IsMatch(message))
        {
            // Mummy rot (both editions' mummy and mummy lord): the cursed target "can't regain hit points", which the simulator
            // does not apply. What is simulated is the drain itself (Stage 3 N5, Q1); the drain's 24-hour clock (death dog,
            // otyugh, diseased giant rat, the curse's own maximum) never ticks inside a fight, so it is no gap (FEAT-PIN P1). The diseased giant rat's no-heal says "except by magical means", and nearly all healing in a simulated fight is magical, so it is no gap either (its warning is cut before the maximum anyway).
            yield return new Gap(Kinds.HpDrain, "curse that stops healing");
        }

        if (ChargeRegex().IsMatch(message))
        {
            yield return new Gap(Kinds.Charge, "charge");
        }

        if (SlowRegex().IsMatch(message))
        {
            yield return new Gap(Kinds.Slow, "slowing");
        }

        if (DisadvantageRegex().IsMatch(message))
        {
            yield return new Gap(Kinds.Disadvantage, "Disadvantage riders");
        }

        if (message.StartsWith("Only the damage to a creature that hits it in melee", StringComparison.Ordinal))
        {
            yield return new Gap(Kinds.ContactDamage, "contact effects");
        }
    }

    /// <summary>
    /// A skipped reaction as the caveat names it: "Split reaction". The 2014 shield guardian's reaction is named Shield,
    /// which reads like the Shield spell (simulated for monsters), so it is named by what it does (lane POLISH P8, check
    /// RE6): "the guardian grants a +2 bonus to the wearer's AC".
    /// </summary>
    private static string ReactionFeature(string name, string message) =>
        name == "Shield" && message.Contains("amulet", StringComparison.Ordinal) ? "AC bonus for its amulet's wearer" : $"{name} reaction";

    // "Not simulated: fire damage heals it." (2014 and 2024 golems, shambling mound).
    [GeneratedRegex(@"\b(?<type>[a-z]+) damage heals it", RegexOptions.CultureInvariant)]
    private static partial Regex AbsorbRegex();

    [GeneratedRegex(@"fails?(?: the saving throw)? by 5 or more", RegexOptions.CultureInvariant)]
    private static partial Regex FailBy5Regex();

    // "Its save's ongoing 1d12 acid damage is tied to no condition …" (aboleth, water elemental); the infernal wounds'
    // "lose 10 (3d6) hit points at the start of each of its turns" (horned and bearded devils).
    [GeneratedRegex(@"tied to no condition|\bloses? \d+ \(\d+d\d+\) hit points at the start", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex OngoingRegex();

    // The mummy rot curse's "The cursed target can't regain hit points" (2014 Rotting Fist) and the 2024 warning's "no healing",
    // read only beside a hit point maximum (the infernal wound's and the aboleth's no-heal text are other gaps or none).
    [GeneratedRegex(@"can't regain hit points|\bno healing\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex NoHealRegex();

    // "moved 20+ feet straight toward it", "after moving 20+ feet", the bulette's "jumps at least 15 ft.".
    [GeneratedRegex(@"\bmoved \d+\+ feet|\bmoving \d+\+ feet|\bjumps at least\b", RegexOptions.CultureInvariant)]
    private static partial Regex ChargeRegex();

    [GeneratedRegex(@"\ba speed change\b|\bspeed is halved\b|can't use reactions|can't take reactions", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SlowRegex();

    [GeneratedRegex(@"\bdisadvantage it imposes\b|\ba penalty\b|\bdisadvantage on strength", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex DisadvantageRegex();
}
