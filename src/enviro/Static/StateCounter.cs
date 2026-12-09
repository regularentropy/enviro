using enviro.Models;
using enviro.Services;

namespace enviro.Static;

/// <summary>
/// Counts environmental variables by edit state and by the corrupted-path overlay.
/// </summary>
internal static class StateCounter
{
    /// <summary>
    /// Counts the rows of one scope in the given edit state.
    /// </summary>
    /// <param name="scope">The scope whose rows are counted.</param>
    /// <param name="state">The state to count.</param>
    /// <returns>The number of matching rows.</returns>
    public static int CountByState(IEnvScope scope, EnvironmentalVariableState state) =>
        scope.Rows.OfType<EnvModel>().Count(v => v.State == state);

    /// <summary>
    /// Counts the rows of one scope whose corrupted-path overlay is set.
    /// </summary>
    /// <param name="scope">The scope whose rows are counted.</param>
    /// <returns>The number of rows marked as corrupted.</returns>
    public static int CountCorrupted(IEnvScope scope) =>
        scope.Rows.OfType<EnvModel>().Count(v => v.IsCorrupted);

    /// <summary>
    /// Counts the rows of one scope whose drift overlay is set.
    /// </summary>
    /// <param name="scope">The scope whose rows are counted.</param>
    /// <returns>The number of rows marked as drifted.</returns>
    public static int CountDrifted(IEnvScope scope) =>
        scope.Rows.OfType<EnvModel>().Count(v => v.IsDrifted);

    /// <summary>
    /// Counts the rows of one scope that have pending edits (anything other than <c>Unchanged</c>).
    /// </summary>
    /// <param name="scope">The scope whose rows are counted.</param>
    /// <returns>The number of pending rows.</returns>
    public static int CountPending(IEnvScope scope) =>
        scope.Rows.OfType<EnvModel>().Count(v => v.State != EnvironmentalVariableState.Unchanged);

    /// <summary>
    /// Counts the rows of one scope by edit state and by both overlays in a single pass.
    /// </summary>
    /// <param name="scope">The scope whose rows are counted.</param>
    /// <returns>The counts per edit state and per overlay.</returns>
    public static ScopeCounts CountAll(IEnvScope scope)
    {
        var added = 0;
        var modified = 0;
        var deleted = 0;
        var corrupted = 0;
        var drifted = 0;

        foreach (var item in scope.Rows)
        {
            if (item is not EnvModel m)
                continue;

            switch (m.State)
            {
                case EnvironmentalVariableState.Added: added++; break;
                case EnvironmentalVariableState.Modified: modified++; break;
                case EnvironmentalVariableState.Deleted: deleted++; break;
            }

            if (m.IsCorrupted)
                corrupted++;
            if (m.IsDrifted)
                drifted++;
        }

        return new ScopeCounts(added, modified, deleted, corrupted, drifted);
    }
}

/// <summary>
/// The row counts of one scope by edit state and by the overlays, as produced by
/// <see cref="StateCounter.CountAll"/>.
/// </summary>
/// <param name="Added">The number of rows in the Added state.</param>
/// <param name="Modified">The number of rows in the Modified state.</param>
/// <param name="Deleted">The number of rows in the Deleted state.</param>
/// <param name="Corrupted">The number of rows marked as corrupted.</param>
/// <param name="Drifted">The number of rows marked as drifted.</param>
internal readonly record struct ScopeCounts(int Added, int Modified, int Deleted, int Corrupted, int Drifted);
