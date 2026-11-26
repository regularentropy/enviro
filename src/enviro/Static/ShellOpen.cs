using System.ComponentModel;
using System.Diagnostics;
using enviro.Services;

namespace enviro.Static;

/// <summary>
/// The one guard for links that reach the shell: only an absolute http(s) URI is ever opened, so
/// no other scheme reaches <see cref="Process.Start(ProcessStartInfo)"/>. Shared by the update
/// and about dialogs, which each carried their own copy of the check and the launch.
/// </summary>
internal static class ShellOpen
{
    /// <summary>
    /// Determines whether <paramref name="url"/> is an absolute http or https URI that is safe
    /// to open through the shell.
    /// </summary>
    /// <param name="url">The address to test.</param>
    /// <returns>True for an absolute http(s) URI; false for anything else.</returns>
    public static bool IsHttpUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";

    /// <summary>
    /// Opens an absolute http(s) URL in the default browser; anything else is ignored. A shell
    /// failure (no default browser, refused launch) is logged and answered with one notice
    /// instead of reaching the global crash dialog.
    /// </summary>
    /// <param name="url">The address to open; null or non-http(s) is ignored.</param>
    /// <param name="log">Where a failed launch is recorded.</param>
    /// <param name="context">The calling dialog's title, used in the log entry and the notice.</param>
    public static void OpenUrl(string? url, IAppLog log, string context)
    {
        if (url is null || !IsHttpUrl(url))
            return;

        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            // No default browser, or the shell refused the launch: a friendly notice, not the global crash dialog.
            log.Error($"Could not open '{url}' from the {context} dialog.", ex);
            DialogHelper.ShowInfo("The link could not be opened in your browser.", context);
        }
    }
}
