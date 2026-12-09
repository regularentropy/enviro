using System.Collections;
using enviro.Models;
using enviro.Services;

namespace enviro.Tests;

internal sealed class FakeEnvironmentStore : IEnvironmentStore
{
    private readonly Dictionary<EnvironmentalVariableType, IDictionary> live = new()
    {
        [EnvironmentalVariableType.User] = Empty(),
        [EnvironmentalVariableType.Machine] = Empty(),
    };

    public List<(string Name, string? Value, EnvironmentalVariableType Type)> Writes { get; } = [];

    public int BroadcastCount { get; private set; }

    public Exception? WriteError { get; set; }

    public IDictionary this[EnvironmentalVariableType type]
    {
        get => live[type];
        set => live[type] = value;
    }

    public IDictionary Read(EnvironmentalVariableType type) => live[type];

    public void Write(string name, string? value, EnvironmentalVariableType type, bool broadcast = true)
    {
        if (WriteError is not null)
            throw WriteError;

        Writes.Add((name, value, type));

        if (broadcast)
            BroadcastCount++;
    }

    public void BroadcastChange() => BroadcastCount++;

    public string? ValueOf(string name) =>
        Writes.LastOrDefault(w => string.Equals(w.Name, name, StringComparison.OrdinalIgnoreCase)).Value;

    public bool WasRemoved(string name) =>
        Writes.Any(w => w.Value is null && string.Equals(w.Name, name, StringComparison.OrdinalIgnoreCase));

    private static IDictionary Empty() => new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
}

internal sealed class NullEnvironmentStore : IEnvironmentStore
{
    private static readonly IDictionary Empty = new Dictionary<string, string?>();

    public IDictionary Read(EnvironmentalVariableType type) => Empty;

    public void Write(string name, string? value, EnvironmentalVariableType type, bool broadcast = true) { }

    public void BroadcastChange() { }
}
