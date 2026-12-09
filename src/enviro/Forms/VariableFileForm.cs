using enviro.Models;
using enviro.Services;
using enviro.Static;

namespace enviro.Forms;

internal enum VariableFileDirection
{
    Export,

    Import,
}

internal sealed partial class VariableFileForm : Form
{
    private readonly IReadOnlyList<VariableFileEntry> _entries;
    private readonly VariableFileDirection _direction;
    private readonly HashSet<(EnvironmentalVariableType Scope, string Name)>? _preselected;

    // Set while a bulk action rewrites many checkboxes, so the footer is refreshed once.
    private bool _updatingSelection;

    // The last selection of more than one row. A checkbox click collapses the grid's selection
    // to the clicked row before the toggle fires, so the group is remembered here and the
    // click on one of its rows toggles all of them — the same as Space.
    private List<DataGridViewRow> _multiSelection = [];

    // True between CellMouseDown on a checkbox cell inside _multiSelection and the matching
    // CellValueChanged, so the single-row SelectionChanged caused by the click does not discard
    // the group before it can be toggled.
    private bool _pendingGroupClick;

    // Debounces the filter box (~120 ms): each keystroke restarts it and the row walk runs once
    // the typing pauses. It rides the designer's components container, so the form's Dispose
    // releases it with the rest of the components.
    private readonly DebouncedGridFilter _filterTimer;

    public VariableFileForm(
        string title,
        VariableFileDirection direction,
        IReadOnlyList<VariableFileEntry> entries,
        IReadOnlyCollection<(EnvironmentalVariableType Scope, string Name)>? preselected = null)
    {
        _entries = entries;
        _direction = direction;
        _preselected = direction == VariableFileDirection.Export && preselected is { Count: > 0 }
            ? new HashSet<(EnvironmentalVariableType Scope, string Name)>(preselected, ScopeNameComparer.Instance)
            : null;

        InitializeComponent();

        Text = title;
        acceptButton.Text = direction == VariableFileDirection.Export ? "Export" : "Import";
        introLabel.Text = direction == VariableFileDirection.Export
            ? "Choose the variables to write to the file."
            : "Choose the variables to merge into the workspace.";
        hintLabel.Text = direction == VariableFileDirection.Export
            ? (_preselected is not null
                ? "Only the variables selected in the grid start checked. Space or a checkbox click toggles all selected rows, Delete clears them."
                : "Every variable starts selected; clear the ones the file should not carry. Space or a checkbox click toggles all selected rows, Delete clears them.")
            : "Rows listed as Overwrites start unselected. Invalid and machine entries cannot be selected. Space or a checkbox click toggles all selected rows, Delete clears them.";
        statusColumn.Visible = direction == VariableFileDirection.Import;
        currentValueColumn.Visible = direction == VariableFileDirection.Import;

        GridStyleHelper.ApplyGridTheme(entriesGrid);
        entriesGrid.CurrentCellDirtyStateChanged += GridCurrentCellDirtyStateChanged;
        entriesGrid.CellValueChanged += GridCellValueChanged;

        // The review grid gets the same filter behaviour as the main grids: hide rows whose
        // name and value do not contain the text, Esc clears. Checkbox states are untouched.
        // Keystrokes are debounced; clearing to empty text applies immediately, so Esc stays
        // instant. The timer is added to the designer's components container for disposal.
        components ??= new System.ComponentModel.Container();
        _filterTimer = new DebouncedGridFilter(filterTextBox, ApplyFilter, container: components);
        ControlHelper.AttachEscClear(filterTextBox);

        // Multi-select bulk keys: Space toggles every selected row's checkbox (to the opposite
        // of the focused row's), Delete unchecks them. A single selected row keeps the checkbox
        // cell's native Space handling. Entries that cannot be selected are skipped.
        entriesGrid.KeyDown += GridKeyDown;

        // Remember every multi-selection; a click on any other cell forgets the group.
        entriesGrid.SelectionChanged += (_, _) =>
        {
            if (_updatingSelection)
                return;

            if (entriesGrid.SelectedRows.Count > 1)
                _multiSelection = entriesGrid.SelectedRows.Cast<DataGridViewRow>().Where(r => r.Visible).ToList();
            else if (!_pendingGroupClick)
                _multiSelection = [];
        };
        entriesGrid.CellMouseDown += (_, e) =>
        {
            if (e.RowIndex >= 0
                && e.ColumnIndex == selectedColumn.Index
                && _multiSelection.Any(r => r.Index == e.RowIndex))
            {
                _pendingGroupClick = true;
            }
            else
            {
                _pendingGroupClick = false;
                _multiSelection = [];
            }
        };

        FillGrid();
        UpdateAcceptState();
    }

    public IReadOnlyList<VariableFileEntry> SelectedEntries { get; private set; } = [];

    private void FillGrid()
    {
        entriesGrid.Rows.Clear();

        foreach (var entry in _entries)
        {
            var index = entriesGrid.Rows.Add(
                IsSelectedByDefault(entry),
                entry.Scope,
                entry.Name,
                entry.Value,
                entry.CurrentValue ?? string.Empty,
                DescribeStatus(entry.Status));

            var row = entriesGrid.Rows[index];

            row.Tag = entry;
            row.Cells[nameColumn.Index].ToolTipText = entry.Name;
            row.Cells[valueColumn.Index].ToolTipText = entry.Value;
            row.Cells[currentValueColumn.Index].ToolTipText = entry.CurrentValue ?? string.Empty;
            StyleStatus(row.Cells[statusColumn.Index], entry.Status);

            // A skipped or elevation-gated entry is visible but cannot be chosen.
            if (IsSelectable(entry))
                continue;

            row.Cells[selectedColumn.Index].ReadOnly = true;
            row.DefaultCellStyle.ForeColor = ThemePalette.MutedText;
        }
    }

    private bool IsSelectedByDefault(VariableFileEntry entry) =>
        _direction == VariableFileDirection.Export
            ? _preselected is null || _preselected.Contains((entry.Scope, entry.Name))
            : entry.Status is VariableFileEntryStatus.New or VariableFileEntryStatus.Unchanged;

    private bool IsSelectable(VariableFileEntry entry) =>
        _direction == VariableFileDirection.Export
        || entry.Status is not (VariableFileEntryStatus.Skipped or VariableFileEntryStatus.MachineSkipped);

    private static string DescribeStatus(VariableFileEntryStatus? status) => status switch
    {
        VariableFileEntryStatus.New => "New",
        VariableFileEntryStatus.Overwrites => "Overwrites",
        VariableFileEntryStatus.Unchanged => "Unchanged",
        VariableFileEntryStatus.Skipped => "Skipped",
        VariableFileEntryStatus.MachineSkipped => "Machine skipped",
        _ => string.Empty,
    };

    private static void StyleStatus(DataGridViewCell cell, VariableFileEntryStatus? status)
    {
        cell.Style.BackColor = ThemePalette.FileStatusBackground(status);

        if (status is VariableFileEntryStatus.Unchanged
            or VariableFileEntryStatus.Skipped
            or VariableFileEntryStatus.MachineSkipped)
            cell.Style.ForeColor = ThemePalette.MutedText;
    }

    private void GridCurrentCellDirtyStateChanged(object? sender, EventArgs e)
    {
        if (entriesGrid.IsCurrentCellDirty)
            entriesGrid.CommitEdit(DataGridViewDataErrorContexts.Commit);
    }

    private void GridCellValueChanged(object? sender, DataGridViewCellEventArgs e)
    {
        if (_updatingSelection || e.RowIndex < 0 || e.ColumnIndex != selectedColumn.Index)
            return;

        UpdateAcceptState();

        if (_multiSelection.Count > 1
            && _multiSelection.Any(r => r.Index == e.RowIndex)
            && entriesGrid.Rows[e.RowIndex].Cells[e.ColumnIndex].Value is bool newValue)
        {
            SetRowsChecked(
                _multiSelection.Where(row => row.Index != e.RowIndex && row.Visible),
                newValue,
                keepSelected: true);

            _multiSelection = entriesGrid.SelectedRows.Count > 1
                ? entriesGrid.SelectedRows.Cast<DataGridViewRow>().Where(r => r.Visible).ToList()
                : [];
        }
    }

    private void GridKeyDown(object? sender, KeyEventArgs e)
    {
        if (entriesGrid.IsCurrentCellInEditMode)
            return;

        var selected = entriesGrid.SelectedRows.Cast<DataGridViewRow>().ToList();

        if (selected.Count == 0)
            return;

        bool? target = e.KeyCode switch
        {
            Keys.Space when selected.Count > 1 => !(entriesGrid.CurrentRow?.Cells[selectedColumn.Index].Value is true),
            Keys.Delete => false,
            _ => null,
        };

        if (target is not { } value)
            return;

        e.SuppressKeyPress = true;
        entriesGrid.EndEdit();

        SetRowsChecked(selected, value);
    }

    private void ApplyFilter()
    {
        // A direct caller must not be overtaken by a debounced apply still pending from typing.
        _filterTimer.Stop();
        _pendingGroupClick = false;
        _multiSelection = [];

        var text = filterTextBox.Text.Trim();

        // Single walk: assign only on change and tally the visible rows in the same pass.
        var visible = ControlHelper.FilterRows(
            entriesGrid,
            row => row.Tag is not VariableFileEntry entry
                || ControlHelper.MatchesFilter(entry.Name, entry.Value, text));

        // The footer carries the match count while a filter is active, like the main grids.
        UpdateAcceptState(visible);
    }

    private void SelectAllClicked(object? sender, EventArgs e) => SetSelection(selected: true);

    private void SelectNoneClicked(object? sender, EventArgs e) => SetSelection(selected: false);

    private void SetSelection(bool selected)
    {
        entriesGrid.EndEdit();
        var rows = filterTextBox.Text.Trim().Length > 0
            ? entriesGrid.Rows.Cast<DataGridViewRow>().Where(row => row.Visible)
            : entriesGrid.Rows.Cast<DataGridViewRow>();
        SetRowsChecked(rows, selected);
    }

    private void SetRowsChecked(IEnumerable<DataGridViewRow> rows, bool isChecked, bool keepSelected = false)
    {
        _updatingSelection = true;

        try
        {
            foreach (var row in rows)
            {
                if (row.Tag is VariableFileEntry entry && IsSelectable(entry))
                {
                    row.Cells[selectedColumn.Index].Value = isChecked;
                    if (keepSelected)
                        row.Selected = true;
                }
            }
        }
        finally
        {
            _updatingSelection = false;
            if (keepSelected)
                _pendingGroupClick = false;
        }

        UpdateAcceptState();
    }

    private void UpdateAcceptState(int? visibleCount = null)
    {
        var selected = entriesGrid.Rows
            .Cast<DataGridViewRow>()
            .Count(row => row.Cells[selectedColumn.Index].Value is true);

        var selectable = _entries.Count(IsSelectable);

        var count = selectable == 0
            ? "No entries can be selected."
            : selected == 0
                ? "Select at least one variable."
                : $"{selected} of {selectable} selected";

        var isFiltered = filterTextBox.Text.Trim().Length > 0;
        var selectableInView = 0;
        var selectedInView = 0;

        if (isFiltered)
        {
            var visible = 0;
            foreach (DataGridViewRow row in entriesGrid.Rows)
            {
                if (!row.Visible)
                    continue;

                visible++;
                if (row.Tag is VariableFileEntry entry && IsSelectable(entry))
                {
                    selectableInView++;
                    if (row.Cells[selectedColumn.Index].Value is true)
                        selectedInView++;
                }
            }

            visible = visibleCount ?? visible;
            count = visible == 0
                ? ControlHelper.FormatMatchCount(0, entriesGrid.Rows.Count)
                : $"{ControlHelper.FormatMatchCount(visible, entriesGrid.Rows.Count)} · {count}";
        }
        else
        {
            selectableInView = selectable;
            selectedInView = selected;
        }

        selectionLabel.Text = count;

        acceptButton.Enabled = selected > 0;
        selectAllButton.Enabled = selectedInView < selectableInView;
        selectNoneButton.Enabled = selectedInView > 0;
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _filterTimer.Dispose();
        base.OnFormClosed(e);
    }

    private void AcceptButtonClicked(object? sender, EventArgs e) =>
        SelectedEntries =
        [
            .. entriesGrid.Rows
                .Cast<DataGridViewRow>()
                .Where(row => row.Tag is VariableFileEntry && row.Cells[selectedColumn.Index].Value is true)
                .Select(row => (VariableFileEntry)row.Tag!),
        ];

    private sealed class ScopeNameComparer : IEqualityComparer<(EnvironmentalVariableType Scope, string Name)>
    {
        public static readonly ScopeNameComparer Instance = new();

        public bool Equals((EnvironmentalVariableType Scope, string Name) x, (EnvironmentalVariableType Scope, string Name) y) =>
            x.Scope == y.Scope && string.Equals(x.Name, y.Name, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((EnvironmentalVariableType Scope, string Name) obj) =>
            HashCode.Combine(obj.Scope, StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Name));
    }
}
