using System.Diagnostics;
using enviro.Models;
using Microsoft.Win32;

namespace enviro.Static;

/// <summary>
/// Jumps the Registry Editor to one of the app's scope keys. regedit's jump is a contract on
/// its own persisted state: writing <c>LastKey</c> before starting the process makes it open
/// with that key selected.
/// </summary>
internal static class RegeditHelper
{
    /// <summary>
    /// The registry key path (regedit export notation) the grid's scope lives under. Pure string
    /// mapping (via <see cref="EnvTypeConverter"/>) so it stays unit-testable off Windows.
    /// </summary>
    public static string KeyPath(EnvironmentalVariableType type) =>
        Enum.IsDefined(type) ? EnvTypeConverter.ToRegistryKeyPath(type) : string.Empty;

    /// <summary>
    /// The <c>LastKey</c> value regedit expects: <c>Computer\&lt;hive&gt;\...</c>.
    /// </summary>
    public static string LastKeyValue(EnvironmentalVariableType type) =>
        KeyPath(type) is { Length: > 0 } path ? $"Computer\\{path}" : string.Empty;

    /// <summary>
    /// Opens regedit focused on the scope key. Launching an external editor is best effort;
    /// a failure (missing regedit, denied registry write, non-Windows platform) is reported
    /// by the return value instead of an exception.
    /// </summary>
    public static bool OpenInRegedit(EnvironmentalVariableType type)
    {
        try
        {
            Registry.SetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Applets\Regedit",
                "LastKey",
                LastKeyValue(type));
            // Absolute path: a bare "regedit.exe" resolves through the executable search order,
            // which includes the user-writable install dir — a planted regedit.exe would run,
            // elevated in an admin session. The Windows folder is not user-writable.
            var regeditPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "regedit.exe");
            using var _ = Process.Start(new ProcessStartInfo { FileName = regeditPath, Arguments = "/m", UseShellExecute = true });
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
