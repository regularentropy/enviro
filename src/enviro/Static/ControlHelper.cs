using enviro.Models;
using enviro.Services;

namespace enviro.Static;

internal static class ControlHelper
{
    public static EnvModel? GetCurrentModel(DataGridView grid) =>
        grid.CurrentRow?.DataBoundItem as EnvModel;

    public static IReadOnlyList<EnvModel> GetSelectedModels(DataGridView grid) =>
        [.. grid.SelectedRows.Cast<DataGridViewRow>()
            .Where(row => row.Visible)
            .OrderBy(row => row.Index)
            .Select(row => row.DataBoundItem as EnvModel)
            .OfType<EnvModel>()];

    public static EnvironmentalVariableType? GetTabType(Control control)
    {
        for (var c = control; c is not null; c = c.Parent)
        {
            if (c.Tag is EnvironmentalVariableType scope)
                return scope;
        }

        return null;
    }

    public static IEnvScope? GetScope(Control control, IEnvService env) =>
        GetTabType(control) is { } type ? env.GetScope(type) : null;

    public static bool MatchesFilter(string name, string value, string text) =>
        text.Length == 0
        || name.Contains(text, StringComparison.OrdinalIgnoreCase)
        || value.Contains(text, StringComparison.OrdinalIgnoreCase);

    public static int FilterRows(
        DataGridView grid,
        Func<DataGridViewRow, bool> predicate,
        bool clearSelectionOnHide = false)
    {
        var visible = 0;

        foreach (DataGridViewRow row in grid.Rows)
        {
            var show = predicate(row);

            if (clearSelectionOnHide && !show && row.Selected)
                row.Selected = false;

            if (row.Visible != show)
                row.Visible = show;

            if (show)
                visible++;
        }

        return visible;
    }

    public static string FormatMatchCount(int visible, int total) =>
        visible == 0 ? "No matches" : $"{visible} of {total} shown";

    public static void AttachEscClear(TextBox filter) =>
        filter.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
            {
                filter.Clear();
                e.SuppressKeyPress = true;
            }
        };

    public static void EnsureVisibleCurrentCell(DataGridView grid, bool selectRow = false)
    {
        if (grid.CurrentRow is { Visible: true })
            return;

        var firstVisible = grid.Rows.Cast<DataGridViewRow>().FirstOrDefault(r => r.Visible);

        if (firstVisible is null)
        {
            grid.CurrentCell = null;
            return;
        }

        grid.CurrentCell = firstVisible.Cells[0];
        if (selectRow)
            firstVisible.Selected = true;
    }
}
