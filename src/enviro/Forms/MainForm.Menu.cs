using enviro.Models;
using enviro.Services;
using enviro.Static;
using System.ComponentModel;
using System.Diagnostics;

namespace enviro;

internal partial class MainForm
{
    /// <summary>    /// Builds one checkable menu item bound to a persisted config flag: toggling writes the
    /// flag and saves immediately, so the choice survives even a crash.
    /// </summary>
    /// <param name="label">The item's text.</param>
    /// <param name="tooltip">The item's tooltip.</param>
    /// <param name="get">Reads the flag from the config model.</param>
    /// <param name="set">Writes the flag onto the config model.</param>
    /// <param name="afterSave">Optional extra action for the new value, run after the save.</param>
    /// <returns>The checkable item.</returns>
    private ToolStripMenuItem CreateConfigToggle(
        string label,
        string tooltip,
        Func<ConfigModel, bool> get,
        Action<ConfigModel, bool> set,
        Action<bool>? afterSave = null)
    {
        var item = new ToolStripMenuItem(label)
        {
            CheckOnClick = true,
            Checked = get(_configService.Config),
            ToolTipText = tooltip,
        };
        item.CheckedChanged += (_, _) =>
        {
            set(_configService.Config, item.Checked);

            // Persist immediately like the other options, so the choice survives even a crash.
            _configService.Save();

            afterSave?.Invoke(item.Checked);
        };
        return item;
    }

    /// <summary>
    /// Builds the Options → Logging menu from the persisted toggles. Errors and audit entries
    /// are independent: a user can keep crash reports while dropping the audit trail.
    /// </summary>
    /// <returns>The submenu listing the two checkable logging settings.</returns>
    private ToolStripMenuItem CreateLoggingMenu()
    {
        var menu = new ToolStripMenuItem("Logging");

        menu.DropDownItems.Add(CreateConfigToggle(
            "Errors and crashes",
            "Writes failures and unhandled exceptions to the log file.",
            c => c.LogErrors, (c, v) => c.LogErrors = v));
        menu.DropDownItems.Add(CreateConfigToggle(
            "Audit entries",
            "Also logs noteworthy events: drift, apply runs, import/export, refresh, start.",
            c => c.LogAudit, (c, v) => c.LogAudit = v));
        return menu;
    }

    /// <summary>
    /// Builds the Options → checkable toggle for the startup update check. Off by default, so
    /// the app makes no network call at startup unless the user turns it on; with it off,
    /// updates are checked only manually via Help → Check for updates.
    /// </summary>
    /// <returns>The checkable menu item bound to the persisted setting.</returns>
    private ToolStripMenuItem CreateUpdateCheckToggle() =>
        CreateConfigToggle(
            "Check for updates on startup",
            "Checks for updates automatically when the app starts.",
            c => c.CheckUpdatesOnStartup, (c, v) => c.CheckUpdatesOnStartup = v);

    /// <summary>
    /// Builds the Options → Theme radio menu from the persisted preference.
    /// </summary>
    /// <returns>The submenu listing the three preferences.</returns>
    private ToolStripMenuItem CreateThemeMenu()
    {
        var menu = new ToolStripMenuItem("Theme");

        foreach (var theme in Enum.GetValues<ThemePreference>())
        {
            var item = new ToolStripMenuItem(theme.ToString())
            {
                Checked = _configService.Config.Theme == theme,
                Tag = theme,
            };

            item.Click += ThemeItemClicked;
            menu.DropDownItems.Add(item);
        }

        return menu;
    }

    /// <summary>
    /// Builds the View menu's checkable corrupted-validation setting from the persisted preference.
    /// </summary>
    /// <remarks>
    /// The toggle is a setting, not a command: it has no shortcut, no toolbar button and no
    /// enablement predicate, so it stays out of the command table.
    /// </remarks>
    /// <returns>The checkable item, with its toggle handler attached.</returns>
    private ToolStripMenuItem CreateCorruptedValidationMenu() =>
        CreateConfigToggle(
            "Check for corrupted variables",
            "Checks whether a variable points to a path or file that doesn't exist.",
            c => c.EnableCorruptedValidation, (c, v) => c.EnableCorruptedValidation = v,
            afterSave: OnCorruptedValidationToggled);

    /// <summary>
    /// Stores a new theme choice and says when it applies; nothing is recoloured live, because the
    /// colour mode is fixed once a window exists.
    /// </summary>
    private void ThemeItemClicked(object? sender, EventArgs e)
    {
        if (sender is not ToolStripMenuItem { Tag: ThemePreference theme } item
            || item.OwnerItem is not ToolStripMenuItem menu)
            return;

        // WinForms menu items have check marks, not radio buttons; writing every sibling makes the
        // three exclusive so the menu reads like the one-of-three choice it is.
        foreach (var sibling in menu.DropDownItems.OfType<ToolStripMenuItem>())
            sibling.Checked = ReferenceEquals(sibling, item);

        if (_configService.Config.Theme == theme)
            return;

        _configService.Config.Theme = theme;

        // Persist immediately like the corruption toggle, so the choice survives even a crash.
        _configService.Save();

        DialogHelper.ShowInfo(
            $"The {item.Text} theme will be used the next time Enviro starts.",
            "Theme");
    }

    /// <summary>
    /// Builds the View menu's "show drifted only" toggle for both grids.
    /// </summary>
    /// <remarks>
    /// The toggle is session-only, so unlike the corruption check it is never persisted.
    /// </remarks>
    /// <returns>The checkable item, with its toggle handler attached.</returns>
    private ToolStripMenuItem CreateDriftOnlyMenu()
    {
        var item = new ToolStripMenuItem("Show drifted only")
        {
            CheckOnClick = true,
            ToolTipText = "Shows only the rows whose value has changed in the registry since enviro last read it."
        };

        item.CheckedChanged += (_, _) =>
        {
            foreach (var grid in AllTab.TabPages.Cast<TabPage>().SelectMany(t => t.Controls.OfType<DataGridView>()))
                _gridFactory.SetDriftOnly(grid, item.Checked);
        };
        return item;
    }

    private void OnCorruptedValidationToggled(bool enabled)
    {
        // Enabling reviews both scopes shortly after; disabling cancels the pending work and
        // clears every mark.
        if (enabled)
            _corruption.RequestScanAll();
        else
            _corruption.ClearOverlay();

        UpdateStatusStrip();
    }

    private void AboutButtonClicked(object sender, EventArgs e)
    {
        using var form = _aboutFormFactory();
        form.ShowDialog(this);
    }

    /// <summary>
    /// Closes the window through the normal close path, so unapplied changes are still confirmed.
    /// </summary>
    private void CloseApplication(object? sender, EventArgs e) => Close();

    public void RestartAsAdmin(object? sender, EventArgs e)
    {
        if (_envService.HasChanges() &&
            DialogHelper.ShowConfirm(
                "There are staged variable changes that are not applied yet. Restarting as administrator discards them.\n\nContinue?",
                "Restart as administrator") != DialogResult.OK)
        {
            return;
        }

        // Kept for this process tree only: the elevated instance reads it from its command line,
        // so nothing is persisted and a later launch (or a reboot) starts centred.
        var bounds = WindowGeometry.CurrentBounds(this, out var maximized);

        ProcessStartInfo proc = new()
        {
            UseShellExecute = true,
            WorkingDirectory = Environment.CurrentDirectory,
            FileName = Application.ExecutablePath,
            Verb = "runas",
            Arguments = $"{WindowGeometry.Argument} {bounds.X},{bounds.Y},{bounds.Width},{bounds.Height},{(maximized ? 1 : 0)}"
        };
        try
        {
            using var _ = Process.Start(proc);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // UAC was cancelled: nothing was started, so keep this instance running.
            DialogHelper.ShowInfo(
                "Elevation was cancelled. The Machine tab stays read-only.",
                "Run as Administrator");
            return;
        }
        catch (Win32Exception ex)
        {
            _log.Error("Could not restart as administrator.", ex);
            DialogHelper.ShowError($"Could not restart as administrator: {ex.Message}", "Run as Administrator");
            return;
        }

        _isRestarting = true;
        Application.Exit();
    }
}
