using System.ComponentModel;
using enviro.Models;
using Xunit;

namespace enviro.Tests.Models;

public class EnvModelTests
{
    [Fact]
    public void PropertyChanged_fires_only_when_the_value_actually_changes()
    {
        var model = new EnvModel
        {
            Name = "A", OriginalName = "A", Path = "v", OriginalPath = "v",
            State = EnvironmentalVariableState.Unchanged,
        };

        var fired = new List<string>();
        model.PropertyChanged += (_, e) => fired.Add(e.PropertyName!);

        model.Name = "A";   // same value: no event
        model.Name = "B";   // changed: event
        model.Path = "v";   // same: no event
        model.Path = "w";   // changed
        model.State = EnvironmentalVariableState.Unchanged; // same
        model.State = EnvironmentalVariableState.Modified;  // changed
        model.IsCorrupted = false; // same
        model.IsCorrupted = true;  // changed
        model.OriginalName = "A";  // same
        model.OriginalPath = "v";  // same

        Assert.Equal(["Name", "Path", "State", "IsCorrupted"], fired);
    }

    [Theory]
    [InlineData("foo", "FOO", true)]
    [InlineData("FOO", "foo", true)]
    [InlineData("foo", "bar", false)]
    [InlineData("foo", " foo", false)] // no trimming
    [InlineData(null, null, true)]
    public void SameName_is_the_case_insensitive_name_identity(string? a, string? b, bool expected) =>
        Assert.Equal(expected, EnvModel.SameName(a, b));

    [Fact]
    public void NameComparer_gives_name_indexes_the_case_insensitive_identity()
    {
        var index = new Dictionary<string, int>(EnvModel.NameComparer) { ["FOO"] = 1 };

        Assert.True(index.ContainsKey("foo"));
        Assert.False(index.ContainsKey("fo"));
    }
}
