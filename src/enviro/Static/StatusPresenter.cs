using enviro.Models;
using enviro.Services;

namespace enviro.Static;

/// <summary>
/// The content of the status strip: pending work plus the corrupted-row and drifted-row counts.
/// </summary>
/// <param name="Pending">The pending-changes summary.</param>
/// <param name="ShowCorrupted">Whether the corrupted-row count is shown, i.e. validation is enabled.</param>
/// <param name="Corrupted">The corrupted-row count text, as of the last completed scan.</param>
/// <param name="Drifted">The drifted-row count text, as of the last completed drift check.</param>
/// <param name="DriftedCount">The drifted-row count itself, so the strip can hide the label at zero.</param>
internal sealed record StatusSummary(string Pending, bool ShowCorrupted, string Corrupted, string Drifted, int DriftedCount);

/// <summary>
/// Computes what the status strip shows from the service state and the setting.
/// It decides nothing about layout; the shell writes the strings onto its labels.
/// </summary>
internal static class StatusPresenter
{
    /// <summary>
    /// Summarises pending work and the corrupted and drifted row counts across both scopes.
    /// </summary>
    /// <param name="service">The service whose two scopes are counted.</param>
    /// <param name="enableCorruptedValidation">Whether the corrupted-row count is shown.</param>
    /// <returns>The strings the status strip shows.</returns>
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
