using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using DndMcp.Domain.Simulation;
using DndMcp.Hosting;
using DndMcp.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace DndMcp.IntegrationTests.Calibration;

/// <summary>
/// The calibration battery (Stage 2 contract 7.1, items 2.9 and S2-D4): fixed fights and dummy cells at seed 42, compared
/// with the numbers committed in <c>snapshot.json</c>. It guards against regressions only. It never asks whether a
/// number is right (that is the exit measurement's question, answered once in the Stage 2 exit report), only whether a
/// change moved it: a change that only reorders random draws moves a 10,000-fight cell by about 0.7 points (one standard
/// deviation at 50%), so a move of more than 3 points in a win, defeat or focus-fire win, or of more than 3% (at least 0.3)
/// in a damage-per-round cell, is a real change that needs explaining before the snapshot is re-taken.
///
/// <para>
/// Running it: <c>Smoke</c> runs in every <c>dotnet test</c>. The full battery and the exit measurement run with
/// <c>DND_MCP_CALIBRATE=1 dotnet test DndMcp.IntegrationTests -c Release -nodeReuse:false --filter Category=Calibration</c>.
/// With <c>DND_MCP_CALIBRATE=update</c> the run also writes <c>snapshot.new.json</c> and <c>calibration-moves.md</c>
/// (every cell, old → new) to the test output directory; copy the snapshot over this folder's after explaining each move.
/// The fights dominate the run time: about 15 s with <c>-c Release</c> and about a minute on the default Debug build (the
/// Domain unoptimized), measured on a busy 16-thread machine; fewer dummy levels would save only a few seconds.
/// </para>
/// </summary>
public sealed class CalibrationTests : IClassFixture<McpServerHarness>
{
    /// <summary>The regression rule's limits (contract 7.1).</summary>
    public const double MaxPointMove = 3.0;

    public const double MaxDprShare = 0.03;

    public const double MinDprMove = 0.3;

    private static readonly SemaphoreSlim FullGate = new(1, 1);
    private static IReadOnlyDictionary<string, CellResult>? _full;
    private static TimeSpan _fullTime;
    private static TimeSpan _fightsTime;
    private static List<(string Id, double Seconds)> _slowest = [];

    private static readonly JsonSerializerOptions SnapshotJson = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly CalibrationRunner _runner;
    private readonly ITestOutputHelper _output;

    public CalibrationTests(McpServerHarness server, ITestOutputHelper output)
    {
        _runner = new CalibrationRunner(server.Services.GetRequiredService<StatBlockService>());
        _output = output;
    }

    /// <summary>
    /// Twelve cells, about two seconds: the standard party's Moderate groups at 3, 8 and 15, the twelve-goblin swarm (D05),
    /// four level 3 wizards against two ogres, the 2014 Iron Golem at 10, 11 and 10 with +1 weapons (the magic-weapon
    /// cliff), four level 8 druids and four level 15 bards against giants (Wild Shape and Inspiration), and the level 20
    /// wizard and 2014 level 17 barbarian dummies. These are the cells the Stage 2 work moved most.
    /// </summary>
    [Fact]
    [Trait("Category", "Calibration")]
    public async Task Smoke()
    {
        var snapshot = ReadSnapshot();
        var results = new Dictionary<string, CellResult>(StringComparer.Ordinal);
        foreach (var cell in CalibrationCells.Smoke)
        {
            results[cell.Id] = await _runner.RunAsync(cell);
        }

        AssertNoMoves(CalibrationCells.Smoke, results, snapshot);
    }

    /// <summary>Every cell of contract 7.1 (C3), with the regression rule.</summary>
    [CalibrationFact]
    [Trait("Category", "Calibration")]
    public async Task FullBattery()
    {
        var results = await FullAsync();
        var snapshot = ReadSnapshot();
        _output.WriteLine(FormattableString.Invariant(
            $"Full battery: {CalibrationCells.All.Count:N0} cells in {_fullTime.TotalSeconds:0.0} s (fights {_fightsTime.TotalSeconds:0.0} s, dummies {(_fullTime - _fightsTime).TotalSeconds:0.0} s)."));
        _output.WriteLine("Slowest fights: " + string.Join(", ", _slowest.Select(t => FormattableString.Invariant($"{t.Id} {t.Seconds:0.00} s"))));
        if (CalibrationFactAttribute.Update)
        {
            var newSnapshot = Path.Combine(AppContext.BaseDirectory, "snapshot.new.json");
            File.WriteAllText(newSnapshot, SnapshotText(results));
            var moves = Path.Combine(AppContext.BaseDirectory, "calibration-moves.md");
            File.WriteAllText(moves, MovesTable(results, snapshot));
            _output.WriteLine($"Wrote {newSnapshot} and {moves}.");
        }

        var extra = snapshot.Keys.Where(k => !CalibrationCells.ById.ContainsKey(k)).ToList();
        Assert.True(extra.Count == 0, $"snapshot.json has cells the battery no longer runs: {string.Join(", ", extra)}.");
        AssertNoMoves(CalibrationCells.All, results, snapshot);
    }

    /// <summary>
    /// The exit measurement (contract 7.2): the S2-D1 damage test on every archetype, level and edition, four-copy parity,
    /// the wizards against ogres, the D8 report on every fight cell and the mixed-archetype speed figure, written to
    /// <c>calibration-report.md</c> in the test output. A one-time measurement for the exit report: it fails only on an
    /// error, never on a result.
    /// </summary>
    [CalibrationFact]
    [Trait("Category", "Calibration")]
    public async Task ExitMeasurement()
    {
        var results = await FullAsync();
        var speed = await SpeedAsync();
        var report = CalibrationReport.Build(results, _fullTime, speed);
        var path = Path.Combine(AppContext.BaseDirectory, "calibration-report.md");
        File.WriteAllText(path, report);
        _output.WriteLine($"Wrote {path}.");
    }

    private async Task<IReadOnlyDictionary<string, CellResult>> FullAsync()
    {
        await FullGate.WaitAsync();
        try
        {
            if (_full is null)
            {
                var clock = Stopwatch.StartNew();
                var results = new Dictionary<string, CellResult>(StringComparer.Ordinal);
                // Fights four at a time, each spread over every thread (overlapping runs hides each one's setup and
                // merge); the many small dummy cells side by side, one thread each. A report never depends on the thread
                // count, so the numbers are the same however the cells are scheduled.
                var times = new ConcurrentBag<(string Id, double Seconds)>();
                var fights = new ConcurrentDictionary<string, CellResult>(StringComparer.Ordinal);
                await Parallel.ForEachAsync(CalibrationCells.All.Where(c => !c.IsDpr), new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (cell, _) =>
                {
                    var cellClock = Stopwatch.StartNew();
                    fights[cell.Id] = await _runner.RunAsync(cell);
                    times.Add((cell.Id, cellClock.Elapsed.TotalSeconds));
                });
                foreach (var (id, result) in fights)
                {
                    results[id] = result;
                }

                _fightsTime = clock.Elapsed;
                _slowest = [.. times.OrderByDescending(t => t.Seconds).Take(8)];

                var dummies = new ConcurrentDictionary<string, CellResult>(StringComparer.Ordinal);
                var specs = new List<(CalibrationCell Cell, SimulationSpec Spec)>();
                foreach (var cell in CalibrationCells.All.Where(c => c.IsDpr))
                {
                    specs.Add((cell, await _runner.SpecAsync(cell)));
                }

                Parallel.ForEach(specs, s =>
                {
                    dummies[s.Cell.Id] = CalibrationRunner.DprResult(Simulator.Run(s.Spec, CalibrationRunner.Seed, maxThreads: 1));
                });
                foreach (var (id, result) in dummies)
                {
                    results[id] = result;
                }

                _fullTime = clock.Elapsed;
                _full = results;
            }

            return _full;
        }
        finally
        {
            FullGate.Release();
        }
    }

    /// <summary>
    /// The mixed-archetype speed figure (contract 3.5, printed, never pinned): level 5 fighter, cleric, wizard and rogue
    /// archetypes against 3 ogres, 10,000 fights, timed after one warm-up run.
    /// </summary>
    private async Task<double> SpeedAsync()
    {
        var cell = new CalibrationCell("speed", "speed", CalibrationCells.E2024,
            [new CellMember("fighter", 5), new CellMember("cleric", 5), new CellMember("wizard", 5), new CellMember("rogue", 5)], [new CellFoe("Ogre", 3)]);
        var spec = await _runner.SpecAsync(cell);
        var plain = new SimulationSpec { Party = spec.Party, Enemies = spec.Enemies, Iterations = 10_000, Edition = spec.Edition };
        Simulator.Run(plain, CalibrationRunner.Seed);
        var best = double.MaxValue;
        for (var i = 0; i < 3; i++)
        {
            var clock = Stopwatch.StartNew();
            Simulator.Run(plain, CalibrationRunner.Seed);
            best = Math.Min(best, clock.Elapsed.TotalSeconds);
        }

        return best;
    }

    private static void AssertNoMoves(IEnumerable<CalibrationCell> cells, IReadOnlyDictionary<string, CellResult> results, IReadOnlyDictionary<string, CellResult> snapshot)
    {
        var moved = new List<string>();
        foreach (var cell in cells)
        {
            if (!snapshot.TryGetValue(cell.Id, out var old))
            {
                moved.Add($"{cell.Id}: not in snapshot.json");
                continue;
            }

            moved.AddRange(Moves(cell, old, results[cell.Id]).Where(m => m.Over).Select(m => $"{cell.Id}: {m.Text}"));
        }

        Assert.True(moved.Count == 0,
            $"{moved.Count} calibration cell move(s) past the regression rule (3.0 points; DPR 3%, at least 0.3). Explain each, then re-take " +
            $"the snapshot with DND_MCP_CALIBRATE=update:{Environment.NewLine}{string.Join(Environment.NewLine, moved)}");
    }

    /// <summary>Each compared number of a cell, old → new, and whether it moved past the regression rule.</summary>
    internal static IEnumerable<(string Text, bool Over)> Moves(CalibrationCell cell, CellResult old, CellResult now)
    {
        if (cell.IsDpr)
        {
            var limit = Math.Max(MaxDprShare * (old.Dpr ?? 0), MinDprMove);
            yield return Move("dpr", old.Dpr, now.Dpr, limit);
            yield break;
        }

        yield return Move("win", old.Win, now.Win, MaxPointMove);
        yield return Move("defeat", old.Defeat, now.Defeat, MaxPointMove);
        yield return Move("win_ff", old.WinFocusFire, now.WinFocusFire, MaxPointMove);
    }

    private static (string Text, bool Over) Move(string name, double? old, double? now, double limit)
    {
        string Show(double? v) => v is { } x ? x.ToString("0.00", CultureInfo.InvariantCulture) : "none";
        var over = old is { } o && now is { } n ? Math.Abs(n - o) > limit : old.HasValue != now.HasValue;
        return ($"{name} {Show(old)} → {Show(now)}", over);
    }

    private static string MovesTable(IReadOnlyDictionary<string, CellResult> results, IReadOnlyDictionary<string, CellResult> snapshot)
    {
        var text = new StringBuilder("# Calibration moves against the committed snapshot\n\n| Cell | Old → new | Past the rule |\n|---|---|---|\n");
        foreach (var cell in CalibrationCells.All)
        {
            var moves = snapshot.TryGetValue(cell.Id, out var old)
                ? Moves(cell, old, results[cell.Id]).ToList()
                : [("not in the snapshot", true)];
            text.Append(CultureInfo.InvariantCulture, $"| {cell.Id} | {string.Join("; ", moves.Select(m => m.Text))} | {(moves.Any(m => m.Over) ? "yes" : "")} |\n");
        }

        return text.ToString();
    }

    private static string SnapshotText(IReadOnlyDictionary<string, CellResult> results)
    {
        // In the battery's own order, so a re-taken snapshot diffs cell by cell.
        var ordered = new Dictionary<string, CellResult>(StringComparer.Ordinal);
        foreach (var cell in CalibrationCells.All)
        {
            ordered[cell.Id] = results[cell.Id];
        }

        return JsonSerializer.Serialize(ordered, SnapshotJson) + "\n";
    }

    private static Dictionary<string, CellResult> ReadSnapshot() =>
        File.Exists(SnapshotPath())
            ? JsonSerializer.Deserialize<Dictionary<string, CellResult>>(File.ReadAllText(SnapshotPath()), SnapshotJson) ?? []
            : [];

    /// <summary>The committed snapshot beside this source file (read from the source tree, so no project file lists it).</summary>
    private static string SnapshotPath([CallerFilePath] string source = "") => Path.Combine(Path.GetDirectoryName(source)!, "snapshot.json");
}
