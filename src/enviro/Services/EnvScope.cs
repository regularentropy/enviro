using enviro.Models;
using enviro.Static;
using System.ComponentModel;

namespace enviro.Services;

internal enum UpsertOutcome
{
    Added,

    Overridden,

    Refused,
}

internal sealed record ImportOutcome(int Added, int Overwritten, int Unchanged, int Skipped);

internal interface IEnvScope
{
    EnvironmentalVariableType Type { get; }

    IBindingList Rows { get; }

    void Add(EnvModel pm);

    void AddExternal(IReadOnlyList<EnvModel> rows);

    void RemoveExternal(IReadOnlyList<EnvModel> rows);

    void BatchOverlayWrites(Func<bool> writes);

    void BatchWrites(Action writes);

    void Update(EnvModel model, string newValue);

    UpsertOutcome Upsert(string name, string value, bool overwrite);

    ImportOutcome Import(IReadOnlyList<KeyValuePair<string, string>> entries);

    (EnvModel? Model, string? Rejection) ApplyEdit(EnvModel model, string newName, string newValue);

    void Delete(EnvModel pm);

    bool Contains(string name);

    EnvModel? GetByName(string name);

    EnvModel? GetByNameOrBaseline(string name);

    void Reset(EnvModel pm);

    void Restore(EnvModel pm);

    void MarkApplied(EnvModel model, EnvironmentalVariableState appliedState);

    void AcceptDrift(EnvModel pm);

    void Sort(string propertyName, ListSortDirection direction);
}

internal sealed class EnvScope(EnvironmentalVariableType type, IUndoHistory history) : IEnvScope
{
    private readonly BindingList<EnvModel> rows = [];

    // While a mutation runs inside another one (an upsert that restores and then updates a row),
    // both append to this one list: only the outermost level pushes, so nested calls stay one step.
    private List<RowDelta>? _currentDeltas;

    // Tracks rows deleted from the live registry so undoing past an apply won't treat them as Unchanged.
    // Only MarkApplied and Replace may mutate this set.
    private readonly HashSet<EnvModel> _appliedDeleted = [];

    public EnvironmentalVariableType Type => type;

    public IBindingList Rows => rows;

    public bool HasChanges() => rows.Any(v => v.State != EnvironmentalVariableState.Unchanged);

    public void Replace(List<EnvModel> newRows)
    {
        // Fresh rows came from the system, so no old applied deletion still applies to them.
        _appliedDeleted.Clear();
        Refill(newRows);
    }

    private void Refill(IReadOnlyList<EnvModel> newRows, Action? beforeRefill = null) =>
        // Listeners do their O(n) work once (filter, action state, status strip) instead of per row.
        BatchWrites(() =>
        {
            beforeRefill?.Invoke();

            rows.Clear();

            foreach (var row in newRows)
            {
                rows.Add(row);
            }
        });

    public void BatchWrites(Action writes) => BatchOverlayWrites(() =>
    {
        writes();
        return true;
    });

    public void BatchOverlayWrites(Func<bool> writes)
    {
        rows.RaiseListChangedEvents = false;

        bool changed;

        try
        {
            changed = writes();
        }
        finally
        {
            rows.RaiseListChangedEvents = true;
        }

        // One notification for the whole batch, and only when something actually changed.
        if (changed)
            rows.ResetBindings();
    }

    private void Record(List<RowDelta> deltas, EnvModel model, RowFields before)
    {
        var after = RowFields.Of(model);

        if (before != after)
            // Index is only read by ApplyDelta's reinsertion fallback (After is null); Record
            // always emits in-place deltas (After non-null), so the O(N) lookup buys nothing.
            deltas.Add(new(model, -1, null, before, after));
    }

    private void Mutate(Action<List<RowDelta>> mutation) => Mutate<object?>(deltas =>
    {
        mutation(deltas);
        return null;
    });

    private T Mutate<T>(Func<List<RowDelta>, T> mutation)
    {
        if (_currentDeltas is { } outer)
            return mutation(outer);

        var deltas = new List<RowDelta>();
        _currentDeltas = deltas;

        try
        {
            return mutation(deltas);
        }
        finally
        {
            _currentDeltas = null;

            if (deltas.Count > 0)
            {
                // Resolve each removal's anchor to the nearest preceding row that survives this
                // same entry, so reinsertion never lands inside a removed run.
                var removed = deltas
                    .Where(d => d.After is null)
                    .ToDictionary(d => d.Model, d => d.Anchor);

                var resolved = new List<RowDelta>(deltas.Count);

                foreach (var delta in deltas)
                {
                    if (delta.After is not null)
                    {
                        resolved.Add(delta);
                        continue;
                    }

                    var anchor = delta.Anchor;

                    while (anchor is not null && removed.TryGetValue(anchor, out var next))
                        anchor = next;

                    resolved.Add(delta with { Anchor = anchor });
                }

                history.Push(new UndoEntry([new ScopeDelta(type, resolved)]));
            }
        }
    }

    public void ApplyDelta(ScopeDelta delta, bool forward) => BatchWrites(() =>
    {
        var count = delta.Rows.Count;

        for (var n = 0; n < count; n++)
        {
            var row = delta.Rows[forward ? n : count - 1 - n];

            if (row.Before is null)
            {
                rows.Remove(row.Model);
                continue;
            }

            if (row.After is null)
            {
                // Reinsert after the anchor's current position; the recorded Index is only a
                // fallback, because an unrecorded Sort may have moved the list since.
                var at = row.Anchor is { } anchor && rows.Contains(anchor)
                    ? rows.IndexOf(anchor) + 1
                    : Math.Clamp(row.Index, 0, rows.Count);

                rows.Insert(at, row.Model);
            }

            WriteFields(row.Model, row.Before);
        }
    });

    private void WriteFields(EnvModel model, RowFields fields)
    {
        var current = RowFields.Of(model);

        // What the system holds for this row right now: an Unchanged row matches it through its
        // live values, any other applied state through its originals; an Added row — or a row
        // whose applied deletion was undone — is not in the system at all.
        var absent = current.State == EnvironmentalVariableState.Added
            || (current.State == EnvironmentalVariableState.Deleted && _appliedDeleted.Contains(model));
        var baseName = absent ? null
            : current.State == EnvironmentalVariableState.Unchanged ? current.Name : current.OriginalName;
        var basePath = absent ? null
            : current.State == EnvironmentalVariableState.Unchanged ? current.Path : current.OriginalPath;

        model.Name = fields.Name;
        model.Path = fields.Path;

        if (fields.State == EnvironmentalVariableState.Deleted)
        {
            model.OriginalName = fields.OriginalName;
            model.OriginalPath = fields.OriginalPath;
            model.State = fields.State;
            return;
        }

        model.OriginalName = baseName ?? fields.OriginalName;
        model.OriginalPath = basePath ?? fields.OriginalPath;
        model.State = baseName is null
            ? EnvironmentalVariableState.Added
            : fields.Name == baseName && fields.Path == basePath
                ? EnvironmentalVariableState.Unchanged
                : EnvironmentalVariableState.Modified;
    }

    public void Add(EnvModel pm) => Mutate(deltas =>
    {
        pm.State = EnvironmentalVariableState.Added;
        pm.OriginalName = pm.Name;
        pm.OriginalPath = pm.Path;

        rows.Add(pm);
        deltas.Add(new(pm, rows.Count - 1, null, null, RowFields.Of(pm)));
    });

    internal static HashSet<string> CollectKnownNames(IEnumerable<EnvModel> source)
    {
        var byName = new HashSet<string>(EnvModel.NameComparer);

        foreach (var row in source)
        {
            byName.Add(row.Name);
            if (row.State != EnvironmentalVariableState.Added)
                byName.Add(row.OriginalName);
        }

        return byName;
    }

    public void AddExternal(IReadOnlyList<EnvModel> newRows)
    {
        var byName = CollectKnownNames(rows);

        BatchOverlayWrites(() =>
        {
            var added = false;

            foreach (var row in newRows)
            {
                if (!byName.Add(row.Name))
                    continue;

                row.IsExternal = true;
                rows.Add(row);
                added = true;
            }

            return added;
        });
    }

    public void RemoveExternal(IReadOnlyList<EnvModel> vanishedRows)
    {
        if (vanishedRows.Count == 0)
            return;

        BatchOverlayWrites(() =>
        {
            var removed = false;

            foreach (var row in vanishedRows)
                removed |= rows.Remove(row);

            return removed;
        });
    }

    public void Update(EnvModel model, string newValue) => Mutate(deltas =>
    {
        if (model.State == EnvironmentalVariableState.Deleted)
            return;

        var before = RowFields.Of(model);

        model.Path = newValue;

        if (model.State != EnvironmentalVariableState.Added)
            model.State = EnvironmentalVariableState.Modified;

        Record(deltas, model, before);
    });

    public UpsertOutcome Upsert(string name, string value, bool overwrite) =>
        Mutate(deltas => ResolveUpsert(GetByName(name), name, value, overwrite, out _));

    private UpsertOutcome ResolveUpsert(
        EnvModel? existing, string name, string value, bool overwrite, out EnvModel row)
    {
        if (existing is null)
        {
            row = new EnvModel { Name = name, Path = value };
            Add(row);
            return UpsertOutcome.Added;
        }

        row = existing;

        if (existing.State == EnvironmentalVariableState.Deleted)
        {
            // Restore first: Update is a no-op on a deleted row, so the order carries the value.
            // If the caller asked for a different name than OriginalName (e.g. a renamed-then-deleted
            // row), keep or rename to the requested name without colliding on OriginalName.
            if (EnvModel.SameName(existing.OriginalName, name))
            {
                Restore(existing);
            }
            else
            {
                Mutate(deltas =>
                {
                    var before = RowFields.Of(existing);
                    existing.Name = name;
                    existing.State = _appliedDeleted.Contains(existing)
                        ? EnvironmentalVariableState.Added
                        : EnvironmentalVariableState.Modified;
                    Record(deltas, existing, before);
                });
            }

            Update(existing, value);
            return UpsertOutcome.Overridden;
        }

        if (!overwrite)
            return UpsertOutcome.Refused;

        if (!EnvModel.SameName(existing.Name, name))
            Rename(existing.Name, name);

        Update(existing, value);
        return UpsertOutcome.Overridden;
    }

    public ImportOutcome Import(IReadOnlyList<KeyValuePair<string, string>> entries) =>
        Mutate(_ => ImportCore(entries));

    private ImportOutcome ImportCore(IReadOnlyList<KeyValuePair<string, string>> entries)
    {
        var added = 0;
        var overwritten = 0;
        var unchanged = 0;
        var skipped = 0;

        // One refresh for the whole file, like Replace/Sort's refill: a 500-row file is one
        // notification instead of 500.
        BatchWrites(() =>
        {
            // One name index for the batch: GetByName is a linear scan, so resolving every entry through
            // it makes a large file quadratic (a 100k-entry import took 85 s on the UI thread). Rows
            // added below are put into the index too, so a name repeated later in the same file still
            // resolves to the row this batch created.
            var byName = new Dictionary<string, EnvModel>(EnvModel.NameComparer);

            // Each row is indexed under its baseline first and its current name second so a row
            // currently holding a name always wins over another row's freed OriginalName.
            foreach (var row in rows)
                byName[row.OriginalName] = row;
            foreach (var row in rows)
                byName[row.Name] = row;

            foreach (var (name, value) in entries)
            {
                if (!ValidationHelper.IsValidEnvironmentVariableInput(name, value))
                {
                    skipped++;
                    continue;
                }

                byName.TryGetValue(name, out var existing);

                if (existing is not null)
                {
                    // The entry carries the row's baseline — the name and value the registry holds.
                    // Importing it cancels a pending edit or deletion, so the row returns to
                    // Unchanged instead of staying dirty with a value that would change nothing.
                    if (existing.State != EnvironmentalVariableState.Added
                        && EnvModel.SameName(existing.OriginalName, name)
                        && string.Equals(existing.OriginalPath, value, StringComparison.Ordinal))
                    {
                        if (existing.State != EnvironmentalVariableState.Unchanged)
                        {
                            // Reset restores the baseline name; drop the current-name key it frees so a later
                            // entry under that name resolves fresh instead of hitting this row.
                            var freedName = existing.Name;
                            Reset(existing);
                            if (!EnvModel.SameName(freedName, existing.Name)
                                && byName.TryGetValue(freedName, out var holder)
                                && ReferenceEquals(holder, existing))
                                byName.Remove(freedName);
                            byName[existing.Name] = existing;
                            byName[existing.OriginalName] = existing;
                        }

                        unchanged++;
                        continue;
                    }

                    // The file already says what the row says: leave the row (and its state) alone,
                    // unless the row was pending-renamed away from the incoming name.
                    if (existing.State != EnvironmentalVariableState.Deleted
                        && EnvModel.SameName(existing.Name, name)
                        && string.Equals(existing.Path, value, StringComparison.Ordinal))
                    {
                        unchanged++;
                        continue;
                    }
                }

                // Import merges and overwrites; it never deletes, so an upsert cannot refuse.
                var priorName = existing?.Name;
                var outcome = ResolveUpsert(existing, name, value, overwrite: true, out var resolved);

                // That call can restore a deleted row under its baseline name or cancel a pending
                // rename, so drop any freed current-name key and re-index under the name the row
                // holds now plus its baseline.
                if (priorName is not null
                    && !EnvModel.SameName(priorName, resolved.Name)
                    && byName.TryGetValue(priorName, out var priorHolder)
                    && ReferenceEquals(priorHolder, resolved))
                    byName.Remove(priorName);

                byName.Remove(name);
                byName.Remove(resolved.OriginalName);
                byName[resolved.Name] = resolved;
                byName[resolved.OriginalName] = resolved;

                if (outcome == UpsertOutcome.Added)
                    added++;
                else
                    overwritten++;
            }
        });

        return new ImportOutcome(added, overwritten, unchanged, skipped);
    }

    public (EnvModel? Model, string? Rejection) ApplyEdit(EnvModel model, string newName, string newValue) =>
        Mutate(deltas => ApplyEditCore(deltas, model, newName, newValue));

    private (EnvModel? Model, string? Rejection) ApplyEditCore(List<RowDelta> deltas, EnvModel model, string newName, string newValue)
    {
        // Reference check: a model another scope (or a stale snapshot) holds is not editable here.
        if (!rows.Contains(model))
            return (null, "The variable is no longer in this list.");

        if (model.State == EnvironmentalVariableState.Deleted)
            return (null, "Restore the variable before editing it.");

        // A blank name has its own reason, so a caller can tell it apart from a collision.
        if (string.IsNullOrWhiteSpace(newName))
            return (null, "The name cannot be empty.");

        // Rename rejects an unknown row and a collision with another variable.
        var beforeRename = RowFields.Of(model);
        var target = Rename(model.Name, newName);

        if (target is null)
            return (null, $"Cannot rename to '{newName}': the name is already in use.");

        Record(deltas, model, beforeRename);

        Update(target, newValue);

        return (target, null);
    }

    private EnvModel? Rename(string oldName, string newName)
    {
        if (string.IsNullOrWhiteSpace(newName))
            return null;

        var foundModel = GetByName(oldName);

        if (foundModel == null)
            return null;

        var target = GetByName(newName);

        if (target != null && target != foundModel)
            return null;

        foundModel.Name = newName;

        // A persisted row has to reach the registry, so the rename makes it Modified; an addition
        // that has not been written yet stays Added.
        if (foundModel.State != EnvironmentalVariableState.Added)
            foundModel.State = EnvironmentalVariableState.Modified;

        return foundModel;
    }

    public void Delete(EnvModel pm) => Mutate(deltas =>
    {
        if (pm.State == EnvironmentalVariableState.Added)
        {
            RemoveWithDelta(deltas, pm);
            return;
        }

        var before = RowFields.Of(pm);
        pm.State = EnvironmentalVariableState.Deleted;
        Record(deltas, pm, before);
    });

    private void RemoveWithDelta(List<RowDelta> deltas, EnvModel model)
    {
        var index = rows.IndexOf(model);
        var anchor = index > 0 ? rows[index - 1] : null;
        rows.Remove(model);
        deltas.Add(new(model, index, anchor, RowFields.Of(model), null));
    }

    public bool Contains(string name) =>
        rows.Any(c => EnvModel.SameName(c.Name, name));

    public EnvModel? GetByName(string name) =>
        rows.FirstOrDefault(s => EnvModel.SameName(s.Name, name));

    public EnvModel? GetByNameOrBaseline(string name) =>
        rows.LastOrDefault(r => EnvModel.SameName(r.Name, name) || EnvModel.SameName(r.OriginalName, name));

    private bool HasOtherWithName(EnvModel pm, string name) =>
        rows.Any(r => !ReferenceEquals(r, pm) && EnvModel.SameName(r.Name, name));

    public void Reset(EnvModel pm) => Mutate(deltas =>
    {
        if (!EnvModel.SameName(pm.Name, pm.OriginalName) && HasOtherWithName(pm, pm.OriginalName))
            return;

        var before = RowFields.Of(pm);
        pm.Name = pm.OriginalName;
        pm.Path = pm.OriginalPath;
        // Read-only against the applied-deleted set: the membership is a fact about the live
        // system, and undo/redo never replay registry writes, so consuming it here would lose
        // it for every later undo past this step.
        pm.State = _appliedDeleted.Contains(pm)
            ? EnvironmentalVariableState.Added
            : EnvironmentalVariableState.Unchanged;
        Record(deltas, pm, before);
    });

    public void Restore(EnvModel pm) => Reset(pm);

    public void MarkApplied(EnvModel model, EnvironmentalVariableState appliedState) => Mutate(deltas =>
    {
        if (appliedState == EnvironmentalVariableState.Deleted)
        {
            RemoveWithDelta(deltas, model);
            _appliedDeleted.Add(model);
            return;
        }

        var before = RowFields.Of(model);
        model.State = EnvironmentalVariableState.Unchanged;
        model.OriginalName = model.Name;
        model.OriginalPath = model.Path;
        // The row now matches the system again, so any drift flag from before the write is stale.
        model.ClearDrift(clearExternal: true);
        _appliedDeleted.Remove(model);
        Record(deltas, model, before);
    });

    public void AcceptDrift(EnvModel pm) => Mutate(deltas =>
    {
        if (!pm.IsDrifted)
            return;

        if (!EnvModel.SameName(pm.Name, pm.OriginalName) && HasOtherWithName(pm, pm.OriginalName))
            return;

        var before = RowFields.Of(pm);

        // A pending rename is dropped with the rest of the pending edit: an Unchanged or Deleted
        // row always carries its baseline name (Reset/Restore/WriteFields all enforce that).
        pm.Name = pm.OriginalName;

        if (pm.LiveValue is { } live)
        {
            pm.Path = live;
            pm.OriginalPath = live;
            pm.State = EnvironmentalVariableState.Unchanged;
            // The variable provably exists live again, so the applied-deletion fact is stale.
            _appliedDeleted.Remove(pm);
        }
        else
        {
            pm.State = EnvironmentalVariableState.Deleted;
        }

        // The workspace now agrees with the registry again, so the overlay is stale.
        pm.ClearDrift(clearExternal: true);

        Record(deltas, pm, before);
    });

    public void Sort(string propertyName, ListSortDirection direction)
    {
        var sortedRows = (propertyName, direction) switch
        {
            (nameof(EnvModel.Name), ListSortDirection.Ascending) => rows.OrderBy(m => m.Name).ToList(),
            (nameof(EnvModel.Name), ListSortDirection.Descending) => rows.OrderByDescending(m => m.Name).ToList(),
            (nameof(EnvModel.Path), ListSortDirection.Ascending) => rows.OrderBy(m => m.Path).ToList(),
            (nameof(EnvModel.Path), ListSortDirection.Descending) => rows.OrderByDescending(m => m.Path).ToList(),
            _ => SortByReflection(propertyName, direction)
        };

        Refill(sortedRows);
    }

    private List<EnvModel> SortByReflection(string propertyName, ListSortDirection direction)
    {
        if (propertyName is null)
            return rows.ToList();

        var property = typeof(EnvModel).GetProperty(propertyName);

        return direction == ListSortDirection.Ascending
            ? rows.OrderBy(m => property?.GetValue(m)).ToList()
            : rows.OrderByDescending(m => property?.GetValue(m)).ToList();
    }
}
