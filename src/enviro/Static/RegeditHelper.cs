using System.Diagnostics;
using enviro.Models;
using Microsoft.Win32;

namespace enviro.Static;

internal static class RegeditHelper
{
    public static string KeyPath(EnvironmentalVariableType type) =>
        Enum.IsDefined(type) ? EnvTypeConverter.ToRegistryKeyPath(type) : string.Empty;

    public static string LastKeyValue(EnvironmentalVariableType type) =>
        KeyPath(type) is { Length: > 0 } path ? $"Computer\\{path}" : string.Empty;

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
