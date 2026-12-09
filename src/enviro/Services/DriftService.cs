using System.Collections;
using enviro.Models;
using enviro.Static;

namespace enviro.Services;

/// <summary>
/// Detects drift between the workspace rows and the live registry: variables that were changed,
/// created or deleted outside of enviro (setx, an installer, group policy) while the workspace
/// was loaded.
/// </summary>
internal interface IDriftService
{
    /// <summary>
    /// Compares every row of one scope against the live registry values of its target and
    /// updates the drift overlay on each row.
    /// </summary>
    /// <param name="scope">The scope to check.</param>
    void CheckScope(IEnvScope scope);

    /// <summary>
    /// Checks both scopes, the user one first.
    /// </summary>
    void CheckAll();

    /// <summary>
    /// Clears the drift overlay from every row of both scopes, e.g. before a full refresh that
    /// re-reads the registry anyway.
    /// </summary>
    void ClearOverlay();

    /// <summary>
    /// Undoes one row's external change in the registry itself: the row's baseline is written
    /// back under its original name (or the variable is deleted when the workspace never had it),
    /// and the drift overlay is cleared. An <c>Added</c> row — an external creation — is removed
    /// from its scope as well, so the next apply has nothing pending that would resurrect it.
    /// Refused for a scope this session must not mutate.
    /// </summary>
    /// <param name="pm">The drifted row to revert.</param>
    /// <returns>True when the registry was written, false otherwise.</returns>
    bool Revert(EnvModel pm);

    /// <summary>
    /// Asynchronously reverts one drifted row in the registry off the UI thread.
    /// </summary>
    /// <param name="pm">The drifted row to revert.</param>
    /// <returns>True when the registry was written, false otherwise.</returns>
    Task<bool> RevertAsync(EnvModel pm);

    /// <summary>
    /// Asynchronously reverts every drifted row across both scopes off the UI thread,
    /// broadcasting <c>WM_SETTINGCHANGE</c> once at the end.
    /// </summary>
    /// <returns>The counts of reverted and failed/refused rows.</returns>
    Task<(int Reverted, int Failed)> RevertAllAsync();
}

/// <summary>
/// The drift check itself: the live variables of a scope's target are read once into a
/// case-insensitive dictionary, then every row's baseline is compared against that snapshot.
/// Synchronous by design — <see cref="EnvService.Reload"/> already reads both scopes on the UI
/// thread and registry reads are cheap.
/// </summary>
/// <param name="env">The service whose two scopes are checked.</param>
/// <param name="store">
/// The live environment reads and reverts go through; injectable so tests never touch the real
/// registry.
/// </param>
/// <param name="log">The failure log; the writer's exceptions are logged and swallowed.</param>
internal sealed class DriftService(
    IEnvService env,
    IEnvironmentStore? store = null,
    IAppLog? log = null) : IDriftService
{
    private readonly IEnvService env = env;
    private readonly IEnvironmentStore store = store ?? new WindowsEnvironmentStore();
    private readonly IAppLog? log = log;

    /// <summary>
    /// Compares every row of one scope against the live registry values of its target and
    /// updates the drift overlay on each row. The baseline a row is compared against is its
    /// original value — or nothing for an <c>Added</c> row, which the registry does not hold
    /// yet — so the check catches external edits, external deletes and external creates alike.
    /// </summary>
    /// <param name="scope">The scope to check.</param>
    public void CheckScope(IEnvScope scope)
    {
        var live = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

        foreach (System.Collections.DictionaryEntry de in store.Read(scope.Type))
            live[(string)de.Key] = de.Value?.ToString();

        List<EnvModel>? vanishedExternal = null;

        // The overlay writes are batched: a check that flips K flags raises one Reset instead of
        // K per-row events, each of which would fan out to the filter, the action state and the
        // status strip. A steady-state check whose writes are all no-ops reports no change and
        // raises nothing at all. AddExternal/RemoveExternal below stay outside the batch — they
        // notify once on their own.
        scope.BatchOverlayWrites(() =>
        {
            var changed = false;

            foreach (EnvModel row in scope.Rows)
            {
                var isAdded = row.State == EnvironmentalVariableState.Added;
                var lookupName = isAdded ? row.Name : row.OriginalName;
                var baseline = isAdded ? null : row.OriginalPath;
                live.TryGetValue(lookupName, out var liveValue);

                if (row.IsExternal && isAdded && liveValue is null)
                {
                    // An externally created variable vanished before Apply: remove it rather than
                    // leaving it as a pending Added row that would resurrect it.
                    vanishedExternal ??= [];
                    vanishedExternal.Add(row);
                    continue;
                }

                var drifted = !(row.State == EnvironmentalVariableState.Deleted && liveValue is null)
                    && !string.Equals(liveValue, baseline, StringComparison.Ordinal);
                var newLive = drifted ? liveValue : null;

                // Log the rising edge only: a flag that stays true across checks must not spam the
                // log every check interval. Name and change type only — never values: env-var
                // values routinely hold secrets and must not land in the plaintext log.
                if (drifted && !row.IsDrifted)
                {
                    var change = liveValue is null ? "was deleted outside enviro" : "was changed outside enviro";
                    log?.Info($"Drift detected: {scope.Type} variable \"{lookupName}\" {change}");
                }

                // The models suppress no-op writes on their own, so compare first: this flag is
                // what decides whether the batch's single Reset is raised at all.
                changed |= row.IsDrifted != drifted || row.LiveValue != newLive;

                row.IsDrifted = drifted;
                row.LiveValue = newLive;
            }

            return changed;
        });

        if (vanishedExternal is not null)
        {
            scope.RemoveExternal(vanishedExternal);

            foreach (var row in vanishedExternal)
                log?.Info($"Drift cleared: {scope.Type} variable \"{row.Name}\" was deleted outside enviro");
        }

        // Live names no row holds were created outside enviro: they come in as Added+drifted rows
        // (without an undo delta — AddExternal records none), so the pending count and the drift
        // overlay make them visible and Apply's delete can still remove them. AddExternal skips
        // every name the scope already holds, so the check is idempotent.
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (EnvModel row in scope.Rows)
        {
            known.Add(row.Name);
            if (row.State != EnvironmentalVariableState.Added)
                known.Add(row.OriginalName);
        }

        var external = live
            .Where(kv => kv.Value is not null && known.Add(kv.Key))
            .Select(kv => new EnvModel
            {
                Name = kv.Key,
                OriginalName = kv.Key,
                Path = kv.Value!,
                OriginalPath = kv.Value!,
                State = EnvironmentalVariableState.Added,
                IsDrifted = true,
                LiveValue = kv.Value,
                IsExternal = true,
            })
            .ToList();

        if (external.Count == 0)
            return;

        scope.AddExternal(external);

        foreach (var row in external)
            log?.Info($"Drift detected: {scope.Type} variable \"{row.Name}\" was created outside enviro");
    }

    /// <summary>
    /// Checks both scopes, the user one first.
    /// </summary>
    public void CheckAll()
    {
        CheckScope(env.User);
        CheckScope(env.Machine);
    }

    /// <summary>
    /// Clears the drift overlay from every row of both scopes.
    /// </summary>
    public void ClearOverlay()
    {
        ClearScope(env.User);
        ClearScope(env.Machine);
    }

    private sealed record PlannedRevert(
        IEnvScope Scope,
        EnvModel Model,
        string TargetName,
        string? TargetValue);

    /// <summary>
    /// Undoes one row's external change in the registry itself: the row's baseline is written
    /// back under its original name, or the variable is deleted when the row is an <c>Added</c>
    /// one the workspace never held. Refused without touching the registry when the row's scope
    /// must not be mutated this session. A failed write keeps the overlay, so the row stays
    /// flagged and a later retry can still reach it. A successful revert of an <c>Added</c> row
    /// also removes the row from its scope (see <see cref="IEnvScope.Delete"/>), so the deleted
    /// variable is not resurrected by the next apply.
    /// </summary>
    /// <param name="pm">The drifted row to revert.</param>
    /// <returns>True when the registry was written, false when refused or failed.</returns>
    public bool Revert(EnvModel pm)
    {
        if (PlanRevert(pm) is not { } plan)
            return false;

        if (!WriteRevert(plan))
            return false;

        store.BroadcastChange();
        CommitRevert(plan);
        return true;
    }

    /// <inheritdoc />
    public async Task<bool> RevertAsync(EnvModel pm)
    {
        if (PlanRevert(pm) is not { } plan)
            return false;

        var succeeded = await Task.Run(() =>
        {
            if (!WriteRevert(plan))
                return false;

            store.BroadcastChange();
            return true;
        });

        if (!succeeded)
            return false;

        CommitRevert(plan);
        return true;
    }

    /// <inheritdoc />
    public async Task<(int Reverted, int Failed)> RevertAllAsync()
    {
        var plans = new List<PlannedRevert>();
        var refused = 0;

        foreach (var scope in env.Scopes)
        {
            foreach (var row in scope.Rows.OfType<EnvModel>().Where(m => m.IsDrifted).ToList())
            {
                if (PlanRevert(row) is { } plan)
                    plans.Add(plan);
                else
                    refused++;
            }
        }

        if (plans.Count == 0)
            return (0, refused);

        var (succeeded, writeFailed) = await Task.Run(() =>
        {
            var ok = new List<PlannedRevert>(plans.Count);
            var failed = 0;

            foreach (var plan in plans)
            {
                if (WriteRevert(plan))
                    ok.Add(plan);
                else
                    failed++;
            }

            if (ok.Count > 0)
                store.BroadcastChange();

            return (ok, failed);
        });

        foreach (var plan in succeeded)
            CommitRevert(plan);

        return (succeeded.Count, refused + writeFailed);
    }

    private PlannedRevert? PlanRevert(EnvModel pm)
    {
        var scope = env.User.Rows.Contains(pm) ? env.User
            : env.Machine.Rows.Contains(pm) ? env.Machine
            : null;

        bool canMutate;

        try
        {
            canMutate = scope is not null && AdminChecker.CanMutate(scope.Type);
        }
        catch (PlatformNotSupportedException)
        {
            // The elevation check is Windows machinery; a platform that cannot even ask is
            // treated as refused, so a headless run never writes the registry.
            canMutate = false;
        }

        if (scope is null || !canMutate)
            return null;

        var targetName = pm.State == EnvironmentalVariableState.Added ? pm.Name : pm.OriginalName;
        var targetValue = pm.State == EnvironmentalVariableState.Added ? null : pm.OriginalPath;
        return new PlannedRevert(scope, pm, targetName, targetValue);
    }

    private bool WriteRevert(PlannedRevert plan)
    {
        try
        {
            // An Added row's baseline is absent by definition, so reverting it deletes the
            // variable something outside enviro created.
            store.Write(plan.TargetName, plan.TargetValue, plan.Scope.Type, broadcast: false);
            return true;
        }
        catch (Exception ex)
        {
            log?.Error($"Failed to revert variable '{plan.TargetName}' to its baseline.", ex);
            return false;
        }
    }

    private void CommitRevert(PlannedRevert plan)
    {
        var pm = plan.Model;
        pm.IsDrifted = false;
        pm.LiveValue = null;

        // Only an externally created Added row leaves the scope on revert; a user-created pending
        // Added row stays in the scope after the colliding external registry key is deleted.
        if (pm.State == EnvironmentalVariableState.Added && pm.IsExternal)
            plan.Scope.Delete(pm);

        log?.Info($"Reverted {plan.Scope.Type} variable \"{plan.TargetName}\" to baseline");
    }

    /// <summary>
    /// Clears the drift overlay from every row of one scope in one batched notification:
    /// a single Reset when any row was flagged, nothing when the scope was already clean.
    /// </summary>
    /// <param name="scope">The scope whose overlay is cleared.</param>
    private static void ClearScope(IEnvScope scope) =>
        scope.BatchOverlayWrites(() =>
        {
            var changed = false;

            foreach (EnvModel row in scope.Rows)
            {
                changed |= row.IsDrifted || row.LiveValue is not null;
                row.IsDrifted = false;
                row.LiveValue = null;
            }

            return changed;
        });
}
