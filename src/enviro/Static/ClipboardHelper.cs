using enviro.Models;

namespace enviro.Static;

/// <summary>
/// Static helper class for clipboard operations with environmental variable models.
/// </summary>
internal static class ClipboardHelper
{
    /// <summary>
    /// Copies plain text to the clipboard, ignoring a clipboard held open by another process.
    /// </summary>
    /// <param name="text">The text to copy.</param>
    public static void CopyText(string? text)
    {
        // Clipboard.SetText throws on both null and empty, so there is nothing to copy.
        if (string.IsNullOrEmpty(text))
            return;

        try
        {
            SetText(text);
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            // Another process holds the clipboard open: an environmental condition, not an app error.
        }
    }

    /// <summary>
    /// One indirection keeps the Windows-only Clipboard call out of CopyText's body, so the
    /// empty-input guard above is reached before anything Windows-only is loaded.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void SetText(string text) => Clipboard.SetText(text);

    /// <summary>
    /// Copies the grid's selected rows to the clipboard in the given format — the one copy path
    /// behind the context menu's copy items and the Ctrl+C / Ctrl+Shift+C commands.
    /// </summary>
    /// <param name="grid">The grid whose selection to copy.</param>
    /// <param name="format">Formats the selected rows (see the Format… methods).</param>
    /// <returns>The copied rows in row order, or null when nothing is selected.</returns>
    public static IReadOnlyList<EnvModel>? CopySelection(DataGridView grid, Func<IReadOnlyList<EnvModel>, string> format)
    {
        var models = ControlHelper.GetSelectedModels(grid);

        if (models.Count == 0)
            return null;

        CopyText(format(models));
        return models;
    }

    /// <summary>
    /// Formats rows as NAME=value lines, one per row, for pasting into scripts or files.
    /// </summary>
    /// <param name="models">The rows to format, in the order they should appear.</param>
    /// <returns>The lines joined by the platform newline.</returns>
    public static string FormatNameValueLines(IEnumerable<EnvModel> models) =>
        FormatLines(models, m => $"{m.Name}={m.Path}");

    /// <summary>
    /// Formats rows as bare values, one per line — what the context menu's "Copy value" puts
    /// on the clipboard for a multi-selection.
    /// </summary>
    public static string FormatValueLines(IEnumerable<EnvModel> models) =>
        FormatLines(models, m => m.Path);

    /// <summary>
    /// Formats rows as bare names, one per line — what the context menu's "Copy name" puts
    /// on the clipboard for a multi-selection.
    /// </summary>
    public static string FormatNameLines(IEnumerable<EnvModel> models) =>
        FormatLines(models, m => m.Name);

    /// <summary>
    /// Formats a selection the way Ctrl+C copies it: one row copies the bare value,
    /// several rows copy NAME=value lines.
    /// </summary>
    /// <param name="models">The selected rows, in row order.</param>
    public static string FormatValueSelection(IReadOnlyList<EnvModel> models) =>
        FormatSelection(models, m => m.Path, FormatNameValueLines);

    /// <summary>
    /// Formats a selection the way Ctrl+Shift+C copies it: one row copies the bare name,
    /// several rows copy one name per line.
    /// </summary>
    /// <param name="models">The selected rows, in row order.</param>
    public static string FormatNameSelection(IReadOnlyList<EnvModel> models) =>
        FormatSelection(models, m => m.Name, FormatNameLines);

    /// <summary>
    /// Joins one selected property per row with the platform newline — the one line format
    /// behind the three public formatters.
    /// </summary>
    private static string FormatLines(IEnumerable<EnvModel> models, Func<EnvModel, string> selector) =>
        string.Join(Environment.NewLine, models.Select(selector));

    /// <summary>
    /// One row copies the bare property, several rows copy the per-line format — the single
    /// single-vs-multi rule behind the two selection formatters.
    /// </summary>
    private static string FormatSelection(
        IReadOnlyList<EnvModel> models,
        Func<EnvModel, string> single,
        Func<IEnumerable<EnvModel>, string> many) =>
        models.Count == 1 ? single(models[0]) : many(models);
}
