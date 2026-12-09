using enviro.Models;
using enviro.Services;
using enviro.Static;
using Microsoft.WindowsAPICodePack.Dialogs;
using System.Diagnostics;

namespace enviro.Forms;

internal partial class PathEntriesControl : UserControl
{
    private const string MissingText = "Missing";
    private const string ExistsText = "Exists";
    private const string NotPathText = "Not a path";

    private readonly ICorruptedPathService? _corruption;

    private bool _suppressChange;

    // Per-session verdict cache so identical segments are statted once; cleared when a new value
    // is loaded.
    private readonly Dictionary<string, PathSegmentState> _segmentVerdicts = new(StringComparer.Ordinal);

    private HashSet<string>? _liveSegments;

    private bool _driftAll;

    private readonly BoundedStack<SegmentDelta> _undo = new();
    private readonly BoundedStack<SegmentDelta> _redo = new();

    private (int Row, string OldValue)? _pendingEdit;

    private int _dragTargetRow = -1;

    private (int RowIndex, Point Origin)? _dragOrigin;

    private enum SegmentDeltaKind { Add, Remove, Move, Edit }

    private sealed record SegmentDelta(SegmentDeltaKind Kind, int Index, int Target, string? OldValue, string? NewValue);

    public event EventHandler? ValueChanged;

    public PathEntriesControl() : this(null) { }

    public PathEntriesControl(ICorruptedPathService? corruption)
    {
        _corruption = corruption;

        InitializeComponent();

        GridStyleHelper.ApplyGridTheme(segmentsGrid);

        segmentsGrid.SelectionChanged += (_, _) => UpdateActionState();
        segmentsGrid.CellBeginEdit += GridCellBeginEdit;
        segmentsGrid.CellValueChanged += GridCellValueChanged;
        segmentsGrid.CellEndEdit += GridCellEndEdit;

        // Keyboard (Ctrl+Up/Ctrl+Down) and drag reorder; the same MoveRow path as the buttons.
        segmentsGrid.AllowDrop = true;
        segmentsGrid.KeyDown += GridKeyDown;
        segmentsGrid.MouseDown += GridMouseDown;
        segmentsGrid.MouseMove += GridMouseMove;
        segmentsGrid.MouseUp += GridMouseUp;
        segmentsGrid.DragEnter += GridDragOver;
        segmentsGrid.DragOver += GridDragOver;
        segmentsGrid.DragDrop += GridDragDrop;

        // Drift overlay: a segment the live registry no longer holds is painted with the drifted
        // row colour, so an external edit reads directly in the segment list.
        segmentsGrid.CellFormatting += (s, e) =>
        {
            if (e.RowIndex < 0 || (!_driftAll && _liveSegments is null))
                return;

            var value = segmentsGrid.Rows[e.RowIndex].Cells[valueColumn.Index].Value?.ToString()?.Trim() ?? string.Empty;

            if (_driftAll || !_liveSegments!.Contains(value))
            {
                var drift = ThemePalette.Row(EnvironmentalVariableState.Unchanged, isCorrupted: false, isDrifted: true);
                e.CellStyle.BackColor = drift.Background;
                e.CellStyle.SelectionBackColor = drift.SelectionBackground;
            }
        };

        UpdateActionState();
    }

    public string JoinedValue =>
        ValidationHelper.JoinPathListVerbatim(segmentsGrid.Rows
            .Cast<DataGridViewRow>()
            .Select(row => row.Cells[valueColumn.Index].Value?.ToString()));

    public void SetDrift(bool drifted, string? liveValue)
    {
        _driftAll = drifted && liveValue is null;
        _liveSegments = drifted && liveValue is not null
            ? new HashSet<string>(
                ValidationHelper.SplitPathList(liveValue).Select(segment => segment.Trim()),
                StringComparer.OrdinalIgnoreCase)
            : null;

        segmentsGrid.Invalidate();
    }

    public void LoadValue(string value)
    {
        _segmentVerdicts.Clear();
        _undo.Clear();
        _redo.Clear();
        _pendingEdit = null;
        _dragOrigin = null;

        _suppressChange = true;

        try
        {
            segmentsGrid.Rows.Clear();

            foreach (var segment in ValidationHelper.SplitPathListVerbatim(value))
                AddRow(segment);

            if (segmentsGrid.Rows.Count > 0)
                segmentsGrid.CurrentCell = segmentsGrid.Rows[0].Cells[valueColumn.Index];
        }
        finally
        {
            _suppressChange = false;
        }

        UpdateActionState();
    }

    public bool CanUndo => _undo.Count > 0;

    public bool CanRedo => _redo.Count > 0;

    public bool IsEditing => segmentsGrid.IsCurrentCellInEditMode;

    public void Undo()
    {
        if (!_undo.TryPop(out var delta))
            return;

        _redo.Push(delta);
        Apply(delta, forward: false);
    }

    public void Redo()
    {
        if (!_redo.TryPop(out var delta))
            return;

        _undo.Push(delta);
        Apply(delta, forward: true);
    }

    private void Apply(SegmentDelta delta, bool forward)
    {
        // Programmatic cell writes raise CellValueChanged, which would notify the host once per
        // cell (and mid-swap for a Move); suppress those and notify exactly once at the end.
        _suppressChange = true;

        try
        {
            switch (delta.Kind)
            {
                case SegmentDeltaKind.Add:
                    if (forward) InsertRow(delta.Index, delta.NewValue);
                    else RemoveRow(delta.Index);
                    break;

                case SegmentDeltaKind.Remove:
                    if (forward) RemoveRow(delta.Index);
                    else InsertRow(delta.Index, delta.OldValue);
                    break;

                case SegmentDeltaKind.Move:
                    if (forward) MoveRows(delta.Index, delta.Target);
                    else MoveRows(delta.Target, delta.Index);
                    break;

                case SegmentDeltaKind.Edit:
                    SetValue(delta.Index, forward ? delta.NewValue : delta.OldValue);
                    break;
            }
        }
        finally
        {
            _suppressChange = false;
        }

        NotifyValueChanged();
    }

    private void Push(SegmentDelta delta)
    {
        _undo.Push(delta);
        _redo.Clear();
    }

    private void InsertRow(int index, string? value)
    {
        index = Math.Clamp(index, 0, segmentsGrid.Rows.Count);
        segmentsGrid.Rows.Insert(index, value ?? string.Empty, string.Empty);
        UpdateExistence(index);
        SelectRow(index);
    }

    private void RemoveRow(int index)
    {
        if (index < 0 || index >= segmentsGrid.Rows.Count)
            return;

        segmentsGrid.Rows.RemoveAt(index);
        SelectRow(Math.Min(index, segmentsGrid.Rows.Count - 1));
    }

    private void MoveRows(int from, int to)
    {
        var moving = segmentsGrid.Rows[from].Cells[valueColumn.Index].Value;
        segmentsGrid.Rows.RemoveAt(from);
        segmentsGrid.Rows.Insert(to, moving ?? string.Empty, string.Empty);

        for (var i = Math.Min(from, to); i <= Math.Max(from, to); i++)
            UpdateExistence(i);

        SelectRow(to);
    }

    private void SetValue(int index, string? value)
    {
        if (index < 0 || index >= segmentsGrid.Rows.Count)
            return;

        segmentsGrid.Rows[index].Cells[valueColumn.Index].Value = value;
        UpdateExistence(index);
        SelectRow(index);
    }

    private void SelectRow(int index)
    {
        if (index >= 0 && index < segmentsGrid.Rows.Count)
            segmentsGrid.CurrentCell = segmentsGrid.Rows[index].Cells[valueColumn.Index];
    }

    private int AddRow(string value)
    {
        var index = segmentsGrid.Rows.Add(value, string.Empty);
        UpdateExistence(index);
        return index;
    }

    private PathSegmentState VerdictOf(string value)
    {
        if (_segmentVerdicts.TryGetValue(value, out var verdict))
            return verdict;

        verdict = _corruption?.ValidateSegment(value) ?? PathSegmentState.NotPath;
        _segmentVerdicts[value] = verdict;
        return verdict;
    }

    private void UpdateExistence(int rowIndex)
    {
        if (rowIndex < 0 || rowIndex >= segmentsGrid.Rows.Count)
            return;

        var row = segmentsGrid.Rows[rowIndex];
        var value = row.Cells[valueColumn.Index].Value?.ToString() ?? string.Empty;
        var cell = row.Cells[existenceColumn.Index];
        var verdict = VerdictOf(value);

        switch (verdict)
        {
            case PathSegmentState.Exists:
                cell.Value = ExistsText;
                break;

            case PathSegmentState.Missing:
                cell.Value = MissingText;
                break;

            default:
                cell.Value = NotPathText;
                break;
        }

        cell.Style.ForeColor = ThemePalette.SegmentText(verdict);
    }

    private void UpdateActionState()
    {
        var index = segmentsGrid.CurrentRow?.Index ?? -1;

        removeButton.Enabled = index >= 0;
        moveUpButton.Enabled = index > 0;
        moveDownButton.Enabled = index >= 0 && index < segmentsGrid.Rows.Count - 1;
        openButton.Enabled = TryGetExistingTarget(out _);
    }

    private void GridCellBeginEdit(object? sender, DataGridViewCellCancelEventArgs e)
    {
        if (e.ColumnIndex == valueColumn.Index && e.RowIndex >= 0)
            _pendingEdit = (e.RowIndex, segmentsGrid.Rows[e.RowIndex].Cells[valueColumn.Index].Value?.ToString() ?? string.Empty);
    }

    private void GridCellValueChanged(object? sender, DataGridViewCellEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex != valueColumn.Index)
            return;

        if (_pendingEdit is { } pending && pending.Row == e.RowIndex)
        {
            var newValue = segmentsGrid.Rows[e.RowIndex].Cells[valueColumn.Index].Value?.ToString() ?? string.Empty;

            if (pending.OldValue != newValue)
                Push(new(SegmentDeltaKind.Edit, e.RowIndex, -1, pending.OldValue, newValue));

            _pendingEdit = null;
        _dragOrigin = null;
        }

        UpdateExistence(e.RowIndex);
        NotifyValueChanged();
    }

    private void GridCellEndEdit(object? sender, DataGridViewCellEventArgs e)
    {
        _pendingEdit = null;
        _dragOrigin = null;

        if (e.RowIndex >= 0 && e.ColumnIndex == valueColumn.Index)
            UpdateExistence(e.RowIndex);
    }

    private void NotifyValueChanged()
    {
        UpdateActionState();

        if (!_suppressChange)
            ValueChanged?.Invoke(this, EventArgs.Empty);
    }

    private void AddButtonClicked(object? sender, EventArgs e)
    {
        using var dialog = new CommonOpenFileDialog
        {
            IsFolderPicker = true,
            Multiselect = false
        };

        if (dialog.ShowDialog() != CommonFileDialogResult.Ok)
            return;

        // The picker's result is newly entered input, so its surrounding spaces are dropped
        // here; rows loaded or edited by the user keep their text verbatim.
        var segment = dialog.FileName.Trim();

        var index = segmentsGrid.Rows.Count;
        Push(new(SegmentDeltaKind.Add, index, -1, null, segment));
        AddRow(segment);
        segmentsGrid.CurrentCell = segmentsGrid.Rows[index].Cells[valueColumn.Index];
        NotifyValueChanged();
    }

    private void RemoveButtonClicked(object? sender, EventArgs e)
    {
        var index = segmentsGrid.CurrentRow?.Index ?? -1;

        if (index < 0)
            return;

        Push(new(SegmentDeltaKind.Remove, index, -1,
            segmentsGrid.Rows[index].Cells[valueColumn.Index].Value?.ToString() ?? string.Empty, null));
        RemoveRow(index);
        NotifyValueChanged();
    }

    private void MoveUpButtonClicked(object? sender, EventArgs e) => MoveCurrentRow(-1);

    private void MoveDownButtonClicked(object? sender, EventArgs e) => MoveCurrentRow(1);

    private void GridKeyDown(object? sender, KeyEventArgs e)
    {
        if (!e.Control || IsEditing || (e.KeyCode != Keys.Up && e.KeyCode != Keys.Down))
            return;

        MoveCurrentRow(e.KeyCode == Keys.Up ? -1 : 1);
        e.Handled = true;
    }

    private void GridMouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || IsEditing)
        {
            _dragOrigin = null;
            return;
        }

        var hit = segmentsGrid.HitTest(e.X, e.Y);
        _dragOrigin = hit.RowIndex >= 0 ? (hit.RowIndex, e.Location) : null;
    }

    private void GridMouseMove(object? sender, MouseEventArgs e)
    {
        if (_dragOrigin is not { } origin || (e.Button & MouseButtons.Left) == 0 || IsEditing)
            return;

        var dragSize = SystemInformation.DragSize;
        var dragBox = new Rectangle(
            origin.Origin.X - dragSize.Width / 2,
            origin.Origin.Y - dragSize.Height / 2,
            dragSize.Width,
            dragSize.Height);

        if (dragBox.Contains(e.X, e.Y))
            return;

        _dragOrigin = null;
        _ = segmentsGrid.DoDragDrop(origin.RowIndex, DragDropEffects.Move);
    }

    private void GridMouseUp(object? sender, MouseEventArgs e) => _dragOrigin = null;

    private void GridDragOver(object? sender, DragEventArgs e)
    {
        if (e.Data?.GetDataPresent(typeof(int)) is not true || IsEditing)
        {
            e.Effect = DragDropEffects.None;
            return;
        }

        var client = segmentsGrid.PointToClient(new Point(e.X, e.Y));
        var hit = segmentsGrid.HitTest(client.X, client.Y);
        _dragTargetRow = hit.RowIndex >= 0 ? hit.RowIndex : segmentsGrid.Rows.Count - 1;
        e.Effect = DragDropEffects.Move;
    }

    private void GridDragDrop(object? sender, DragEventArgs e)
    {
        if (e.Data?.GetData(typeof(int)) is not int from || IsEditing)
            return;

        var target = _dragTargetRow;
        _dragTargetRow = -1;

        MoveRow(from, target);
    }

    private void MoveCurrentRow(int offset)
    {
        var index = segmentsGrid.CurrentRow?.Index ?? -1;

        if (index < 0)
            return;

        MoveRow(index, index + offset);
    }

    private void MoveRow(int from, int to)
    {
        if (from < 0 || to < 0 || from == to
            || from >= segmentsGrid.Rows.Count || to >= segmentsGrid.Rows.Count)
            return;

        Push(new(SegmentDeltaKind.Move, from, to, null, null));
        MoveRows(from, to);
        NotifyValueChanged();
    }

    private void OpenButtonClicked(object? sender, EventArgs e)
    {
        segmentsGrid.EndEdit();

        if (!TryGetExistingTarget(out var target))
            return;

        try
        {
            var startInfo = ValidationHelper.IsExistingDirectory(target)
                ? new ProcessStartInfo { FileName = target, UseShellExecute = true }
                : new ProcessStartInfo { FileName = "explorer.exe", Arguments = $"/select,\"{target}\"", UseShellExecute = true };

            using var process = Process.Start(startInfo);
        }
        catch (Exception ex)
        {
            DialogHelper.ShowError($"Could not open \"{target}\": {ex.Message}", "Open path");
        }
    }

    private bool TryGetExistingTarget(out string target)
    {
        target = string.Empty;

        var value = segmentsGrid.CurrentRow?.Cells[valueColumn.Index].Value?.ToString()?.Trim();

        if (string.IsNullOrWhiteSpace(value) || VerdictOf(value) != PathSegmentState.Exists)
            return false;

        target = Environment.ExpandEnvironmentVariables(value);
        return true;
    }
}
