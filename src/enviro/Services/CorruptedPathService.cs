using enviro.Models;
using enviro.Static;

namespace enviro.Services;

internal enum PathSegmentState
{
    Exists,

    Missing,

    NotPath,
}

internal interface ICorruptedPathService
{
    PathSegmentState ValidateSegment(string segment);

    bool IsCorrupted(string value);

    void RequestScan(IEnvScope scope);

    void RequestScanAll();

    void Cancel();

    void ClearOverlay();
}

internal sealed class CorruptedPathService : ICorruptedPathService
{
    private const int DebounceMilliseconds = 150;

    private readonly IEnvService _env;
    private readonly IConfigService _config;
    private readonly IAppLog _log;

    private readonly Dictionary<IEnvScope, CancellationTokenSource> _pending = [];

    public CorruptedPathService(IEnvService env, IConfigService config, IAppLog log)
    {
        _env = env;
        _config = config;
        _log = log;
    }

    public PathSegmentState ValidateSegment(string segment)
    {
        // Expanded once, here: the predicates below see the same expanded text.
        var expanded = Environment.ExpandEnvironmentVariables(segment);

        if (!ValidationHelper.IsPathToDirectory(expanded))
            return PathSegmentState.NotPath;

        return ValidationHelper.IsMissingPath(expanded) ? PathSegmentState.Missing : PathSegmentState.Exists;
    }

    public bool IsCorrupted(string value)
    {
        foreach (var segment in ValidationHelper.SplitPathList(value))
        {
            if (ValidateSegment(segment) == PathSegmentState.Missing)
                return true;
        }

        return false;
    }

    public void RequestScan(IEnvScope scope)
    {
        if (!_config.Config.EnableCorruptedValidation)
            return;

        var post = CreateMarshaller();

        if (post is null)
        {
            // Without a way back to the requesting thread the verdicts would write models off it.
            _log.Error($"Corrupted-path scan of the {scope.Type} scope skipped: no synchronization context.");
            return;
        }

        CancelScope(scope);

        var cancellation = new CancellationTokenSource();
        _pending[scope] = cancellation;

        _ = ScanAsync(scope, post, cancellation.Token);
    }

    public void RequestScanAll()
    {
        foreach (var scope in _env.Scopes)
            RequestScan(scope);
    }

    public void Cancel()
    {
        var pending = _pending.Values.ToArray();
        _pending.Clear();

        foreach (var cancellation in pending)
        {
            cancellation.Cancel();
            cancellation.Dispose();
        }
    }

    public void ClearOverlay()
    {
        Cancel();

        foreach (var scope in _env.Scopes)
        {
            scope.BatchOverlayWrites(() =>
            {
                var changed = false;

                foreach (var row in scope.Rows.OfType<EnvModel>())
                {
                    changed |= row.IsCorrupted;
                    row.IsCorrupted = false;
                }

                return changed;
            });
        }
    }

    private async Task ScanAsync(
        IEnvScope scope,
        Action<Action> post,
        CancellationToken cancellation)
    {
        try
        {
            await Task.Delay(DebounceMilliseconds, cancellation).ConfigureAwait(false);

            post(() =>
            {
                try
                {
                    if (cancellation.IsCancellationRequested)
                        return;

                    // Snapshot on the requesting thread, after the debounce: the worker only sees
                    // values, never the live rows.
                    List<(EnvModel Row, string Value)> snapshot =
                        [.. scope.Rows.OfType<EnvModel>().Select(row => (Row: row, Value: row.Path))];

                    _ = ComputeAndApplyAsync(scope, snapshot, post, cancellation);
                }
                catch (Exception ex)
                {
                    _log.Error("Corrupted-path scan failed.", ex);
                }
            });
        }
        catch (OperationCanceledException)
        {
            // A newer request, the disabled option or the closing window superseded this scan.
        }
        catch (Exception ex)
        {
            _log.Error("Corrupted-path scan failed.", ex);
        }
    }

    private async Task ComputeAndApplyAsync(
        IEnvScope scope,
        List<(EnvModel Row, string Value)> snapshot,
        Action<Action> post,
        CancellationToken cancellation)
    {
        try
        {
            var verdicts = await Task.Run(() => snapshot
                .Select(entry => (entry.Row, entry.Value, Corrupted: IsCorrupted(entry.Value)))
                .ToList(), cancellation).ConfigureAwait(false);

            post(() => Apply(scope, verdicts, cancellation));
        }
        catch (OperationCanceledException)
        {
            // A newer request, the disabled option or the closing window superseded this scan.
        }
        catch (Exception ex)
        {
            _log.Error("Corrupted-path scan failed.", ex);
        }
    }

    internal static void Apply(
        IEnvScope scope,
        List<(EnvModel Row, string Value, bool Corrupted)> verdicts,
        CancellationToken cancellation)
    {
        if (cancellation.IsCancellationRequested)
            return;

        var rows = new HashSet<EnvModel>(scope.Rows.Cast<EnvModel>());

        foreach (var verdict in verdicts)
        {
            if (rows.Contains(verdict.Row) && verdict.Row.Path == verdict.Value)
                verdict.Row.IsCorrupted = verdict.Corrupted;
        }
    }

    private static Action<Action>? CreateMarshaller()
    {
        var context = SynchronizationContext.Current;

        return context is null ? null : action => context.Post(_ => action(), null);
    }

    private void CancelScope(IEnvScope scope)
    {
        if (_pending.Remove(scope, out var cancellation))
        {
            cancellation.Cancel();
            cancellation.Dispose();
        }
    }
}
