using enviro.Static;
using enviro.Services;
using System.ComponentModel;

namespace enviro.Forms;

internal partial class UpdateForm : Form
{
    private readonly UpdateResponse _update;
    private readonly IAppLog _log;
    private readonly IUpdateInstaller _installer;

    // True while the shell holds staged-but-unapplied variable changes, so a restart can warn.
    private readonly Func<bool> _hasPendingChanges;

    // Arms Update.exe and exits — but only when arming succeeded, so a failed arm leaves the
    // app running and the unsaved-changes prompt is not shown a second time on exit. Returns
    // false when the restart could not be started.
    private readonly Func<bool> _restartForUpdate;

    // Records the ignore for this release, so the startup window stays quiet until a newer one.
    private readonly Action _ignoreUpdate;

    // Cancels an in-flight download when the window closes: the download has no UI left to
    // report to, and its continuation must not touch disposed controls.
    private readonly CancellationTokenSource _downloadCancellation = new();

    // What the window shows. Every control's visibility, text and the default button is derived
    // from this in Render, so no handler can leave the window in a half-updated state.
    private UpdateViewState _state;

    // The version a successful download reported; the staged states name it.
    private string? _stagedVersion;

    public UpdateForm(UpdateResponse update, IAppLog log, IUpdateInstaller installer, Func<bool> hasPendingChanges, Func<bool> restartForUpdate, Action ignoreUpdate)
    {
        _update = update;
        _log = log;
        _installer = installer;
        _hasPendingChanges = hasPendingChanges;
        _restartForUpdate = restartForUpdate;
        _ignoreUpdate = ignoreUpdate;
        InitializeComponent();

        // This is a normal window, so it shows a title-bar icon; use the app's icon instead of the
        // WinForms default.
        Icon = Properties.Resources.favicon;

        ThemeArtwork.ApplyLogo(appIcon, this);

        var response = update;
        versionLabel.Text = $"You have v{response.CurrentVersion}. Version v{response.Tag} is available.";
        releaseNotesLabel.Text = $"Release notes for v{response.Tag}";

        // The notes are Markdown, so they are rendered as RTF: bold headings, real bullets and
        // clickable links. Colours and the body font come from the palette and the box itself, so the
        // notes follow the active colour mode and scale with the window font.
        releaseNotesTextBox.BackColor = ThemePalette.GridBackground;
        releaseNotesTextBox.ForeColor = ThemePalette.CellText;
        releaseNotesTextBox.Rtf = ReleaseNotesFormatter.ToRtf(
            response.ReleaseNotes,
            releaseNotesTextBox.Font.Name,
            releaseNotesTextBox.Font.SizeInPoints,
            ThemePalette.CellText,
            ThemePalette.LinkText);
        releaseNotesTextBox.SelectionStart = 0;
        releaseNotesTextBox.SelectionLength = 0;

        // The install action exists only where an update can actually be staged: the Velopack
        // installed layout in a non-elevated process. Portable stays link-only, and an elevated
        // process is told the update applies on a normal launch instead.
        var initialState = UpdateFormState.Initial(_installer);

        // A package staged before this window opened already names its version; the staged
        // states display it, and the ignore action discards the download instead of tagging
        // the release.
        if (initialState == UpdateViewState.Staged)
            _stagedVersion = _installer.PendingVersion;

        Render(initialState);
    }

    private void Render(UpdateViewState state)
    {
        _state = state;

        // The download action is the primary action while it is available; it stays visible but
        // disabled while the package downloads.
        updateButton.Visible = state is
            UpdateViewState.Ready or UpdateViewState.Downloading or UpdateViewState.DownloadFailed;
        updateButton.Enabled = state is UpdateViewState.Ready or UpdateViewState.DownloadFailed;

        // A staged package applies on the next restart, so ignoring it is moot: the same button
        // removes the download instead, because a package that cannot be applied would otherwise
        // be retried on every launch.
        var staged = state is
            UpdateViewState.Staged or UpdateViewState.RestartFailed or UpdateViewState.DiscardFailed;
        restartButton.Visible = staged;
        ignoreButton.Text = staged ? "&Discard download" : "&Ignore";

        // The release URL arrives from the GitHub response, so only a plain http(s) address may reach
        // the shell; anything else leaves the action unavailable instead of a dead click or a crash.
        openReleaseButton.Enabled = ShellOpen.IsHttpUrl(_update.LastReleaseURL);

        downloadProgressBar.Visible = state is
            UpdateViewState.Downloading
                or UpdateViewState.Staged
                or UpdateViewState.RestartFailed
                or UpdateViewState.DiscardFailed;

        if (staged)
            downloadProgressBar.Value = 100;

        updateStatusLabel.Text = state switch
        {
            UpdateViewState.InfoPortable =>
                "Portable: verify the zip against SHA256SUMS.txt on the release page, then unpack it over this folder. Settings are kept.",
            UpdateViewState.InfoElevated => "Applies on the next launch without admin rights.",
            UpdateViewState.Downloading => "Downloading…",
            UpdateViewState.DownloadFailed => "The download could not be completed — try again, or use the release page.",
            UpdateViewState.Staged => $"v{_stagedVersion} downloaded — applies on next restart.",
            UpdateViewState.RestartFailed => "The restart could not be started — see the log.",
            UpdateViewState.DiscardFailed => "The downloaded update could not be removed — see the log.",
            _ => string.Empty,
        };
        updateStatusLabel.Visible = updateStatusLabel.Text.Length > 0;

        // Enter runs the primary action of the current state; the informational states close
        // instead, so a stray Enter never launches a browser.
        AcceptButton = state switch
        {
            UpdateViewState.Staged
                or UpdateViewState.RestartFailed
                or UpdateViewState.DiscardFailed => restartButton,
            UpdateViewState.InfoPortable or UpdateViewState.InfoElevated => closeButton,
            _ => updateButton,
        };
    }

    private void closeButton_Click(object sender, EventArgs e)
    {
        Close();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _downloadCancellation.Cancel();
        _downloadCancellation.Dispose();
        base.OnFormClosed(e);
    }

    private void openReleaseButton_Click(object sender, EventArgs e)
    {
        ShellOpen.OpenUrl(_update.LastReleaseURL, _log, "Updater");
    }

    private void ignoreButton_Click(object sender, EventArgs e)
    {
        // Once a package is staged this button removes the download instead of ignoring the
        // release; the release page stays one click away either way.
        if (_state is UpdateViewState.Staged or UpdateViewState.RestartFailed or UpdateViewState.DiscardFailed)
        {
            switch (_installer.DiscardPending())
            {
                case UpdateOutcome.Succeeded:
                    Close();
                    return;

                // Both refusals leave the package staged; the installer has logged why.
                case UpdateOutcome.NothingToDo:
                case UpdateOutcome.Failed:
                    Render(UpdateViewState.DiscardFailed);
                    return;
            }
        }

        // Ignoring is recorded by the shell (it owns the config) and closes the window; the
        // release stays hidden until a newer one exists, and Help → Check for updates still
        // finds it on demand.
        _ignoreUpdate();
        Close();
    }

    private async void updateButton_Click(object sender, EventArgs e)
    {
        Render(UpdateViewState.Downloading);

        // Closing the window cancels the download; from then on the continuation must not touch
        // the form, whose controls may already be disposed.
        var token = _downloadCancellation.Token;

        try
        {
            var progress = new Progress<double>(RenderProgress);

            var outcome = await _installer.DownloadAsync(_update, progress, token);

            if (token.IsCancellationRequested || IsDisposed)
                return;

            if (outcome is { } staged)
            {
                _stagedVersion = staged;
                Render(UpdateViewState.Staged);
                return;
            }

            Render(UpdateViewState.DownloadFailed);
        }
        catch (OperationCanceledException)
        {
            // The window closed mid-download; cancelling is the expected outcome.
        }
        catch (Exception ex)
        {
            // Any download/apply failure goes to the log and falls back to the release link.
            _log.Error("Update download failed; the release page remains available.", ex);

            if (token.IsCancellationRequested || IsDisposed)
                return;

            Render(UpdateViewState.DownloadFailed);
        }
    }

    private void restartButton_Click(object sender, EventArgs e)
    {
        // Staged-but-unapplied variable changes live only in this process; say so before restarting.
        if (_hasPendingChanges() &&
            !DialogHelper.ConfirmDiscardPendingChanges(
                "Restarting now applies the update and discards them",
                "Restart now"))
        {
            return;
        }

        // Update.exe waits for this process to exit, then applies the staged package and
        // relaunches. The callback exits only when the arm succeeded.
        if (!_restartForUpdate())
        {
            // Arming failed: the window stays open and says why instead of looking unchanged.
            Render(UpdateViewState.RestartFailed);
            return;
        }

        // The callback's Application.Exit() ran inside this modal loop, which does not unwind
        // on a quit request, so the window closes here and the owner re-issues the exit once
        // ShowDialog has returned.
        Close();
    }

    private void RenderProgress(double fraction)
    {
        // A cancelled download has no window to report to; the closing form disposes the bar.
        if (_downloadCancellation.IsCancellationRequested || IsDisposed)
            return;

        downloadProgressBar.Value = Math.Clamp((int)(fraction * 100), 0, 100);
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

internal enum UpdateViewState
{
    InfoPortable,

    InfoElevated,

    Ready,

    Downloading,

    DownloadFailed,

    Staged,

    RestartFailed,

    DiscardFailed,
}

internal static class UpdateFormState
{
    public static UpdateViewState Initial(IUpdateInstaller installer) =>
        installer.CanStage
            ? installer.HasPendingUpdate
                ? UpdateViewState.Staged
                : UpdateViewState.Ready
            : installer.IsAvailable
                ? UpdateViewState.InfoElevated
                : UpdateViewState.InfoPortable;
}
