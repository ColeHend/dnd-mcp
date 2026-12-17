using System.Globalization;
using System.Text;
using DndMcp.Domain.Dpr;

namespace DndMcp.IntegrationTests.Calibration;

/// <summary>
/// The exit measurement's text (Stage 2 contract 7.2, written once into the exit report): the S2-D1 damage test, four-copy
/// parity, the wizards against ogres, the D8 report and the many-enemies table C6 reads. Pass or fail is printed; nothing
/// here is asserted.
/// </summary>
internal static class CalibrationReport
{
    /// <summary>0.7.1's warlock line (Eldritch Blast, Agonizing Blast, Hex) on the table dummy, levels 1-20, frozen (contract 7.2).</summary>
    public static readonly double[] WarlockBaseline =
    [
        6.33, 8.30, 8.30, 8.97, 17.90, 17.90, 17.90, 19.20, 20.53, 19.20,
        28.47, 28.47, 28.47, 28.47, 28.47, 28.47, 38.13, 38.13, 38.13, 38.13,
    ];

    /// <summary>0.75 × <see cref="WarlockBaseline"/>, as contract 7.2 prints it.</summary>
    public static readonly double[] Floor =
    [
        4.75, 6.23, 6.23, 6.73, 13.43, 13.43, 13.43, 14.40, 15.40, 14.40,
        21.35, 21.35, 21.35, 21.35, 21.35, 21.35, 28.60, 28.60, 28.60, 28.60,
    ];

    /// <summary>The archetypes the floor applies to (S2-D1: cleric, druid and bard are exempt).</summary>
    public static readonly HashSet<string> DamageFocused =
        new(StringComparer.Ordinal) { "fighter", "barbarian", "paladin", "ranger", "rogue", "monk", "wizard", "sorcerer", "warlock" };

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>One archetype's S2-D1 verdict in one edition.</summary>
    internal sealed record Curve(
        string Archetype,
        string Edition,
        double[] Dpr,
        bool[] BelowFloor,
        bool[] Fell,
        (string Name, double Ratio, double Need, bool Pass)[] Anchors)
    {
        public bool FloorPass => !BelowFloor.Any(b => b);

        public bool AnchorsPass => Anchors.All(a => a.Pass);

        public bool FallPass => !Fell.Any(f => f);

        public bool Pass => FloorPass && AnchorsPass && FallPass;
    }

    public static Curve CurveFor(IReadOnlyDictionary<string, CellResult> results, string archetype, string edition)
    {
        var dpr = Enumerable.Range(1, 20).Select(l => results[$"2b/{edition}/L{l}-{archetype}"].Dpr!.Value).ToArray();
        var below = dpr.Select((d, i) => DamageFocused.Contains(archetype) && d < Floor[i]).ToArray();
        var fell = new bool[20];
        var best = dpr[0];
        for (var i = 1; i < 20; i++)
        {
            fell[i] = dpr[i] < 0.9 * best;
            best = Math.Max(best, dpr[i]);
        }

        (string, double, double, bool) Anchor(int from, int to, double need)
        {
            var ratio = dpr[from - 1] == 0 ? double.PositiveInfinity : dpr[to - 1] / dpr[from - 1];
            return ($"{to}/{from}", ratio, need, ratio >= need);
        }

        return new Curve(archetype, edition, dpr, below, fell, [Anchor(1, 5, 1.05), Anchor(5, 11, 1.05), Anchor(11, 17, 1.05), Anchor(17, 20, 0.95)]);
    }

    public static string Build(IReadOnlyDictionary<string, CellResult> results, TimeSpan batteryTime, double speedSeconds)
    {
        var text = new StringBuilder();
        text.Append("# Calibration report (Stage 2 exit measurement)\n\n");
        text.Append(Invariant, $"Battery: {CalibrationCells.All.Count:N0} cells in {batteryTime.TotalSeconds:0.0} s. ");
        text.Append(Invariant, $"Mixed-archetype speed figure (level 5 fighter, cleric, wizard, rogue vs 3 Ogres, 10,000 fights, 2024): {speedSeconds:0.000} s.\n\n");
        DamageTest(text, results);
        ParityTable(text, results);
        Wizards(text, results);
        D8Report(text, results);
        ManyEnemies(text, results);
        return text.ToString();
    }

    private static void DamageTest(StringBuilder text, IReadOnlyDictionary<string, CellResult> results)
    {
        text.Append("## S2-D1: single-target damage per round on the table dummy\n\n");
        text.Append("Markers: `*` below the floor (0.75 × the frozen 0.7.1 warlock line; damage-focused archetypes only), `v` more than 10% below the ");
        text.Append("best earlier level, `!` outside ±25% of `rules://tables/dpr-targets-by-level` (printed only, never a fail).\n\n");
        foreach (var edition in new[] { CalibrationCells.E2024, CalibrationCells.E2014 })
        {
            var curves = CalibrationCells.Archetypes.Select(a => CurveFor(results, a, edition)).ToList();
            text.Append(Invariant, $"### {edition}\n\n| Level | Target | Floor | {string.Join(" | ", CalibrationCells.Archetypes)} |\n");
            text.Append("|---|---|---|").Append(string.Concat(Enumerable.Repeat("---|", CalibrationCells.Archetypes.Length))).Append('\n');
            for (var i = 0; i < 20; i++)
            {
                var target = ReferenceCurves.TargetsByLevel[i].RpgbotTarget;
                text.Append(Invariant, $"| {i + 1} | {target:0.00} | {Floor[i]:0.00} |");
                foreach (var c in curves)
                {
                    var ratio = c.Dpr[i] / target;
                    var marks = (c.BelowFloor[i] ? "*" : "") + (c.Fell[i] ? "v" : "") + (ratio is < 0.75 or > 1.25 ? "!" : "");
                    text.Append(Invariant, $" {c.Dpr[i]:0.0}{marks} |");
                }

                text.Append('\n');
            }

            text.Append("\n| Archetype | Floor | 5/1 ≥ 1.05 | 11/5 ≥ 1.05 | 17/11 ≥ 1.05 | 20/17 ≥ 0.95 | Worst fall | Outside ±25% | Verdict |\n");
            text.Append("|---|---|---|---|---|---|---|---|---|\n");
            foreach (var c in curves)
            {
                var floor = !DamageFocused.Contains(c.Archetype) ? "exempt"
                    : c.FloorPass ? "pass"
                    : "FAIL at " + Levels(c.BelowFloor);
                var anchors = string.Join(" | ", c.Anchors.Select(a => FormattableString.Invariant($"{a.Ratio:0.000} {(a.Pass ? "pass" : "FAIL")}")));
                var (fall, level) = WorstFall(c.Dpr);
                var fallText = fall <= 0 ? "none" : FormattableString.Invariant($"{fall:0.0}% at L{level}{(fall > 10 ? " FAIL" : "")}");
                var outside = c.Dpr.Select((d, i) => d / ReferenceCurves.TargetsByLevel[i].RpgbotTarget).Count(r => r is < 0.75 or > 1.25);
                text.Append(Invariant, $"| {c.Archetype} | {floor} | {anchors} | {fallText} | {outside}/20 | {(c.Pass ? "pass" : "**FAIL**")} |\n");
            }

            text.Append('\n');
        }
    }

    /// <summary>The largest fall below the best earlier level, in percent, and where.</summary>
    internal static (double Percent, int Level) WorstFall(double[] dpr)
    {
        var best = dpr[0];
        var worst = (Percent: 0.0, Level: 0);
        for (var i = 1; i < dpr.Length; i++)
        {
            var fall = best <= 0 ? 0 : (1 - dpr[i] / best) * 100;
            if (fall > worst.Percent)
            {
                worst = (fall, i + 1);
            }

            best = Math.Max(best, dpr[i]);
        }

        return worst;
    }

    private static string Levels(bool[] flags)
    {
        var levels = flags.Select((f, i) => (f, i + 1)).Where(x => x.f).Select(x => x.Item2).ToList();
        var parts = new List<string>();
        for (var i = 0; i < levels.Count;)
        {
            var j = i;
            while (j + 1 < levels.Count && levels[j + 1] == levels[j] + 1)
            {
                j++;
            }

            parts.Add(i == j ? $"L{levels[i]}" : $"L{levels[i]}-{levels[j]}");
            i = j + 1;
        }

        return string.Join(", ", parts);
    }

    private static void ParityTable(StringBuilder text, IReadOnlyDictionary<string, CellResult> results)
    {
        text.Append("## Four-copy parity (block 2a)\n\nFour copies of one archetype: level 3 vs 2 Ogres, level 8 vs 3 Hill Giants, level 15 vs 5 Frost Giants. ");
        text.Append("A 2024 cell at level 8 or 15 passes with party defeat under 15%; under 2% is \"easier than the label\" and never fails. ");
        text.Append("Other cells are printed only.\n\n");
        foreach (var edition in new[] { CalibrationCells.E2024, CalibrationCells.E2014 })
        {
            foreach (var level in new[] { 3, 8, 15 })
            {
                text.Append(Invariant, $"### {edition}, level {level}\n\n| Archetype | Win % | Defeat % | Focus-fire win % | Band | Label | Verdict |\n|---|---|---|---|---|---|---|\n");
                foreach (var archetype in CalibrationCells.Archetypes)
                {
                    var r = results[$"2a/{edition}/L{level}-{archetype}"];
                    var band = D8.Bands[D8.Band(r.Defeat!.Value)];
                    var judged = edition == CalibrationCells.E2024 && level is 8 or 15;
                    var verdict = !judged ? "printed" : r.Defeat < 2 ? "pass (easier than the label)" : r.Defeat < 15 ? "pass" : "**FAIL**";
                    text.Append(Invariant, $"| {archetype} | {r.Win:0.00} | {r.Defeat:0.00} | {Show(r.WinFocusFire)} | {band} | {r.Label} | {verdict} |\n");
                }

                text.Append('\n');
            }
        }
    }

    private static void Wizards(StringBuilder text, IReadOnlyDictionary<string, CellResult> results)
    {
        var r = results["2a/2024/L3-wizard"];
        text.Append("## Four level 3 wizards vs 2 Ogres (2024)\n\n");
        text.Append(Invariant, $"Win {r.Win:0.00}%, defeat {r.Defeat:0.00}% ({(r.Defeat < 15 ? "pass" : "FAIL")}: Moderate needs defeat under 15%). ");
        text.Append("0.7.1: win 19.02%, defeat 80.98%.\n\n");
    }

    private static void D8Report(StringBuilder text, IReadOnlyDictionary<string, CellResult> results)
    {
        text.Append("## D8 report: every fight cell's label and band\n\nBand from party defeat: Low under 2%, Moderate under 15%, High 15-40%, Deadly over 40%. ");
        text.Append("Label: 2024 from the XP budget (beyond High is Deadly); 2014 from the DMG thresholds and multiplier (Trivial and Easy are Low, ");
        text.Append("Medium Moderate, Hard High).\n\n");
        var fights = CalibrationCells.All.Where(c => !c.IsDpr).ToList();
        text.Append("| Block | Cells | Agree | Harsher by 1 | by 2 | by 3 | Easier by 1 | by 2 | by 3 |\n|---|---|---|---|---|---|---|---|---|\n");
        foreach (var block in fights.GroupBy(c => c.Block))
        {
            var offs = block.Select(c => D8.Band(results[c.Id].Defeat!.Value) - D8.Index(results[c.Id].Label!)).ToList();
            text.Append(Invariant, $"| {block.Key} | {offs.Count} | {offs.Count(o => o == 0)} | {offs.Count(o => o == 1)} | {offs.Count(o => o == 2)} | {offs.Count(o => o == 3)} | ");
            text.Append(Invariant, $"{offs.Count(o => o == -1)} | {offs.Count(o => o == -2)} | {offs.Count(o => o == -3)} |\n");
        }

        text.Append("\n| Cell | Fight | Label | Defeat % | Band | Agreement | Win % | Focus-fire win % | Rounds |\n|---|---|---|---|---|---|---|---|---|\n");
        foreach (var cell in fights)
        {
            var r = results[cell.Id];
            text.Append(Invariant, $"| {cell.Id} | {cell.Describe()} | {r.Label} | {r.Defeat:0.00} | {D8.Bands[D8.Band(r.Defeat!.Value)]} | ");
            text.Append(Invariant, $"{D8.Agreement(r.Label!, r.Defeat!.Value)} | {r.Win:0.00} | {Show(r.WinFocusFire)} | {r.Rounds:0.00} |\n");
        }

        text.Append('\n');
    }

    /// <summary>
    /// C6's input: the 2024 standard-party cells of B1 (swarm and group columns) by enemies per party member, with the share
    /// whose D8 band is at least one band harsher than the label.
    /// </summary>
    private static void ManyEnemies(StringBuilder text, IReadOnlyDictionary<string, CellResult> results)
    {
        text.Append("## Many enemies: harsher-than-label share by enemies per party member (B1 group and swarm, then every 2024 fight cell)\n\n");
        void Table(string title, IEnumerable<CalibrationCell> cells)
        {
            text.Append(Invariant, $"{title}\n\n| Enemies per member | Cells | Harsher by 1+ | Share | Cells (defeat %, label) |\n|---|---|---|---|---|\n");
            foreach (var g in cells.GroupBy(Ratio).OrderBy(g => g.Key))
            {
                var harsher = g.Count(c => D8.Band(results[c.Id].Defeat!.Value) > D8.Index(results[c.Id].Label!));
                var list = string.Join("; ", g.Select(c => FormattableString.Invariant($"{c.Id} {results[c.Id].Defeat:0.0} {results[c.Id].Label}")));
                text.Append(Invariant, $"| {g.Key:0.##} | {g.Count()} | {harsher} | {(double)harsher / g.Count():0.00} | {list} |\n");
            }

            text.Append('\n');
        }

        Table("B1, group and swarm columns:", CalibrationCells.All.Where(c => c.Block == "B1" && !c.Id.EndsWith("-solo", StringComparison.Ordinal)));
        Table("Every 2024 fight cell but 2a (B1 all columns, party size, mixed level):",
            CalibrationCells.All.Where(c => !c.IsDpr && c.Edition == CalibrationCells.E2024 && c.Block != "2a"));
        Table("Every 2014 fight cell but 2a (B1-2014, checks):",
            CalibrationCells.All.Where(c => !c.IsDpr && c.Edition == CalibrationCells.E2014 && c.Block != "2a"));
    }

    private static double Ratio(CalibrationCell cell) =>
        Math.Round((double)cell.Enemies.Sum(e => e.Count) / cell.Party.Sum(p => p.Count), 2);

    private static string Show(double? value) => value is { } v ? v.ToString("0.00", Invariant) : "skipped";
}
