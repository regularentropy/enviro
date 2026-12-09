using enviro.Services;
using Microsoft.Win32;
using Xunit;

namespace enviro.Tests.Services;

public class EnvironmentStoreTests
{
    [Theory]
    [InlineData("%SystemRoot%\\System32", null, RegistryValueKind.ExpandString)]
    [InlineData("plain", RegistryValueKind.ExpandString, RegistryValueKind.ExpandString)]
    [InlineData("plain", RegistryValueKind.String, RegistryValueKind.String)]
    [InlineData("plain", null, RegistryValueKind.String)]
    public void DetermineValueKind_preserves_and_detects_expand_strings(
        string value, RegistryValueKind? existingKind, RegistryValueKind expected) =>
        Assert.Equal(expected, WindowsEnvironmentStore.DetermineValueKind(value, existingKind));
}
