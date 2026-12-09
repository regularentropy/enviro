using enviro.Factories;
using enviro.Forms;
using enviro.Models;
using enviro.Services;
using enviro.Static;
using Microsoft.WindowsAPICodePack.Dialogs;
using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;

namespace enviro;

internal partial class MainForm : Form
{
    private readonly ITabFactory _tabFactory;
    private readonly IEnvGridFactory _gridFactory;
    private readonly IEnvService _envService;
    private readonly IActionFactory<EnvModel> _entryFormFactory;
    private readonly IUpdateChecker _checker;
    private readonly IUpdateInstaller _installer;
    private readonly MetadataRepository _mr;
    private readonly IConfigService _configService;
    private readonly ICorruptedPathService _corruption;
    private readonly IAppLog _log;
    private readonly ApplyCoordinator _applyCoordinator;
    private readonly IVariableFileService _variableFiles;
    private readonly IRegFileService _regFiles;
    private readonly IUndoHistory _undoHistory;
    private readonly IDriftService _drift;

    // Builds the About dialog on demand, so the shell holds no container.
    private readonly Func<AboutForm> _aboutFormFactory;

    // Set when the process is deliberately torn down (elevation restart, discard, or
    // apply-then-close) so the close guard does not ask a second time.
    private bool _isRestarting;

    // Guards against re-entrant Apply, close, or workspace mutations while ApplyAsync runs off the UI thread.
    private bool _isApplying;

    // Clears the transient message (applied changes, failed settings save) from the status strip.
    private readonly System.Windows.Forms.Timer _applyStatusTimer;

    // Re-checks the live registry periodically so external changes surface without a refresh.
    private readonly System.Windows.Forms.Timer _driftTimer;

    // Every command the shell exposes, defined once; the shortcuts dispatch through it.
    private readonly MainCommandTable _commands;

    // Each command's projected controls, refreshed together so their enablement cannot drift.
    private readonly List<(MainCommand Command, ToolStripItem[] Targets)> _commandTargets = [];

    // The command the Apply button mirrors, matched by reference in UpdateActionState, plus the
    // two fonts the pending-changes emphasis switches between; created once and disposed never.
    private MainCommand _applyCommand = null!;
    private Font? _applyButtonRegularFont;
    private Font? _applyButtonBoldFont;

    // The View → "Show drifted only" item, kept so the drifted status label can toggle it.
    private ToolStripMenuItem? _driftOnlyItem;

    // Set while a coalesced UpdateActionState is posted: a burst of list/selection events then
    // costs one recompute per message-pump cycle instead of one per event.
    private bool _actionStatePending;

    // The update the startup notification found; the status-strip label opens it on click.
    private UpdateResponse? _startupUpdate;

    public MainForm(IEnvService es, IActionFactory<EnvModel> af, IUpdateChecker checker, IUpdateInstaller installer, MetadataRepository mr, ITabFactory tf, IEnvGridFactory gf, Func<AboutForm> aboutForm, IConfigService cs, IAppLog log, ICorruptedPathService corruption, ApplyCoordinator applyCoordinator, IVariableFileService variableFiles, IUndoHistory undoHistory, IRegFileService regFiles, IDriftService drift)
    {
        InitializeComponent();

        // A Form shows the WinForms default icon unless told otherwise; use the app's icon so the
        // title bar and taskbar match the executable's embedded icon.
        Icon = Properties.Resources.favicon;

        _tabFactory = tf;
        _gridFactory = gf;
        _checker = checker;
        _installer = installer;
        _mr = mr;
        _envService = es;
        _entryFormFactory = af;
        _aboutFormFactory = aboutForm;
        _configService = cs;
        _corruption = corruption;
        _log = log;
        _applyCoordinator = applyCoordinator;
        _variableFiles = variableFiles;
        _regFiles = regFiles;
        _undoHistory = undoHistory;
        _drift = drift;

        ApplyElevationWindowGeometry();

        _applyStatusTimer = new System.Windows.Forms.Timer { Interval = 5000 };
        _applyStatusTimer.Tick += (_, _) =>
        {
            _applyStatusTimer.Stop();
            applyStatusLabel.Text = string.Empty;
        };

        // Drift has no toggle: the live registry is re-checked periodically so an external
        // change made while the app idles still shows up without a manual refresh.
        _driftTimer = new System.Windows.Forms.Timer { Interval = 30000 };
        _driftTimer.Tick += (_, _) =>
        {
            _drift.CheckAll();
            UpdateStatusStrip();
        };
        _driftTimer.Start();

        // A failed settings save is reported without a dialog: the app keeps running, just unsaved.
        _configService.SaveFailed += OnConfigSaveFailed;

        this.Name = Assembly.GetExecutingAssembly().GetName().Name;

        // Legend for the grid's state-indicator column, available without using colour vision.
        statusStrip1.ShowItemToolTips = true;
        pendingStatusLabel.ToolTipText = "Row markers: + added · ~ modified · – deleted · ! corrupted · ≠ drifted. Click the pending count to apply.";
        driftStatusLabel.ToolTipText = "Click to show drifted rows only.";

        // Elevation cannot change while the process runs, so the label is written once here.
        elevationStatusLabel.Text = AdminChecker.IsAdmin() ? "Administrator" : "Standard user";

        AllTab.Controls.AddRange([
            _tabFactory.Create(EnvironmentalVariableType.User),
            _tabFactory.Create(EnvironmentalVariableType.Machine, () => RestartAsAdmin(this, EventArgs.Empty)),
        ]);

        // Keep the toolbar's Add/Edit/Delete state in sync with the active tab, row and focus:
        // the !FocusIsTextBox() predicates must re-evaluate when the filter box gains or loses
        // focus, otherwise a menu click (which does not re-check IsEnabled) would fire mid-text-edit.
        AllTab.SelectedIndexChanged += (_, _) => UpdateActionState();

        foreach (var grid in AllTab.TabPages.Cast<TabPage>().SelectMany(t => t.Controls.OfType<DataGridView>()))
        {
            grid.SelectionChanged += (_, _) => ScheduleUpdateActionState();

            if (_gridFactory.FilterOf(grid) is { } filter)
            {
                filter.GotFocus += (_, _) => UpdateActionState();
                filter.LostFocus += (_, _) => UpdateActionState();
            }
        }

        _envService.User.Rows.ListChanged += (_, _) => ScheduleUpdateActionState();
        _envService.Machine.Rows.ListChanged += (_, _) => ScheduleUpdateActionState();

        // The undo/redo stacks change after the rows do, so the command enablement needs this too.
        _undoHistory.StackChanged += OnUndoStackChanged;

        _commands = CreateCommandSurfaces();
        _applyCommand = _commands.Commands.First(c => c.Label == "Apply");
        UpdateActionState();
        RestorePersistedView();

        // The status strip is clickable where it names an action: the pending count applies,
        // the drifted count toggles the drifted-only view, the update label opens the updater.
        pendingStatusLabel.Click += (_, _) =>
        {
            if (_envService.HasChanges())
                Apply(this, EventArgs.Empty);
        };
        driftStatusLabel.Click += (_, _) =>
        {
            if (_driftOnlyItem is { } item)
                item.Checked = !item.Checked;
        };
        updateStatusLabel.ForeColor = ThemePalette.LinkText;
        updateStatusLabel.ToolTipText = "Click to open the updater.";
        updateStatusLabel.Click += (_, _) =>
        {
            if (_startupUpdate is { } response)
                ShowUpdateForm(response, this);
        };

        optionsToolStripMenuItem.DropDownItems.Add(CreateThemeMenu());
        optionsToolStripMenuItem.DropDownItems.Add(CreateLoggingMenu());
        optionsToolStripMenuItem.DropDownItems.Add(CreateUpdateCheckToggle());
    }

    /// <summary>
    /// Asks what to do with unapplied changes before the window closes.
    /// </summary>
    /// <remarks>
    /// The close attempt is always cancelled first, so the window only closes once the
    /// user's choice is known (and, for "Yes", only after the apply succeeds).
    /// </remarks>
    protected override async void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);

        if (e.Cancel || _isRestarting)
            return;

        if (_isApplying)
        {
            e.Cancel = true;
            return;
        }

        if (!_envService.HasChanges())
            return;

        e.Cancel = true;

        switch (DialogHelper.ShowUnsavedChanges(_applyCoordinator.PendingChanges()))
        {
            case DialogResult.No:
                _isRestarting = true;
                Close();
                return;

            case DialogResult.Yes:
                break;

            default:
                return;
        }

        var outcome = await RunApplyAsync();

        // A failed run leaves rows unwritten, so the window stays open.
        if (!outcome.Succeeded)
        {
            DialogHelper.ShowError(outcome.Message, "Apply");
            return;
        }

        _isRestarting = true;
        Close();
    }

    /// <summary>
    /// Applies the bounds passed by an elevation restart when they still fit one screen;
    /// every other launch centres the window.
    /// </summary>
    /// <remarks>
    /// The values live only in this process's command line, so they cannot survive a reboot or
    /// leak into a later ordinary launch.
    /// </remarks>
    private void ApplyElevationWindowGeometry()
    {
        var workingAreas = Screen.AllScreens.Select(screen => screen.WorkingArea);

        if (WindowGeometry.TryParse(Environment.GetCommandLineArgs(), out var bounds, out var maximized)
            && WindowGeometry.IsOnScreen(bounds, workingAreas))
        {
            StartPosition = FormStartPosition.Manual;
            Bounds = bounds;

            if (maximized)
                WindowState = FormWindowState.Maximized;

            return;
        }

        // No restart argument: fall back to the bounds persisted on the last close when they
        // still fit entirely inside one screen, so a moved or resized window survives a restart.
        var saved = _configService.Config.WindowBounds;

        if (saved is not null
            && WindowGeometry.IsOnScreen(new Rectangle(saved.X, saved.Y, saved.Width, saved.Height), workingAreas))
        {
            StartPosition = FormStartPosition.Manual;
            Bounds = new Rectangle(saved.X, saved.Y, saved.Width, saved.Height);

            if (_configService.Config.WindowMaximized)
                WindowState = FormWindowState.Maximized;

            return;
        }

        CenterToScreen();
    }

    /// <summary>
    /// Applies the persisted per-scope view state once the tabs exist: the active tab, each
    /// grid's filter text and each grid's sort.
    /// </summary>
    private void RestorePersistedView()
    {
        AllTab.SelectedIndex = Math.Clamp(_configService.Config.ActiveTab, 0, AllTab.TabPages.Count - 1);

        foreach (var tab in AllTab.TabPages.Cast<TabPage>())
        {
            if (ControlHelper.GetTabType(tab) is not { } type
                || tab.Controls.OfType<DataGridView>().FirstOrDefault() is not { } grid)
                continue;

            if (_gridFactory.FilterOf(grid) is { } filter)
                filter.Text = FilterFor(type);

            if (SortFor(type) is { } sort)
                _gridFactory.RestoreSort(grid, sort.Property, sort.Descending);
        }

        UpdateActionState();
    }

    /// <summary>
    /// Writes the window bounds, active tab, filter texts and sorts into the config; the exit
    /// hook saves the dirty config when the application ends.
    /// </summary>
    private void PersistViewState()
    {
        var bounds = WindowGeometry.CurrentBounds(this, out var maximized);

        _configService.Config.WindowBounds = new WindowBounds(bounds.X, bounds.Y, bounds.Width, bounds.Height);
        _configService.Config.WindowMaximized = maximized;
        _configService.Config.ActiveTab = AllTab.SelectedIndex;

        foreach (var tab in AllTab.TabPages.Cast<TabPage>())
        {
            if (ControlHelper.GetTabType(tab) is not { } type
                || tab.Controls.OfType<DataGridView>().FirstOrDefault() is not { } grid)
                continue;

            SetFilter(type, _gridFactory.FilterOf(grid)?.Text.Trim() ?? string.Empty);

            var sorted = grid.Columns.Cast<DataGridViewColumn>()
                .FirstOrDefault(c => c.HeaderCell.SortGlyphDirection != SortOrder.None);

            SetSort(type, sorted is { DataPropertyName: { Length: > 0 } property }
                ? new SortPreference(property, sorted.HeaderCell.SortGlyphDirection == SortOrder.Descending)
                : null);
        }
    }

    /// <summary>
    /// The persisted filter text of one scope.
    /// </summary>
    /// <param name="type">The scope whose filter is read.</param>
    private string FilterFor(EnvironmentalVariableType type) =>
        type == EnvironmentalVariableType.User
            ? _configService.Config.UserFilter
            : _configService.Config.MachineFilter;

    /// <summary>
    /// Writes one scope's filter text into the config.
    /// </summary>
    /// <param name="type">The scope whose filter is written.</param>
    /// <param name="value">The filter text to persist.</param>
    private void SetFilter(EnvironmentalVariableType type, string value)
    {
        if (type == EnvironmentalVariableType.User)
            _configService.Config.UserFilter = value;
        else
            _configService.Config.MachineFilter = value;
    }

    /// <summary>
    /// The persisted sort of one scope, or null when its grid is in list order.
    /// </summary>
    /// <param name="type">The scope whose sort is read.</param>
    private SortPreference? SortFor(EnvironmentalVariableType type) =>
        type == EnvironmentalVariableType.User
            ? _configService.Config.UserSort
            : _configService.Config.MachineSort;

    /// <summary>
    /// Writes one scope's sort into the config.
    /// </summary>
    /// <param name="type">The scope whose sort is written.</param>
    /// <param name="value">The sort to persist, or null for list order.</param>
    private void SetSort(EnvironmentalVariableType type, SortPreference? value)
    {
        if (type == EnvironmentalVariableType.User)
            _configService.Config.UserSort = value;
        else
            _configService.Config.MachineSort = value;
    }

    /// <summary>
    /// Re-reads both scopes from the system, discarding pending edits only after confirmation.
    /// </summary>
    private void RefreshEntryClicked(object? sender, EventArgs e)
    {
        if (_envService.HasChanges())
        {
            var pending = _applyCoordinator.PendingChanges();

            var result = DialogHelper.ShowConfirm(
                $"{pending} {(pending == 1 ? "change has" : "changes have")} not been applied.\n\n" +
                "Refreshing discards them. Continue?",
                "Refresh");

            if (result != DialogResult.OK)
                return;
        }

        // Rows are rebuilt from the OS; the filter text stays and re-applies through the list
        // change, only the transient apply message is cleared.
        applyStatusLabel.Text = string.Empty;
        _applyStatusTimer.Stop();

        try
        {
            _envService.Reload();
        }
        catch (Exception ex)
        {
            // Reload leaves the previous rows in place when the read throws.
            _log.Error("Refresh failed; the previous rows were kept.", ex);
            DialogHelper.ShowError("The variables could not be re-read from the system.", "Refresh");
            return;
        }

        _log.Info("Workspace refreshed from the system.");

        // The reloaded models start clean; review both scopes again and refresh the status strip.
        _corruption.RequestScanAll();
        _drift.CheckAll();
        UpdateStatusStrip();
        UpdateActionState();
    }

    /// <summary>
    /// The grid of the currently selected tab.
    /// </summary>
    private DataGridView? GetActiveGrid() =>
        AllTab.SelectedTab?.Controls.OfType<DataGridView>().FirstOrDefault();


    /// <summary>
    /// Writes the summarised workspace state onto the status-strip labels.
    /// </summary>
    private void UpdateStatusStrip()
    {
        var status = StatusPresenter.Describe(
            _envService, _configService.Config.EnableCorruptedValidation);

        pendingStatusLabel.Text = status.Pending;

        // The drifted count occupies the strip only while there is drift to look at; clicking
        // it toggles the drifted-only view.
        driftStatusLabel.Text = status.Drifted;
        driftStatusLabel.Visible = status.DriftedCount > 0;

        if (status.ShowCorrupted)
        {
            corruptedStatusLabel.Text = status.Corrupted;
            corruptedStatusLabel.Visible = true;
        }
        else
        {
            corruptedStatusLabel.Visible = false;
        }
    }

    private void CreateEntryClicked(object? sender, EventArgs e)
    {
        if (GetActiveGrid() is { } grid)
            RowActionHelper.Create(grid, _envService, _entryFormFactory);
    }

    /// <summary>
    private void EditEntryClicked(object? sender, EventArgs e)
    {
        if (GetActiveGrid() is { } grid)
            RowActionHelper.Edit(grid, _envService, _entryFormFactory);
    }

    private void DeleteEntryClicked(object? sender, EventArgs e)
    {
        if (GetActiveGrid() is { } grid)
            RowActionHelper.Delete(grid, _envService, _undoHistory);
    }


    private async void Apply(object sender, EventArgs e)
    {
        // Defensive no-op: the entry is disabled whenever there is nothing to apply or a run is active.
        if (_isApplying || !_envService.HasChanges())
            return;

        var outcome = await RunApplyAsync();

        if (!outcome.Succeeded)
        {
            DialogHelper.ShowError(outcome.Message, "Apply");
            return;
        }

        // A successful apply resets the workspace; start from the full list again.
        _gridFactory.ClearFilters();

        // The written rows now match the registry, so the drift overlay is stale until re-checked.
        _drift.CheckAll();
        UpdateStatusStrip();

        ShowTransientStatus(outcome.Message);
    }

    private async Task<ApplyOutcome> RunApplyAsync()
    {
        _isApplying = true;
        UseWaitCursor = true;
        applyStatusLabel.Text = "Applying...";
        _applyStatusTimer.Stop();
        UpdateActionState();

        try
        {
            return await _applyCoordinator.ApplyAsync();
        }
        finally
        {
            _isApplying = false;
            UseWaitCursor = false;
            if (applyStatusLabel.Text == "Applying...")
                applyStatusLabel.Text = string.Empty;
            UpdateActionState();
        }
    }

    private void OnConfigSaveFailed(object? sender, string message) => ShowTransientStatus(message);

    /// <summary>
    /// The number of drifted rows across both scopes; drives the bulk drift commands.
    /// </summary>
    private int DriftedCount() =>
        StateCounter.CountDrifted(_envService.User) + StateCounter.CountDrifted(_envService.Machine);

    /// <summary>
    /// Takes the live registry value of every drifted row into the workspace as its new
    /// baseline, in one undo step.
    /// </summary>
    private void AcceptAllDrift()
    {
        using var batch = _undoHistory.BeginBatch();
        var count = 0;

        foreach (var scope in _envService.Scopes)
        {
            foreach (var row in scope.Rows.OfType<EnvModel>().Where(m => m.IsDrifted).ToList())
            {
                scope.AcceptDrift(row);
                count++;
            }
        }

        UpdateActionState();
        UpdateStatusStrip();
        ShowTransientStatus(count == 1
            ? "Accepted the live value of 1 variable."
            : $"Accepted the live values of {count} variables.");
    }

    /// <summary>
    /// Writes every drifted row's baseline back to the registry. Rows in a scope this session
    /// must not mutate are refused individually and reported in the summary.
    /// </summary>
    private void RevertAllDrift()
    {
        var reverted = 0;
        var failed = 0;

        foreach (var scope in _envService.Scopes)
        {
            foreach (var row in scope.Rows.OfType<EnvModel>().Where(m => m.IsDrifted).ToList())
            {
                if (_drift.Revert(row))
                    reverted++;
                else
                    failed++;
            }
        }

        // The registry changed under the rows, so the drift overlay needs a fresh look.
        _drift.CheckAll();
        UpdateActionState();
        UpdateStatusStrip();

        if (failed > 0)
            DialogHelper.ShowWarning(
                $"Reverted {reverted}; {failed} could not be written (the Machine scope needs administrator).",
                "Revert all drifted");
        else
            ShowTransientStatus(reverted == 1
                ? "Reverted 1 drifted variable."
                : $"Reverted {reverted} drifted variables.");
    }

    /// <summary>
    /// Refreshes the command enablement when the undo/redo stacks change.
    /// </summary>
    private void OnUndoStackChanged(object? sender, EventArgs e) => UpdateActionState();

    /// <summary>
    /// Schedules one <see cref="UpdateActionState"/> per message-pump cycle: list and selection
    /// bursts (a drift check, an apply, a bulk select) request it many times, but only the first
    /// request posts a recompute and the rest are absorbed. Before the handle exists there is no
    /// pump yet, so constructor-time events stay synchronous. Only the UI enablement is delayed —
    /// service-state reads (<c>HasChanges</c> and friends) never go through here.
    /// </summary>
    private void ScheduleUpdateActionState()
    {
        if (IsDisposed || Disposing)
            return;

        // Bulk selection suppresses the per-row scheduled recomputes; SelectAllRows recomputes once synchronously at the end.
        if (_suppressActionState) return;

        if (_actionStatePending)
            return;

        if (!IsHandleCreated)
        {
            UpdateActionState();
            return;
        }

        _actionStatePending = true;

        BeginInvoke(() =>
        {
            _actionStatePending = false;

            // The form can close with a post still in flight; a disposed control must not be touched.
            if (!IsDisposed)
                UpdateActionState();
        });
    }

    /// <summary>
    /// Shows a message in the status strip for a few seconds instead of a modal dialog.
    /// </summary>
    /// <param name="message">The message to show.</param>
    private void ShowTransientStatus(string message)
    {
        applyStatusLabel.Text = message;
        _applyStatusTimer.Stop();
        _applyStatusTimer.Start();
    }

    /// <summary>
    /// Requests the first corrupted-path scan once the window is up.
    /// </summary>
    /// <remarks>
    /// The grid asks for a scan while it is created, which happens in the constructor, before
    /// <c>Application.Run</c> pumps messages — that request can be lost, leaving the overlay empty
    /// until something else asks again. This one is issued on the UI thread inside the running loop.
    /// </remarks>
    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);

        _corruption.RequestScanAll();

        // First drift check once the window is up, so the label shows a real count.
        _drift.CheckAll();
        UpdateStatusStrip();

        // After an update was applied and the app relaunched, say so once: the previous run
        // recorded the staged version before exiting, so an applied update means the running
        // version now equals it. When they differ the apply never landed — say nothing.
        var lastApplied = _configService.Config.LastAppliedVersion;
        if (lastApplied is not null)
        {
            // Compared as a version, not a string: the staged version may carry a fourth
            // component ("1.1.0.0") while the display version is 3-part ("1.1.0").
            if (UpdateChecker.IsSameRelease(lastApplied, _mr.Version))
                ShowTransientStatus($"Updated to v{_mr.DisplayVersion}.");

            _configService.Config.LastAppliedVersion = null;
            _configService.Save();
        }

        // A staged update is applied before anything else interactive happens; applying exits
        // the process and relaunches. An elevated process never applies: it is told instead.
        // The whole block is guarded like the check below, because the Velopack manager can
        // throw when it cannot locate the install, and that must not reach the crash dialog.
        try
        {
            if (_installer.HasPendingUpdate)
            {
                if (!_installer.CanStage)
                {
                    // Non-blocking: no modal on every start, just a transient strip message.
                    ShowTransientStatus("Update waiting — applies on the next launch without admin rights.");
                }
                else
                {
                    var stagedVersion = _installer.PendingVersion;

                    // Recorded before the exit, so the relaunched app can announce the update.
                    if (stagedVersion is not null)
                    {
                        _configService.Config.LastAppliedVersion = stagedVersion;
                        _configService.Save();
                    }

                    switch (_installer.ApplyAndRestart())
                    {
                        case UpdateOutcome.Failed:
                        {
                            // The package stays staged after a failed apply, so without this way
                            // out the same dialog would come back on every launch.
                            var discard = DialogHelper.ShowConfirm(
                                "The update could not be applied — the current version keeps running. See the log.\n\n" +
                                "Discard the downloaded update so the app stops retrying it?",
                                "Updater");

                            if (discard == DialogResult.OK)
                            {
                                // The installer logs the outcome; this path needs the package
                                // gone and nothing else, so every case is a no-op here.
                                switch (_installer.DiscardPending())
                                {
                                    case UpdateOutcome.Succeeded:
                                    case UpdateOutcome.NothingToDo:
                                    case UpdateOutcome.Failed:
                                        break;
                                }
                            }

                            break;
                        }

                        case UpdateOutcome.NothingToDo:
                        case UpdateOutcome.Elevated:
                        case UpdateOutcome.Succeeded:
                            break;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _log.Error("The pending update could not be applied; starting normally.", ex);
        }

        // Startup check: fire-and-forget, so the shell stays responsive until the update window opens.
        if (_configService.Config.CheckUpdatesOnStartup)
            _ = NotifyAboutUpdateOnStartupAsync();
    }

    /// <summary>
    /// Stops the transient-status timer when the window goes away.
    /// </summary>
    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        PersistViewState();

        // The exit hook still saves after the window is gone; it must not touch a dead form.
        _configService.SaveFailed -= OnConfigSaveFailed;
        _undoHistory.StackChanged -= OnUndoStackChanged;

        // No scan may outlive the window: pending work is dropped and in-flight verdicts discarded.
        _corruption.Cancel();

        _applyStatusTimer.Stop();
        _driftTimer.Stop();
        base.OnFormClosed(e);
    }
}
