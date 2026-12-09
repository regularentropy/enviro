using System.ComponentModel;
using enviro.Models;
using enviro.Services;
using enviro.Static;

internal interface IEnvAdapter
{
    Task<ApplyResult> ApplyAsync();
}

internal sealed record ApplyResult(
    int UserApplied,
    int MachineApplied,
    EnvironmentalVariableType? FailedScope,
    EnvModel? FailedModel,
    string? Error)
{
    public bool Succeeded => Error is null;
}

internal sealed class EnvAdapter(
    IEnvService _es,
    IAppLog _log,
    IEnvironmentStore? store = null) : IEnvAdapter
{
    private readonly IEnvironmentStore store = store ?? new WindowsEnvironmentStore();

    private sealed record PlannedWrite(
        EnvModel Model,
        EnvironmentalVariableState State,
        string Name,
        string? Value,
        string? OldKeyToRemove,
        string OriginalName,
        string OriginalPath);

    private sealed record ScopePlan(IEnvScope Scope, List<PlannedWrite> Items);

    public async Task<ApplyResult> ApplyAsync()
    {
        var plans = new List<ScopePlan>(2);

        // Scopes are in fixed order (User, then Machine); a scope this session must not mutate
        // (machine without elevation) is skipped, leaving its rows pending.
        foreach (var scope in _es.Scopes)
        {
            if (!AdminChecker.CanMutate(scope.Type))
                continue;

            var items = PlanScope(scope);
            if (items.Count > 0)
                plans.Add(new ScopePlan(scope, items));
        }

        if (plans.Count == 0)
            return new ApplyResult(0, 0, null, null, null);

        // Run registry writes and the single desktop-wide WM_SETTINGCHANGE broadcast off the UI
        // thread so slow/busy top-level windows never freeze the application.
        var (results, failedScope, failedModel, error) = await Task.Run(() => ExecutePlans(plans));

        var userApplied = 0;
        var machineApplied = 0;

        foreach (var (scope, succeeded) in results)
        {
            CommitScope(scope, succeeded);

            if (scope.Type == EnvironmentalVariableType.User)
                userApplied = succeeded.Count;
            else
                machineApplied = succeeded.Count;
        }

        return new ApplyResult(userApplied, machineApplied, failedScope, failedModel, error);
    }

    internal (int Applied, EnvModel? Failed, string? Error) ApplyAndClean(IEnvScope scope)
    {
        var items = PlanScope(scope);
        if (items.Count == 0)
            return (0, null, null);

        var (succeeded, failed, error) = WriteScope(scope.Type, items);

        if (succeeded.Count > 0)
            store.BroadcastChange();

        CommitScope(scope, succeeded);
        return (succeeded.Count, failed, error);
    }

    private (List<(IEnvScope Scope, List<PlannedWrite> Succeeded)> Results, EnvironmentalVariableType? FailedScope, EnvModel? FailedModel, string? Error)
        ExecutePlans(List<ScopePlan> plans)
    {
        var results = new List<(IEnvScope, List<PlannedWrite>)>(plans.Count);
        var totalApplied = 0;
        EnvironmentalVariableType? failedScope = null;
        EnvModel? failedModel = null;
        string? error = null;

        foreach (var plan in plans)
        {
            var (succeeded, failed, writeError) = WriteScope(plan.Scope.Type, plan.Items);
            results.Add((plan.Scope, succeeded));
            totalApplied += succeeded.Count;

            if (failed is not null)
            {
                failedScope = plan.Scope.Type;
                failedModel = failed;
                error = writeError;
                break;
            }
        }

        if (totalApplied > 0)
            store.BroadcastChange();

        return (results, failedScope, failedModel, error);
    }

    private static List<PlannedWrite> PlanScope(IEnvScope scope)
    {
        // Name -> count of rows holding it; replaces an O(N) scan per written row. Kept in sync
        // below as deleted rows leave the set, so the collision check stays exact.
        var nameCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var model in scope.Rows.OfType<EnvModel>())
            nameCounts[model.Name] = nameCounts.GetValueOrDefault(model.Name) + 1;

        // Deleted first, so a variable that is going away is removed before new names are written.
        EnvironmentalVariableState[] order =
        [
            EnvironmentalVariableState.Deleted,
            EnvironmentalVariableState.Modified,
            EnvironmentalVariableState.Added,
        ];

        var planned = new List<PlannedWrite>();

        foreach (var state in order)
        {
            foreach (var model in scope.Rows.OfType<EnvModel>())
            {
                if (model.State != state)
                    continue;

                // Only remove OriginalName when it differs case-insensitively and no other pending row now owns it.
                string? oldKeyToRemove = null;
                if (state != EnvironmentalVariableState.Added
                    && !EnvModel.SameName(model.OriginalName, model.Name)
                    && nameCounts.GetValueOrDefault(model.OriginalName) == 0)
                {
                    oldKeyToRemove = model.OriginalName;
                }

                planned.Add(new PlannedWrite(
                    model,
                    state,
                    model.Name,
                    state == EnvironmentalVariableState.Deleted ? null : model.Path,
                    oldKeyToRemove,
                    model.OriginalName,
                    model.OriginalPath));

                if (state == EnvironmentalVariableState.Deleted)
                    nameCounts[model.Name]--;
            }
        }

        return planned;
    }

    private (List<PlannedWrite> Succeeded, EnvModel? Failed, string? Error) WriteScope(
        EnvironmentalVariableType scopeType,
        List<PlannedWrite> items)
    {
        var succeeded = new List<PlannedWrite>(items.Count);

        foreach (var item in items)
        {
            var oldKeyRemoved = false;

            try
            {
                if (item.OldKeyToRemove is not null)
                {
                    store.Write(item.OldKeyToRemove, null, scopeType, broadcast: false);
                    oldKeyRemoved = true;
                }

                store.Write(item.Name, item.Value, scopeType, broadcast: false);
            }
            catch (Exception ex)
            {
                // The new name was never written, so the deleted old key held the only copy.
                if (oldKeyRemoved)
                    RestoreOldKey(item.OriginalName, item.OriginalPath, scopeType);

                _log.Error($"Could not write {scopeType} variable \"{item.Name}\".", ex);
                return (succeeded, item.Model, ex.Message);
            }

            succeeded.Add(item);
        }

        return (succeeded, null, null);
    }

    private static void CommitScope(IEnvScope scope, List<PlannedWrite> succeeded)
    {
        if (succeeded.Count == 0)
            return;

        // One list reset after the whole run instead of one notification per written row.
        scope.BatchWrites(() =>
        {
            foreach (var item in succeeded)
                scope.MarkApplied(item.Model, item.State);
        });
    }

    private void RestoreOldKey(string originalName, string originalPath, EnvironmentalVariableType type)
    {
        try
        {
            store.Write(originalName, originalPath, type, broadcast: false);
        }
        catch (Exception ex)
        {
            _log.Error($"Could not restore the original value of variable \"{originalName}\".", ex);
        }
    }
}
