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
    // True while an update check runs, from the startup or the menu path: the two share the
    // flag so they cannot race each other into two update windows. Touched on the UI thread
    // only, so a plain bool is enough — no lock.
    private bool _updateCheckInFlight;

    // True while the update window is up. ShowDialog pumps the message loop, so the status-label
    // click (or a second check's tail) can fire while the modal is open; the guard keeps a second
    // UpdateForm from stacking on it, and two windows from downloading into the same packages dir.
    private bool _updateFormOpen;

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
        RecordPendingUpdateForAnnouncement();

        _isRestarting = true;
        Application.Exit();
        return true;
    }

    private void RecordPendingUpdateForAnnouncement()
    {
        if (_installer.PendingVersion is { } staged)
        {
            _configService.Config.LastAppliedVersion = staged;
            _configService.Save();
        }
    }

    private async void checkForUpdatesToolStripMenuItem_Click(object sender, EventArgs e)
    {
        // Disabled while the check is in flight, so a second one cannot start.
        checkForUpdatesToolStripMenuItem.Enabled = false;
        var ownsCheck = false;
        try
        {
            // Shared with the startup check: while one is in flight — or the update window is
            // up — this one stays out, so two checks cannot race each other into two windows.
            ownsCheck = TryBeginUpdateCheck();
            if (!ownsCheck)
            {
                // A startup check (or an open update window) owns the mark; say so instead of
                // a silently dead click. The menu stays enabled: the owner does not manage it.
                ShowTransientStatus("An update check is already running.");
                return;
            }

            // The strip says what it is doing, because a disabled entry alone reads as a dead menu item.
            ShowTransientStatus("Checking for updates…");

            var update = await _checker.CheckForUpdatesAsync();

            if (IsDisposed || Disposing)
                return;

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
            if (IsDisposed || Disposing)
                return;

            ReportUpdateCheckFailure(ex);
        }
        catch (Exception ex)
        {
            // Velopack's own exception types (an unreadable feed, a missing install) are neither
            // HTTP nor cancellation failures; this handler is async void, so without this catch
            // they would escape into the global crash dialog. Same answer as the startup path.
            _log.Error("Update check failed.", ex);

            if (IsDisposed || Disposing)
                return;

            DialogHelper.ShowInfo("Cannot check for updates right now.", "Updater");
        }
        finally
        {
            if (!IsDisposed && !Disposing)
            {
                // Only release the mark this handler took; a concurrent path may own it.
                if (ownsCheck)
                    EndUpdateCheck();

                checkForUpdatesToolStripMenuItem.Enabled = true;
            }
        }
    }

    /// <summary>
    /// Marks an update check as in flight, unless one already runs or the update window is up.
    /// The startup and menu paths share the flag, so neither can race the other into a second
    /// update window; both run on the UI thread only, so a plain bool is enough.
    /// </summary>
    /// <returns>True when the caller owns the check and must call <see cref="EndUpdateCheck"/>.</returns>
    private bool TryBeginUpdateCheck()
    {
        if (_updateCheckInFlight || _updateFormOpen)
            return false;

        _updateCheckInFlight = true;
        return true;
    }

    /// <summary>
    /// Releases the check-in-flight mark a caller took with <see cref="TryBeginUpdateCheck"/>.
    /// </summary>
    private void EndUpdateCheck() => _updateCheckInFlight = false;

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
    /// stays available and startup never shows an error. A shell that closed while the check
    /// ran is skipped quietly, and a check already in flight (or an open update window) makes
    /// this one return without doing anything.
    /// </summary>
    private async Task NotifyAboutUpdateOnStartupAsync()
    {
        // Fire-and-forget: when a check from the menu (or an open update window) is already in
        // flight, this one skips silently — two checks could otherwise race into two windows.
        var ownsCheck = TryBeginUpdateCheck();
        if (!ownsCheck)
            return;

        try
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

            // The shell may have closed while the check ran (it is bounded by the checker's
            // request timeout, but that is still up to seconds); touching UI on a disposed
            // form throws, so the liveness is checked before anything is shown.
            if (IsDisposed || Disposing)
                return;

            // The task is discarded, so a failure in this UI tail — a shell that closed mid-check,
            // or release notes the RTF renderer rejects — would vanish unobserved; log it instead.
            try
            {
                ShowUpdateAvailable(update);

                ShowUpdateForm(update, this);
            }
            catch (Exception ex)
            {
                _log.Error("Showing the update window on startup failed.", ex);
            }
        }
        finally
        {
            EndUpdateCheck();
        }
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
        // ShowDialog pumps the message loop, so the status-label click or a second check's tail
        // can fire while a window is already up; a second UpdateForm would stack on it and race
        // its download into the same packages dir, so the guard refuses it.
        if (_updateFormOpen)
            return;

        _updateFormOpen = true;
        try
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
        }
        finally
        {
            _updateFormOpen = false;
        }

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
