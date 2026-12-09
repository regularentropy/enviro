using enviro.Models;

namespace enviro.Services;

internal interface IEnvService
{
    IEnvScope User { get; }

    IEnvScope Machine { get; }

    IEnvScope GetScope(EnvironmentalVariableType type);

    IReadOnlyList<IEnvScope> Scopes { get; }

    bool HasChanges();

    bool CanUndo { get; }

    bool CanRedo { get; }

    void Undo();

    void Redo();

    void Reload();
}

internal sealed class EnvService : IEnvService
{
    private readonly IEnvironmentStore store;
    private readonly IUndoHistory _undoHistory;
    private readonly EnvScope user;
    private readonly EnvScope machine;

    public EnvService(IUndoHistory undoHistory, IEnvironmentStore? store = null)
    {
        this.store = store ?? new WindowsEnvironmentStore();
        _undoHistory = undoHistory;
        user = new EnvScope(EnvironmentalVariableType.User, undoHistory);
        machine = new EnvScope(EnvironmentalVariableType.Machine, undoHistory);

        Reload();
    }

    public IEnvScope User => user;

    public IEnvScope Machine => machine;

    public IReadOnlyList<IEnvScope> Scopes => [user, machine];

    public IEnvScope GetScope(EnvironmentalVariableType type) => ScopeOf(type);

    private EnvScope ScopeOf(EnvironmentalVariableType type) =>
        type switch
        {
            EnvironmentalVariableType.User => user,
            EnvironmentalVariableType.Machine => machine,
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown environmental variable type."),
        };

    public bool HasChanges() => user.HasChanges() || machine.HasChanges();

    public bool CanUndo => _undoHistory.CanUndo;

    public bool CanRedo => _undoHistory.CanRedo;

    public void Undo()
    {
        if (_undoHistory.Undo() is { } entry)
            ApplyEntry(entry, forward: false);
    }

    public void Redo()
    {
        if (_undoHistory.Redo() is { } entry)
            ApplyEntry(entry, forward: true);
    }

    private void ApplyEntry(UndoEntry entry, bool forward)
    {
        foreach (var delta in entry.Scopes)
            ScopeOf(delta.Type).ApplyDelta(delta, forward);
    }

    public void Reload()
    {
        // Read both scopes before touching the lists: a throw while reading must leave the
        // rows the user is looking at untouched.
        var userRows = LoadVariables(EnvironmentalVariableType.User);
        var machineRows = LoadVariables(EnvironmentalVariableType.Machine);

        user.Replace(userRows);
        machine.Replace(machineRows);

        // The old rows are gone, so no recorded snapshot of them is meaningful anymore.
        _undoHistory.Clear();
    }

    private List<EnvModel> LoadVariables(EnvironmentalVariableType type)
    {
        var variables = new List<EnvModel>();

        foreach (System.Collections.DictionaryEntry de in store.Read(type))
        {
            var name = de.Key?.ToString() ?? string.Empty;
            var path = de.Value?.ToString() ?? string.Empty;
            variables.Add(new EnvModel
            {
                Name = name,
                OriginalName = name,
                Path = path,
                OriginalPath = path,
                State = EnvironmentalVariableState.Unchanged,
            });
        }

        return [.. variables.OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase)];
    }
}
