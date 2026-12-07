using System.ComponentModel;
using enviro.Models;
using enviro.Services;
using enviro.Static;

namespace enviro.Forms;

/// <summary>
/// Form used to edit entries. Path-like values can be edited either as text or as an
/// ordered list of segments, in the same window.
/// </summary>
internal partial class EditForm : AbstractEntryForm
{
    private readonly EnvModel _pm_ref;
    private readonly PropertyChangedEventHandler _driftHandler;

    public EditForm(IEnvScope scope, EnvModel pm, ICorruptedPathService corruption)
        : base(scope, corruption)
    {
        _pm_ref = pm;

        nameTextBox.Text = pm.Name;
        pathTextBox.Text = pm.Path;

        // The drift overlay can appear or clear while this dialog is open (the periodic drift
        // check runs on the UI thread), so the warning follows the row's flag.
        UpdateDriftOverlay(pm);
        // Stored in a field so it can be detached on close: the model is owned by the service and
        // outlives this dialog, so a leaked subscription would root every EditForm forever and keep
        // the 30s drift timer calling UpdateDriftOverlay on closed forms.
        _driftHandler = (_, e) =>
        {
            if (e.PropertyName is nameof(EnvModel.IsDrifted) or nameof(EnvModel.LiveValue))
                UpdateDriftOverlay(pm);
        };
        pm.PropertyChanged += _driftHandler;

        this.Text = "Edit";
        addButton.Text = "Save";
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        // Detach before the base call so the service-owned model releases this closed form.
        _pm_ref.PropertyChanged -= _driftHandler;
        base.OnFormClosed(e);
    }

    /// <summary>
    /// Save stays disabled until the trimmed name or value differs from the bound model.
    /// </summary>
    protected override bool HasPendingChange() =>
        _pm_ref is not null
        && (nameTextBox.Text.Trim() != _pm_ref.Name || pathTextBox.Text.Trim() != _pm_ref.Path);

    protected override void RunAction(object sender, EventArgs e)
    {
        var newName = nameTextBox.Text.Trim();
        var newPath = pathTextBox.Text.Trim();

        if (!ValidationHelper.ValidateEnvironmentVariableInput(newName, newPath))
            return;

        if (!HasPendingChange())
        {
            DialogHelper.ShowInfo("No changes detected", "Edit");
            return;
        }

        var edit = _scope.ApplyEdit(_pm_ref, newName, newPath);

        if (edit.Model is null)
        {
            DialogHelper.ShowError(edit.Rejection ?? string.Empty, "Validation");
            return;
        }

        this.Close();
    }
}
