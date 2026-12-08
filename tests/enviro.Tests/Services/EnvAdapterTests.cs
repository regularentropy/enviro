using System.ComponentModel;
using enviro.Models;
using enviro.Services;
using Xunit;

namespace enviro.Tests.Services;

/// <summary>
/// Tests for the <see cref="EnvAdapter"/> apply run through the internal ApplyAndClean seam:
/// batched list notifications and the O(1) rename-collision check.
/// </summary>
public class EnvAdapterTests
{
    [Fact]
    public void Apply_run_raises_one_reset_not_per_row_events()
    {
        var env = new EnvService(new UndoHistory());
        var adapter = new EnvAdapter(env, new FakeLog());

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
        }
        finally
        {
            env.User.Rows.ListChanged -= handler;
            for (var i = 0; i < 200; i++)
                Environment.SetEnvironmentVariable($"ENVIRO_O8_{i}", null, EnvironmentVariableTarget.User);
        }
    }

    [Fact]
    public void Chained_rename_does_not_delete_the_key_another_row_now_holds()
    {
        if (!System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows))
            Assert.Skip("User-target registry values are only observable on Windows.");

        var env = new EnvService(new UndoHistory());
        var adapter = new EnvAdapter(env, new FakeLog());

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

        try
        {
            var (applied, failed, error) = adapter.ApplyAndClean(env.User);

            Assert.Equal(2, applied);
            Assert.Null(failed);
            Assert.Null(error);
            Assert.Equal("kept", Environment.GetEnvironmentVariable("ENVIRO_O8_OLD", EnvironmentVariableTarget.User));
            Assert.Equal("new", Environment.GetEnvironmentVariable("ENVIRO_O8_NEW", EnvironmentVariableTarget.User));
        }
        finally
        {
            Environment.SetEnvironmentVariable("ENVIRO_O8_OLD", null, EnvironmentVariableTarget.User);
            Environment.SetEnvironmentVariable("ENVIRO_O8_NEW", null, EnvironmentVariableTarget.User);
        }
    }
}
