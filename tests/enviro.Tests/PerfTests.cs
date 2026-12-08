using System.Diagnostics;
using enviro.Models;
using enviro.Services;
using Xunit;

namespace enviro.Tests;

/// <summary>
/// Headless perf guards for the q4opt.md hot paths (O2, O3). Timings are reported; the
/// asserted bounds sit far below the measured quadratic baseline but far above the linear
/// implementation, so a regression to per-item scans fails while CI noise never does.
/// Baseline at 55ce858 (WSL): see docs/q4opt-baseline.md.
/// </summary>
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
}
