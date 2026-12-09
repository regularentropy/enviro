using enviro.Models;
using System.Security.Principal;

namespace enviro.Static;

internal interface IAdminChecker
{
    bool IsAdmin { get; }
}

internal sealed class ProcessAdminChecker : IAdminChecker
{
    public bool IsAdmin => AdminChecker.IsAdmin();
}

internal static class AdminChecker
{
    // Elevation cannot change while the process runs, so the check is evaluated once.
    private static readonly Lazy<bool> IsElevated = new(() =>
        new WindowsPrincipal(WindowsIdentity.GetCurrent())
        .IsInRole(WindowsBuiltInRole.Administrator));

    public static bool IsAdmin() => IsElevated.Value;

    public static bool CanMutate(EnvironmentalVariableType scope) =>
        scope != EnvironmentalVariableType.Machine || IsAdmin();

    public static bool CanMutate(Control c) =>
        ControlHelper.GetTabType(c) is { } scope && CanMutate(scope);

    public static bool ValidateTab(Control c)
    {
        if (CanMutate(c))
            return true;

        DialogHelper.ShowError("Please run as administrator.", "Access Denied");
        return false;
    }
}
