using enviro.Static;
using Xunit;

namespace enviro.Tests.Static;

public class ControlHelperTests
{
    [Fact]
    public void MatchesFilter_empty_text_matches_everything() =>
        Assert.True(ControlHelper.MatchesFilter("PATH", @"C:\bin", ""));

    [Theory]
    [InlineData("path", true)]  // name, case-insensitive
    [InlineData("BIN", true)]   // value, case-insensitive
    [InlineData("java", false)]
    public void MatchesFilter_checks_name_and_value_ignoring_case(string text, bool expected) =>
        Assert.Equal(expected, ControlHelper.MatchesFilter("PATH", @"C:\bin", text));
}
