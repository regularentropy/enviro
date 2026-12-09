using enviro.Models;
using enviro.Services;
using enviro.Static;

namespace enviro.Forms;

internal partial class CreateForm : AbstractEntryForm
{
    public CreateForm(IEnvScope scope, ICorruptedPathService corruption) : base(scope, corruption)
    {
        this.Text = "Create";
        addButton.Text = "Create";

    }

    protected override string? CustomWarning()
    {
        var name = nameTextBox.Text.Trim();

        if (name.Length == 0)
            return null;

        var existing = FindExisting(name);

        if (existing is null)
            return null;

        return existing.State == EnvironmentalVariableState.Deleted
            ? $"'{existing.Name}' is marked for deletion — creating it restores the row."
            : $"'{existing.Name}' already exists — saving overwrites its value.";
    }

    protected override bool CommitEntry(string name, string path)
    {
        var existing = FindExisting(name);

        if (existing is not null)
        {
            // A pending deletion is not in the registry, and creating over it restores the row.
            var message = existing.State == EnvironmentalVariableState.Deleted
                ? $"'{existing.Name}' is marked for deletion.\n\nCreating it restores the row with the value:\n{path}\n\nContinue?"
                : $"'{existing.Name}' already exists with value:\n{existing.Path}\n\nOverride?";

            if (DialogHelper.ShowConfirm(message) != DialogResult.OK)
                return false;
        }

        _scope.Upsert(name, path, overwrite: existing is not null);
        return true;
    }

    private EnvModel? FindExisting(string name) =>
        _scope.Contains(name) ? _scope.GetByName(name) : null;
}
