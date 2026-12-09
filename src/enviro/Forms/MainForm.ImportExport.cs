using enviro.Forms;
using enviro.Models;
using enviro.Services;
using enviro.Static;
using Microsoft.WindowsAPICodePack.Dialogs;

namespace enviro;

internal partial class MainForm
{
    /// Writes the variables the user keeps to a file they choose — JSON or .reg, picked by the
    /// dialog's filter: the file matches the grid, and a row whose deletion is still pending is
    /// not backed up.
    /// </summary>
    private void ExportVariables()
    {
        var entries = _variableFiles.Entries(_variableFiles.Snapshot(_envService));

        if (entries.Count == 0)
        {
            DialogHelper.ShowInfo("There are no variables to export.", "Export variables");
            return;
        }

        using var dialog = new CommonSaveFileDialog
        {
            // No default extension: the extension is forced below to match the selected filter,
            // and overwrite is confirmed on the final name because the dialog only validates the
            // typed name, before that extension is appended.
            DefaultFileName = $"enviro-variables-{DateTime.Now:yyyyMMdd}",
        };
        dialog.Filters.Add(new CommonFileDialogFilter("JSON files", "*.json"));
        dialog.Filters.Add(new CommonFileDialogFilter("Registration files", "*.reg"));

        if (dialog.ShowDialog() != CommonFileDialogResult.Ok)
            return;

        // The selected filter decides the format (the file may not exist yet, so its extension
        // alone cannot be trusted); the name is forced to carry that format's extension.
        var reg = dialog.SelectedFileTypeIndex == 2;
        IVariableFileService files = reg ? _regFiles : _variableFiles;
        var path = dialog.FileName;

        if (reg && !path.EndsWith(".reg", StringComparison.OrdinalIgnoreCase))
            path += ".reg";

        if (!reg && !path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            path += ".json";

        // The dialog's overwrite prompt checked the typed name, not the final one with the forced
        // extension, so an existing file could be silently replaced.
        if (File.Exists(path) &&
            DialogHelper.ShowConfirm(
                $"\"{Path.GetFileName(path)}\" already exists in this folder.\nOverwrite it?", "Export variables")
                != DialogResult.OK)
            return;

        using var review = new VariableFileForm("Export variables", VariableFileDirection.Export, entries);

        if (review.ShowDialog(this) != DialogResult.OK)
            return;

        if (files.Save(path, VariableFile.FromEntries(review.SelectedEntries)) is { } error)
        {
            DialogHelper.ShowError(error, "Export variables");
            return;
        }

        ShowTransientStatus(
            $"Exported {review.SelectedEntries.Count} " +
            $"{(review.SelectedEntries.Count == 1 ? "variable" : "variables")} to {Path.GetFileName(path)}");

        _log.Info(
            $"Exported {review.SelectedEntries.Count} " +
            $"{(review.SelectedEntries.Count == 1 ? "variable" : "variables")} to {Path.GetFileName(path)} ({(reg ? ".reg" : ".json")}).");
    }

    /// <summary>
    /// Merges the entry selection of a chosen file into the workspace: user entries always, machine
    /// entries only when this session may write them. The rows are reviewed and applied like any
    /// other edit; Apply writes the registry.
    /// </summary>
    private void ImportVariables()
    {
        using var dialog = new CommonOpenFileDialog { Multiselect = false };
        dialog.Filters.Add(new CommonFileDialogFilter("JSON files", "*.json"));
        dialog.Filters.Add(new CommonFileDialogFilter("Registration files", "*.reg"));

        if (dialog.ShowDialog() != CommonFileDialogResult.Ok)
            return;

        // The file's extension decides the reader, so a .reg picked under the JSON filter still parses as .reg.
        IVariableFileService files = Path.GetExtension(dialog.FileName).Equals(".reg", StringComparison.OrdinalIgnoreCase)
            ? _regFiles
            : _variableFiles;

        var (file, error) = files.Read(dialog.FileName);

        if (file is null)
        {
            DialogHelper.ShowError(error ?? $"The variables could not be read from:\n{dialog.FileName}", "Import variables");
            return;
        }

        // The same gate Apply uses: a machine section is only selectable in an elevated session.
        var canImportMachine = AdminChecker.CanMutate(EnvironmentalVariableType.Machine);
        var entries = files.Compare(file, _envService, canImportMachine);

        if (entries.Count == 0)
        {
            DialogHelper.ShowInfo("The file contains no variables.", "Import variables");
            return;
        }

        using var review = new VariableFileForm("Import variables", VariableFileDirection.Import, entries);

        if (review.ShowDialog(this) != DialogResult.OK)
            return;

        if (review.SelectedEntries.Count == 0)
        {
            ShowTransientStatus("No variables were selected; nothing was imported.");
            return;
        }

        // One import is one undo step, even when it merges into both scopes.
        using var batch = _undoHistory.BeginBatch();

        var user = ImportSelected(EnvironmentalVariableType.User, review.SelectedEntries);
        var machine = ImportSelected(EnvironmentalVariableType.Machine, review.SelectedEntries);

        // The window disables a machine entry without elevation, so the file's section is still
        // reported as skipped even though nothing was handed to the machine scope.
        var machineSkipped = file.MachineEntries().Count > 0 && !canImportMachine;

        // Each import raised its one list refresh, so the grids, the status strip and the
        // corruption overlay are already up to date.
        var summary = DescribeImport(user, machine, machineSkipped);
        ShowTransientStatus(summary);
        _log.Info($"Import from {Path.GetFileName(dialog.FileName)}: {summary}");
    }

    /// <summary>
    /// Merges one scope's selected entries; an empty selection does not touch the scope.
    /// </summary>
    /// <param name="scope">The scope to merge into.</param>
    /// <param name="entries">The checked entries.</param>
    /// <returns>What the merge did, or zero counts when no entry belonged to the scope.</returns>
    private ImportOutcome ImportSelected(
        EnvironmentalVariableType scope, IReadOnlyList<VariableFileEntry> entries)
    {
        var selected = entries
            .Where(entry => entry.Scope == scope)
            .Select(entry => new KeyValuePair<string, string>(entry.Name, entry.Value))
            .ToList();

        return selected.Count == 0
            ? new ImportOutcome(0, 0, 0, 0)
            : _envService.GetScope(scope).Import(selected);
    }

    /// <summary>
    /// Phrases one import for the transient status message, keeping it short enough for the strip.
    /// </summary>
    /// <param name="user">What the user scope's import did.</param>
    /// <param name="machine">What the machine scope's import did (all skipped when it was gated).</param>
    /// <param name="machineSkipped">Whether the machine section was skipped for lack of elevation.</param>
    /// <returns>The message to show.</returns>
    private static string DescribeImport(ImportOutcome user, ImportOutcome machine, bool machineSkipped)
    {
        var added = user.Added + machine.Added;
        var overwritten = user.Overwritten + machine.Overwritten;
        var unchanged = user.Unchanged + machine.Unchanged;
        var skipped = user.Skipped + machine.Skipped;

        var message = $"Imported {added + overwritten} {(added + overwritten == 1 ? "variable" : "variables")}: " +
                      $"{added} added, {overwritten} updated, {unchanged} unchanged";

        if (skipped > 0)
            message += $", {skipped} skipped";

        return machineSkipped
            ? message + ". Machine section skipped — run as administrator."
            : message + ".";
    }
}
