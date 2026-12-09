namespace enviro.Models;

/// <summary>
/// One observable environment-variable row. All transitions are imposed by the row's
/// <c>IEnvScope</c>, the grid factory or the adapter; the model only raises change notifications.
/// </summary>
internal class EnvModel : ObservableObject
{
    /// <summary>
    /// The one name-identity rule for variables: names compare case-insensitively
    /// (<see cref="StringComparison.OrdinalIgnoreCase"/>), matching Windows variable-name semantics.
    /// Lookups, duplicate checks and rename collisions all go through it.
    /// </summary>
    public static readonly StringComparer NameComparer = StringComparer.OrdinalIgnoreCase;

    /// <summary>
    /// Case-insensitive name equality; the single comparison behind <c>IEnvScope</c> lookups,
    /// duplicate checks and rename collisions. See <see cref="NameComparer"/>.
    /// </summary>
    /// <param name="a">One name.</param>
    /// <param name="b">The other name.</param>
    /// <returns>True when the names are the same variable name.</returns>
    public static bool SameName(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    public string Name
    {
        get;
        set => SetProperty(ref field, value);
    }

    /// <summary>
    /// The name the variable is stored under in Windows: set at load time and after a successful
    /// apply, so a pending rename knows which key to remove.
    /// </summary>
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

    /// <summary>
    /// Indicates whether the path points to a location that does not exist.
    /// This is a diagnostic overlay and is independent of <see cref="State"/>.
    /// </summary>
    public bool IsCorrupted
    {
        get;
        set => SetProperty(ref field, value);
    }

    /// <summary>
    /// Indicates whether the live registry value differs from the row's baseline, i.e. the
    /// variable changed outside of enviro. This is a diagnostic overlay and is independent of
    /// <see cref="State"/>.
    /// </summary>
    public bool IsDrifted
    {
        get;
        set => SetProperty(ref field, value);
    }

    /// <summary>
    /// The value the registry currently holds for this row while <see cref="IsDrifted"/> is set;
    /// null otherwise.
    /// </summary>
    public string? LiveValue
    {
        get;
        set => SetProperty(ref field, value);
    }

    /// <summary>
    /// Whether this row entered the scope via <c>AddExternal</c> (an external creation detected
    /// by drift checking) rather than being created by the user.
    /// </summary>
    public bool IsExternal { get; set; }

    /// <summary>
    /// Clears the drift overlay flags on this row, and optionally clears <see cref="IsExternal"/>.
    /// </summary>
    internal void ClearDrift(bool clearExternal = false)
    {
        IsDrifted = false;
        LiveValue = null;
        if (clearExternal)
            IsExternal = false;
    }
}
