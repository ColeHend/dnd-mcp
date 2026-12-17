using System.Globalization;

namespace DndMcp.Domain.Simulation;

/// <summary>
/// What a run with <c>antimagic</c> says about it (lane ANTI, A1.7): one line in the run's notes, from the input and the
/// per-run tallies (each object's figures among them), and the notes the input and the fights give. A run without the
/// input gets none of it, so nothing it prints or serializes changes.
/// </summary>
internal static class AntimagicReport
{
    /// <summary>The run's notes with the antimagic notes after them, or <paramref name="notes"/> itself when the run has no input.</summary>
    public static IReadOnlyList<string> WithNotes(IReadOnlyList<string> notes, FieldTally? tally) =>
        tally is null ? notes : [.. notes, .. Notes(tally)];

    /// <summary>
    /// The notes in order: the input's own (a resumed fight's fresh fields, a build's save effect that counts as a spell),
    /// the result line, the creatures Antimagic Susceptibility incapacitated (A2.7), a 2014 druid that stayed in beast form
    /// inside a full field, then "No spellcaster was ever inside a field." when no field ever covered one.
    /// </summary>
    public static IEnumerable<string> Notes(FieldTally tally)
    {
        var plan = tally.Plan;
        foreach (var note in plan.InputNotes)
        {
            yield return note;
        }

        yield return Line(tally);
        foreach (var name in tally.Susceptible)
        {
            yield return $"{name} is incapacitated in the full field (Antimagic Susceptibility).";
        }

        if (tally.FormInFullField > 0)
        {
            yield return "A 2014 druid stays in beast form inside the full field (a table may rule Wild Shape ends there).";
        }

        if (plan.Fields.Length > 0 && tally.CasterCovered == 0)
        {
            yield return "No spellcaster was ever inside a field.";
        }
    }

    /// <summary>
    /// The result line: the opening (the fields, their anchors, where they converge), the per-fight figures that apply to
    /// this input (each object's among them), then what fields never touch.
    /// </summary>
    internal static string Line(FieldTally tally)
    {
        var plan = tally.Plan;
        var n = Math.Max(1, tally.Fights);
        var groups = new List<string>();

        var spells = new List<string>();
        if (plan.CanBeFull)
        {
            spells.Add($"{Mean(tally.KeptFromCasting, n)} spells kept from being cast by the full field");
        }

        if (plan.HasCheck)
        {
            spells.Add($"{Mean(tally.FailedChecks, n)} failed their check");
        }

        // With no field nothing suppresses an ongoing spell, so the figure would always read 0% (lane POLISH P12, check AX4).
        if (tally.Ongoing.Count > 0 && plan.Fields.Length > 0)
        {
            spells.Add($"{Join(tally.Ongoing.Keys)} suppressed in {Join(tally.Ongoing.Values.Select(v => Percent(v.Suppressed, n)))}");
        }

        if (spells.Count > 0)
        {
            groups.Add(string.Join(", ", spells));
        }

        var anchors = new List<string>();
        for (var f = 0; f < plan.Fields.Length; f++)
        {
            var field = plan.Fields[f];
            if (field.Anchor == FieldAnchor.Object)
            {
                anchors.Add($"{field.Name} {Destroyed(tally, field.Object)}");
            }
            else if (field.Anchor == FieldAnchor.Carried)
            {
                var dropped = $"{(field.Object >= 0 ? field.Name : $"{field.Name}'s carrier")} dropped in {Percent(tally.CarrierDropped[f], n)}";
                anchors.Add(field.Object >= 0 ? $"{dropped} and {Destroyed(tally, field.Object)}" : dropped); // A3: "dropped in 5% and destroyed in 1% (mean round 5.4)"
            }
        }

        if (anchors.Count > 0)
        {
            groups.Add(string.Join(", ", anchors));
        }

        // 3.4: what each object's burst did, per burst, in object order
        for (var i = 0; i < plan.Objects.Length; i++)
        {
            if (plan.Bursts[i] is not null && tally.Destroyed[i] > 0)
            {
                groups.Add(BurstReport.Group(plan.Objects[i].Label, plan.Objects[i].Side == 1 ? "the party" : "the enemies", tally.Destroyed[i],
                    tally.BurstCaught[i], tally.BurstRemoved[i], tally.BurstDropped[i], tally.BurstKilled[i], tally.BurstConcentration[i]));
            }
        }

        var absorbing = plan.Creatures.Where(c => c.AbsorbMaxLevel >= 0).Select(c => c.AbsorbTempHp).Distinct().ToList();
        if (absorbing.Count > 0)
        {
            var each = absorbing.Count == 1 ? $"+{Number(absorbing[0])} temp HP" : "temp HP";
            groups.Add($"spells absorbed {Mean(tally.Absorbed, n)} times ({each})");
        }

        if (plan.Creatures.Any(c => c.HitsEndConcentration))
        {
            groups.Add($"hits ended concentration {Mean(tally.ConcentrationEnded, n)} times");
        }

        if (plan.Fields.Length == 0)
        {
            return $"Antimagic creature traits, per fight: {string.Join("; ", groups)}.";
        }

        var figures = groups.Count == 0 ? string.Empty : $" Per fight: {string.Join("; ", groups)}.";
        var burst = Enumerable.Range(0, plan.Objects.Length).Any(i => plan.Bursts[i] is not null && tally.Destroyed[i] > 0)
            ? "; bursts hit only the other side's nearest line"
            : string.Empty;
        return $"{plan.Opening}{figures} Rage, monk strikes and non-magical build features are untouched{burst}.";
    }

    /// <summary>"A", "A and B", "A, B and C".</summary>
    private static string Join(IEnumerable<string> items)
    {
        var list = items.ToList();
        return list.Count <= 1 ? string.Concat(list) : $"{string.Join(", ", list.Take(list.Count - 1))} and {list[^1]}";
    }

    private static string Destroyed(FieldTally tally, int obj) =>
        tally.Destroyed[obj] == 0 ? "never destroyed" : $"destroyed in {Percent(tally.Destroyed[obj], Math.Max(1, tally.Fights))} (mean round {RoundMean(tally, obj)})";

    private static string RoundMean(FieldTally tally, int obj) =>
        ((double)tally.DestroyedRoundSum[obj] / Math.Max(1, tally.Destroyed[obj])).ToString("0.0", CultureInfo.InvariantCulture);

    private static string Mean(long sum, long fights) => ((double)sum / fights).ToString("0.0", CultureInfo.InvariantCulture);

    private static string Percent(long count, long fights) => ((double)count / fights).ToString("0%", CultureInfo.InvariantCulture);

    private static string Number(int value) => value.ToString("N0", CultureInfo.InvariantCulture);
}
