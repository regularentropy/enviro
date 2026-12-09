using enviro.Models;
using enviro.Services;
using System.ComponentModel;
using System.Data;
using System.Runtime.CompilerServices;

namespace enviro.Static;

internal static class GridStyleHelper
{
    public static void ApplyGridTheme(DataGridView grid)
    {
        grid.BackgroundColor = ThemePalette.GridBackground;
        grid.GridColor = ThemePalette.GridLines;

        grid.DefaultCellStyle.BackColor = ThemePalette.GridBackground;
        grid.DefaultCellStyle.ForeColor = ThemePalette.CellText;

        grid.EnableHeadersVisualStyles = ThemePalette.SystemHeaders;
        grid.ColumnHeadersDefaultCellStyle.BackColor = ThemePalette.HeaderBackground;
        grid.ColumnHeadersDefaultCellStyle.ForeColor = ThemePalette.HeaderText;
        grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = ThemePalette.HeaderBackground;
        grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = ThemePalette.HeaderText;
        grid.RowHeadersDefaultCellStyle.BackColor = ThemePalette.HeaderBackground;
        grid.RowHeadersDefaultCellStyle.ForeColor = ThemePalette.HeaderText;

        // Follow the font/DPI size instead of a fixed pixel height.
        grid.RowTemplate.Height = grid.Font.Height + 12;
    }

    public static void ApplyStateFormatting(DataGridViewCellFormattingEventArgs e, EnvModel model, Font fallbackFont)
    {
        var colors = ThemePalette.Row(model.State, model.IsCorrupted, model.IsDrifted);

        e.CellStyle.BackColor = colors.Background;
        e.CellStyle.SelectionBackColor = colors.SelectionBackground;
        e.CellStyle.SelectionForeColor = ThemePalette.SelectionText;

        if (model.State == EnvironmentalVariableState.Deleted)
        {
            // One strikeout derivative per base font, cached for its lifetime: a fresh Font per
            // formatting pass would churn GDI handles towards the process-wide cap and is never
            // disposed per paint. The derivative is collected together with its base font.
            var baseFont = e.CellStyle.Font ?? fallbackFont;
            e.CellStyle.Font = StrikeoutFonts.GetValue(baseFont, f => new Font(f, FontStyle.Strikeout));
        }
    }

    private static readonly ConditionalWeakTable<Font, Font> StrikeoutFonts = new();

    public static string GetStateIndicator(EnvModel model) =>
        model.IsCorrupted
            ? "!"
            : model.IsDrifted
            ? "≠"
            : model.State switch
            {
                EnvironmentalVariableState.Added => "+",
                EnvironmentalVariableState.Modified => "~",
                EnvironmentalVariableState.Deleted => "–",
                _ => string.Empty
            };

    public static void SortGrid(DataGridView grid, IEnvScope scope, int columnIndex)
    {
        var column = grid.Columns[columnIndex];
        var propertyName = column.DataPropertyName;

        if (string.IsNullOrEmpty(propertyName)) return;

        var sortOrder = column.HeaderCell.SortGlyphDirection == SortOrder.Ascending
            ? SortOrder.Descending
            : SortOrder.Ascending;

        // Capture the user's place before the bound list is cleared and refilled.
        var selectedModel = grid.CurrentRow?.DataBoundItem as EnvModel;
        var selectedColumn = grid.CurrentCell?.ColumnIndex ?? 0;
        var firstDisplayedRow = grid.FirstDisplayedScrollingRowIndex;

        scope.Sort(
            propertyName,
            sortOrder == SortOrder.Ascending ? ListSortDirection.Ascending : ListSortDirection.Descending);

        ApplySortGlyph(grid, column, sortOrder);

        RestorePosition(grid, selectedModel, selectedColumn, firstDisplayedRow);
    }

    public static void ApplySortGlyph(DataGridView grid, DataGridViewColumn column, SortOrder order)
    {
        foreach (DataGridViewColumn col in grid.Columns)
            col.HeaderCell.SortGlyphDirection = SortOrder.None;

        column.HeaderCell.SortGlyphDirection = order;
    }

    private static void RestorePosition(DataGridView grid, EnvModel? selectedModel, int columnIndex, int firstDisplayedRow)
    {
        if (selectedModel is not null && grid.Rows.Count > 0 && grid.Columns.Count > 0)
        {
            var rowIndex = FindRow(grid, selectedModel);

            if (rowIndex >= 0 && grid.Rows[rowIndex].Visible)
            {
                grid.CurrentCell = grid[Math.Clamp(columnIndex, 0, grid.Columns.Count - 1), rowIndex];
                grid.Rows[rowIndex].Selected = true;
            }
        }

        if (firstDisplayedRow >= 0 && firstDisplayedRow < grid.Rows.Count && grid.Rows[firstDisplayedRow].Visible)
            grid.FirstDisplayedScrollingRowIndex = firstDisplayedRow;
    }

    private static int FindRow(DataGridView grid, EnvModel model)
    {
        foreach (DataGridViewRow row in grid.Rows)
        {
            if (ReferenceEquals(row.DataBoundItem, model))
                return row.Index;
        }

        return -1;
    }
}
