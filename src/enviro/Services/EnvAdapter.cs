using System.ComponentModel;
using enviro.Models;
using enviro.Services;
using enviro.Static;

/// <summary>
/// Adapter interface for applying environmental variable changes to the system.
/// </summary>
internal interface IEnvAdapter
{
    /// <summary>
    /// Applies all pending environmental variable changes to the system.
    /// </summary>
    /// <returns>What the run managed to write, and which row stopped it.</returns>
    Task<ApplyResult> ApplyAsync();
}

/// <summary>
/// Outcome of one apply run. Rows are written and cleaned one at a time, so a failure
/// leaves the rows written before it clean and the failing row (and everything after it) dirty.
/// </summary>
/// <param name="UserApplied">Rows written in the user scope.</param>
/// <param name="MachineApplied">Rows written in the machine scope.</param>
/// <param name="FailedScope">Scope of the row that threw, or null when nothing failed.</param>
/// <param name="FailedModel">The row that threw, or null when nothing failed.</param>
/// <param name="Error">Message of the exception that stopped the run, or null when nothing failed.</param>
internal sealed record ApplyResult(
    int UserApplied,
    int MachineApplied,
    EnvironmentalVariableType? FailedScope,
    EnvModel? FailedModel,
    string? Error)
{
    /// <summary>
    /// Whether every pending change was written.
    /// </summary>
    public bool Succeeded => Error is null;
}

/// <summary>
/// Adapter for applying environmental variable changes to the Windows registry.
/// Handles creating, modifying, and deleting environmental variables.
/// </summary>
/// <param name="_es">The service managing environmental variables.</param>
/// <param name="_log">Where a failed write is recorded.</param>
/// <param name="store">
/// The live environment the run writes into; injectable so tests never touch the real registry.
/// </param>
internal sealed class EnvAdapter(
    IEnvService _es,
    IAppLog _log,
    IEnvironmentStore? store = null) : IEnvAdapter
{
    private readonly IEnvironmentStore store = store ?? new WindowsEnvironmentStore();

    /// <summary>
    /// Applies all pending changes to the system environment variables.
    /// User variables are always applied; machine variables are applied only when the machine
    /// scope accepts mutations, i.e. when the process is elevated.
    /// </summary>
    /// <returns>The rows written per scope, and the row that stopped the run if one threw.</returns>
    public Task<ApplyResult> ApplyAsync()
    {
        var userApplied = 0;
        var machineApplied = 0;

        // Scopes are in fixed order (User, then Machine); a scope this session must not mutate
        // (machine without elevation) is skipped, leaving its rows pending.
        foreach (var scope in _es.Scopes)
        {
            if (!AdminChecker.CanMutate(scope.Type))
                continue;

            var (applied, failed, error) = ApplyAndClean(scope);

            if (scope.Type == EnvironmentalVariableType.User)
                userApplied = applied;
            else
                machineApplied = applied;

            if (failed is not null)
                return Task.FromResult(new ApplyResult(userApplied, machineApplied, scope.Type, failed, error));
        }

        return Task.FromResult(new ApplyResult(userApplied, machineApplied, null, null, null));
    }

    /// <summary>
    /// Writes every pending row of one scope, cleaning each row as soon as it is written.
    /// Stops at the first row that throws.
    /// </summary>
    /// <param name="scope">The scope whose pending rows are written.</param>
    /// <returns>The number of rows written, plus the row and error message that stopped the run (if any).</returns>
    internal (int Applied, EnvModel? Failed, string? Error) ApplyAndClean(IEnvScope scope)
    {
        var applied = 0;

        // Name -> count of pending rows holding it; replaces an O(N) scan per written row. Kept in
        // sync below as rows leave the pending set, so the collision check stays exact.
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

        // One list reset after the whole run instead of one notification per written row.
        // IEnvScope.Rows is only ever the scope's BindingList<EnvModel>, which owns the events.
        var rows = (BindingList<EnvModel>)scope.Rows;
        rows.RaiseListChangedEvents = false;

        try
        {
            foreach (var state in order)
            {
                // Snapshot: a written deleted row leaves the list while this loop runs.
                foreach (var model in scope.Rows.OfType<EnvModel>().Where(m => m.State == state).ToList())
                {
                    var oldKeyRemoved = false;

                    try
                    {
                        // A renamed row was never written under its new name, so the key to remove is
                        // the original one. Windows keys are case-insensitive, so a case-only rename
                        // (Path -> PATH) is not a rename at all: removing the "old" key would delete
                        // the same live value the write below puts back, and a failed write would
                        // leave the variable gone. The removal is skipped when another row now holds
                        // that name: with chained renames the other row's write owns the key, and
                        // deleting it here would drop the value that write just put there. The O(1)
                        // count lookup covers that: a count of zero means no other pending row holds
                        // the name, so the old key is safely removable. The row itself is never its
                        // own bucket, because a row whose name equals its original name is excluded
                        // by the SameName guard.
                        if (state != EnvironmentalVariableState.Added
                            && !EnvModel.SameName(model.OriginalName, model.Name)
                            && nameCounts.GetValueOrDefault(model.OriginalName) == 0)
                        {
                            store.Write(model.OriginalName, null, scope.Type);
                            oldKeyRemoved = true;
                        }

                        store.Write(
                            model.Name,
                            state == EnvironmentalVariableState.Deleted ? null : model.Path,
                            scope.Type);
                    }
                    catch (Exception ex)
                    {
                        // The new name was never written, so the deleted old key held the only copy.
                        if (oldKeyRemoved)
                            RestoreOldKey(model, scope.Type);

                        _log.Error($"Could not write {scope.Type} variable \"{model.Name}\".", ex);
                        return (applied, model, ex.Message);
                    }

                    scope.MarkApplied(model, state);
                    if (state == EnvironmentalVariableState.Deleted)
                        nameCounts[model.Name]--;
                    applied++;
                }
            }

            return (applied, null, null);
        }
        finally
        {
            rows.RaiseListChangedEvents = true;
            if (applied > 0)
                rows.ResetBindings();
        }
    }

    /// <summary>
    /// Writes a renamed row's original key back with its original value, after the write under the
    /// new name failed and the old key had already been removed.
    /// </summary>
    /// <remarks>
    /// Best effort: the run is already failing and the row stays dirty, so a failed restore is only
    /// logged and never replaces the original failure.
    /// </remarks>
    /// <param name="model">The renamed row whose old key is gone.</param>
    /// <param name="type">The scope the row belongs to.</param>
    private void RestoreOldKey(EnvModel model, EnvironmentalVariableType type)
    {
        try
        {
            store.Write(model.OriginalName, model.OriginalPath, type);
        }
        catch (Exception ex)
        {
            _log.Error($"Could not restore the original value of variable \"{model.OriginalName}\".", ex);
        }
    }
}
