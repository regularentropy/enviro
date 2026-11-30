using enviro.Models;

namespace enviro.Static;

/// <summary>
/// Static helper class for converting between EnvironmentalVariableType and EnvironmentVariableTarget.
/// </summary>
internal static class EnvTypeConverter
{
    /// <summary>
    /// Converts an EnvironmentalVariableType to the corresponding EnvironmentVariableTarget.
    /// </summary>
    /// <param name="type">The environmental variable type to convert.</param>
    /// <returns>EnvironmentVariableTarget.User for User type, EnvironmentVariableTarget.Machine for Machine type.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The type is neither <see cref="EnvironmentalVariableType.User"/> nor
    /// <see cref="EnvironmentalVariableType.Machine"/>.
    /// </exception>
    public static EnvironmentVariableTarget ToTarget(EnvironmentalVariableType type) =>
        type switch
        {
            EnvironmentalVariableType.User => EnvironmentVariableTarget.User,
            EnvironmentalVariableType.Machine => EnvironmentVariableTarget.Machine,
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown environmental variable type.")
        };

    /// <summary>
    /// The registry key path (regedit export notation) a scope's variables live under — the one
    /// mapping behind .reg exports and the regedit jump, so both render the same key.
    /// </summary>
    /// <param name="type">The environmental variable type to convert.</param>
    /// <returns>The full key path, e.g. <c>HKEY_CURRENT_USER\Environment</c> for User.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The type is neither <see cref="EnvironmentalVariableType.User"/> nor
    /// <see cref="EnvironmentalVariableType.Machine"/>.
    /// </exception>
    public static string ToRegistryKeyPath(EnvironmentalVariableType type) =>
        type switch
        {
            EnvironmentalVariableType.User => @"HKEY_CURRENT_USER\Environment",
            EnvironmentalVariableType.Machine => @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Environment",
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown environmental variable type.")
        };
}
