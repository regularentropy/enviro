using enviro.Models;
using enviro.Services;
using enviro.Static;
using Microsoft.WindowsAPICodePack.Dialogs;

namespace enviro.Forms;

internal abstract partial class AbstractEntryForm : Form
{
    protected const int TextModeHeight = 204;

    protected const int EntriesModeHeight = 500;

    protected readonly IEnvScope _scope;

    private readonly ContextMenuStrip _browseMenu;
    private readonly PathEntriesControl _entriesControl;
    private bool _entriesMode;

    public AbstractEntryForm(IEnvScope scope, ICorruptedPathService corruption)
    {
        InitializeComponent();

        _scope = scope;

        nameTextBox.TextChanged += TextBox_Changed;
        pathTextBox.TextChanged += TextBox_Changed;

        _browseMenu = new ContextMenuStrip();
        _browseMenu.Items.Add("Browse folder…", null, (_, _) => Browse(isFolder: true));
        _browseMenu.Items.Add("Browse file…", null, (_, _) => Browse(isFolder: false));

        browseButton.Click += BrowseButtonClicked;

        // Sits in the value row next to the plain text box; only one of the two is visible.
        _entriesControl = new PathEntriesControl(corruption) { Dock = DockStyle.Fill, Visible = false };
        _entriesControl.ValueChanged += (_, _) => pathTextBox.Text = _entriesControl.JoinedValue;
        tableLayoutPanel3.Controls.Add(_entriesControl, 0, 1);

        entriesButton.Click += (_, _) => SetEntriesMode(!_entriesMode);
        // Always offered: the segment list is the tool for building and extending a path list,
        // so it must not require the user to type a ';' before it appears.
        entriesButton.Visible = true;

        errorLabel.ForeColor = ThemePalette.ErrorText;

        UpdateActionState();

        this.CenterToScreen();
    }

    protected void UpdateActionState()
    {
        var error = ValidationHelper.InputError(nameTextBox.Text, pathTextBox.Text);
        var warning = error is null ? CustomWarning() : null;

        errorLabel.Text = error ?? warning ?? string.Empty;
        addButton.Enabled = HasPendingChange() && error is null;
    }

    protected virtual string? CustomWarning() => null;

    protected virtual bool HasPendingChange() => true;

    protected void UpdateDriftOverlay(EnvModel? pm) =>
        _entriesControl.SetDrift(pm is { IsDrifted: true }, pm?.LiveValue);

    private void TextBox_Changed(object? sender, EventArgs e) => UpdateActionState();

    protected void RunAction(object sender, EventArgs e)
    {
        var name = nameTextBox.Text.Trim();
        var path = pathTextBox.Text.Trim();

        if (!ValidationHelper.ValidateEnvironmentVariableInput(name, path))
            return;

        if (CommitEntry(name, path))
            this.Close();
    }

    protected abstract bool CommitEntry(string name, string path);

    private void BrowseButtonClicked(object? sender, EventArgs e) =>
        _browseMenu.Show(browseButton, new Point(0, browseButton.Height));

    private void Browse(bool isFolder)
    {
        using var dialog = new CommonOpenFileDialog
        {
            IsFolderPicker = isFolder,
            AllowNonFileSystemItems = true,
            Multiselect = isFolder
        };

        if (dialog.ShowDialog() != CommonFileDialogResult.Ok)
            return;

        var picks = isFolder ? dialog.FileNames : [dialog.FileName];
        var picked = ValidationHelper.JoinPathList(picks);
        var existing = pathTextBox.Text.Trim();

        // Append when editing a semicolon-separated list; replace for single-value variables.
        pathTextBox.Text = existing.Contains(';')
            ? (existing.EndsWith(';') ? $"{existing}{picked}" : $"{existing};{picked}")
            : picked;
    }

    private void SetEntriesMode(bool enabled)
    {
        _entriesMode = enabled;

        if (enabled)
            _entriesControl.LoadValue(pathTextBox.Text);

        tableLayoutPanel4.Visible = !enabled;
        _entriesControl.Visible = enabled;
        entriesButton.Text = enabled ? "Edit string" : "Edit entries";

        // In entries mode the value row owns the height instead of hugging the text box.
        tableLayoutPanel3.AutoSize = !enabled;
        tableLayoutPanel3.RowStyles[1] = enabled
            ? new RowStyle(SizeType.Percent, 100F)
            : new RowStyle(SizeType.AutoSize);

        ClientSize = new Size(ClientSize.Width, ScaledHeight(enabled ? EntriesModeHeight : TextModeHeight));

        UpdateActionState();
    }

    private int ScaledHeight(int logicalHeight) =>
        (int)Math.Round(logicalHeight * DeviceDpi / 96.0);

    protected void Close(object sender, EventArgs e)
    {
        this.Close();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _browseMenu.Dispose();
        base.OnFormClosed(e);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (_entriesMode && !_entriesControl.IsEditing && ActiveControl is not TextBox)
        {
            if (keyData == (Keys.Control | Keys.Z) && _entriesControl.CanUndo)
            {
                _entriesControl.Undo();
                return true;
            }

            if (keyData == (Keys.Control | Keys.Y) && _entriesControl.CanRedo)
            {
                _entriesControl.Redo();
                return true;
            }
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }
}
