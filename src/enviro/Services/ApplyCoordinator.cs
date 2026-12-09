using enviro.Models;
using enviro.Static;

namespace enviro.Services;

internal sealed record ApplyOutcome(bool Succeeded, string Message);

internal sealed class ApplyCoordinator(IEnvService _es, IEnvAdapter _adapter, IUndoHistory _undo, IAppLog _log)
{
    public int PendingChanges() => CountPending(_es.User) + CountPending(_es.Machine);

    public async Task<ApplyOutcome> ApplyAsync()
    {
        // One apply run is one undo step: the per-row cleanups merge into a single entry. Undoing
        // it reconciles the rows against the new system baseline (EnvScope.WriteFields), so
        // undoing further lands them as pending against the applied values and Apply can revert.
        using var batch = _undo.BeginBatch();

        var result = await _adapter.ApplyAsync();

        // The success text counts what the run actually wrote, not what was pending before it:
        // a skipped machine scope (non-elevated session) leaves its rows pending, and those
        // must not be reported as applied.
        var applied = result.UserApplied + result.MachineApplied;

        // Audit trail: one entry per apply run. A failed row is already logged as an error by
        // the adapter with its exception, so here only the run's outcome is recorded.
        if (result.Succeeded)
            _log.Info($"Applied {applied} {(applied == 1 ? "change" : "changes")} ({result.UserApplied} User, {result.MachineApplied} Machine).");
        else
            _log.Info($"Apply run stopped at the {result.FailedScope} variable \"{result.FailedModel?.Name}\": {result.Error}");

        return result.Succeeded
            ? new ApplyOutcome(true, $"Applied {applied} {(applied == 1 ? "change" : "changes")}")
            : new ApplyOutcome(false, DescribeFailure(result));
    }

    private string DescribeFailure(ApplyResult result) =>
        "Failed to apply changes.\n" +
        $"{result.FailedScope} variable \"{result.FailedModel?.Name}\" could not be written: {result.Error}\n" +
        $"{DescribeWritten(result)}\n" +
        $"{DescribePendingChanges()}";

    private static string DescribeWritten(ApplyResult result)
    {
        var written = result.UserApplied + result.MachineApplied;
        return written == 0
            ? "No changes were written."
            : $"{written} {(written == 1 ? "change was" : "changes were")} written before the failure.";
    }

    private string DescribePendingChanges()
    {
        var userCount = CountPending(_es.User);
        var machineCount = CountPending(_es.Machine);
        var total = userCount + machineCount;

        if (total == 0)
            return "No changes appear to be pending.";

        var scopes = new List<string>(2);

        if (userCount > 0)
            scopes.Add($"{userCount} User");

        if (machineCount > 0)
            scopes.Add($"{machineCount} Machine");

        var noun = total == 1 ? "change is" : "changes are";
        return $"{total} {noun} still pending ({string.Join(", ", scopes)}).";
    }

    private static int CountPending(IEnvScope scope) =>
        StateCounter.CountPending(scope);
}
