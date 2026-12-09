using System.ComponentModel;
using enviro.Models;
using enviro.Services;
using Xunit;

namespace enviro.Tests.Services;

/// <summary>
/// Tests for the <see cref="EnvAdapter"/> apply run through the internal ApplyAndClean seam:
/// batched list notifications and the O(1) rename-collision check. Every test writes through
/// <see cref="FakeEnvironmentStore"/>, never the real user environment.
/// </summary>
public class EnvAdapterTests
{
    [Fact]
    public void Apply_run_raises_one_reset_not_per_row_events()
    {
        var env = new EnvService(new UndoHistory());
        var store = new FakeEnvironmentStore();
        var adapter = new EnvAdapter(env, new FakeLog(), store);

        var added = Enumerable.Range(0, 200).Select(i => new EnvModel
        {
            Name = $"ENVIRO_O8_{i}",
            Path = $"value{i}",
            OriginalName = $"ENVIRO_O8_{i}",
            OriginalPath = $"value{i}",
            State = EnvironmentalVariableState.Added,
        }).ToList();

        ((EnvScope)env.User).Replace(added);

        var events = new List<ListChangedType>();
        ListChangedEventHandler handler = (_, e) => events.Add(e.ListChangedType);
        env.User.Rows.ListChanged += handler;

        try
        {
            var (applied, failed, error) = adapter.ApplyAndClean(env.User);

            Assert.Equal(200, applied);
            Assert.Null(failed);
            Assert.Null(error);
            Assert.Equal([ListChangedType.Reset], events);
            Assert.Equal(200, store.Writes.Count);
            Assert.All(store.Writes, w => Assert.Equal(EnvironmentalVariableType.User, w.Type));
            Assert.Equal("value7", store.ValueOf("ENVIRO_O8_7"));
        }
        finally
        {
            env.User.Rows.ListChanged -= handler;
        }
    }

    [Fact]
    public void Chained_rename_does_not_delete_the_key_another_row_now_holds()
    {
        var env = new EnvService(new UndoHistory());
        var store = new FakeEnvironmentStore();
        var adapter = new EnvAdapter(env, new FakeLog(), store);

        var oldRow = new EnvModel
        {
            Name = "ENVIRO_O8_NEW",
            Path = "new",
            OriginalName = "ENVIRO_O8_OLD",
            OriginalPath = "old",
            State = EnvironmentalVariableState.Modified,
        };
        var holder = new EnvModel
        {
            Name = "ENVIRO_O8_OLD",
            Path = "kept",
            OriginalName = "ENVIRO_O8_OLD",
            OriginalPath = "kept",
            State = EnvironmentalVariableState.Added,
        };
        ((EnvScope)env.User).Replace([oldRow, holder]);

        var (applied, failed, error) = adapter.ApplyAndClean(env.User);

        Assert.Equal(2, applied);
        Assert.Null(failed);
        Assert.Null(error);

        // The renamed row's key is owned by the other row now, so it is never removed — the
        // removal would drop the value the other row's write puts there right after it.
        Assert.False(store.WasRemoved("ENVIRO_O8_OLD"));
        Assert.Equal("kept", store.ValueOf("ENVIRO_O8_OLD"));
        Assert.Equal("new", store.ValueOf("ENVIRO_O8_NEW"));
    }

    [Fact]
    public void Apply_of_a_renamed_Added_row_does_not_delete_or_restore_OriginalName()
    {
        var env = new EnvService(new UndoHistory());
        var store = new FakeEnvironmentStore();
        store[EnvironmentalVariableType.User]["X"] = "external";
        var adapter = new EnvAdapter(env, new FakeLog(), store);

        env.User.Upsert("X", "v1", overwrite: true);
        var row = env.User.GetByName("X")!;
        env.User.ApplyEdit(row, "Y", "v1");

        var (applied, failed, error) = adapter.ApplyAndClean(env.User);

        Assert.Equal(1, applied);
        Assert.Null(failed);
        Assert.Null(error);
        Assert.False(store.WasRemoved("X"));
        Assert.Equal("v1", store.ValueOf("Y"));
    }

    [Fact]
    public async Task ApplyAsync_broadcasts_once_for_an_entire_batch()
    {
        var env = new EnvService(new UndoHistory());
        var store = new FakeEnvironmentStore();
        var adapter = new EnvAdapter(env, new FakeLog(), store);

        for (var i = 0; i < 10; i++)
            env.User.Upsert($"ENVIRO_BATCH_{i}", $"val{i}", overwrite: true);

        var result = await adapter.ApplyAsync();

        Assert.True(result.Succeeded);
        Assert.Equal(10, result.UserApplied);
        Assert.Equal(10, store.Writes.Count);
        Assert.Equal(1, store.BroadcastCount);
        Assert.False(env.HasChanges());
    }

    [Fact]
    public async Task ApplyAsync_with_no_pending_changes_does_not_write_or_broadcast()
    {
        var env = new EnvService(new UndoHistory());
        var store = new FakeEnvironmentStore();
        var adapter = new EnvAdapter(env, new FakeLog(), store);

        var result = await adapter.ApplyAsync();

        Assert.True(result.Succeeded);
        Assert.Equal(0, result.UserApplied);
        Assert.Equal(0, result.MachineApplied);
        Assert.Empty(store.Writes);
        Assert.Equal(0, store.BroadcastCount);
    }
}
