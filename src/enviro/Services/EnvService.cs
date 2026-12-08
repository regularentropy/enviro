using enviro.Models;

namespace enviro.Services;

/// <summary>
/// Service interface for the in-memory variable store: the two scopes plus the operations that
/// span both of them.
/// </summary>
internal interface IEnvService
{
    /// <summary>
    /// Gets the user-level scope.
    /// </summary>
    IEnvScope User { get; }

    /// <summary>
    /// Gets the machine-level scope.
    /// </summary>
    IEnvScope Machine { get; }

    /// <summary>
    /// Gets the scope that owns the rows of the given variable type.
    /// </summary>
    /// <param name="type">The type of environmental variable (User or Machine).</param>
    /// <returns>The matching scope.</returns>
    IEnvScope GetScope(EnvironmentalVariableType type);

    /// <summary>
    /// Both scopes in fixed order — <see cref="User"/>, then <see cref="Machine"/> — for the
    /// loops that span the whole workspace (scan-all, overlay clear, bulk drift actions).
    /// </summary>
    IReadOnlyList<IEnvScope> Scopes { get; }

    /// <summary>
    /// Determines whether any environmental variables have been modified.
    /// </summary>
    /// <returns>True if there are changes, false otherwise.</returns>
    bool HasChanges();

    /// <summary>
    /// Whether the workspace has a recorded change that <see cref="Undo"/> can restore.
    /// </summary>
    bool CanUndo { get; }

    /// <summary>
    /// Whether an undone change is waiting for <see cref="Redo"/>.
    /// </summary>
    bool CanRedo { get; }

    /// <summary>
    /// Restores the workspace to the state before the most recent recorded change. Only the
    /// in-memory rows are touched; the registry is never written.
    /// </summary>
    void Undo();

    /// <summary>
    /// Re-applies the most recently undone change to the in-memory rows.
    /// </summary>
    void Redo();

    /// <summary>
    /// Re-reads both scopes from the system, discarding every in-memory edit. The refreshed
    /// lists are in name order and every model starts as <c>Unchanged</c> with no corrupted overlay.
    /// A read that throws leaves the previous rows in place. The undo history is cleared, because
    /// no snapshot of the discarded rows is meaningful anymore.
    /// </summary>
    void Reload();
}

/// <summary>
/// Service for managing environmental variables, including adding, removing, updating, and tracking changes.
/// </summary>
internal sealed class EnvService : IEnvService
{
    private readonly Func<EnvironmentVariableTarget, System.Collections.IDictionary> readVariables;
    private readonly IUndoHistory _undoHistory;
    private readonly EnvScope user;
    private readonly EnvScope machine;

    /// <summary>
    /// Initializes a new instance of the <see cref="EnvService"/> class.
    /// Loads all environmental variables from the system.
    /// </summary>
    /// <param name="undoHistory">The history every workspace mutation is recorded on.</param>
    public EnvService(IUndoHistory undoHistory, Func<EnvironmentVariableTarget, System.Collections.IDictionary>? readVariables = null)
    {
        this.readVariables = readVariables ?? Environment.GetEnvironmentVariables;
        _undoHistory = undoHistory;
        user = new EnvScope(EnvironmentalVariableType.User, undoHistory);
        machine = new EnvScope(EnvironmentalVariableType.Machine, undoHistory);

        Reload();
    }

    /// <summary>
    /// Gets the user-level scope.
    /// </summary>
    public IEnvScope User => user;

    /// <summary>
    /// Gets the machine-level scope.
    /// </summary>
    public IEnvScope Machine => machine;

    /// <summary>
    /// Both scopes in fixed order (User, then Machine).
    /// </summary>
    public IReadOnlyList<IEnvScope> Scopes => [user, machine];

    /// <summary>
    /// Gets the scope that owns the rows of the given variable type.
    /// </summary>
    /// <param name="type">The type of environmental variable (User or Machine).</param>
    /// <returns>The matching scope.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The type is neither <see cref="EnvironmentalVariableType.User"/> nor
    /// <see cref="EnvironmentalVariableType.Machine"/>.
    /// </exception>
    public IEnvScope GetScope(EnvironmentalVariableType type) => ScopeOf(type);

    /// <summary>
    /// The concrete scope behind a variable type, for callers that need the scope's own members
    /// (like the snapshot restore). Exhaustive over <c>User</c>/<c>Machine</c> and fail-closed for
    /// anything else, exactly like <see cref="GetScope"/>.
    /// </summary>
    /// <param name="type">The type of environmental variable (User or Machine).</param>
    /// <returns>The matching scope.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The type is neither <see cref="EnvironmentalVariableType.User"/> nor
    /// <see cref="EnvironmentalVariableType.Machine"/>.
    /// </exception>
    private EnvScope ScopeOf(EnvironmentalVariableType type) =>
        type switch
        {
            EnvironmentalVariableType.User => user,
            EnvironmentalVariableType.Machine => machine,
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown environmental variable type."),
        };

    /// <summary>
    /// Determines whether any environmental variables have been modified.
    /// </summary>
    /// <returns>True if any user or machine variables are not in unchanged state.</returns>
    public bool HasChanges() => user.HasChanges() || machine.HasChanges();

    /// <summary>
    /// Whether the workspace has a recorded change that <see cref="Undo"/> can restore.
    /// </summary>
    public bool CanUndo => _undoHistory.CanUndo;

    /// <summary>
    /// Whether an undone change is waiting for <see cref="Redo"/>.
    /// </summary>
    public bool CanRedo => _undoHistory.CanRedo;

    /// <summary>
    /// Restores the workspace to the state before the most recent recorded change, through the
    /// scopes so the service-owned rows stay the only writers. Only in-memory rows are touched;
    /// the registry is never written.
    /// </summary>
    public void Undo()
    {
        if (_undoHistory.Undo() is { } entry)
            ApplyEntry(entry, forward: false);
    }

    /// <summary>
    /// Re-applies the most recently undone change to the in-memory rows.
    /// </summary>
    public void Redo()
    {
        if (_undoHistory.Redo() is { } entry)
            ApplyEntry(entry, forward: true);
    }

    /// <summary>
    /// Applies an entry's deltas to the scopes they were recorded on. Undo applies the popped
    /// entry's before-side in reverse; redo applies the swapped entry's before-side — the original
    /// post-change state — in mutation order.
    /// </summary>
    /// <param name="entry">The entry popped from the history.</param>
    /// <param name="forward">False for undo, true for redo.</param>
    private void ApplyEntry(UndoEntry entry, bool forward)
    {
        foreach (var delta in entry.Scopes)
            ScopeOf(delta.Type).ApplyDelta(delta, forward);
    }

    /// <summary>
    /// Re-reads both scopes from the system, discarding every in-memory edit; the undo history is
    /// cleared, because the discarded rows can no longer be restored.
    /// </summary>
    public void Reload()
    {
        // Read both scopes before touching the lists: a throw while reading must leave the
        // rows the user is looking at untouched.
        var userRows = LoadVariables(EnvironmentVariableTarget.User);
        var machineRows = LoadVariables(EnvironmentVariableTarget.Machine);

        user.Replace(userRows);
        machine.Replace(machineRows);

        // The old rows are gone, so no recorded snapshot of them is meaningful anymore.
        _undoHistory.Clear();
    }

    /// <summary>
    /// Reads environmental variables from the specified target into a fresh, name-ordered list.
    /// </summary>
    /// <param name="target">The environment variable target (User or Machine).</param>
    private List<EnvModel> LoadVariables(EnvironmentVariableTarget target)
    {
        var variables = new List<EnvModel>();

        foreach (System.Collections.DictionaryEntry de in readVariables(target))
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
