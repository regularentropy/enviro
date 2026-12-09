using enviro.Models;
using enviro.Services;
using Xunit;

namespace enviro.Tests.Services;

/// <summary>
/// Scope operations in the orders a user can reach them from the UI: double actions, no-op
/// actions, case tricks. Each test pins whether the call records an undo step.
/// </summary>
public class EnvScopeEdgeCaseTests
{
    private static (EnvScope Scope, UndoHistory History) NewScope()
    {
        var history = new UndoHistory();
        return (new EnvScope(EnvironmentalVariableType.User, history), history);
    }

    [Fact]
    public void Deleting_the_same_row_twice_records_only_the_first_delete()
    {
        var ws = new Workspace();
        ws.User.Replace([Workspace.Row("A", "v")]);
        var a = ws.User.GetByName("A")!;

        ws.User.Delete(a);
        ws.User.Delete(a); // already Deleted: no field moves

        Assert.Equal(EnvironmentalVariableState.Deleted, a.State);
        Assert.True(ws.History.CanUndo);

        ws.Undo(); // the single recorded step

        Assert.False(ws.History.CanUndo); // the second delete added no step
        Assert.Equal(EnvironmentalVariableState.Unchanged, a.State);
    }

    [Fact]
    public void Restoring_an_unchanged_row_records_nothing()
    {
        var (scope, history) = NewScope();
        scope.Replace([Workspace.Row("A", "v")]);

        scope.Restore(scope.GetByName("A")!);

        Assert.False(history.CanUndo);
    }

    [Fact]
    public void Reset_of_an_unchanged_row_records_nothing()
    {
        var (scope, history) = NewScope();
        scope.Replace([Workspace.Row("A", "v")]);

        scope.Reset(scope.GetByName("A")!);

        Assert.False(history.CanUndo);
    }

    [Fact]
    public void ApplyEdit_to_the_same_name_still_marks_a_persisted_row_modified()
    {
        var (scope, history) = NewScope();
        scope.Replace([Workspace.Row("A", "v")]);
        var a = scope.GetByName("A")!;

        var (model, rejection) = scope.ApplyEdit(a, "A", "v");

        Assert.Null(rejection);
        Assert.Same(a, model);
        Assert.Equal(EnvironmentalVariableState.Modified, a.State); // the rename rule fires even for a no-op name
        Assert.True(history.CanUndo);
    }

    [Fact]
    public void Contains_is_case_insensitive_but_does_not_trim()
    {
        var (scope, _) = NewScope();
        scope.Replace([Workspace.Row("FOO", "v")]);

        Assert.True(scope.Contains("foo"));
        Assert.False(scope.Contains(" FOO"));
        Assert.False(scope.Contains("FOO "));
    }

    [Fact]
    public void Reset_and_Restore_do_not_create_duplicate_names_when_OriginalName_was_taken()
    {
        var (scope, _) = NewScope();
        scope.Replace([Workspace.Row("A", "v1")]);
        var first = scope.GetByName("A")!;
        scope.ApplyEdit(first, "B", "v1");
        scope.Upsert("A", "vNew", overwrite: false);

        scope.Reset(first);
        Assert.Equal("B", first.Name);
        Assert.Single(scope.Rows.Cast<EnvModel>(), r => EnvModel.SameName(r.Name, "A"));

        scope.Delete(first);
        scope.Restore(first);
        Assert.Equal("B", first.Name);
        Assert.Equal(EnvironmentalVariableState.Deleted, first.State);
    }

    [Fact]
    public void Upsert_on_a_renamed_then_deleted_row_keeps_the_requested_name()
    {
        var (scope, _) = NewScope();
        scope.Replace([Workspace.Row("FOO", "v1")]);
        var row = scope.GetByName("FOO")!;
        scope.ApplyEdit(row, "BAR", "v1");
        scope.Delete(row);

        var outcome = scope.Upsert("BAR", "v2", overwrite: false);

        Assert.Equal(UpsertOutcome.Overridden, outcome);
        Assert.Equal("BAR", row.Name);
        Assert.Equal("v2", row.Path);
        Assert.Equal(EnvironmentalVariableState.Modified, row.State);
    }

    [Fact]
    public void Import_over_pending_rename_cancels_rename_when_baseline_name_is_imported()
    {
        var (scope, _) = NewScope();
        scope.Replace([Workspace.Row("FOO", "v1")]);
        var row = scope.GetByName("FOO")!;
        scope.ApplyEdit(row, "BAR", "v2");

        var outcome = scope.Import([new KeyValuePair<string, string>("FOO", "v2")]);

        Assert.Equal(1, outcome.Overwritten);
        Assert.Equal("FOO", row.Name);
        Assert.Equal("v2", row.Path);
        Assert.False(scope.Contains("BAR"));
    }

    [Fact]
    public void Sort_by_null_property_keeps_order_without_throwing()
    {
        var (scope, _) = NewScope();
        scope.Replace([Workspace.Row("B", "2"), Workspace.Row("A", "1")]);

        scope.Sort(null!, System.ComponentModel.ListSortDirection.Ascending);

        Assert.Equal(["B", "A"], scope.Rows.Cast<EnvModel>().Select(r => r.Name).ToArray());
    }
}
