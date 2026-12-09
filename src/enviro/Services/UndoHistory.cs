using enviro.Models;

namespace enviro.Services;

internal interface IUndoHistory
{
    bool CanUndo { get; }

    bool CanRedo { get; }

    event EventHandler? StackChanged;

    void Push(UndoEntry entry);

    UndoEntry? Undo();

    UndoEntry? Redo();

    void Clear();

    IDisposable BeginBatch();
}

internal sealed record UndoEntry(IReadOnlyList<ScopeDelta> Scopes)
{
    public UndoEntry Swapped() =>
        new([.. Scopes.Select(scope => scope with
        {
            Rows = [.. scope.Rows.Select(row => row with { Before = row.After, After = row.Before })]
        })]);
}

internal sealed record ScopeDelta(EnvironmentalVariableType Type, IReadOnlyList<RowDelta> Rows);

// Before == null -> added; After == null -> removed; Anchor keeps insert position across grid sorts.
internal sealed record RowDelta(EnvModel Model, int Index, EnvModel? Anchor, RowFields? Before, RowFields? After);

internal sealed record RowFields(
    string Name,
    string OriginalName,
    string Path,
    string OriginalPath,
    EnvironmentalVariableState State)
{
    public static RowFields Of(EnvModel model) =>
        new(model.Name, model.OriginalName, model.Path, model.OriginalPath, model.State);
}

internal sealed class UndoHistory : IUndoHistory
{
    private readonly BoundedStack<UndoEntry> _undo = new();
    private readonly BoundedStack<UndoEntry> _redo = new();

    // While a batch is open, the per-scope delta lists merge into the batch's single entry.
    // Clear() nulls _batch but leaves the depth counting, which marks the open batch as
    // disarmed: Push drops whatever is recorded inside it and EndBatch commits nothing.
    private Dictionary<EnvironmentalVariableType, List<RowDelta>>? _batch;
    private int _batchDepth;

    public bool CanUndo => _undo.Count > 0;

    public bool CanRedo => _redo.Count > 0;

    public event EventHandler? StackChanged;

    public void Push(UndoEntry entry)
    {
        if (_batchDepth > 0)
        {
            // A batch disarmed by Clear() has _batch null: its deltas reference rows the
            // reload discarded, so pushes inside the still-open batch are dropped instead of
            // merged — EndBatch then commits nothing.
            if (_batch is { } batch)
            {
                // Every push appends its deltas, so the merged entry spans the whole batch.
                foreach (var delta in entry.Scopes)
                {
                    if (!batch.TryGetValue(delta.Type, out var rows))
                        batch[delta.Type] = rows = [];
                    rows.AddRange(delta.Rows);
                }
            }

            return;
        }

        _undo.Push(entry);
        _redo.Clear();
        StackChanged?.Invoke(this, EventArgs.Empty);
    }

    public UndoEntry? Undo()
    {
        if (!_undo.TryPop(out var entry))
            return null;

        _redo.Push(entry.Swapped());
        StackChanged?.Invoke(this, EventArgs.Empty);

        return entry;
    }

    public UndoEntry? Redo()
    {
        if (!_redo.TryPop(out var entry))
            return null;

        _undo.Push(entry.Swapped());
        StackChanged?.Invoke(this, EventArgs.Empty);

        return entry;
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
        _batch = null;
        StackChanged?.Invoke(this, EventArgs.Empty);
    }

    public IDisposable BeginBatch()
    {
        _batchDepth++;

        // Only the outermost batch owns the dictionary: a batch disarmed by Clear() has _batch
        // null while the depth still counts, and a nested BeginBatch must not re-arm it.
        if (_batchDepth == 1)
            _batch ??= [];

        return new Batch(this);
    }

    private void EndBatch()
    {
        if (--_batchDepth > 0)
            return;

        var merged = _batch is { Count: > 0 } batch
            ? new UndoEntry([.. batch.Select(kv => new ScopeDelta(kv.Key, [.. kv.Value]))])
            : null;

        _batch = null;

        if (merged is not null)
            Push(merged);
    }

    private sealed class Batch(UndoHistory owner) : IDisposable
    {
        public void Dispose() => owner.EndBatch();
    }
}
