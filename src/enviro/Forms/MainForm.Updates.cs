using enviro.Forms;
using enviro.Models;
using enviro.Services;
using enviro.Static;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Windows.Forms;

namespace enviro;

internal partial class MainForm
{
    /// <summary>
    /// Arms Update.exe for the staged update and exits the process, which lets Update.exe apply
    /// the package and relaunch. Exits only when arming succeeded — a failed arm leaves the app
    /// running — and sets <see cref="_isRestarting"/> only then, so OnFormClosing skips the
    /// unsaved-changes prompt exactly once for this exit.
    /// </summary>
    /// <returns>False when the restart could not be started and the app keeps running.</returns>
    private bool RestartForUpdate()
    {
        if (!_installer.WaitExitThenApply())
            return false;

        // Recorded before the exit, so the relaunched app can announce the update once.
        if (_installer.PendingVersion is { } staged)
        {
            _configService.Config.LastAppliedVersion = staged;
            _configService.Save();
        }

        _isRestarting = true;
        Application.Exit();
        return true;
    }

    private async void checkForUpdatesToolStripMenuItem_Click(object sender, EventArgs e)
    {
        // Disabled while the check is in flight, so a second one cannot start. The strip says
        // what it is doing, because a disabled entry alone reads as a dead menu item.
        checkForUpdatesToolStripMenuItem.Enabled = false;
        ShowTransientStatus("Checking for updates…");
        try
        {
            var update = await _checker.CheckForUpdatesAsync();

            if (update is null)
            {
                ShowTransientStatus("No updates found.");
                DialogHelper.ShowMessage("No updates found", "Updater");
                return;
            }

            // The strip indication outlives the window, so closing it leaves the way back.
            ShowUpdateAvailable(update);
            ShowUpdateForm(update);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            ReportUpdateCheckFailure(ex);
        }
        finally
        {
            checkForUpdatesToolStripMenuItem.Enabled = true;
        }
    }

    /// <summary>
    /// Reports one failed update check: no connection and a missing repository are Info entries,
    /// every other failure is an Error; the dialog text names the cause.
    /// </summary>
    /// <param name="ex">The exception the check threw.</param>
    private void ReportUpdateCheckFailure(Exception ex)
    {
        switch (ex)
        {
            case HttpRequestException { InnerException: SocketException }:
                _log.Info("Update check failed: no internet connection.");
                DialogHelper.ShowInfo("Cannot access the internet", "Updater");
                break;

            case HttpRequestException { StatusCode: HttpStatusCode.NotFound }:
                _log.Info("Update check failed: the repository returned 404.");
                DialogHelper.ShowInfo("The repository is unavailable.\nCheck the owners webpage.", "Updater");
                break;

            // Any other HTTP failure (5xx, DNS, TLS, …) still deserves a plain answer.
            case HttpRequestException http:
                _log.Error("Update check failed.", http);
                DialogHelper.ShowInfo("Cannot check for updates right now.", "Updater");
                break;

            // HttpClient timeout: the host never answered.
            case OperationCanceledException oce:
                _log.Error("Update check timed out.", oce);
                DialogHelper.ShowInfo("Cannot access the internet", "Updater");
                break;
        }
    }

    /// <summary>
    /// Checks for an update once the window is up and, when one exists that the user has not
    /// ignored, opens the update window and shows the clickable status-strip label. The window
    /// is shown on every start while such an update exists; only "Ignore this update" silences
    /// it, and only until a newer release appears. Any failure is silent here — the menu check
    /// stays available and startup never shows an error.
    /// </summary>
    private async Task NotifyAboutUpdateOnStartupAsync()
    {
        UpdateResponse? update;
        try
        {
            update = await _checker.CheckForUpdatesAsync();
        }
        catch (HttpRequestException)
        {
            _log.Info("Startup update check failed; the Help → check for updates menu stays available.");
            return;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            // Velopack throws its own types (a not-installed layout, an unreadable feed); the
            // task is discarded, so without this catch the failure would vanish unlogged.
            _log.Error("Startup update check failed.", ex);
            return;
        }

        if (update is null || !UpdateChecker.ShouldShowUpdate(_configService.Config.IgnoredUpdateTag, update.Tag))
            return;

        ShowUpdateAvailable(update);

        ShowUpdateForm(update, this);
    }

    /// <summary>
    /// Shows that an update is known in the status strip and makes its label open the window, so
    /// the indication does not disappear with the window that announced it.
    /// </summary>
    /// <param name="update">The update to announce.</param>
    private void ShowUpdateAvailable(UpdateResponse update)
    {
        _startupUpdate = update;

        updateStatusLabel.Text = $"Update v{update.Tag} available";
        updateStatusLabel.Visible = true;
    }

    /// <summary>
    /// Opens the update window for <paramref name="update"/>; the ignore action in it records
    /// the version so the startup check stays quiet until a newer one exists.
    /// </summary>
    /// <param name="update">The update to show.</param>
    /// <param name="owner">The window to centre on, or null for the default.</param>
    private void ShowUpdateForm(UpdateResponse update, IWin32Window? owner = null)
    {
        using var form = new UpdateForm(
            update,
            _log,
            _installer,
            _envService.HasChanges,
            RestartForUpdate,
            () => IgnoreUpdate(update));

        if (owner is null)
            form.ShowDialog();
        else
            form.ShowDialog(owner);

        // The restart path armed Update.exe and asked the process to exit from inside the
        // modal loop, which ignores the quit request; now that ShowDialog has returned, the
        // main loop can act on it, the same place the elevation restart exits from.
        if (_isRestarting)
            Application.Exit();
    }

    /// <summary>
    /// Records that the user does not want to hear about <paramref name="response"/>'s version
    /// again: the tag is saved immediately so the choice survives a crash, and the strip
    /// indicator for it is hidden. Only a newer release (a different tag) is announced again.
    /// </summary>
    /// <param name="update">The update the user ignored.</param>
    private void IgnoreUpdate(UpdateResponse update)
    {
        _configService.Config.IgnoredUpdateTag = update.Tag;
        _configService.Save();

        if (_startupUpdate?.Tag != update.Tag)
            return;

        _startupUpdate = null;
        updateStatusLabel.Visible = false;
    }
}
