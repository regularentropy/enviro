using enviro.Models;

namespace enviro.Static;

internal static class EnvTypeConverter
{
    public static EnvironmentVariableTarget ToTarget(EnvironmentalVariableType type) =>
        type switch
        {
            EnvironmentalVariableType.User => EnvironmentVariableTarget.User,
            EnvironmentalVariableType.Machine => EnvironmentVariableTarget.Machine,
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown environmental variable type.")
        };

    public static string ToRegistryKeyPath(EnvironmentalVariableType type) =>
        type switch
        {
            EnvironmentalVariableType.User => @"HKEY_CURRENT_USER\Environment",
            EnvironmentalVariableType.Machine => @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Environment",
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown environmental variable type.")
        };
}
