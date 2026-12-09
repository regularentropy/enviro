using System.Diagnostics;
using enviro.Models;
using enviro.Services;
using enviro.Static;
using Xunit;

namespace enviro.Tests;

/// <summary>
/// Perf guards measure wall-clock milliseconds, so they run exclusively: a parallel test
/// collection sharing the CPU (or triggering GCs) inflates the measured run past the bound
/// without any algorithmic regression.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class PerfGuardCollection
{
    public const string Name = "Perf guards";
}

/// <summary>
/// Headless perf guards for the q4opt.md hot paths (O2, O3). Timings are reported; the
/// asserted bounds sit far below the measured quadratic baseline but far above the linear
/// implementation, so a regression to per-item scans fails while CI noise never does.
/// Baseline at 55ce858 (WSL): see docs/q4opt-baseline.md.
/// </summary>
[Collection(PerfGuardCollection.Name)]
public class PerfTests(ITestOutputHelper output)
{
    private static EnvModel Row(int i) =>
        new() { Name = $"V{i}", OriginalName = $"V{i}", Path = $"value{i}", OriginalPath = $"value{i}" };

    [Fact]
    public void Scan_apply_of_10000_verdicts_stays_linear()
    {
        var scope = new EnvScope(EnvironmentalVariableType.User, new UndoHistory());
        var rows = Enumerable.Range(0, 10000).Select(Row).ToList();
        scope.Replace(rows);
        var verdicts = rows.Select(r => (Row: r, Value: r.Path, Corrupted: false)).ToList();

        // Warm up JIT before measuring.
        CorruptedPathService.Apply(scope, verdicts, CancellationToken.None);

        var sw = Stopwatch.StartNew();
        CorruptedPathService.Apply(scope, verdicts, CancellationToken.None);
        sw.Stop();

        output.WriteLine($"O2 scan-apply, 10000 rows: {sw.ElapsedMilliseconds} ms");
        Assert.True(sw.ElapsedMilliseconds < 25,
            $"scan-apply took {sw.ElapsedMilliseconds} ms — quadratic Contains regression? (baseline 119 ms, linear ~1 ms)");
    }

    [Fact]
    public void A_batch_of_5000_pushes_stays_linear()
    {
        var history = new UndoHistory();
        var model = Row(0);
        var entry = new UndoEntry([new ScopeDelta(EnvironmentalVariableType.User,
            [new RowDelta(model, 0, null, null, RowFields.Of(model))])]);

        // Warm up JIT before measuring on a fresh history.
        var warmHistory = new UndoHistory();
        using (warmHistory.BeginBatch())
        {
            warmHistory.Push(entry);
            warmHistory.Push(entry);
        }

        var sw = Stopwatch.StartNew();
        using (history.BeginBatch())
        {
            for (var i = 0; i < 5000; i++)
                history.Push(entry);
        }
        sw.Stop();

        output.WriteLine($"O3 batch, 5000 pushes: {sw.ElapsedMilliseconds} ms");
        Assert.True(sw.ElapsedMilliseconds < 25,
            $"5000-push batch took {sw.ElapsedMilliseconds} ms — quadratic merge regression? (baseline ~105 ms, linear ~2 ms)");
        Assert.True(history.CanUndo);
    }

    [Fact]
    public void Apply_cleanup_of_8000_rows_stays_linear()
    {
        var env = new EnvService(new UndoHistory());
        // The writes are dropped: a real user-target write also broadcasts WM_SETTINGCHANGE to
        // every top-level window of the session and waits for the answers, so thousands of them
        // measure the desktop (and stall a CI runner) instead of the apply loop guarded here.
        var adapter = new EnvAdapter(env, new FakeLog(), new NullEnvironmentStore());
        static List<EnvModel> Added(int count) => Enumerable.Range(0, count).Select(i => new EnvModel
        {
            Name = $"ENVIRO_O8_{i}",
            Path = $"value{i}",
            OriginalName = $"ENVIRO_O8_{i}",
            OriginalPath = $"value{i}",
            State = EnvironmentalVariableState.Added,
        }).ToList();

        long Measure(int count)
        {
            ((EnvScope)env.User).Replace(Added(count));
            var sw = Stopwatch.StartNew();
            adapter.ApplyAndClean(env.User);
            sw.Stop();
            return sw.ElapsedMilliseconds;
        }

        // The first full-size runs pay tiered-JIT cost, which reads as a false regression; warm
        // the path up until it is promoted so the guard sees the algorithm, not the jitter.
        for (var warm = 0; warm < 6; warm++)
            Measure(8000);

        // Best of five: a GC or a scheduler pre-emption inflates a single run, and the ratio of
        // two inflated runs says nothing about the algorithm. The fastest run is the quiet one.
        long Best(int count) => Enumerable.Range(0, 5).Select(_ => Measure(count)).Min();

        var small = Best(2000);
        var large = Best(8000);

        output.WriteLine($"O8 apply-cleanup: 2000 rows {small} ms, 8000 rows {large} ms");

        // Four times the rows: a linear run costs about four times as much, a per-row collision
        // scan/IndexOf about sixteen. The bound sits between the two, and unlike a wall-clock
        // ceiling it does not move with the speed of the machine that runs it.
        Assert.True(large < Math.Max(small, 1) * 10,
            $"apply-cleanup grew from {small} ms at 2000 rows to {large} ms at 8000 rows — per-row collision scan/IndexOf regression? (linear ~4x, quadratic ~16x)");
    }

    [Fact]
    public void Status_describe_of_1000_calls_stays_single_pass()
    {
        var service = new EnvService(new UndoHistory());
        foreach (var env in service.Scopes)
        {
            var rows = Enumerable.Range(0, 5000).Select(i =>
                i switch
                {
                    < 1500 => new EnvModel { Name = $"V{i}", OriginalName = $"V{i}", Path = "v", OriginalPath = "v", State = EnvironmentalVariableState.Added },
                    < 3000 => new EnvModel { Name = $"V{i}", OriginalName = $"V{i}", Path = "v", OriginalPath = "v", State = EnvironmentalVariableState.Modified, IsCorrupted = i % 7 == 0 },
                    < 3500 => new EnvModel { Name = $"V{i}", OriginalName = $"V{i}", Path = "v", OriginalPath = "v", State = EnvironmentalVariableState.Deleted },
                    _ => new EnvModel { Name = $"V{i}", OriginalName = $"V{i}", Path = "v", OriginalPath = "v", IsDrifted = i % 5 == 0 }
                }).ToList();
            ((EnvScope)env).Replace(rows);
        }

        for (var w = 0; w < 50; w++)
            StatusPresenter.Describe(service, true);

        long bestMs = long.MaxValue;
        for (var run = 0; run < 3; run++)
        {
            var sw = Stopwatch.StartNew();
            for (var i = 0; i < 1000; i++)
                StatusPresenter.Describe(service, true);
            sw.Stop();
            bestMs = Math.Min(bestMs, sw.ElapsedMilliseconds);
        }

        output.WriteLine($"O4 describe, 1000 calls (best of 3): {bestMs} ms");
        Assert.True(bestMs < 350,
            $"1000 describes took {bestMs} ms — 10 LINQ-passes regression? (baseline 696 ms, single-pass ~160 ms)");
    }
}
