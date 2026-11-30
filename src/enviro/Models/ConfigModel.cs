using System.Text.Json.Serialization;

namespace enviro.Models;

/// <summary>
/// The theme Enviro starts in: follow Windows, or force one of the two palettes.
/// </summary>
/// <remarks>
/// Persisted as a string. A config file without the key reads as <see cref="System"/>, so an older
/// file keeps working.
/// </remarks>
internal enum ThemePreference
{
    /// <summary>
    /// Follow the Windows light/dark setting when the app starts.
    /// </summary>
    System,

    /// <summary>
    /// Always start in the light palette.
    /// </summary>
    Light,

    /// <summary>
    /// Always start in the dark palette.
    /// </summary>
    Dark,
}

/// <summary>
/// The persisted window bounds, as plain numbers so the JSON stays readable and stable.
/// </summary>
internal sealed record WindowBounds(int X, int Y, int Width, int Height);

/// <summary>
/// The persisted sort of one scope's grid: the bound model property and the direction.
/// </summary>
internal sealed record SortPreference(string Property, bool Descending);

/// <summary>
/// The persisted settings. New properties default sensibly, so an older config file without
/// them still loads clean.
/// </summary>
internal class ConfigModel : ObservableObject
{
    /// <summary>
    /// The window bounds to restore on the next start; null centres the window.
    /// </summary>
    public WindowBounds? WindowBounds
    {
        get;
        set => SetProperty(ref field, value);
    }

    /// <summary>
    /// Whether the window was maximized on the last close.
    /// </summary>
    public bool WindowMaximized
    {
        get;
        set => SetProperty(ref field, value);
    }

    /// <summary>
    /// The index of the tab that was active on the last close (0 = User, 1 = Machine).
    /// </summary>
    public int ActiveTab
    {
        get;
        set => SetProperty(ref field, value);
    }

    /// <summary>
    /// The filter text the User grid had on the last close.
    /// </summary>
    public string UserFilter
    {
        get;
        set => SetProperty(ref field, value);
    } = string.Empty;

    /// <summary>
    /// The filter text the Machine grid had on the last close.
    /// </summary>
    public string MachineFilter
    {
        get;
        set => SetProperty(ref field, value);
    } = string.Empty;

    /// <summary>
    /// The sort the User grid had on the last close; null for the default order.
    /// </summary>
    public SortPreference? UserSort
    {
        get;
        set => SetProperty(ref field, value);
    }

    /// <summary>
    /// The sort the Machine grid had on the last close; null for the default order.
    /// </summary>
    public SortPreference? MachineSort
    {
        get;
        set => SetProperty(ref field, value);
    }

    public bool EnableCorruptedValidation
    {
        get;
        set => SetProperty(ref field, value);
    }

    /// <summary>
    /// Whether failures and unhandled exceptions are written to the log; default on, so a
    /// broken run still leaves a trace. An older config file without the key reads as true.
    /// </summary>
    public bool LogErrors
    {
        get;
        set => SetProperty(ref field, value);
    } = true;

    /// <summary>
    /// Whether audit entries (drift, apply runs, import/export, refresh, start) are written to
    /// the log on top of the errors; default on. An older config file without the key reads as true.
    /// </summary>
    public bool LogAudit
    {
        get;
        set => SetProperty(ref field, value);
    } = true;

    /// <summary>
    /// The theme to apply at startup; a change takes effect on the next start.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter<ThemePreference>))]
    public ThemePreference Theme
    {
        get;
        set => SetProperty(ref field, value);
    }

    /// <summary>
    /// Whether the app checks for updates automatically on startup; default off, so an older
    /// config file without the key reads as false and the app stays offline until the user
    /// checks manually via Help → Check for updates.
    /// </summary>
    public bool CheckUpdatesOnStartup
    {
        get;
        set => SetProperty(ref field, value);
    } = false;

    /// <summary>
    /// The release tag the user ignored (UpdateForm's "Ignore"); null when nothing is ignored.
    /// The startup check stays quiet while it matches the latest tag, and a newer release has a
    /// different tag, so that one is shown again. Nothing else clears it.
    /// </summary>
    public string? IgnoredUpdateTag
    {
        get;
        set => SetProperty(ref field, value);
    }

    /// <summary>
    /// The version of the staged update that was handed to Update.exe; written before the
    /// process exits so the relaunched app can say "Updated to v…". Cleared on the next start
    /// after the check. Null when no update was applied.
    /// </summary>
    public string? LastAppliedVersion
    {
        get;
        set => SetProperty(ref field, value);
    }
}
