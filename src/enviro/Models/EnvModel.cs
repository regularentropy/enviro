namespace enviro.Models;

internal class EnvModel : ObservableObject
{
    public static readonly StringComparer NameComparer = StringComparer.OrdinalIgnoreCase;

    public static bool SameName(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    public string Name
    {
        get;
        set => SetProperty(ref field, value);
    }

    public string OriginalName
    {
        get;
        set => SetProperty(ref field, value);
    }

    public string Path
    {
        get;
        set => SetProperty(ref field, value);
    }

    public string OriginalPath
    {
        get;
        set => SetProperty(ref field, value);
    }

    public EnvironmentalVariableState State
    {
        get;
        set => SetProperty(ref field, value);
    }

    public bool IsCorrupted
    {
        get;
        set => SetProperty(ref field, value);
    }

    public bool IsDrifted
    {
        get;
        set => SetProperty(ref field, value);
    }

    public string? LiveValue
    {
        get;
        set => SetProperty(ref field, value);
    }

    public bool IsExternal { get; set; }

    internal void ClearDrift(bool clearExternal = false)
    {
        IsDrifted = false;
        LiveValue = null;
        if (clearExternal)
            IsExternal = false;
    }
}
