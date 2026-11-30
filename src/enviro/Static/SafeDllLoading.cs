using System.Runtime.InteropServices;

namespace enviro.Static;

/// <summary>
/// Win32 loader hardening (G1 from the threat model). With the default DLL search order, a
/// library planted next to the exe in a user-writable install directory would be picked up
/// before the system copy, and a "restart as admin" on top of that is a local privilege
/// escalation. Restricting the default search to the application and system directories
/// closes the plant; this matters most for the per-user installed layout Velopack creates,
/// so it is applied unconditionally and before anything else can load a library.
/// </summary>
internal static class SafeDllLoading
{
    private const uint LOAD_LIBRARY_SEARCH_DEFAULT_DIRS = 0x00001000;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetDefaultDllDirectories(uint directoryFlags);

    /// <summary>
    /// Applies the restricted default DLL search order. Must be the first statement of Main.
    /// A missing entry point (Windows 7 without KB2533623) is not fatal — the call is a
    /// hardening measure — so the failure is swallowed instead of crashing the start.
    /// </summary>
    public static void Apply()
    {
        try
        {
            SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_DEFAULT_DIRS);
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }
}
