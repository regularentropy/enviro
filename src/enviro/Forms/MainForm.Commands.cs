using enviro.Models;
using enviro.Static;
using System.Windows.Forms;

namespace enviro;

internal partial class MainForm
{
    private bool _suppressActionState;

    private void UpdateActionState()
    {
        foreach (var (command, targets) in _commandTargets)
        {
            var enabled = command.IsEnabled;

            foreach (var target in targets)
                target.Enabled = enabled;

            // The Apply button carries the pending-changes emphasis: bold while there is something
            // to apply, regular once the workspace is clean. Matched by reference so a different
            // command that happens to spell "Apply" in another language never takes the emphasis.
            if (ReferenceEquals(command, _applyCommand))
            {
                _applyButtonRegularFont ??= applyToolStripButton.Font;
                _applyButtonBoldFont ??= new Font(_applyButtonRegularFont, _applyButtonRegularFont.Style | FontStyle.Bold);

                applyToolStripButton.Font = enabled ? _applyButtonBoldFont : _applyButtonRegularFont;
            }
        }

        UpdateStatusStrip();
    }

    private bool CanMutate() => !_isApplying && GetActiveGrid() is { } grid && AdminChecker.CanMutate(grid);

    private bool HasSelection() => GetActiveGrid() is { } grid && grid.SelectedRows.Count > 0;

    private bool SingleSelection() =>
        GetActiveGrid() is { } grid && grid.SelectedRows.Count == 1;

    private void SelectAllRows()
    {
        if (GetActiveGrid() is not { } grid)
            return;

        _suppressActionState = true;
        try
        {
            foreach (DataGridViewRow row in grid.Rows)
                row.Selected = row.Visible;

            if (grid.CurrentCell is null)
                ControlHelper.EnsureVisibleCurrentCell(grid);
        }
        finally
        {
            _suppressActionState = false;
        }

        UpdateActionState();
    }

    private void CopySelection(Func<IReadOnlyList<EnvModel>, string> format, string what)
    {
        if (GetActiveGrid() is not { } grid
            || ClipboardHelper.CopySelection(grid, format) is not { } models)
            return;

        ShowTransientStatus(models.Count == 1
            ? $"Copied {what} of \"{models[0].Name}\"."
            : $"Copied {models.Count} variables.");
    }

    private bool FocusIsTextBox() => ActiveControl is TextBox;

    private TextBox? ActiveFilter() => GetActiveGrid() is { } grid ? _gridFactory.FilterOf(grid) : null;

    private void FocusFilter()
    {
        if (ActiveFilter() is not { } filter)
            return;

        filter.Focus();
        filter.SelectAll();
    }

    private MainCommandTable CreateCommandSurfaces()
    {
        var exportVariables = new MainCommand("Export variables…", [], ExportVariables, () => true);
        var importVariables = new MainCommand("Import variables…", [], ImportVariables, () => !_isApplying);
        // Menu-only and self-disabling when the process is already elevated, so the item cannot
        // restart an administrator session into the same state.
        var restartAsAdmin = new MainCommand("Restart as administrator", [],
            () => RestartAsAdmin(this, EventArgs.Empty),
            () => !AdminChecker.CanMutate(EnvironmentalVariableType.Machine));
        var add = new MainCommand("Add", [Keys.Control | Keys.N], () => CreateEntryClicked(this, EventArgs.Empty), CanMutate);
        // Edit acts on exactly one row, so it is unavailable in a multi-selection; Delete and
        // Copy stay available and act on all selected rows. Shortcuts are suppressed while a
        // TextBox has focus (allowInTextBox: false) so native text editing keeps its keys, while
        // the toolbar buttons and menu items remain clickable.
        var edit = new MainCommand("Edit", [Keys.F2, Keys.Control | Keys.E], () => EditEntryClicked(this, EventArgs.Empty), () => CanMutate() && SingleSelection(), allowInTextBox: false);
        var delete = new MainCommand("Delete", [Keys.Delete], () => DeleteEntryClicked(this, EventArgs.Empty), () => CanMutate() && HasSelection(), allowInTextBox: false);
        var copyValue = new MainCommand("Copy value", [Keys.Control | Keys.C],
            () => CopySelection(ClipboardHelper.FormatValueSelection, "value"),
            HasSelection, allowInTextBox: false);
        var copyName = new MainCommand("Copy name", [Keys.Control | Keys.Shift | Keys.C],
            () => CopySelection(ClipboardHelper.FormatNameSelection, "name"),
            HasSelection, allowInTextBox: false);
        var refresh = new MainCommand("Refresh", [Keys.F5], () => RefreshEntryClicked(this, EventArgs.Empty), () => !_isApplying);
        var apply = new MainCommand("Apply", [Keys.Control | Keys.S], () => Apply(this, EventArgs.Empty), () => !_isApplying && _envService.HasChanges());
        var undo = new MainCommand("Undo", [Keys.Control | Keys.Z], () => _envService.Undo(), () => !_isApplying && _envService.CanUndo, allowInTextBox: false);
        var redo = new MainCommand("Redo", [Keys.Control | Keys.Y], () => _envService.Redo(), () => !_isApplying && _envService.CanRedo, allowInTextBox: false);
        var selectAll = new MainCommand("Select all", [Keys.Control | Keys.A], SelectAllRows, () => GetActiveGrid() is { } g && g.Rows.Count > 0, allowInTextBox: false);
        var focusFilter = new MainCommand("Focus filter", [Keys.Control | Keys.F], FocusFilter, () => ActiveFilter() is not null);
        var acceptAllDrift = new MainCommand("Accept all live values", [], AcceptAllDrift, () => !_isApplying && DriftedCount() > 0);
        var revertAllDrift = new MainCommand("Revert all drifted", [], RevertAllDrift, () => !_isApplying && DriftedCount() > 0);

        // Menu-only commands: no toolbar button and no shortcut key, so the command surface stays
        // five buttons wide and the shortcut router is untouched.
        Project(exportVariables, null, fileToolStripMenuItem, 0);
        Project(importVariables, null, fileToolStripMenuItem, 1);
        fileToolStripMenuItem.DropDownItems.Insert(2, new ToolStripSeparator());
        Project(restartAsAdmin, null, fileToolStripMenuItem, 3);

        // Both menus are inserted after File and ahead of the designer's Options and Help menus.
        var variablesMenu = new ToolStripMenuItem("Variables");
        menuStrip1.Items.Insert(1, variablesMenu);

        Project(add, addToolStripButton, variablesMenu);
        Project(edit, editToolStripButton, variablesMenu);
        Project(delete, deleteToolStripButton, variablesMenu);
        variablesMenu.DropDownItems.Add(new ToolStripSeparator());
        Project(copyValue, null, variablesMenu);
        Project(copyName, null, variablesMenu);
        variablesMenu.DropDownItems.Add(new ToolStripSeparator());

        // Menu-only: undo/redo are workspace commands, not row actions, so the text-only toolbar
        // keeps its five buttons and the shortcuts ride the command table alone.
        Project(undo, null, variablesMenu);
        Project(redo, null, variablesMenu);
        variablesMenu.DropDownItems.Add(new ToolStripSeparator());
        Project(apply, applyToolStripButton, variablesMenu);
        variablesMenu.DropDownItems.Add(new ToolStripSeparator());
        Project(selectAll, null, variablesMenu);

        var viewMenu = new ToolStripMenuItem("View");
        menuStrip1.Items.Insert(2, viewMenu);

        Project(refresh, refreshToolStripButton, viewMenu);
        Project(focusFilter, null, viewMenu);
        viewMenu.DropDownItems.Add(CreateCorruptedValidationMenu());
        _driftOnlyItem = CreateDriftOnlyMenu();
        viewMenu.DropDownItems.Add(_driftOnlyItem);
        viewMenu.DropDownItems.Add(new ToolStripSeparator());
        Project(acceptAllDrift, null, viewMenu);
        Project(revertAllDrift, null, viewMenu);

        return new MainCommandTable([exportVariables, importVariables, restartAsAdmin, add, edit, delete, copyValue, copyName, refresh, apply, focusFilter, acceptAllDrift, revertAllDrift, undo, redo, selectAll]);
    }

    private void Project(MainCommand command, ToolStripButton? button, ToolStripMenuItem menu, int? index = null)
    {
        var item = new ToolStripMenuItem(command.Label);

        // A menu-only command has no shortcut to show.
        if (command.Shortcuts.Length > 0)
            item.ShortcutKeys = command.Shortcuts[0];

        item.Click += (_, _) => command.Execute();

        if (index is { } position)
            menu.DropDownItems.Insert(position, item);
        else
            menu.DropDownItems.Add(item);

        _commandTargets.Add((command, button is null ? [item] : [button, item]));
    }
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData) =>
        _commands.TryExecute(keyData, FocusIsTextBox()) || base.ProcessCmdKey(ref msg, keyData);
}
