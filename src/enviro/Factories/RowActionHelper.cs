using System.Diagnostics.CodeAnalysis;
using enviro.Models;
using enviro.Services;
using enviro.Static;

namespace enviro.Factories;

/// <summary>
/// Scope-guarded create, edit and delete operations shared by the context menu, the toolbar
/// and the keyboard shortcuts.
/// </summary>
internal static class RowActionHelper
{
    /// <summary>
    /// Resolves the grid's scope and runs the mutation guard on it in one step: a control with
    /// no scope-carrying ancestor fails closed, and a read-only scope shows the one dialog.
    /// </summary>
    /// <param name="grid">The grid that determines the scope.</param>
    /// <param name="env">The store the scope is resolved on.</param>
    /// <param name="scope">The grid's scope when the guard passed; null otherwise.</param>
    /// <returns>True when the scope exists and accepts mutations in this session.</returns>
    public static bool TryGetMutableScope(
        DataGridView grid, IEnvService env, [NotNullWhen(true)] out IEnvScope? scope)
    {
        scope = ControlHelper.GetScope(grid, env);
        return scope is not null && AdminChecker.ValidateTab(grid);
    }

    /// <summary>
    /// Opens the create dialog for the grid's scope.
    /// </summary>
    /// <param name="grid">The grid that determines the scope.</param>
    /// <param name="env">The store that owns the scopes.</param>
    /// <param name="forms">The factory that builds the entry dialog.</param>
    public static void Create(DataGridView grid, IEnvService env, IActionFactory<EnvModel> forms)
    {
        if (!TryGetMutableScope(grid, env, out var scope))
            return;

        // ShowDialog only hides the form, so a using is required to dispose it and release the graph.
        using var form = forms.Create(scope.Type);
        form.ShowDialog();
    }

    /// <summary>
    /// Opens the edit dialog for the grid's single selected row, falling back to the current row
    /// when the selection is not exactly one row. The double-click and context-menu paths collapse
    /// selection to the clicked row, so they are unchanged.
    /// </summary>
    /// <param name="grid">The grid that holds the row and determines the scope.</param>
    /// <param name="env">The store that owns the scopes.</param>
    /// <param name="forms">The factory that builds the entry dialog.</param>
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

    /// <summary>
    /// Removes the grid's selected rows, through the scope so state tracking stays intact.
    /// A bulk delete is wrapped in one undo batch, so it is a single undo step like an import.
    /// </summary>
    /// <param name="grid">The grid that holds the rows and determines the scope.</param>
    /// <param name="env">The store that owns the scopes.</param>
    /// <param name="undoHistory">The history the batch is opened on.</param>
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
