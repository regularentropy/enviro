using enviro.Static;
using enviro.Services;
using System.ComponentModel;

namespace enviro.Forms;

internal partial class UpdateForm : Form
{
    private readonly UpdateResponse _updateResponse;
    private readonly IAppLog _log;
    private readonly IUpdateService _updateService;

    // True while the shell holds staged-but-unapplied variable changes, so a restart can warn.
    private readonly Func<bool> _hasPendingChanges;

    public UpdateForm(UpdateResponse ur, IAppLog log, IUpdateService updateService, Func<bool> hasPendingChanges)
    {
        _updateResponse = ur;
        _log = log;
        _updateService = updateService;
        _hasPendingChanges = hasPendingChanges;
        InitializeComponent();

        // The install action exists only where an update can actually be staged: the Velopack
        // installed layout in a non-elevated process. Portable stays link-only, and an elevated
        // process is told the update applies on a normal launch instead.
        if (_updateService.CanStageUpdates)
        {
            updateButton.Visible = true;
        }
        else if (_updateService.IsInstalledMode)
        {
            updateStatusLabel.Text = "This update will be applied when Enviro next runs without administrator rights.";
            updateStatusLabel.Visible = true;
        }

        // The release URL arrives from the GitHub response, so only a plain http(s) address may reach
        // the shell; anything else leaves the action unavailable instead of a dead click or a crash.
        openReleaseButton.Enabled = ShellOpen.IsHttpUrl(_updateResponse.LastReleaseURL);

        // This is a normal window, so it shows a title-bar icon; use the app's icon instead of the
        // WinForms default.
        Icon = Properties.Resources.favicon;

        // The logo ships as black ink; recolour it for the active palette so it does not vanish on
        // a dark window.
        appIcon.Image = ThemeArtwork.Tint(Properties.Resources.pen_square_svgrepo_com);

        versionLabel.Text = $"You have v{ur.CurrentVersion}. Version v{ur.Tag} is available.";
        releaseNotesLabel.Text = $"Release notes for v{ur.Tag}";

        // The notes are Markdown, so they are rendered as RTF: bold headings, real bullets and
        // clickable links. Colours and the body font come from the palette and the box itself, so the
        // notes follow the active colour mode and scale with the window font.
        releaseNotesTextBox.BackColor = ThemePalette.GridBackground;
        releaseNotesTextBox.ForeColor = ThemePalette.CellText;
        releaseNotesTextBox.Rtf = ReleaseNotesFormatter.ToRtf(
            ur.ReleaseNotes,
            releaseNotesTextBox.Font.Name,
            releaseNotesTextBox.Font.SizeInPoints,
            ThemePalette.CellText,
            ThemePalette.LinkText);
        releaseNotesTextBox.SelectionStart = 0;
        releaseNotesTextBox.SelectionLength = 0;
    }

    private void closeButton_Click(object sender, EventArgs e)
    {
        Close();
    }

    private void openReleaseButton_Click(object sender, EventArgs e)
    {
        ShellOpen.OpenUrl(_updateResponse.LastReleaseURL, _log, "Updater");
    }

    private async void updateButton_Click(object sender, EventArgs e)
    {
        updateButton.Enabled = false;
        downloadProgressBar.Visible = true;
        updateStatusLabel.Text = "Downloading…";
        updateStatusLabel.Visible = true;

        try
        {
            var progress = new Progress<double>(p =>
                downloadProgressBar.Value = Math.Clamp((int)(p * 100), 0, 100));

            var staged = await _updateService.DownloadUpdateAsync(progress);

            if (staged)
            {
                downloadProgressBar.Value = 100;
                updateStatusLabel.Text = $"v{_updateResponse.Tag} is downloaded and will be applied on the next restart.";
                updateButton.Visible = false;
                restartButton.Visible = true;
            }
            else
            {
                updateStatusLabel.Text = "Nothing new to download.";
                updateButton.Enabled = true;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Any download/apply failure goes to the log and falls back to the release link.
            _log.Error("Update download failed; the release page remains available.", ex);
            downloadProgressBar.Visible = false;
            updateStatusLabel.Text = "Download failed — use the release page instead.";
            updateButton.Enabled = true;
        }
    }

    private void restartButton_Click(object sender, EventArgs e)
    {
        // Staged-but-unapplied variable changes live only in this process; say so before restarting.
        if (_hasPendingChanges() &&
            DialogHelper.ShowConfirm(
                "There are staged variable changes that are not applied yet. Restarting now applies the update and discards them.\n\nContinue?",
                "Restart now") != DialogResult.OK)
        {
            return;
        }

        // Update.exe waits for this process to exit, then applies the staged package and relaunches.
        _updateService.WaitExitThenApplyAndRestart();
        Application.Exit();
    }

    private void releaseNotesTextBox_LinkClicked(object sender, LinkClickedEventArgs e)
    {
        // The notes are untrusted text and the label hides where the click really goes, so a link from
        // them names its target before anything reaches the shell.
        if (e.LinkText is not { } url || !ShellOpen.IsHttpUrl(url))
            return;

        if (DialogHelper.ShowConfirm($"Open this address in your browser?\n\n{url}", "Open link") != DialogResult.OK)
            return;

        ShellOpen.OpenUrl(url, _log, "Updater");
    }
}
