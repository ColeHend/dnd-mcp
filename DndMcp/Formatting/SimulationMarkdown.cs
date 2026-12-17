using System.Globalization;
using System.Text;
using DndMcp.Domain.Simulation;
using DndMcp.Formatting.Srd;

namespace DndMcp.Formatting;

/// <summary>
/// Renders a <see cref="SimulationReport"/> for <c>balance_simulate</c>: the headline first (P(party wins) with its 95%
/// interval, a member dead or left dying, defeat, draw, rounds, then up to three caveats), the meta line with who starts
/// how, then the per-combatant table, the comparison when asked, what the stat blocks leave out, the policies and
/// assumptions, the seed with how to reproduce the result, and the replayed fight last.
///
/// <para>
/// <b>Bounded.</b> A typical result (a party of four against a few kinds of monster) stays under 8,000 characters and
/// every result under <see cref="MaxChars"/> (24,000; about 6,000 tokens, well under Claude Code's 10,000-token warning).
/// Lists that grow with the fight are capped and say how many they leave out (warnings per stat block and stat blocks
/// shown, resources per combatant, notes), and the replay log gets what room is left, cut at a line with its summary kept
/// whole: the outcome of the replayed fight is never the part that is lost. <c>SimulateOutputSizeTests</c> pins both
/// ceilings, the second with the largest fight the limits allow.
/// </para>
/// <para>
/// <b>Probabilities never round onto 0% or 100%</b> unless exact (<see cref="BalanceMarkdownText.Percent"/>): "the party
/// wins 100%" after 9,996 wins in 10,000 reads as a certainty the dice never gave. Every fight-level proportion carries
/// its Wilson interval, and the rounds and the comparison's differences their CLT intervals, so a model comparing two runs
/// can tell a difference from noise; the per-combatant figures have none (<see cref="SimulationReport"/> says why).
/// </para>
/// </summary>
internal static partial class SimulationMarkdown
{
    /// <summary>The ceiling on any result, replay log included (about 6,000 tokens).</summary>
    public const int MaxChars = 24_000;

    /// <summary>Warnings shown per stat block before "and N more".</summary>
    public const int MaxWarningsPerBlock = 4;

    /// <summary>Stat blocks whose warnings are listed; the rest are named with their counts.</summary>
    public const int MaxWarningBlocks = 6;

    /// <summary>Resources shown per combatant before "and N more".</summary>
    public const int MaxResources = 6;

    /// <summary>Resource lines (combatants) shown before the rest are summarised.</summary>
    public const int MaxResourceLines = 12;

    /// <summary>Notes bullets shown: the Read as lines (never cut) first, then resolution notes in the room left.</summary>
    public const int MaxNotes = 8;

    /// <summary>
    /// The assumptions' room. The simulator's general lines come first and the party archetypes' own (about 700 characters
    /// each) last, so a party of many distinct archetypes loses only the tail of those, with a count; the general rules of
    /// the fight are always shown.
    /// </summary>
    public const int MaxAssumptionsChars = 6_000;

    /// <summary>Entries named per side in the title.</summary>
    private const int MaxTitleEntries = 3;

    // Room the replay needs beyond its log: the heading, the fence and the cut note.
    private const int ReplayOverhead = 400;

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <param name="seedGiven">The caller passed the seed (the reproduce hint then says the same call repeats it).</param>
    /// <param name="notes">How the monsters were found (forms, another edition's stat block), from the host's lookup.</param>
    public static string Format(SimulationReport report, bool seedGiven, IReadOnlyList<string> notes) => Format(report, seedGiven, notes, reserve: 0);

    /// <summary>
    /// <c>balance_simulate {encounter}</c>'s result: the encounter's notes block (<see cref="EncounterNotes"/>), then the
    /// report, which fits in what the block leaves of <see cref="MaxChars"/>, so the whole result never passes it. A report
    /// shorter than that room is the same text it would be alone, so an encounter's report still equals its explicit
    /// call's byte for byte.
    /// </summary>
    /// <param name="campaignSlug">The campaign the encounter belongs to.</param>
    /// <param name="fromState">The run resumes the live fight.</param>
    public static string FormatEncounter(
        SimulationReport report, bool seedGiven, IReadOnlyList<string> notes, Repository.Campaign.Combat.EncounterSimulation simulation, string campaignSlug,
        bool fromState)
    {
        var block = EncounterNotes(simulation, campaignSlug, fromState);
        return block + Format(report, seedGiven, notes, reserve: block.Length);
    }

    // The report within MaxChars − reserve. The reserve is an EncounterNotes block, at most MaxEncounterNotesChars by
    // construction, so the report always keeps at least seven eighths of the room; and the room the call's Read as lines
    // take after the result (ResultRoom: at most six short lines), so the whole result, those lines included, stays within
    // MaxChars (Stage 1 review F-H1).
    private static string Format(SimulationReport report, bool seedGiven, IReadOnlyList<string> notes, int reserve)
    {
        ArgumentNullException.ThrowIfNull(report);
        var max = MaxChars - Math.Clamp(reserve, 0, MaxEncounterNotesChars) - Math.Min(ResultRoom.Reserved, MaxChars / 8);
        var blocks = new List<string?>
        {
            Title(report) + "\n\n" + Headline(report),
            Meta(report, seedGiven),
            Combatants(report),
            Resources(report),
            Compare(report),
            Warnings(report),
            Policies(report),
            Assumptions(report),
            Notes(report.InputNotes, report.RunNotes, notes),
            SeedLine(report, seedGiven),
        };

        var main = SrdMarkdownText.Blocks(blocks);
        if (report.ReplayLog is not { } log || report.ReplayIteration is not { } iteration)
        {
            return Cap(main + "\n", max);
        }

        var room = max - main.Length - ReplayOverhead;
        return Cap(main + "\n\n" + Replay(iteration, report, log, room) + "\n", max);
    }

    /// <summary>
    /// The most an encounter's notes block takes (<see cref="EncounterNotes"/>), whatever the encounter holds: its notes are
    /// cut with a count past it, and a single note longer than <see cref="MaxEncounterNoteChars"/> (forty neutral names in one
    /// line) is excerpted. Without the bound a long block would leave the report too little room, and the result would pass
    /// the cap.
    /// </summary>
    public const int MaxEncounterNotesChars = 3_000;

    /// <summary>The longest one note of the block prints (<see cref="MaxEncounterNotesChars"/>); a longer one ends with "…".</summary>
    public const int MaxEncounterNoteChars = 600;

    // Room the block keeps for its last line ("- … and 1,234 more notes.") and its closing blank line.
    private const int EncounterNotesTail = 64;

    /// <summary>
    /// The block <c>balance_simulate {encounter}</c> prints BEFORE the report (contract §6.11): which fight it is, and what
    /// only the encounter form says (who was left out and the fix, the neutral and left combatants omitted, where the party
    /// came from, what the live state holds that the simulation cannot). It is its own <c># </c> section so the report
    /// that follows (from <c># Fight simulation: </c>) is byte for byte the report of the equivalent explicit call (the same
    /// seed and entries, the sheet-seeded members as <c>character</c> entries): nothing only the encounter knows may reach
    /// that report, and a reader (or a test) drops this block to compare the two. Two forms have no explicit equal, and the
    /// block says so instead of claiming one: <paramref name="fromState"/> (no call carries a live state) and a fight in a
    /// lair (balance_simulate takes no lair, so the same entries given explicitly fight outside it, with other legendary
    /// counts and other numbers; contract §6.11 pins a lair encounter in the encounter form only). A claim the explicit
    /// call cannot keep would send the model after a report no call it can make reproduces.
    /// </summary>
    /// <param name="campaignSlug">The campaign the encounter belongs to.</param>
    /// <param name="fromState">The run resumes the live fight.</param>
    public static string EncounterNotes(Repository.Campaign.Combat.EncounterSimulation simulation, string campaignSlug, bool fromState)
    {
        ArgumentNullException.ThrowIfNull(simulation);
        var text = new StringBuilder();
        text.Append(Invariant, $"# Encounter \"{Campaign.CampaignMarkdownText.Excerpt(OneLine(simulation.EncounterName), 200)}\" as a simulation\n\n");
        var how = fromState
            ? "resumed from its live state (HP, conditions, concentration, uses left, the turn)"
            : "as a fresh fight from its combatants";
        text.Append(Invariant, $"{campaignSlug} · {simulation.Status} · {simulation.Edition} rules{(simulation.Lair ? " · in a lair" : string.Empty)} · {how}. ");

        // A fresh fight out of a lair has an explicit form (its entries, the same seed: contract §6.11). A resumed one has
        // none, since no explicit call carries a live state; nor has a lair fight, since balance_simulate takes no lair (the
        // explicit call with the same entries fights outside it and reports other numbers). The claim is made only where it
        // holds.
        text.Append(
            fromState
                ? "No explicit call can resume a fight, so this report has no explicit form; the same call with the same seed repeats it. These notes are this encounter's own.\n"
                : simulation.Lair
                    ? "No explicit call can put a fight in a lair, so this report has no explicit form; the same call with the same seed repeats it. These notes are this encounter's own.\n"
                    : "The report below is the one an explicit call with the same entries and seed gives; these notes are this encounter's own.\n");
        if (simulation.Notes.Count == 0)
        {
            text.Append("\nEvery combatant of the encounter is in the fight below.\n\n");
            return text.ToString();
        }

        text.Append('\n');
        var shown = 0;
        foreach (var note in simulation.Notes)
        {
            var line = "- " + Campaign.CampaignMarkdownText.Excerpt(OneLine(note), MaxEncounterNoteChars) + "\n";
            if (text.Length + line.Length > MaxEncounterNotesChars - EncounterNotesTail)
            {
                break;
            }

            text.Append(line);
            shown++;
        }

        if (shown < simulation.Notes.Count)
        {
            text.Append(Invariant, $"- … and {Plural(simulation.Notes.Count - shown, "more note", "more notes")}.\n");
        }

        return text.Append('\n').ToString();
    }

    private static string OneLine(string text) => text.ReplaceLineEndings(" ").Trim();

    /// <summary>
    /// The last line of defence for <see cref="MaxChars"/>: every section is capped on its own, but 40 entries with
    /// 80-character names make a table and a replay summary long enough to pass it together. Cut at a line, close an open
    /// code fence, and say so; the headline, at the top, is never what is cut.
    /// </summary>
    private static string Cap(string text, int max)
    {
        if (text.Length <= max)
        {
            return text;
        }

        const string Note = "\n*[Cut to keep the result readable: {0} more characters not shown. Fewer entries, shorter names or no replay fit whole.]*\n";
        var cut = text.LastIndexOf('\n', max - 300);
        var kept = text[..cut];
        var fence = kept.Split('\n').Count(l => l.StartsWith("```", StringComparison.Ordinal)) % 2 == 1 ? "\n```" : string.Empty;
        return kept + fence + "\n" + string.Format(Invariant, Note, Number(text.Length - cut));
    }

    private static string Title(SimulationReport report)
    {
        var party = report.Combatants.Where(c => c.Side == "party").ToList();
        var enemies = report.Combatants.Where(c => c.Side != "party").ToList();
        return $"# Fight simulation: {Side(party)} vs {Side(enemies)}";

        static string Side(IReadOnlyList<CombatantReport> side)
        {
            var named = side.Take(MaxTitleEntries).Select(c => c.Count > 1 ? $"{c.Name} ×{c.Count.ToString(Invariant)}" : c.Name);
            var more = side.Count > MaxTitleEntries ? $" and {Plural(side.Count - MaxTitleEntries, "more entry", "more entries")}" : string.Empty;
            return string.Join(", ", named) + more;
        }
    }

    /// <summary>
    /// The outcome lines (contract Stage 1, 1.4, D4). The fight ends the moment a side has nobody above 0 HP, so a wipe
    /// leaves its members dying, not dead, and their death saves are never rolled: "a party member dies 4%" beside a 100%
    /// defeat reads as a 4% death risk (sonnet P09). So the line after the win rate leads with the fights in which a
    /// party member dies or is left dying, with each part beside it, and defeat says what it means at the table: every PC
    /// at 0 HP, a TPK unless the enemies leave. The caveats (<see cref="SimulationReport.Caveats"/>) close the block, where a
    /// model reads before it quotes a figure.
    /// </summary>
    private static string Headline(SimulationReport report)
    {
        var fights = Number(report.Iterations);
        var dying = report.AnyPartyDying.Count == 0
            ? "."
            : $" · left dying {Percent(report.AnyPartyDying.Estimate)} ({Interval(report.AnyPartyDying)}).\n" +
              "*Left dying: at 0 HP and not stable when the fight stopped; their death saves are not rolled.*";
        var caveats = report.Caveats.Count == 0 ? string.Empty : "\n" + string.Join("\n", report.Caveats);
        return
            $"**The party wins {Percent(report.PartyWins.Estimate)}** of {fights} fights ({Every(report.PartyWins)}95% CI {Interval(report.PartyWins)}).\n" +
            $"A party member dies or is left dying: {Percent(report.AnyPartyDeadOrDying.Estimate)} ({Interval(report.AnyPartyDeadOrDying)}) · " +
            $"dies {Percent(report.AnyPartyDeath.Estimate)} ({Interval(report.AnyPartyDeath)}){dying}\n" +
            $"Party defeated (every PC at 0 HP: a TPK unless the enemies leave) {Percent(report.PartyDefeated.Estimate)} ({Interval(report.PartyDefeated)}) · " +
            $"draw at round {report.RoundCap.ToString(Invariant)} {Percent(report.Draw.Estimate)} ({Interval(report.Draw)}).\n" +
            $"Rounds: mean {Decimal(report.Rounds.Mean.Mean, 2)} (95% CI {Decimal(report.Rounds.Mean.Low, 2)}–{Decimal(report.Rounds.Mean.High, 2)}), " +
            $"median {Number(report.Rounds.P50)}, 90th percentile {Number(report.Rounds.P90)}." + Sensitivity(report) + caveats;
    }

    /// <summary>
    /// The sensitivity line (Stage 2 item 2.8, D6), under the rounds and above the caveats: the same fights with the enemies
    /// on the other targeting policy, so a model can tell a result that rests on how the enemies pick targets (12 Goblin
    /// Warriors against a level 3 party: 48% with spread, 18% with focus fire) from one that does not. A skipped pass is
    /// always said, with what leaves room for it: it is skipped only when the run used more than half the work budget, so
    /// that needs no second test here (lane POLISH P12, check RE1: re-counting the run's work from the report missed a
    /// resumed fight's placeholder creatures, and a skip near the edge went unsaid).
    /// </summary>
    private static string Sensitivity(SimulationReport report)
    {
        if (report.Sensitivity is not { } other)
        {
            return string.Empty;
        }

        var enemies = other.EnemyPolicy == SimulationValues.Targeting.FocusFire ? "enemies on focus fire" : "enemies spreading their attacks";
        if (other.Skipped)
        {
            return $"\nSensitivity ({enemies}) skipped: it would exceed the work limit; fewer fights or a lower round_cap leave room.";
        }

        return $"\nWith {enemies} (the same fights): the party wins {Percent(other.PartyWins.Estimate)} (95% CI {Interval(other.PartyWins)}).";
    }

    // "all 10,000; " / "none; ": a whole-run result is exact for these fights, and the interval says what it means beyond them.
    private static string Every(Proportion proportion) =>
        proportion.Total == 0 ? string.Empty
        : proportion.Count == proportion.Total ? $"all {Number(proportion.Total)}; "
        : proportion.Count == 0 ? "none; "
        : string.Empty;

    private static string Meta(SimulationReport report, bool seedGiven)
    {
        var parts = new List<string>
        {
            $"{report.Edition} rules",
            $"{Number(report.Iterations)} fights",
            $"round cap {report.RoundCap.ToString(Invariant)}",
            report.EnemyHp == SimulationValues.EnemyHp.Roll ? "enemy HP rolled" : "enemy HP average",
            report.Surprise switch
            {
                SimulationValues.Surprise.Party => "the party is surprised",
                SimulationValues.Surprise.Enemies => "the enemies are surprised",
                _ => "no surprise",
            },
        };

        if (report.MagicWeapons is { } magicWeapons)
        {
            parts.Add($"party magic weapons {magicWeapons}");
        }

        if (report.Precision is { } precision)
        {
            parts.Add(report.PrecisionReached == true
                ? $"precision ±{Percent(precision)} reached (±{Percent(report.PartyWins.HalfWidth)})"
                : $"precision ±{Percent(precision)} not reached in {Number(report.Iterations)} fights (±{Percent(report.PartyWins.HalfWidth)}){WorkLimit(report)}");
        }

        parts.Add($"seed {Seed(report.Seed)}{(seedGiven ? string.Empty : " (random)")}");

        // Who starts how (contract Stage 1, 1.4, C04): a result read as "who wins from here" must say whether it began here.
        return "*" + string.Join(" · ", parts) + "*\n" + report.Start;
    }

    /// <summary>
    /// Why precision mode stopped short of 100,000 fights, when it did: the next batch would have passed the work limit
    /// (<see cref="SimulationReport.PrecisionMaxFights"/>). Without it, "not reached in 20,000 fights" reads as a fight
    /// limit of 20,000, and nothing says that a lower round cap would buy more fights.
    /// </summary>
    private static string WorkLimit(SimulationReport report)
    {
        if (report.PrecisionMaxFights is not { } most || most >= SimulationLimits.MaxIterations)
        {
            return string.Empty;
        }

        var combatants = Plural(report.Combatants.Sum(c => c.Count), "combatant", "combatants");
        var cap = report.RoundCap.ToString(Invariant);
        return report.Compare is null
            ? $", the most the work limit allows for {combatants} to round cap {cap}; a lower round cap or fewer combatants allow more"
            : $", the most the work limit allows for {combatants} to round cap {cap} with compare; a lower round cap, fewer combatants " +
              "or no compare allow more";
    }

    private static string Combatants(SimulationReport report)
    {
        var rows = report.Combatants.Select(c => (IReadOnlyList<string>)
        [
            c.Count > 1 ? $"{c.Name} ×{c.Count.ToString(Invariant)}" : c.Name,
            c.Side == "party" ? "party" : "enemy",
            c.Source,
            c.ArmorClass.ToString(Invariant),
            Decimal(c.MaxHp, 1),
            Percent(c.DroppedToZero.Estimate),
            c.DeathSaves || c.Side == "party" ? Percent(c.DeadAtEnd.Estimate) : "—",
            c.DeathSaves ? Percent(c.DyingAtEnd.Estimate) : "—",
            $"{Decimal(c.HpLost.Mean, 1)} ({Number(c.HpLostP50)} / {Number(c.HpLostP90)})",
            $"{Decimal(c.DamageDealt.Mean, 1)} ({Decimal(c.DamageDealtEffective.Mean, 1)})",
            $"{Decimal(c.DamageTaken.Mean, 1)} ({Decimal(c.DamageTakenEffective.Mean, 1)})",
            Decimal(c.Kills.Mean, 2),
        ]);

        // "The rest die at 0 HP" is untrue of a monster that regenerates from 0 HP (a troll is down until its turn), so the
        // note leaves it out when one fights (contract Stage 1, 1.4, C05). "Dying at end" is said here only when the
        // headline's "Left dying" note, which defines it, is not printed (plan D13: a typical result stays under 8,000).
        var restDie = report.Combatants.Any(c => c.RegeneratesFromZero) ? string.Empty : " (the rest die at 0 HP)";
        var dying = report.AnyPartyDying.Count == 0 ? "Dying at end: at 0 HP and not stable. " : string.Empty;
        return "### Per combatant\n\n" +
               "Per creature per fight; copies of an entry are pooled and share one initiative roll. Damage is after resistances; " +
               $"(effective): the HP removed. Dead at end: every party member and whatever makes death saves{restDie}. " +
               $"{dying}Kills: a death from failed death saves or stopped regeneration counts for no one.\n\n" +
               SrdMarkdownText.Table(
                   ["Combatant", "Side", "From", "AC", report.Resumed ? "HP at start" : "HP", "Dropped to 0", "Dead at end", "Dying at end", "HP lost mean (p50 / p90)", "Damage dealt (effective)", "Damage taken (effective)", "Kills"],
                   rows);
    }

    private static string? Resources(SimulationReport report)
    {
        var lines = new List<string>();
        foreach (var c in report.Combatants)
        {
            var items = ResourceItems(c.Resources);
            if (c.LegendaryResistanceSpent is { } lr)
            {
                items.Add($"Legendary Resistance {Decimal(lr, 2)} used");
            }

            if (c.LegendaryActions is { } legendary)
            {
                items.Add($"legendary actions {Decimal(legendary, 2)} taken");
            }

            if (items.Count == 0)
            {
                continue;
            }

            var shown = string.Join(" · ", items.Take(MaxResources));
            var more = items.Count > MaxResources ? $" · and {Plural(items.Count - MaxResources, "more", "more")}" : string.Empty;
            lines.Add($"- **{c.Name}**{(c.Count > 1 ? " (each)" : string.Empty)}: {shown}{more}");
        }

        if (lines.Count == 0)
        {
            return null;
        }

        var body = string.Join("\n", lines.Take(MaxResourceLines));
        if (lines.Count > MaxResourceLines)
        {
            body += $"\n- … and {Plural(lines.Count - MaxResourceLines, "more combatant", "more combatants")} with limited resources.";
        }

        return "### Resources used per fight (mean)\n\n" + body;
    }

    /// <summary>
    /// A creature's resources as items: each limited use on its own ("Action Surge 0.97 of 1", "Fire Breath 1.80" for a
    /// recharge, which has no fixed number), and its spell pools together as one item where the first was (Stage 2 item
    /// R2.5): "spell slots used 1st 1.20 of 4, 2nd 0.80 of 3; Mystic Arcanum 6th 1.00 of 1". A caster's nine slot levels
    /// as nine items filled the line's room and pushed its other resources past the cap.
    /// </summary>
    private static List<string> ResourceItems(IReadOnlyList<ResourceUsage> resources)
    {
        var items = new List<string>();
        var slots = new List<string>();
        var arcana = new List<string>();
        var at = -1;
        foreach (var usage in resources)
        {
            var pool = SpellPool().Match(usage.Name);
            if (!pool.Success)
            {
                items.Add($"{usage.Name} {Used(usage)}");
                continue;
            }

            at = at < 0 ? items.Count : at;
            (pool.Groups["kind"].Value == "slot" ? slots : arcana).Add($"{Ordinal(int.Parse(pool.Groups["level"].Value, Invariant))} {Used(usage)}");
        }

        if (at >= 0)
        {
            var parts = new List<string>();
            if (slots.Count > 0)
            {
                parts.Add("spell slots used " + string.Join(", ", slots));
            }

            if (arcana.Count > 0)
            {
                parts.Add("Mystic Arcanum " + string.Join(", ", arcana));
            }

            items.Insert(at, string.Join("; ", parts));
        }

        return items;

        static string Used(ResourceUsage usage) =>
            usage.Available > 0 ? $"{Decimal(usage.MeanUsed, 2)} of {usage.Available.ToString(Invariant)}" : Decimal(usage.MeanUsed, 2);
    }

    // The simulator names a slot pool "spell slots (slot:3)" and a warlock's arcanum "Mystic Arcanum (arcanum:6)" after their keys.
    [System.Text.RegularExpressions.GeneratedRegex(@"^(?:spell slots \((?<kind>slot):(?<level>\d)\)|Mystic Arcanum \((?<kind>arcanum):(?<level>\d)\))$")]
    private static partial System.Text.RegularExpressions.Regex SpellPool();

    private static string Ordinal(int level) => level switch
    {
        1 => "1st",
        2 => "2nd",
        3 => "3rd",
        _ => $"{level.ToString(Invariant)}th",
    };

    private static string? Compare(SimulationReport report)
    {
        if (report.Compare is not { } compare)
        {
            return null;
        }

        var rows = new List<IReadOnlyList<string>>
        {
            new[]
            {
                "Party wins",
                $"{Percent(compare.BaselineWins.Estimate)} ({Interval(compare.BaselineWins)})",
                $"{Percent(compare.VariantWins.Estimate)} ({Interval(compare.VariantWins)})",
                Points(compare.WinDifference),
            },
            new[]
            {
                "A party member dies",
                $"{Percent(compare.BaselineAnyDeath.Estimate)} ({Interval(compare.BaselineAnyDeath)})",
                $"{Percent(compare.VariantAnyDeath.Estimate)} ({Interval(compare.VariantAnyDeath)})",
                Points(compare.AnyDeathDifference),
            },
            new[]
            {
                "Rounds (mean)",
                Decimal(compare.BaselineRounds.Mean, 2),
                Decimal(compare.VariantRounds.Mean, 2),
                $"{Signed(compare.RoundsDifference.Mean, 2)} ({Signed(compare.RoundsDifference.Low, 2)} to {Signed(compare.RoundsDifference.High, 2)})",
            },
        };

        // Beside the deaths whenever either run left a member dying: a feature that ends fights sooner leaves the fallen
        // fewer rounds to fail their death saves, so "a party member dies" alone reads as lives saved. Led, as the headline
        // is, by dead or dying (review pins.4): the table's first death row was the figure D4 says understates the risk.
        var dying = compare.BaselineAnyDying.Count + compare.VariantAnyDying.Count > 0;
        if (dying)
        {
            rows.Insert(2, new[]
            {
                "A party member is left dying",
                $"{Percent(compare.BaselineAnyDying.Estimate)} ({Interval(compare.BaselineAnyDying)})",
                $"{Percent(compare.VariantAnyDying.Estimate)} ({Interval(compare.VariantAnyDying)})",
                Points(compare.AnyDyingDifference),
            });
            rows.Insert(1, new[]
            {
                "A party member dies or is left dying",
                $"{Percent(compare.BaselineAnyDeadOrDying.Estimate)} ({Interval(compare.BaselineAnyDeadOrDying)})",
                $"{Percent(compare.VariantAnyDeadOrDying.Estimate)} ({Interval(compare.VariantAnyDeadOrDying)})",
                Points(compare.AnyDeadOrDyingDifference),
            });
        }

        return $"### Compare: {compare.MemberName} (party entry {compare.Member.ToString(Invariant)}) with {compare.Feature}\n\n" +
               $"The same {Number(report.Iterations)} fights (the same dice) without and with the feature; the difference is " +
               "paired fight by fight (95% CI), so it resolves far smaller changes than two separate runs could. The headline " +
               "above is the fight without the feature.\n\n" +
               SrdMarkdownText.Table(["Per fight", "Without", "With", "Difference (95% CI)"], rows) +
               (dying
                   ? "\n\n*Read the deaths with the dying: the dying's death saves are not rolled, and a feature that ends fights " +
                     "sooner leaves them fewer rounds to fail, so fewer deaths beside more left dying is not lives saved.*"
                   : string.Empty);
    }

    // "+1.3 points (+0.9 to +1.7)": a paired difference of two proportions, in percentage points.
    private static string Points(MeanEstimate difference) =>
        $"{Signed(difference.Mean * 100, 2)} points ({Signed(difference.Low * 100, 2)} to {Signed(difference.High * 100, 2)})";

    private static string? Warnings(SimulationReport report)
    {
        if (report.Warnings.Count == 0)
        {
            return null;
        }

        var text = new StringBuilder("### What the simulation leaves out\n\n");
        // Short on purpose (plan D13: the tightest typical result has little room left once every lane's text is in).
        // rules_get refuses a custom ref, so its pointer goes when every warned block, the "Also warned" ones too, is a custom one (Stage 3 BB9, CA3).
        var listed = report.Warnings.Take(MaxWarningBlocks).ToList();
        var pointer = report.Warnings.All(b => CustomStatBlocks.IsCustomRef(b.Ref))
            ? string.Empty
            : " (rules_get format \"combatant\" shows one whole)";
        text.Append(Invariant, $"Per stat block{pointer}:\n");
        foreach (var block in listed)
        {
            var distinct = block.Warnings.DistinctBy(w => (w.Where, w.Message)).ToList();
            text.Append(Invariant, $"\n**{block.Name}** (`{block.Ref}`, {(block.Side == "party" ? "party" : "enemies")}):\n");
            foreach (var warning in distinct.Take(MaxWarningsPerBlock))
            {
                text.Append(Invariant, $"- {warning.Where}: {warning.Message}\n");
            }

            if (distinct.Count > MaxWarningsPerBlock)
            {
                text.Append(Invariant, $"- … and {Plural(distinct.Count - MaxWarningsPerBlock, "more", "more")}.\n");
            }
        }

        if (report.Warnings.Count > MaxWarningBlocks)
        {
            var rest = report.Warnings.Skip(MaxWarningBlocks)
                .Select(b => $"{b.Name} ({b.Warnings.Count.ToString(Invariant)})");
            text.Append(Invariant, $"\nAlso warned: {string.Join(", ", rest)}.\n");
        }

        return text.ToString().TrimEnd();
    }

    private static string Policies(SimulationReport report) =>
        // A row that names something no creature in this fight has is left out (Stage 3 S6); the JSON keeps it.
        "### Policies\n\n" + string.Join("\n", report.Policies.Where(p => !report.IdlePolicies.Contains(p.Name)).Select(p => $"- {p.Name} {p.Value}: {p.Meaning}"));

    private static string Assumptions(SimulationReport report)
    {
        var text = new StringBuilder("### Assumptions\n\n");
        var shown = 0;
        // A general line that says nothing about this fight is left out (plan D13); the report's JSON keeps it.
        var idle = report.IdleAssumptions.ToHashSet(StringComparer.Ordinal);
        var assumptions = report.Assumptions.Where(a => !idle.Contains(a)).ToList();
        foreach (var assumption in assumptions)
        {
            // A line with a shorter form prints that instead (Stage 3 S6); the JSON keeps the whole line.
            var line = "- " + (report.ShortAssumptions.TryGetValue(assumption, out var shorter) ? shorter : assumption) + "\n";
            if (shown > 0 && text.Length + line.Length > MaxAssumptionsChars)
            {
                break;
            }

            text.Append(line);
            shown++;
        }

        if (shown < assumptions.Count)
        {
            text.Append(
                $"- … and {Plural(assumptions.Count - shown, "more assumption", "more assumptions")} (the party archetypes' own " +
                "simplifications, listed last); a fight with fewer distinct archetypes shows them.\n");
        }

        return text.ToString().TrimEnd();
    }

    /// <summary>
    /// The notes: first every line on how the input was read (<see cref="SimulationReport.InputNotes"/>, each "Read as: …",
    /// contract Stage 1 §3.1), never capped, because a model that does not see how its call was read reports the wrong
    /// fight; then the run's own notes (<see cref="SimulationReport.RunNotes"/>: the solo note, Stage 2 item 2.7), also never
    /// capped; then the host's resolution notes in the room <see cref="MaxNotes"/> leaves, with a count of the rest.
    /// </summary>
    private static string? Notes(IReadOnlyList<string> inputNotes, IReadOnlyList<string> runNotes, IReadOnlyList<string> notes)
    {
        IReadOnlyList<string> first = [.. inputNotes, .. runNotes];
        if (first.Count == 0 && notes.Count == 0)
        {
            return null;
        }

        var room = Math.Max(0, MaxNotes - first.Count);
        var lines = first.Concat(notes.Take(room)).Select(n => "- " + n);
        var more = notes.Count > room ? $"\n- … and {Plural(notes.Count - room, "more note", "more notes")}." : string.Empty;
        return "### Notes\n\n" + string.Join("\n", lines) + more;
    }

    // How to repeat the run. A drawn seed is below 2^53 (SimulateTools.RandomSeed), so it is printed as the JSON number the
    // schema takes and any client passes it back exactly (fix F1, U10: a quoted one was refused by the integer-only schema,
    // and a 64-bit number came back rounded).
    private static string SeedLine(SimulationReport report, bool seedGiven) =>
        seedGiven
            ? $"Seed {Seed(report.Seed)} (given): the same call gives this result again, fight for fight."
            : $"Seed {Seed(report.Seed)} (drawn at random): pass \"seed\": {Seed(report.Seed)} with the same arguments to " +
              "reproduce this result exactly.";

    /// <summary>
    /// The replayed fight in a text block, within <paramref name="room"/> characters: the event lines are cut at a line
    /// when they do not fit, and the summary (from "Summary of fight") is always kept whole.
    /// </summary>
    private static string Replay(int iteration, SimulationReport report, string log, int room)
    {
        var at = log.LastIndexOf("Summary of fight ", StringComparison.Ordinal);
        var events = at >= 0 ? log[..at] : log;
        var summary = at >= 0 ? log[at..] : string.Empty;
        var eventRoom = Math.Max(0, room - summary.Length);
        string? cutNote = null;
        if (events.Length > eventRoom)
        {
            var cut = eventRoom <= 0 ? 0 : events.LastIndexOf('\n', Math.Max(0, eventRoom - 1));
            var kept = cut <= 0 ? string.Empty : events[..(cut + 1)];
            cutNote = $"… {Number(events.Length - kept.Length)} more characters of this fight's events are not shown, to keep the " +
                      "result readable; the summary below is complete.\n";
            events = kept;
        }

        var outcome = report.ReplayOutcome switch
        {
            SimulationValues.Outcomes.PartyWins => "the party wins",
            SimulationValues.Outcomes.PartyDefeated => "the party is defeated",
            _ => "a draw at the round cap",
        };
        var rounds = report.ReplayRounds is { } r ? $" in {Plural(r, "round", "rounds")}" : string.Empty;
        return $"### Fight {Number(iteration)}, turn by turn ({outcome}{rounds})\n\n" +
               "```text\n" + events + cutNote + summary.TrimEnd() + "\n```";
    }

    private static string Percent(double probability) => BalanceMarkdownText.Percent(probability);

    // "97.31–97.89%": a Wilson interval with its bounds printed like the estimate (never rounded onto 0% or 100%). At none
    // or all of the fights the bound on that side is exactly 0% or 100% (SimulationStatistics.Wilson makes it so).
    private static string Interval(Proportion proportion)
    {
        var low = Percent(proportion.Low);
        var high = Percent(proportion.High);
        return low.EndsWith('%') && !low.StartsWith('<') && !low.StartsWith('>') ? $"{low[..^1]}–{high}" : $"{low} to {high}";
    }

    private static string Decimal(double value, int decimals) =>
        double.IsFinite(value)
            ? BalanceMarkdownText.Round(value, decimals).ToString(decimals switch { 1 => "0.0", 2 => "0.00", _ => "0" }, Invariant)
            : "—";

    // "+0.21", "−0.40" (a true minus sign), "0.00".
    private static string Signed(double value, int decimals)
    {
        if (!double.IsFinite(value))
        {
            return "—";
        }

        var rounded = BalanceMarkdownText.Round(value, decimals);
        var format = decimals == 1 ? "0.0" : "0.00";
        return rounded switch
        {
            > 0 => "+" + rounded.ToString(format, Invariant),
            < 0 => "−" + (-rounded).ToString(format, Invariant),
            _ => rounded.ToString(format, Invariant),
        };
    }

    private static string Number(long value) => value.ToString("N0", Invariant);

    private static string Seed(ulong seed) => seed.ToString(Invariant);

    private static string Plural(long count, string one, string many) => $"{Number(count)} {(count == 1 ? one : many)}";
}
