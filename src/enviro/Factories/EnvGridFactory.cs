using enviro.Models;
using enviro.Services;
using enviro.Static;
using System.ComponentModel;
using System.Text;

namespace enviro.Factories;

/// <summary>
/// Factory interface for creating DataGridView instances for environmental variables.
/// </summary>
internal interface IEnvGridFactory
{
    /// <summary>
    /// Creates a configured DataGridView for the specified environmental variable type.
    /// </summary>
    /// <param name="tab">The type of environmental variable (User or Machine).</param>
    /// <returns>A configured DataGridView instance.</returns>
    DataGridView Create(EnvironmentalVariableType tab);

    /// <summary>
    /// Connects a filter box and a match-count label to the grid. The grid hides rows whose name
    /// and value do not contain the filter text (case-insensitive), re-applies the filter after
    /// every list change and sort, and writes "N of M shown" (or "No matches") onto the label.
    /// </summary>
    /// <param name="grid">The grid to filter.</param>
    /// <param name="filter">The text box that supplies the filter text.</param>
    /// <param name="count">The label that shows how many rows the current filter keeps visible.</param>
    void AttachFilter(DataGridView grid, TextBox filter, Label count);

    /// <summary>
    /// The filter box connected to a grid.
    /// </summary>
    /// <param name="grid">The grid whose filter box should be returned.</param>
    /// <returns>The filter box attached through <see cref="AttachFilter"/>, or null when there is none.</returns>
    TextBox? FilterOf(DataGridView grid);

    /// <summary>
    /// Clears every attached filter box, showing all rows again.
    /// </summary>
    void ClearFilters();

    /// <summary>
    /// Shows only drifted rows on a grid. Combined with the filter text, so both restrictions can
    /// be active at once.
    /// </summary>
    /// <param name="grid">The grid to filter.</param>
    /// <param name="on">True to show only drifted rows, false to clear the restriction.</param>
    void SetDriftOnly(DataGridView grid, bool on);

    /// <summary>
    /// Whether a grid currently shows drifted rows only.
    /// </summary>
    /// <param name="grid">The grid whose flag should be returned.</param>
    /// <returns>True when the grid shows drifted rows only.</returns>
    bool DriftOnlyOf(DataGridView grid);

    /// <summary>
    /// Applies a persisted sort to a grid without toggling: sorts the scope's rows by the given
    /// property, sets that column's sort glyph and re-applies the filter.
    /// </summary>
    /// <param name="grid">The grid whose sort should be restored.</param>
    /// <param name="propertyName">The bound model property to sort by.</param>
    /// <param name="descending">Whether the sort is descending.</param>
    void RestoreSort(DataGridView grid, string propertyName, bool descending);
}

/// <summary>
/// Factory for creating and configuring DataGridView instances for displaying environmental variables.
/// </summary>
internal sealed class EnvGridFactory : IEnvGridFactory
{
    private const string StateIndicatorColumnName = "StateIndicator";

    private readonly IEnvService env;
    private readonly IContextMenuFactory cf;
    private readonly IActionFactory<EnvModel> af;
    private readonly ICorruptedPathService _corruption;

    // Filter boxes are owned by the tab pages; the grids live for the lifetime of the window.
    private readonly Dictionary<DataGridView, TextBox> _filters = [];

    // The match-count label of each filter row, in the same mapping style as the filter boxes.
    private readonly Dictionary<DataGridView, Label> _filterCounts = [];

    // Session-only drift filter state, per grid, in the same mapping style as the filter boxes.
    private readonly Dictionary<DataGridView, bool> _driftOnly = [];

    // One debounce timer per grid, same mapping style: each keystroke restarts it and the Tick
    // applies the filter once, instead of walking the rows on every keystroke.
    private readonly Dictionary<DataGridView, System.Windows.Forms.Timer> _filterTimers = [];

    // Rows the filter currently hides, per grid, so the empty-text fast path can skip the walk
    // when nothing is hidden. New rows default to visible, so after a reset/refill/sort a stale
    // count only costs one harmless re-show walk — a stale 0 can never skip a needed hide.
    private readonly Dictionary<DataGridView, int> _hiddenRows = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="EnvGridFactory"/> class.
    /// </summary>
    /// <param name="envService">The service for managing environmental variables.</param>
    /// <param name="actionFactory">The factory for creating action forms.</param>
    /// <param name="contextMenuFactory">The factory for creating context menus.</param>
    /// <param name="corruption">The service that owns the corrupted-path overlay.</param>
    public EnvGridFactory(IEnvService envService, IActionFactory<EnvModel> actionFactory, IContextMenuFactory contextMenuFactory, ICorruptedPathService corruption)
    {
        env = envService;
        cf = contextMenuFactory;
        af = actionFactory;
        _corruption = corruption;
    }

    /// <summary>
    /// Creates a DataGridView configured for displaying and editing environmental variables.
    /// Includes event handlers for double-click editing, corrupted variable check, right-click context menu, and cell formatting.
    /// </summary>
    /// <param name="tab">The type of environmental variable (User or Machine).</param>
    /// <returns>A fully configured DataGridView instance.</returns>
    public DataGridView Create(EnvironmentalVariableType tab)
    {
        DataGridView grid = new()
        {
            AutoSize = false,
            Dock = DockStyle.Fill,
            RowHeadersVisible = false,
            ReadOnly = true,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = true,
            ScrollBars = ScrollBars.Both,
            BorderStyle = BorderStyle.None,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            EditMode = DataGridViewEditMode.EditProgrammatically,
            AllowUserToResizeRows = false,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            // Off because the grid's own truncated-value tooltip would show next to the CellMouseEnter
            // tooltip below, which already covers a clipped Name/Value cell.
            ShowCellToolTips = false,
        };

        // The palette owns the grid chrome; the state colours still arrive per cell below.
        GridStyleHelper.ApplyGridTheme(grid);

        // Comfortable row density that follows the font/DPI size instead of a fixed pixel value.
        grid.RowTemplate.Height = grid.Font.Height + 12;

        var headerFont = new Font(grid.Font, FontStyle.Bold);
        grid.ColumnHeadersDefaultCellStyle.Font = headerFont;
        grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(4, 2, 4, 2);

        grid.AutoGenerateColumns = false;

        // The indicator column is first in the array below, and the column order is fixed
        // (AllowUserToOrderColumns stays false), so its index is 0 for the grid's lifetime.
        const int indicatorColumnIndex = 0;
        grid.Columns.AddRange([
            new DataGridViewTextBoxColumn()
            {
                Name = StateIndicatorColumnName,
                HeaderText = string.Empty,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
                Width = 28,
                SortMode = DataGridViewColumnSortMode.NotSortable,
                DefaultCellStyle = new DataGridViewCellStyle { Alignment = DataGridViewContentAlignment.MiddleCenter }
            },
            // Name fixed-width so a long Value cannot squeeze it in Fill mode; Value keeps Fill with a floor.
            new DataGridViewTextBoxColumn() { Name="NameText", HeaderText = "Name", DataPropertyName = nameof(EnvModel.Name), SortMode = DataGridViewColumnSortMode.Automatic, AutoSizeMode = DataGridViewAutoSizeColumnMode.None, Width = 240, MinimumWidth = 140 },
            new DataGridViewTextBoxColumn() { Name="PathText", HeaderText = "Value", DataPropertyName = nameof(EnvModel.Path), SortMode = DataGridViewColumnSortMode.Automatic, MinimumWidth = 120 }
        ]);

        var scope = env.GetScope(tab);

        // The grid binds to the service-owned rows, so every change arrives as a ListChanged event.
        var bindingSource = new BindingSource { DataSource = scope.Rows };

        grid.DataSource = bindingSource;

        grid.ColumnHeaderMouseClick += (s, e) =>
        {
            GridStyleHelper.SortGrid(grid, scope, e.ColumnIndex);
            ApplyFilter(grid);
        };

        // Corrupted variable detection: the service scans off the UI thread and debounces, so a
        // burst of changes costs one scan. The subscription is always attached so turning the
        // option on never requires rebuilding the grid.
        bindingSource.ListChanged += (s, e) =>
        {
            if (e.ListChangedType == ListChangedType.ItemChanged
                && e.PropertyDescriptor?.Name is nameof(EnvModel.IsCorrupted) or nameof(EnvModel.State)
                    or nameof(EnvModel.IsDrifted) or nameof(EnvModel.LiveValue))
            {
                // Overlay-only write: State, IsCorrupted and the drift overlay have no bound
                // column, so DataGridView repaints no cell for them and the row keeps its old
                // colour until something else invalidates the grid. Visibility depends on these
                // properties only under drift-only, so the filter re-runs only then (the #0005
                // current-row guard inside ApplyFilter still applies on that path); structural
                // changes and Name/Path edits below always take the full synchronous filter.
                if (DriftOnlyOf(grid))
                    ApplyFilter(grid);

                // Hidden rows keep their grid indices — the filter sets row.Visible, it never
                // removes — so the list position maps 1:1 to grid.Rows and one row repaints.
                if (e.NewIndex >= 0 && e.NewIndex < grid.Rows.Count)
                    grid.InvalidateRow(e.NewIndex);

                // No scan for overlay writes: a state change carries no new value, and the drift
                // properties never ask for one either — DriftService runs on its own triggers,
                // never as a reaction to its own overlay writes. A reset or restore still
                // reaches the scan through its Name/Path changes below.
                return;
            }

            // Rows may have been added, removed or reordered; keep the filter applied. This stays
            // synchronous for structural changes (Reset/ItemAdded/ItemDeleted) — the #0005 fix
            // hides the currency manager's current row safely only if the filter runs now.
            ApplyFilter(grid);

            _corruption.RequestScan(scope);
        };

        // Review the rows already bound to this grid; the service ignores the request while
        // validation is off.
        _corruption.RequestScan(scope);

        // Hover tells the row's story: a drifted row shows what the registry holds now, the
        // indicator column explains its glyph, and a clipped name/value cell shows its full text.
        var toolTip = new ToolTip();

        grid.Disposed += (_, _) =>
        {
            headerFont.Dispose();
            toolTip.Dispose();

            if (_filterTimers.Remove(grid, out var timer))
            {
                timer.Stop();
                timer.Dispose();
            }

            _filters.Remove(grid);
            _filterCounts.Remove(grid);
            _driftOnly.Remove(grid);
            _hiddenRows.Remove(grid);
        };

        // A PATH value has few spaces to wrap on, so the native tooltip draws it as one screen-wide
        // line; breaking it here keeps the popup a readable block.
        void ShowToolTip(string text) => toolTip.SetToolTip(grid, WrapToolTip(text));

        grid.CellMouseEnter += (s, e) =>
        {
            if (e.RowIndex < 0 || grid.Rows[e.RowIndex].DataBoundItem is not EnvModel model)
            {
                ShowToolTip(string.Empty);
                return;
            }

            if (model.IsDrifted)
            {
                ShowToolTip($"enviro: {model.OriginalPath}\nsystem: {model.LiveValue ?? "(deleted)"}");
                return;
            }

            if (e.ColumnIndex == indicatorColumnIndex)
            {
                ShowToolTip(DescribeState(model));
                return;
            }

            if (e.ColumnIndex >= 0 && grid.Columns[e.ColumnIndex].Name is "NameText" or "PathText")
            {
                var text = grid.Columns[e.ColumnIndex].Name == "NameText" ? model.Name : model.Path;
                ShowToolTip(TextRenderer.MeasureText(text, grid.Font).Width > grid.Columns[e.ColumnIndex].Width - 8
                    ? text
                    : string.Empty);
                return;
            }

            ShowToolTip(string.Empty);
        };

        grid.CellMouseDoubleClick += (s, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0) return;

            // The tab banner already says a read-only scope is read-only, so a double-click on it
            // stays silent; the scope rule itself is AdminChecker's.
            if (!AdminChecker.CanMutate(grid)) return;

            // The same guarded edit as the toolbar, the context menu and the shortcuts: the scope
            // comes from the grid's tab, so no elevation decision is taken from this factory.
            RowActionHelper.Edit(grid, env, af);
        };

        grid.MouseClick += (s, e) =>
        {
            if (e.Button == MouseButtons.Right)
            {
                // Getting the place of the cursor
                var hit = grid.HitTest(e.X, e.Y);

                // Clicking the empty area offers Create, or nothing on a read-only scope.
                if (hit.RowIndex < 0)
                {
                    if (cf.CreateForEmptyArea(grid) is { } emptyMenu)
                    {
                        DisposeOnClose(emptyMenu, grid);
                        emptyMenu.Show(grid, e.Location);
                    }
                    return;
                }

                // A right-click inside the current multi-selection keeps it, so the menu acts
                // on every selected row; outside it collapses to the clicked row.
                if (!grid.SelectedRows.Cast<DataGridViewRow>().Any(r => r.Index == hit.RowIndex))
                    grid.CurrentCell = grid[hit.ColumnIndex, hit.RowIndex];

                // A filter that hid every row nulled the current cell, and the fast path that
                // restores visibility never sets it back — so CurrentRow can be null here even
                // though the clicked row is still selected.
                if (grid.CurrentRow is null)
                    grid.CurrentCell = grid[hit.ColumnIndex, hit.RowIndex];

                if (grid.CurrentRow?.DataBoundItem is not EnvModel model)
                    return;

                var cms = cf.CreateForRow(grid, model);
                DisposeOnClose(cms, grid);
                cms.Show(grid, e.Location);
            }
        };

        grid.CellFormatting += (s, e) =>
            {
                if (e.RowIndex < 0 || e.ColumnIndex < 0 || grid.Rows[e.RowIndex].DataBoundItem is not EnvModel pm)
                    return;

                GridStyleHelper.ApplyStateFormatting(e, pm, grid.Font);

                // The indicator column is unbound: render the state glyph from the model.
                if (e.ColumnIndex == indicatorColumnIndex)
                {
                    e.Value = GridStyleHelper.GetStateIndicator(pm);
                    e.FormattingApplied = true;
                }
            };

        return grid;
    }

    /// <summary>
    /// Connects a filter box and its match-count label to the grid and applies the current text immediately.
    /// </summary>
    /// <param name="grid">The grid to filter.</param>
    /// <param name="filter">The text box that supplies the filter text.</param>
    /// <param name="count">The label that shows how many rows the current filter keeps visible.</param>
    public void AttachFilter(DataGridView grid, TextBox filter, Label count)
    {
        _filters[grid] = filter;
        _filterCounts[grid] = count;

        if (_filterTimers.TryGetValue(grid, out var existingTimer))
        {
            existingTimer.Stop();
            existingTimer.Dispose();
        }

        // Keystrokes are debounced (~120 ms): each one restarts the timer and the walk runs once
        // the typing pauses. Clearing to empty text applies immediately, so Esc stays instant.
        var timer = new System.Windows.Forms.Timer { Interval = 120 };
        timer.Tick += (_, _) =>
        {
            timer.Stop();

            // The form can close with a debounce still pending; a disposed grid must not be touched.
            if (grid.IsDisposed)
                return;

            ApplyFilter(grid);
        };
        _filterTimers[grid] = timer;

        filter.TextChanged += (_, _) =>
        {
            if (filter.Text.Trim().Length == 0 && !DriftOnlyOf(grid))
            {
                timer.Stop();
                ApplyFilter(grid);
                return;
            }

            timer.Stop();
            timer.Start();
        };
    }

    /// <summary>
    /// The filter box connected to a grid; the mapping is owned here, so the shell never has to
    /// find the box by control type.
    /// </summary>
    /// <param name="grid">The grid whose filter box should be returned.</param>
    /// <returns>The filter box attached through <see cref="AttachFilter"/>, or null when there is none.</returns>
    public TextBox? FilterOf(DataGridView grid) => _filters.GetValueOrDefault(grid);

    /// <summary>
    /// Clears every attached filter box, showing all rows again.
    /// </summary>
    public void ClearFilters()
    {
        foreach (var grid in _filters.Keys)
        {
            FilterOf(grid)?.Clear();

            // Clear() raises TextChanged, which already applies on the empty-text path; this
            // settles the drift-only case too, where the timer would otherwise wait out its
            // interval before the rows come back.
            ApplyFilter(grid);
        }
    }

    /// <inheritdoc/>
    public void SetDriftOnly(DataGridView grid, bool on)
    {
        _driftOnly[grid] = on;
        ApplyFilter(grid);
    }

    /// <inheritdoc/>
    public bool DriftOnlyOf(DataGridView grid) => _driftOnly.GetValueOrDefault(grid);

    /// <inheritdoc/>
    public void RestoreSort(DataGridView grid, string propertyName, bool descending)
    {
        var column = grid.Columns.Cast<DataGridViewColumn>()
            .FirstOrDefault(c => c.DataPropertyName == propertyName);

        if (column is null || ControlHelper.GetScope(grid, env) is not { } scope)
            return;

        scope.Sort(
            propertyName,
            descending ? ListSortDirection.Descending : ListSortDirection.Ascending);

        GridStyleHelper.ApplySortGlyph(grid, column, descending ? SortOrder.Descending : SortOrder.Ascending);

        ApplyFilter(grid);
    }

    /// <summary>
    /// Hides the rows the filter text and the drift-only flag exclude. The bound list itself is
    /// never touched, so sorting and change tracking are unaffected. The selection is kept on a
    /// visible row; when nothing matches, the current cell is cleared.
    /// </summary>
    /// <param name="grid">The grid whose filter should be applied.</param>
    private static void DisposeOnClose(ContextMenuStrip menu, DataGridView grid) =>
        menu.Closed += (_, _) =>
        {
            if (grid.IsHandleCreated && !grid.IsDisposed)
                grid.BeginInvoke(menu.Dispose);
            else
                menu.Dispose();
        };

    private void ApplyFilter(DataGridView grid)
    {
        // A direct caller (list change, sort, drift toggle, clear) must not be overtaken by a
        // debounced apply still pending from typing.
        _filterTimers.GetValueOrDefault(grid)?.Stop();

        var driftOnly = DriftOnlyOf(grid);
        var text = FilterOf(grid)?.Text.Trim() ?? string.Empty;

        // Fast path: no restriction active and nothing hidden — the label is already empty, so
        // report every row as visible without walking them.
        if (text.Length == 0 && !driftOnly && _hiddenRows.GetValueOrDefault(grid) == 0)
        {
            UpdateFilterCount(grid, text, driftOnly, grid.Rows.Count);
            return;
        }

        // One predicate for the guard and the loop: drift-only can hide the current row even with
        // an empty text filter (MatchesFilter is true for empty text), and hiding the currency
        // manager's row throws.
        bool Visible(EnvModel m) => ControlHelper.MatchesFilter(m.Name, m.Path, text) && (!driftOnly || m.IsDrifted);

        // Clear the current cell first so WinForms does not try to keep a row that is about to be hidden.
        if (grid.CurrentRow is { DataBoundItem: EnvModel current } && !Visible(current))
            grid.CurrentCell = null;

        // Single walk: assign only on change and tally visible and hidden in the same pass. An
        // empty filter with rows still hidden re-shows everything here and resets the count.
        var visible = 0;
        var hidden = 0;

        foreach (DataGridViewRow row in grid.Rows)
        {
            var show = row.DataBoundItem is not EnvModel model || Visible(model);

            if (!show && row.Selected)
                row.Selected = false;

            if (row.Visible != show)
                row.Visible = show;

            if (show)
                visible++;
            else
                hidden++;
        }

        _hiddenRows[grid] = hidden;

        EnsureVisibleSelection(grid);
        UpdateFilterCount(grid, text, driftOnly, visible);
    }

    /// <summary>
    /// Writes the match count onto the filter row's label: empty while no restriction is active,
    /// "No matches" when the filter hides everything, otherwise "N of M shown".
    /// </summary>
    /// <param name="grid">The grid whose count label should be updated.</param>
    /// <param name="text">The trimmed filter text.</param>
    /// <param name="driftOnly">Whether the drift-only restriction is active.</param>
    /// <param name="visible">Rows still visible, tallied by the filter walk that calls this.</param>
    private void UpdateFilterCount(DataGridView grid, string text, bool driftOnly, int visible)
    {
        if (_filterCounts.GetValueOrDefault(grid) is not { } count)
            return;

        if (text.Length == 0 && !driftOnly)
        {
            count.Text = string.Empty;
            return;
        }

        count.Text = visible == 0
            ? "No matches"
            : $"{visible} of {grid.Rows.Count} shown";
    }

    /// <summary>
    /// The indicator column's glyph in words, so a row's state reads without the legend tooltip.
    /// </summary>
    /// <param name="model">The row's model.</param>
    /// <returns>The tooltip text, or an empty string for an unchanged, unmarked row.</returns>
    private static string DescribeState(EnvModel model)
    {
        if (model.IsCorrupted)
            return "Corrupted — the value points to a missing location";

        return model.State switch
        {
            EnvironmentalVariableState.Added => "Added — not applied yet",
            EnvironmentalVariableState.Modified => $"Modified — original: {model.OriginalPath}",
            EnvironmentalVariableState.Deleted => "Marked for deletion — not applied yet",
            _ => string.Empty,
        };
    }

    /// <summary>
    /// Breaks a long tooltip line at a path separator or space so the native tooltip does not draw
    /// a PATH value as one screen-wide line.
    /// </summary>
    /// <param name="text">The tooltip text, possibly multi-line already.</param>
    /// <param name="width">The maximum characters per line.</param>
    /// <returns>The text with lines no longer than <paramref name="width"/> characters.</returns>
    internal static string WrapToolTip(string text, int width = 64)
    {
        if (text.Length <= width)
            return text;

        var sb = new StringBuilder(text.Length + text.Length / width);

        foreach (var line in text.Split('\n'))
        {
            for (var start = 0; start < line.Length;)
            {
                var take = Math.Min(width, line.Length - start);

                if (start + take < line.Length)
                {
                    // Prefer a separator so a path breaks between segments, not inside one.
                    var cut = line.LastIndexOfAny([';', '\\', '/', ' '], start + take - 1, take);

                    if (cut > start)
                        take = cut - start + 1;
                }

                sb.Append(line, start, take).Append('\n');
                start += take;
            }
        }

        return sb.ToString().TrimEnd('\n');
    }

    /// <summary>
    /// Moves the selection to the first visible row when the previous one was filtered out.
    /// </summary>
    /// <param name="grid">The grid whose selection should be repaired.</param>
    private static void EnsureVisibleSelection(DataGridView grid)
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
        firstVisible.Selected = true;
    }
}
