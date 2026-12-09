using System.Text.Json.Serialization;

namespace enviro.Models;

internal enum ThemePreference
{
    System,

    Light,

    Dark,
}

internal sealed record WindowBounds(int X, int Y, int Width, int Height);

internal sealed record SortPreference(string Property, bool Descending);

internal class ConfigModel : ObservableObject
{
    public WindowBounds? WindowBounds
    {
        get;
        set => SetProperty(ref field, value);
    }

    public bool WindowMaximized
    {
        get;
        set => SetProperty(ref field, value);
    }

    public int ActiveTab
    {
        get;
        set => SetProperty(ref field, value);
    }

    public string UserFilter
    {
        get;
        set => SetProperty(ref field, value);
    } = string.Empty;

    public string MachineFilter
    {
        get;
        set => SetProperty(ref field, value);
    } = string.Empty;

    public SortPreference? UserSort
    {
        get;
        set => SetProperty(ref field, value);
    }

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

    public bool LogErrors
    {
        get;
        set => SetProperty(ref field, value);
    } = true;

    public bool LogAudit
    {
        get;
        set => SetProperty(ref field, value);
    } = true;

    [JsonConverter(typeof(JsonStringEnumConverter<ThemePreference>))]
    public ThemePreference Theme
    {
        get;
        set => SetProperty(ref field, value);
    }

    public bool CheckUpdatesOnStartup
    {
        get;
        set => SetProperty(ref field, value);
    } = false;

    public string? IgnoredUpdateTag
    {
        get;
        set => SetProperty(ref field, value);
    }

    public string? LastAppliedVersion
    {
        get;
        set => SetProperty(ref field, value);
    }
}
