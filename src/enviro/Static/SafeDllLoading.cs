using System.Runtime.InteropServices;

namespace enviro.Static;

internal static class SafeDllLoading
{
    private const uint LOAD_LIBRARY_SEARCH_DEFAULT_DIRS = 0x00001000;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetDefaultDllDirectories(uint directoryFlags);

    public static void Apply()
    {
        try
        {
            SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_DEFAULT_DIRS);
        }
        // Hardening is best-effort: entry point is missing on Win7 without KB2533623.
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }
}
