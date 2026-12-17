using System.Globalization;

namespace DndMcp.Domain.Simulation;

/// <summary>
/// What a burst did (3.4): the figures per burst, for an anti-magic object's group in its result line and for a death-burst
/// monster's run note. The counts are integer sums the fights add to (<see cref="CreatureTally"/>, <see cref="FieldTally"/>),
/// so the text is the same whichever thread ran which fight.
/// </summary>
internal static class BurstReport
{
    /// <summary>
    /// One death-burst note per entry that fights with a death burst. Nothing for a run with no such entry.
    /// </summary>
    public static IEnumerable<string> Notes(PreparedRun run, RunTally tally)
    {
        var n = Math.Max(1, tally.Fights);
        for (var e = 0; e < run.Entries.Count; e++)
        {
            var entry = run.Entries[e];
            if (entry.Placeholder || entry.Ids.Length == 0 || run.Setup.Templates[entry.Ids[0]].DeathBurst is not { } burst)
            {
                continue;
            }

            long bursts = 0, caught = 0, removed = 0, dropped = 0, killed = 0, ended = 0;
            foreach (var id in entry.Ids)
            {
                var c = tally.Creatures[id];
                bursts += c.Bursts;
                caught += c.BurstCaught;
                removed += c.BurstRemoved;
                dropped += c.BurstDropped;
                killed += c.BurstKilled;
                ended += c.BurstConcentration;
            }

            var name = $"{entry.Label}'s {burst.Name}";
            if (bursts == 0)
            {
                yield return $"{name} never went off.";
                continue;
            }

            var copies = entry.Ids.Length > 1 ? $" ({entry.Ids.Length.ToString(CultureInfo.InvariantCulture)} creatures)" : string.Empty;
            var times = $"{name} went off {Mean(bursts, n)} times a fight{copies}; ";
            yield return caught == 0
                ? $"{times}it caught no one."
                : $"{times}{Figures(entry.Side == 1 ? "the party" : "the enemies", bursts, caught, removed, dropped, killed, ended)}.";
        }
    }

    /// <summary>An object's group in the antimagic line: "Set Stone's burst, each time: …", or "… burst caught no one".</summary>
    public static string Group(string name, string side, long bursts, long caught, long removed, long dropped, long killed, long ended) =>
        caught == 0 ? $"{name}'s burst caught no one" : $"{name}'s burst, {Figures(side, bursts, caught, removed, dropped, killed, ended)}";

    /// <summary>"each time: 3.8 of the party caught, 50.5 HP removed in all, 0.17 dropped to 0 HP", then killed and ended only when there are any. Means per burst.</summary>
    private static string Figures(string side, long bursts, long caught, long removed, long dropped, long killed, long ended) =>
        $"each time: {Mean(caught, bursts)} of {side} caught, {Mean(removed, bursts)} HP removed in all, {Fraction(dropped, bursts)} dropped to 0 HP" +
        (killed > 0 ? $", {Fraction(killed, bursts)} killed" : string.Empty) +
        (ended > 0 ? $", {Fraction(ended, bursts)} concentrations ended" : string.Empty);

    private static string Mean(long sum, long count) => ((double)sum / count).ToString("0.0", CultureInfo.InvariantCulture);

    private static string Fraction(long sum, long count) => ((double)sum / count).ToString("0.00", CultureInfo.InvariantCulture);
}
