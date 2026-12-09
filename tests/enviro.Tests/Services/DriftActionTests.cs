using enviro.Models;
using enviro.Services;
using enviro.Static;
using Xunit;

namespace enviro.Tests.Services;

public class DriftActionTests
{
    private static void FlagDrift(EnvModel row, string? liveValue = null)
    {
        row.IsDrifted = true;
        row.LiveValue = liveValue;
    }

    private static (DriftService Svc, List<(string Name, string? Value, EnvironmentalVariableType Type)> Writes) WriterService(IEnvService env)
    {
        var store = new FakeEnvironmentStore();
        var svc = new DriftService(env, store);
        return (svc, store.Writes);
    }

    // ---- EnvScope.AcceptDrift ----

    [Fact]
    public void AcceptDrift_takes_the_live_value_over_as_the_new_baseline()
    {
        var ws = new Workspace();
        var row = Workspace.Row("A", "v");
        ws.User.Replace([row]);
        FlagDrift(row, "setx wrote this");

        ws.User.AcceptDrift(row);

        Assert.Equal("setx wrote this", row.Path);
        Assert.Equal("setx wrote this", row.OriginalPath);
        Assert.Equal(EnvironmentalVariableState.Unchanged, row.State);
        Assert.False(row.IsDrifted);
        Assert.Null(row.LiveValue);
    }

    [Fact]
    public void AcceptDrift_is_one_undo_step()
    {
        var ws = new Workspace();
        var row = Workspace.Row("A", "v");
        ws.User.Replace([row]);
        FlagDrift(row, "setx wrote this");

        ws.User.AcceptDrift(row);

        ws.Undo();

        // The workspace value comes back; the accepted live value stays as the baseline the row
        // is now pending against (see EnvScope.WriteFields), like undoing past an apply.
        Assert.Equal("v", row.Path);
        Assert.Equal(EnvironmentalVariableState.Modified, row.State);

        ws.Redo();

        Assert.Equal("setx wrote this", row.Path);
        Assert.Equal("setx wrote this", row.OriginalPath);
        Assert.Equal(EnvironmentalVariableState.Unchanged, row.State);
    }

    [Fact]
    public void AcceptDrift_on_an_externally_deleted_row_marks_a_pending_deletion()
    {
        var ws = new Workspace();
        var row = Workspace.Row("A", "v");
        ws.User.Replace([row]);
        FlagDrift(row); // live value null: the registry no longer has the variable

        ws.User.AcceptDrift(row);

        Assert.Equal(EnvironmentalVariableState.Deleted, row.State);
        Assert.Equal("A", row.OriginalName);
        Assert.Equal("v", row.OriginalPath);
        Assert.False(row.IsDrifted);
        Assert.Null(row.LiveValue);
    }

    [Fact]
    public void AcceptDrift_drops_a_pending_edit_of_a_drifted_row()
    {
        var ws = new Workspace();
        var row = Workspace.Row("A", "baseline");
        ws.User.Replace([row]);
        ws.User.Update(row, "edited in enviro");
        FlagDrift(row, "setx wrote a third value");

        ws.User.AcceptDrift(row);

        Assert.Equal("setx wrote a third value", row.Path);
        Assert.Equal("setx wrote a third value", row.OriginalPath);
        Assert.Equal(EnvironmentalVariableState.Unchanged, row.State);
    }

    [Fact]
    public void AcceptDrift_on_a_non_drifted_row_is_a_no_op()
    {
        var ws = new Workspace();
        var row = Workspace.Row("A", "v");
        ws.User.Replace([row]);

        ws.User.AcceptDrift(row);

        Assert.Equal("v", row.Path);
        Assert.Equal(EnvironmentalVariableState.Unchanged, row.State);
        Assert.False(ws.History.CanUndo); // nothing was recorded, so no empty undo step
    }

    [Fact]
    public void AcceptDrift_drops_a_pending_rename_and_restores_the_original_name()
    {
        var ws = new Workspace();
        var row = Workspace.Row("A", "v");
        ws.User.Replace([row]);
        ws.User.ApplyEdit(row, "B", "v"); // pending rename A→B: Name=B, OriginalName=A
        FlagDrift(row, "setx wrote this");

        ws.User.AcceptDrift(row);

        Assert.Equal("A", row.Name);
        Assert.Equal(row.OriginalName, row.Name);
        Assert.Equal("setx wrote this", row.Path);
        Assert.Equal(EnvironmentalVariableState.Unchanged, row.State);
    }

    [Fact]
    public void AcceptDrift_of_a_live_deleted_row_drops_a_pending_rename()
    {
        var ws = new Workspace();
        var row = Workspace.Row("A", "v");
        ws.User.Replace([row]);
        ws.User.ApplyEdit(row, "B", "v"); // pending rename A→B
        FlagDrift(row); // live value null: the registry no longer has the variable

        ws.User.AcceptDrift(row);

        Assert.Equal("A", row.Name);
        Assert.Equal(EnvironmentalVariableState.Deleted, row.State);
    }

    // ---- DriftService.Revert ----

    [Fact]
    public void Revert_writes_the_baseline_back_under_the_original_name()
    {
        var env = new EnvService(new UndoHistory());
        var row = Workspace.Row("A", "baseline");
        ((EnvScope)env.User).Replace([row]);
        env.User.ApplyEdit(row, "RENAMED", "edited");
        Assert.Equal("RENAMED", row.Name);
        Assert.Equal("A", row.OriginalName);
        FlagDrift(row, "setx wrote this");
        var (svc, writes) = WriterService(env);

        var reverted = svc.Revert(row);

        Assert.True(reverted);
        var write = Assert.Single(writes);
        Assert.Equal("A", write.Name);
        Assert.Equal("baseline", write.Value);
        Assert.Equal(EnvironmentalVariableType.User, write.Type);
        Assert.False(row.IsDrifted);
        Assert.Null(row.LiveValue);
    }

    [Fact]
    public void Revert_of_an_external_creation_removes_the_row_so_apply_has_nothing_pending()
    {
        var env = new EnvService(new UndoHistory());
        ((EnvScope)env.User).Replace([]);
        // What the drift check produces for a variable created outside enviro: an Added+drifted row.
        var row = new EnvModel
        {
            Name = "NEW",
            OriginalName = "NEW",
            Path = "installer value",
            OriginalPath = "installer value",
            State = EnvironmentalVariableState.Added,
            IsDrifted = true,
            LiveValue = "installer value",
        };
        env.User.AddExternal([row]);
        var (svc, writes) = WriterService(env);

        var reverted = svc.Revert(row);

        Assert.True(reverted);
        var write = Assert.Single(writes);
        Assert.Equal("NEW", write.Name);
        Assert.Null(write.Value); // the external creation is deleted from the registry
        Assert.Equal(EnvironmentalVariableType.User, write.Type);
        Assert.Null(env.User.GetByName("NEW")); // and the row left: no pending Added to resurrect it
        Assert.False(env.HasChanges());
        Assert.False(row.IsDrifted);
        Assert.Null(row.LiveValue);

        Assert.True(env.CanUndo); // the removal went through the undo-recorded API
        env.Undo();
        Assert.Same(row, env.User.GetByName("NEW")); // undo brings the row back
        Assert.Equal(EnvironmentalVariableState.Added, row.State);
    }

    [Fact]
    public void Revert_of_a_drifted_live_row_keeps_the_row_and_only_clears_the_overlay()
    {
        var env = new EnvService(new UndoHistory());
        var row = Workspace.Row("A", "baseline");
        ((EnvScope)env.User).Replace([row]);
        FlagDrift(row, "setx wrote this");
        var (svc, writes) = WriterService(env);

        var reverted = svc.Revert(row);

        Assert.True(reverted);
        Assert.Single(writes);
        Assert.NotNull(env.User.GetByName("A")); // a persisted row stays in its scope
        Assert.Equal(EnvironmentalVariableState.Unchanged, row.State);
        Assert.False(env.HasChanges()); // the baseline was written back: nothing pending
        Assert.False(row.IsDrifted);
        Assert.Null(row.LiveValue);
    }

    [Fact]
    public void Revert_refuses_a_scope_this_session_must_not_mutate()
    {
        var env = new EnvService(new UndoHistory());
        var row = Workspace.Row("M", "baseline");
        ((EnvScope)env.Machine).Replace([row]);
        FlagDrift(row, "changed externally");
        var (svc, writes) = WriterService(env);

        var reverted = svc.Revert(row);

        // CanMutate is Windows machinery, so only a Windows runner can differentiate; there an
        // elevated runner lets the fake writer accept, a standard one is refused. Anywhere the
        // check cannot even evaluate, Revert refuses too.
        if (OperatingSystem.IsWindows() && AdminChecker.CanMutate(EnvironmentalVariableType.Machine))
        {
            Assert.True(reverted);
            Assert.Single(writes);
        }
        else
        {
            Assert.False(reverted);
            Assert.Empty(writes);
            Assert.True(row.IsDrifted);
            Assert.Equal("changed externally", row.LiveValue);
        }
    }

    [Fact]
    public void A_failing_write_keeps_the_overlay_and_returns_false()
    {
        var env = new EnvService(new UndoHistory());
        var row = Workspace.Row("A", "baseline");
        ((EnvScope)env.User).Replace([row]);
        FlagDrift(row, "setx wrote this");
        var log = new FakeLog();
        var svc = new DriftService(env, new FakeEnvironmentStore { WriteError = new IOException("registry is locked") }, log);

        var reverted = svc.Revert(row);

        Assert.False(reverted);
        Assert.True(row.IsDrifted);
        Assert.Equal("setx wrote this", row.LiveValue);
        Assert.Single(log.Entries);
    }

    [Fact]
    public void AcceptDrift_on_an_externally_deleted_row_does_not_redrift_on_next_check()
    {
        var env = new EnvService(new UndoHistory());
        var row = Workspace.Row("A", "v");
        ((EnvScope)env.User).Replace([row]);
        var store = new FakeEnvironmentStore(); // A is absent from live registry
        var svc = new DriftService(env, store, new FakeLog());

        svc.CheckScope(env.User);
        Assert.True(row.IsDrifted);
        Assert.Null(row.LiveValue);

        env.User.AcceptDrift(row);
        Assert.False(row.IsDrifted);
        Assert.Equal(EnvironmentalVariableState.Deleted, row.State);

        svc.CheckScope(env.User);
        Assert.False(row.IsDrifted);
        Assert.Null(row.LiveValue);
    }

    [Fact]
    public void Revert_of_a_user_created_Added_row_keeps_the_row_and_deletes_the_colliding_registry_key()
    {
        var env = new EnvService(new UndoHistory());
        ((EnvScope)env.User).Replace([]);
        env.User.Add(new EnvModel { Name = "USER_NEW", Path = "mine" });
        var row = env.User.GetByName("USER_NEW")!;
        FlagDrift(row, "external");
        var (svc, writes) = WriterService(env);

        var reverted = svc.Revert(row);

        Assert.True(reverted);
        var write = Assert.Single(writes);
        Assert.Equal("USER_NEW", write.Name);
        Assert.Null(write.Value);
        Assert.Same(row, env.User.GetByName("USER_NEW"));
        Assert.Equal(EnvironmentalVariableState.Added, row.State);
        Assert.False(row.IsDrifted);
        Assert.Null(row.LiveValue);
    }

    [Fact]
    public async Task RevertAsync_reverts_one_row_and_broadcasts_once()
    {
        var env = new EnvService(new UndoHistory());
        var row = Workspace.Row("A", "orig");
        ((EnvScope)env.User).Replace([row]);
        FlagDrift(row, "live");
        var store = new FakeEnvironmentStore();
        var svc = new DriftService(env, store);

        var reverted = await svc.RevertAsync(row);

        Assert.True(reverted);
        Assert.Single(store.Writes);
        Assert.Equal(1, store.BroadcastCount);
        Assert.False(row.IsDrifted);
        Assert.Null(row.LiveValue);
    }

    [Fact]
    public async Task RevertAllAsync_reverts_all_drifted_rows_and_broadcasts_once()
    {
        var env = new EnvService(new UndoHistory());
        var rows = Enumerable.Range(0, 10)
            .Select(i => Workspace.Row($"DRIFT_{i}", $"orig{i}"))
            .ToList();
        ((EnvScope)env.User).Replace(rows);
        foreach (var row in rows)
            FlagDrift(row, "external");

        var store = new FakeEnvironmentStore();
        var svc = new DriftService(env, store);

        var (reverted, failed) = await svc.RevertAllAsync();

        Assert.Equal(10, reverted);
        Assert.Equal(0, failed);
        Assert.Equal(10, store.Writes.Count);
        Assert.Equal(1, store.BroadcastCount);
        Assert.All(rows, r =>
        {
            Assert.False(r.IsDrifted);
            Assert.Null(r.LiveValue);
        });
    }
}
