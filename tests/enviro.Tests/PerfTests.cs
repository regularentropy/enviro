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
        var adapter = new EnvAdapter(env, new FakeLog());
        static List<EnvModel> Added() => Enumerable.Range(0, 8000).Select(i => new EnvModel
        {
            Name = $"ENVIRO_O8_{i}",
            Path = $"value{i}",
            OriginalName = $"ENVIRO_O8_{i}",
            OriginalPath = $"value{i}",
            State = EnvironmentalVariableState.Added,
        }).ToList();
        ((EnvScope)env.User).Replace(Added());

        try
        {
            // The first full-size runs pay tiered-JIT cost on slow machines (~40 ms vs ~20 ms
            // steady state, reached only after a few runs), which reads as a false regression;
            // warm the path up twice and measure the third run so the guard sees the algorithm,
            // not the jitter.
            adapter.ApplyAndClean(env.User);
            ((EnvScope)env.User).Replace(Added());
            adapter.ApplyAndClean(env.User);
            ((EnvScope)env.User).Replace(Added());

            var sw = Stopwatch.StartNew();
            adapter.ApplyAndClean(env.User);
            sw.Stop();

            output.WriteLine($"O8 apply-cleanup, 8000 rows: {sw.ElapsedMilliseconds} ms");
            Assert.True(sw.ElapsedMilliseconds < 36,
                $"apply-cleanup of 8000 rows took {sw.ElapsedMilliseconds} ms — per-row collision scan/IndexOf regression? (quadratic baseline 77 ms, linear ~17 ms)");
        }
        finally
        {
            for (var i = 0; i < 8000; i++)
                Environment.SetEnvironmentVariable($"ENVIRO_O8_{i}", null, EnvironmentVariableTarget.User);
        }
    }

    [Fact]
    public void Status_describe_of_1000_calls_stays_single_pass()
    {
        var service = new EnvService(new UndoHistory());
        foreach (var (type, env) in new[] { (EnvironmentalVariableType.User, service.User), (EnvironmentalVariableType.Machine, service.Machine) })
        {
            var scope = new EnvScope(type, new UndoHistory());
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

        var sw = Stopwatch.StartNew();
        for (var i = 0; i < 1000; i++)
            StatusPresenter.Describe(service, true);
        sw.Stop();

        output.WriteLine($"O4 describe, 1000 calls: {sw.ElapsedMilliseconds} ms");
        Assert.True(sw.ElapsedMilliseconds < 350,
            $"1000 describes took {sw.ElapsedMilliseconds} ms — 10 LINQ-passes regression? (baseline 696 ms, single-pass ~160 ms)");
    }
}
