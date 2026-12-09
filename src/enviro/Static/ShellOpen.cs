using System.ComponentModel;
using System.Diagnostics;
using enviro.Services;

namespace enviro.Static;

internal static class ShellOpen
{
    public static bool IsHttpUrl(string url) => CanonicalHttpUrl(url) is not null;

    // Return Uri.AbsoluteUri (not the raw string): Uri.TryCreate accepts quotes and spaces.
    internal static string? CanonicalHttpUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
            ? uri.AbsoluteUri
            : null;

    public static void OpenUrl(string? url, IAppLog log, string context)
    {
        var canonical = CanonicalHttpUrl(url);

        if (canonical is null)
            return;

        try
        {
            Process.Start(new ProcessStartInfo(canonical) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            // No default browser, or the shell refused the launch: a friendly notice, not the global crash dialog.
            log.Error($"Could not open '{canonical}' from the {context} dialog.", ex);
            DialogHelper.ShowInfo("The link could not be opened in your browser.", context);
        }
    }
}
