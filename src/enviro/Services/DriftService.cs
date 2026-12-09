using System.Collections;
using enviro.Models;
using enviro.Static;

namespace enviro.Services;

internal interface IDriftService
{
    void CheckScope(IEnvScope scope);

    void CheckAll();

    void ClearOverlay();

    bool Revert(EnvModel pm);

    Task<bool> RevertAsync(EnvModel pm);

    Task<(int Reverted, int Failed)> RevertAllAsync();
}

internal sealed class DriftService(
    IEnvService env,
    IEnvironmentStore? store = null,
    IAppLog? log = null) : IDriftService
{
    private readonly IEnvService env = env;
    private readonly IEnvironmentStore store = store ?? new WindowsEnvironmentStore();
    private readonly IAppLog? log = log;

    public void CheckScope(IEnvScope scope)
    {
        var live = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

        foreach (System.Collections.DictionaryEntry de in store.Read(scope.Type))
            live[(string)de.Key] = de.Value?.ToString();

        List<EnvModel>? vanishedExternal = null;

        // Batch overlay writes so flipping multiple flags raises at most one Reset.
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
        var known = EnvScope.CollectKnownNames(scope.Rows.Cast<EnvModel>());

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

    public void CheckAll()
    {
        foreach (var scope in env.Scopes)
            CheckScope(scope);
    }

    public void ClearOverlay()
    {
        foreach (var scope in env.Scopes)
            ClearScope(scope);
    }

    private sealed record PlannedRevert(
        IEnvScope Scope,
        EnvModel Model,
        string TargetName,
        string? TargetValue);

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
        pm.ClearDrift();

        // Only an externally created Added row leaves the scope on revert; a user-created pending
        // Added row stays in the scope after the colliding external registry key is deleted.
        if (pm.State == EnvironmentalVariableState.Added && pm.IsExternal)
            plan.Scope.Delete(pm);

        log?.Info($"Reverted {plan.Scope.Type} variable \"{plan.TargetName}\" to baseline");
    }

    private static void ClearScope(IEnvScope scope) =>
        scope.BatchOverlayWrites(() =>
        {
            var changed = false;

            foreach (EnvModel row in scope.Rows)
            {
                changed |= row.IsDrifted || row.LiveValue is not null;
                row.ClearDrift();
            }

            return changed;
        });
}
