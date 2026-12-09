using enviro.Models;
using enviro.Services;

namespace enviro.Static;

/// <summary>
/// Static helper class for extracting information from controls.
/// </summary>
internal static class ControlHelper
{
    /// <summary>
    /// Gets the currently selected environmental variable model from a DataGridView.
    /// </summary>
    /// <param name="grid">The DataGridView to extract the model from.</param>
    /// <returns>The EnvModel bound to the current row, or null if no row is selected.</returns>
    public static EnvModel? GetCurrentModel(DataGridView grid) =>
        grid.CurrentRow?.DataBoundItem as EnvModel;

    /// <summary>
    /// Gets the models of all selected rows, ordered by row index so bulk actions are
    /// deterministic regardless of the order the user clicked the rows.
    /// </summary>
    /// <param name="grid">The DataGridView whose selection to read.</param>
    /// <returns>The selected models, in row order; empty when nothing is selected.</returns>
    public static IReadOnlyList<EnvModel> GetSelectedModels(DataGridView grid) =>
        [.. grid.SelectedRows.Cast<DataGridViewRow>()
            .Where(row => row.Visible)
            .OrderBy(row => row.Index)
            .Select(row => row.DataBoundItem as EnvModel)
            .OfType<EnvModel>()];

    /// <summary>
    /// Determines the environmental variable type carried by the nearest ancestor control's
    /// <see cref="Control.Tag"/>; <c>TabFactory</c> tags each tab page with its scope.
    /// </summary>
    /// <param name="control">The control whose ancestor chain will be walked, starting with the control itself.</param>
    /// <returns>The scope of the nearest scope-carrying ancestor, or null when no ancestor carries one.</returns>
    public static EnvironmentalVariableType? GetTabType(Control control)
    {
        for (var c = control; c is not null; c = c.Parent)
        {
            if (c.Tag is EnvironmentalVariableType scope)
                return scope;
        }

        return null;
    }

    /// <summary>
    /// Resolves the scope that owns the given control: the nearest scope-carrying ancestor's
    /// <see cref="Control.Tag"/> through the service's fail-closed mapping. A control with no
    /// scope-carrying ancestor yields null — never a default scope.
    /// </summary>
    /// <param name="control">The control whose scope is wanted (typically a DataGridView).</param>
    /// <param name="env">The store the scope is resolved on.</param>
    /// <returns>The grid's scope, or null when no ancestor carries one.</returns>
    public static IEnvScope? GetScope(Control control, IEnvService env) =>
        GetTabType(control) is { } type ? env.GetScope(type) : null;

    /// <summary>
    /// Whether a name/value pair matches the filter text in either field, case-insensitive.
    /// Empty text matches everything. Shared by the main grids and the review window, which
    /// filter rows by name and value alike.
    /// </summary>
    /// <param name="name">The row's name.</param>
    /// <param name="value">The row's value.</param>
    /// <param name="text">The trimmed filter text, possibly empty.</param>
    /// <returns>True when the name or value contains the text, ignoring case.</returns>
    public static bool MatchesFilter(string name, string value, string text) =>
        text.Length == 0
        || name.Contains(text, StringComparison.OrdinalIgnoreCase)
        || value.Contains(text, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Esc empties the filter box instead of doing nothing.
    /// </summary>
    /// <param name="filter">The filter box the handler is attached to.</param>
    public static void AttachEscClear(TextBox filter) =>
        filter.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
            {
                filter.Clear();
                e.SuppressKeyPress = true;
            }
        };
}
