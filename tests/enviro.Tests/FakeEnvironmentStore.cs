using System.Collections;
using enviro.Models;
using enviro.Services;

namespace enviro.Tests;

/// <summary>
/// An <see cref="IEnvironmentStore"/> backed by dictionaries: reads come from what a test seeds,
/// writes are recorded instead of reaching the registry. Tests must never use the real store —
/// every real write also broadcasts <c>WM_SETTINGCHANGE</c> to all top-level windows of the
/// session and waits for them, so a suite that performs thousands of writes stalls for minutes on
/// a busy desktop and never finishes on a CI runner.
/// </summary>
internal sealed class FakeEnvironmentStore : IEnvironmentStore
{
    private readonly Dictionary<EnvironmentalVariableType, IDictionary> live = new()
    {
        [EnvironmentalVariableType.User] = Empty(),
        [EnvironmentalVariableType.Machine] = Empty(),
    };

    /// <summary>
    /// Every write in order, so a test can assert on the sequence (removals carry a null value).
    /// A recorded write does not change what <see cref="Read"/> returns: a test that wants a later
    /// read to see it seeds the dictionary itself.
    /// </summary>
    public List<(string Name, string? Value, EnvironmentalVariableType Type)> Writes { get; } = [];

    /// <summary>How many times <see cref="BroadcastChange"/> (or a broadcasting <see cref="Write"/>) ran.</summary>
    public int BroadcastCount { get; private set; }

    /// <summary>When set, every write throws it — the failed-write paths.</summary>
    public Exception? WriteError { get; set; }

    /// <summary>The live variables of one scope, seedable per test.</summary>
    /// <param name="type">The scope whose variables to read or replace.</param>
    public IDictionary this[EnvironmentalVariableType type]
    {
        get => live[type];
        set => live[type] = value;
    }

    /// <inheritdoc />
    public IDictionary Read(EnvironmentalVariableType type) => live[type];

    /// <inheritdoc />
    public void Write(string name, string? value, EnvironmentalVariableType type, bool broadcast = true)
    {
        if (WriteError is not null)
            throw WriteError;

        Writes.Add((name, value, type));

        if (broadcast)
            BroadcastCount++;
    }

    /// <inheritdoc />
    public void BroadcastChange() => BroadcastCount++;

    /// <summary>
    /// The value a name ended up with after the last write, or null when it was never written or
    /// its last write removed it. Windows names are case-insensitive.
    /// </summary>
    /// <param name="name">The variable name to look up.</param>
    public string? ValueOf(string name) =>
        Writes.LastOrDefault(w => string.Equals(w.Name, name, StringComparison.OrdinalIgnoreCase)).Value;

    /// <summary>Whether any write removed <paramref name="name"/>.</summary>
    /// <param name="name">The variable name to look up.</param>
    public bool WasRemoved(string name) =>
        Writes.Any(w => w.Value is null && string.Equals(w.Name, name, StringComparison.OrdinalIgnoreCase));

    private static IDictionary Empty() => new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// An <see cref="IEnvironmentStore"/> that holds nothing and drops every write. For the perf
/// guards, which measure the code under test: recording thousands of writes would add its own
/// allocations and GCs to the measured run.
/// </summary>
internal sealed class NullEnvironmentStore : IEnvironmentStore
{
    private static readonly IDictionary Empty = new Dictionary<string, string?>();

    /// <inheritdoc />
    public IDictionary Read(EnvironmentalVariableType type) => Empty;

    /// <inheritdoc />
    public void Write(string name, string? value, EnvironmentalVariableType type, bool broadcast = true) { }

    /// <inheritdoc />
    public void BroadcastChange() { }
}
