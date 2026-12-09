using enviro.Models;

namespace enviro.Static;

internal static class ClipboardHelper
{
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

    // NoInlining keeps the Windows-only Clipboard reference out of CopyText's JIT frame.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void SetText(string text) => Clipboard.SetText(text);

    public static IReadOnlyList<EnvModel>? CopySelection(DataGridView grid, Func<IReadOnlyList<EnvModel>, string> format)
    {
        var models = ControlHelper.GetSelectedModels(grid);

        if (models.Count == 0)
            return null;

        CopyText(format(models));
        return models;
    }

    public static string FormatNameValueLines(IEnumerable<EnvModel> models) =>
        FormatLines(models, m => $"{m.Name}={m.Path}");

    public static string FormatValueLines(IEnumerable<EnvModel> models) =>
        FormatLines(models, m => m.Path);

    public static string FormatNameLines(IEnumerable<EnvModel> models) =>
        FormatLines(models, m => m.Name);

    public static string FormatValueSelection(IReadOnlyList<EnvModel> models) =>
        FormatSelection(models, m => m.Path, FormatNameValueLines);

    public static string FormatNameSelection(IReadOnlyList<EnvModel> models) =>
        FormatSelection(models, m => m.Name, FormatNameLines);

    private static string FormatLines(IEnumerable<EnvModel> models, Func<EnvModel, string> selector) =>
        string.Join(Environment.NewLine, models.Select(selector));

    private static string FormatSelection(
        IReadOnlyList<EnvModel> models,
        Func<EnvModel, string> single,
        Func<IEnumerable<EnvModel>, string> many) =>
        models.Count == 1 ? single(models[0]) : many(models);
}
