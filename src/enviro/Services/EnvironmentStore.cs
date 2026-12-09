using System.Collections;
using System.Runtime.InteropServices;
using enviro.Models;
using enviro.Static;
using Microsoft.Win32;

namespace enviro.Services;

/// <summary>
/// The live system environment as the workspace sees it: the variables one scope holds, and one
/// write into that scope. The single boundary between the in-memory workspace and the registry —
/// every service that reads or writes the real environment goes through it, so the machinery is
/// described once and tests can replace all of it with one fake.
/// </summary>
/// <remarks>
/// A write is not a local operation: for the user or machine scope Windows also broadcasts
/// <c>WM_SETTINGCHANGE</c> to every top-level window of the session and waits up to a second for
/// each answer, so its cost depends on what else runs on the machine. Tests therefore never use
/// the real store — thousands of real writes measure the desktop, not the code, and stall a CI
/// runner indefinitely.
/// </remarks>
internal interface IEnvironmentStore
{
    /// <summary>
    /// Reads the live variables of one scope.
    /// </summary>
    /// <param name="type">The scope to read.</param>
    /// <returns>The name/value pairs the system holds for that scope.</returns>
    IDictionary Read(EnvironmentalVariableType type);

    /// <summary>
    /// Writes one variable into one scope.
    /// </summary>
    /// <param name="name">The variable name.</param>
    /// <param name="value">The value, or null to remove the variable.</param>
    /// <param name="type">The scope to write in.</param>
    /// <param name="broadcast">
    /// Whether to broadcast <c>WM_SETTINGCHANGE</c> immediately after the write. Batch callers
    /// pass <c>false</c> per row and call <see cref="BroadcastChange"/> once at the end.
    /// </param>
    void Write(string name, string? value, EnvironmentalVariableType type, bool broadcast = true);

    /// <summary>
    /// Notifies top-level windows in the session that environment variables changed.
    /// </summary>
    void BroadcastChange();
}

/// <summary>
/// The production <see cref="IEnvironmentStore"/>: the Windows registry, read and written directly
/// so <c>REG_EXPAND_SZ</c> values stay unexpanded and are preserved on write, with the same
/// <c>WM_SETTINGCHANGE</c> broadcast <see cref="Environment.SetEnvironmentVariable(string, string?, EnvironmentVariableTarget)"/>
/// performs.
/// </summary>
internal sealed class WindowsEnvironmentStore : IEnvironmentStore
{
    // Direct RegistryKey writes do not notify running shells on their own, so we replicate the
    // WM_SETTINGCHANGE ("Environment") broadcast that Environment.SetEnvironmentVariable performs;
    // without it, Explorer and newly launched terminals keep stale variables until logoff/reboot.
    private const int HwndBroadcast = 0xffff;     // HWND_BROADCAST: all top-level windows in the session
    private const int WmSettingChange = 0x001a;   // WM_SETTINGCHANGE
    private const int SmtoAbortIfHung = 0x0002;   // SMTO_ABORTIFHUNG: skip unresponsive windows
    private const int BroadcastTimeoutMs = 1000;  // per-window wait limit (matches .NET BCL)

    /// <inheritdoc />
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

    /// <inheritdoc />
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

    /// <inheritdoc />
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

    /// <summary>
    /// Chooses <see cref="RegistryValueKind.ExpandString"/> when the value references an
    /// environment variable (<c>%</c>) or was already <c>REG_EXPAND_SZ</c>; otherwise
    /// <see cref="RegistryValueKind.String"/>.
    /// </summary>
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
