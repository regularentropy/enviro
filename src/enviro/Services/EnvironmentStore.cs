using System.Collections;
using enviro.Models;
using enviro.Static;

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
    void Write(string name, string? value, EnvironmentalVariableType type);
}

/// <summary>
/// The production <see cref="IEnvironmentStore"/>: the Windows registry, reached through the
/// BCL environment API. The only place that maps a domain scope onto a registry target.
/// </summary>
internal sealed class WindowsEnvironmentStore : IEnvironmentStore
{
    /// <inheritdoc />
    public IDictionary Read(EnvironmentalVariableType type) =>
        Environment.GetEnvironmentVariables(EnvTypeConverter.ToTarget(type));

    /// <inheritdoc />
    public void Write(string name, string? value, EnvironmentalVariableType type) =>
        Environment.SetEnvironmentVariable(name, value, EnvTypeConverter.ToTarget(type));
}
