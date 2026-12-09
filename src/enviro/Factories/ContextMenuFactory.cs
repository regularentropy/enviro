using enviro.Models;
using enviro.Services;
using enviro.Static;

namespace enviro.Factories;

internal interface IContextMenuFactory
{
    ContextMenuStrip CreateForRow(DataGridView grid, EnvModel pm);

    ContextMenuStrip? CreateForEmptyArea(DataGridView grid);
}

internal sealed class ContextMenuFactory : IContextMenuFactory
{
    private readonly IEnvService _env;
    private readonly IActionFactory<EnvModel> _entryFormFactory;
    private readonly IDriftService _drift;
    private readonly IUndoHistory _undo;

    public ContextMenuFactory(IEnvService envService, IActionFactory<EnvModel> factory, IDriftService drift, IUndoHistory undoHistory)
    {
        _env = envService;
        _entryFormFactory = factory;
        _drift = drift;
        _undo = undoHistory;
    }

    public ContextMenuStrip CreateForRow(DataGridView grid, EnvModel pm)
    {
        var cms = new ContextMenuStrip();

        // Without elevation the Machine scope is read-only, so don't offer mutating actions
        // that would only be rejected on click.
        bool canMutate = AdminChecker.CanMutate(grid);

        // A right-click inside a multi-selection keeps it, so the menu can tell: single-row
        // actions (Edit, Restore, Reset) hide when several rows are selected, bulk ones
        // (Delete, Copy) stay and act on all of them.
        var selectedCount = grid.SelectedRows.Count;

        // Restore/Reset are ungated in-memory operations, but they still belong to the grid's scope;
        // a control without one denies them like every other mutation.
        var scope = ControlHelper.GetScope(grid, _env);

        if (canMutate && scope is not null && selectedCount <= 1)
        {
            if (pm.State == EnvironmentalVariableState.Deleted)
                cms.Items.Add("Restore", null, (_, _) => scope.Restore(pm));
            else if (pm.State == EnvironmentalVariableState.Modified)
                cms.Items.Add("Reset", null, (_, _) => scope.Reset(pm));
        }

        if (canMutate)
        {
            if (selectedCount <= 1)
                cms.Items.Add("Edit", null, (_, _) => RowActionHelper.Edit(grid, _env, _entryFormFactory));

            cms.Items.Add(
                selectedCount > 1 ? $"Delete {selectedCount} variables" : "Delete",
                null,
                (_, _) => RowActionHelper.Delete(grid, _env, _undo));
            cms.Items.Add(new ToolStripSeparator());
        }

        // Copy items: name and value copy one property per line; "Copy variables" copies the
        // whole selection as NAME=value lines, the same text Ctrl+C puts on the clipboard for
        // a multi-selection.
        cms.Items.Add("Copy name", null, (_, _) => ClipboardHelper.CopySelection(grid, ClipboardHelper.FormatNameLines));
        cms.Items.Add("Copy value", null, (_, _) => ClipboardHelper.CopySelection(grid, ClipboardHelper.FormatValueLines));
        cms.Items.Add("Copy variables (name=value)", null, (_, _) => ClipboardHelper.CopySelection(grid, ClipboardHelper.FormatNameValueLines));

        // The remaining items act on the current row only, so like Edit/Restore/Reset they
        // hide in a multi-selection; the bulk equivalents live in the View menu.
        if (selectedCount <= 1 && pm.State == EnvironmentalVariableState.Modified)
            cms.Items.Add("Copy original path", null, (_, _) => ClipboardHelper.CopyText(pm.OriginalPath));

        // The Registry Editor is scope-level, not row-level, so it stays in a multi-selection.
        AddRegeditItem(cms, grid, separator: true);

        // Only a drifted row carries the live value the registry holds instead of the baseline.
        if (selectedCount <= 1 && pm.IsDrifted)
        {
            // Accepting the live value is an in-memory edit like Reset, so it is ungated.
            cms.Items.Add("Use live value", null, (_, _) => scope?.AcceptDrift(pm));

            // Reverting writes the baseline back to the registry, so it needs the permission.
            if (canMutate)
                cms.Items.Add("Revert to enviro value", null, async (_, _) =>
                {
                    if (!await _drift.RevertAsync(pm))
                        DialogHelper.ShowError($"Could not write the original value of \"{pm.Name}\" back to the registry.", "Revert");
                });

            if (pm.LiveValue is not null)
                cms.Items.Add("Copy live value", null, (_, _) => ClipboardHelper.CopyText(pm.LiveValue));
        }

        return cms;
    }

    public ContextMenuStrip? CreateForEmptyArea(DataGridView grid)
    {
        var canMutate = AdminChecker.CanMutate(grid);
        var cms = new ContextMenuStrip();

        if (canMutate)
            cms.Items.Add("Add", null, (_, _) => RowActionHelper.Create(grid, _env, _entryFormFactory));

        AddRegeditItem(cms, grid, separator: canMutate);

        if (cms.Items.Count == 0)
        {
            cms.Dispose();
            return null;
        }

        return cms;
    }

    private static void AddRegeditItem(ContextMenuStrip cms, DataGridView grid, bool separator)
    {
        if (ControlHelper.GetTabType(grid) is not { } scope)
            return;

        if (separator)
            cms.Items.Add(new ToolStripSeparator());

        cms.Items.Add("Open in Registry Editor", null, (_, _) =>
        {
            if (!RegeditHelper.OpenInRegedit(scope))
                DialogHelper.ShowError($"Could not open the registry key {RegeditHelper.KeyPath(scope)} in Registry Editor.", "Registry Editor");
        });
    }
}
