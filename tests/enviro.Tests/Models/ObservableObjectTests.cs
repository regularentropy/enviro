using enviro.Models;
using Xunit;

namespace enviro.Tests.Models;

public class ObservableObjectTests
{
    private sealed class Probe : ObservableObject
    {
        private string _text = "init";

        public string Text
        {
            get => _text;
            set => SetProperty(ref _text, value);
        }

        public int Number
        {
            get;
            set => SetProperty(ref field, value);
        }

        public bool TrySetText(string value) => SetProperty(ref _text, value);
    }

    [Fact]
    public void SetProperty_raises_PropertyChanged_only_on_a_real_change_with_the_property_name()
    {
        var probe = new Probe();
        var fired = new List<string?>();
        probe.PropertyChanged += (_, e) => fired.Add(e.PropertyName);

        probe.Text = "init";  // same value: silent
        probe.Text = "new";   // changed
        probe.Number = 0;     // same as the default: silent
        probe.Number = 1;     // changed

        Assert.Equal(["Text", "Number"], fired);
    }

    [Fact]
    public void SetProperty_returns_whether_the_value_changed()
    {
        var probe = new Probe();

        Assert.False(probe.TrySetText("init"));
        Assert.True(probe.TrySetText("new"));
        Assert.Equal("new", probe.Text);
    }
}
