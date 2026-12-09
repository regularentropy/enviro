using enviro.Models;
using enviro.Services;

namespace enviro.Static;

internal sealed record StatusSummary(string Pending, bool ShowCorrupted, string Corrupted, string Drifted, int DriftedCount);

internal static class StatusPresenter
{
    public static StatusSummary Describe(IEnvService service, bool enableCorruptedValidation)
    {
        var user = StateCounter.CountAll(service.User);
        var machine = StateCounter.CountAll(service.Machine);

        var added = user.Added + machine.Added;
        var modified = user.Modified + machine.Modified;
        var deleted = user.Deleted + machine.Deleted;
        var total = added + modified + deleted;

        var pending = total == 0
            ? "No pending changes"
            : $"{added} added · {modified} modified · {deleted} deleted";

        var corrupted = $"{user.Corrupted + machine.Corrupted} corrupted";
        var driftedCount = user.Drifted + machine.Drifted;
        var drifted = $"{driftedCount} drifted";

        return new StatusSummary(pending, enableCorruptedValidation, corrupted, drifted, driftedCount);
    }
}
