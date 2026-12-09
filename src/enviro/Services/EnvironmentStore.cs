using System.Collections;
using System.Runtime.InteropServices;
using enviro.Models;
using enviro.Static;
using Microsoft.Win32;

namespace enviro.Services;

internal interface IEnvironmentStore
{
    IDictionary Read(EnvironmentalVariableType type);

    void Write(string name, string? value, EnvironmentalVariableType type, bool broadcast = true);

    void BroadcastChange();
}

internal sealed class WindowsEnvironmentStore : IEnvironmentStore
{
    // Direct RegistryKey writes do not notify running shells on their own, so we replicate the
    // WM_SETTINGCHANGE ("Environment") broadcast that Environment.SetEnvironmentVariable performs;
    // without it, Explorer and newly launched terminals keep stale variables until logoff/reboot.
    private const int HwndBroadcast = 0xffff;     // HWND_BROADCAST: all top-level windows in the session
    private const int WmSettingChange = 0x001a;   // WM_SETTINGCHANGE
    private const int SmtoAbortIfHung = 0x0002;   // SMTO_ABORTIFHUNG: skip unresponsive windows
    private const int BroadcastTimeoutMs = 1000;  // per-window wait limit (matches .NET BCL)

    public IDictionary Read(EnvironmentalVariableType type)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var key = OpenScopeKey(type, writable: false);

        if (key is null)
            return result;

        foreach (var name in key.GetValueNames())
        {
            if (string.IsNullOrEmpty(name))
                continue;

            var value = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);

            if (value is not null)
                result[name] = value.ToString() ?? string.Empty;
        }

        return result;
    }

    public void Write(string name, string? value, EnvironmentalVariableType type, bool broadcast = true)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);

        if (value is null)
        {
            using var key = OpenScopeKey(type, writable: true);
            key?.DeleteValue(name, throwOnMissingValue: false);
        }
        else
        {
            using var key = OpenOrCreateScopeKey(type);
            var existingKind = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not null
                ? key.GetValueKind(name)
                : (RegistryValueKind?)null;
            var kind = DetermineValueKind(value, existingKind);
            key.SetValue(name, value, kind);
        }

        if (broadcast)
            BroadcastChange();
    }

    public void BroadcastChange()
    {
        // Tell Explorer and other top-level windows to reload their environment block.
        _ = SendMessageTimeout(
            new IntPtr(HwndBroadcast),
            WmSettingChange,
            IntPtr.Zero,
            "Environment",
            SmtoAbortIfHung,
            BroadcastTimeoutMs,
            out _);
    }

    internal static RegistryValueKind DetermineValueKind(string value, RegistryValueKind? existingKind) =>
        existingKind == RegistryValueKind.ExpandString || value.Contains('%', StringComparison.Ordinal)
            ? RegistryValueKind.ExpandString
            : RegistryValueKind.String;

    private static (RegistryKey Root, string SubKey) ScopeSubKey(EnvironmentalVariableType type) =>
        type switch
        {
            EnvironmentalVariableType.User => (Registry.CurrentUser, "Environment"),
            EnvironmentalVariableType.Machine => (Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment"),
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown environmental variable type.")
        };

    private static RegistryKey? OpenScopeKey(EnvironmentalVariableType type, bool writable)
    {
        var (root, subKey) = ScopeSubKey(type);
        return root.OpenSubKey(subKey, writable);
    }

    private static RegistryKey OpenOrCreateScopeKey(EnvironmentalVariableType type)
    {
        var (root, subKey) = ScopeSubKey(type);
        return root.OpenSubKey(subKey, writable: true)
            ?? root.CreateSubKey(subKey, writable: true);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr hWnd,
        int msg,
        IntPtr wParam,
        string lParam,
        int flags,
        int timeout,
        out IntPtr lpdwResult);
}
