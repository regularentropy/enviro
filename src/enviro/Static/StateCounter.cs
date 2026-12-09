using enviro.Models;
using enviro.Services;

namespace enviro.Static;

internal static class StateCounter
{
    public static int CountByState(IEnvScope scope, EnvironmentalVariableState state) =>
        scope.Rows.OfType<EnvModel>().Count(v => v.State == state);

    public static int CountCorrupted(IEnvScope scope) =>
        scope.Rows.OfType<EnvModel>().Count(v => v.IsCorrupted);

    public static int CountDrifted(IEnvScope scope) =>
        scope.Rows.OfType<EnvModel>().Count(v => v.IsDrifted);

    public static int CountPending(IEnvScope scope) =>
        scope.Rows.OfType<EnvModel>().Count(v => v.State != EnvironmentalVariableState.Unchanged);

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

internal readonly record struct ScopeCounts(int Added, int Modified, int Deleted, int Corrupted, int Drifted);
