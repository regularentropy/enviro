using System.Diagnostics.CodeAnalysis;
using enviro.Models;
using enviro.Services;
using enviro.Static;

namespace enviro.Factories;

internal static class RowActionHelper
{
    public static bool TryGetMutableScope(
        DataGridView grid, IEnvService env, [NotNullWhen(true)] out IEnvScope? scope)
    {
        scope = ControlHelper.GetScope(grid, env);
        return scope is not null && AdminChecker.ValidateTab(grid);
    }

    public static void Create(DataGridView grid, IEnvService env, IActionFactory<EnvModel> forms)
    {
        if (!TryGetMutableScope(grid, env, out var scope))
            return;

        // ShowDialog only hides the form, so a using is required to dispose it and release the graph.
        using var form = forms.Create(scope.Type);
        form.ShowDialog();
    }

    public static void Edit(DataGridView grid, IEnvService env, IActionFactory<EnvModel> forms)
    {
        if (!TryGetMutableScope(grid, env, out var scope))
            return;

        var selected = ControlHelper.GetSelectedModels(grid);
        var model = selected.Count == 1 ? selected[0] : ControlHelper.GetCurrentModel(grid);

        if (model is not null)
        {
            // ShowDialog only hides the form, so a using is required to dispose it and release the graph.
            using var form = forms.Create(model, scope.Type);
            form.ShowDialog();
        }
    }

    public static void Delete(DataGridView grid, IEnvService env, IUndoHistory undoHistory)
    {
        if (!TryGetMutableScope(grid, env, out var scope))
            return;

        var models = ControlHelper.GetSelectedModels(grid);

        if (models.Count == 0)
            return;

        using var batch = undoHistory.BeginBatch();

        foreach (var model in models)
            scope.Delete(model);
    }
}
