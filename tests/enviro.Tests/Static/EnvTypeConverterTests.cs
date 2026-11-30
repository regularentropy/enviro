using enviro.Models;
using enviro.Static;
using Xunit;

namespace enviro.Tests.Static;

public class EnvTypeConverterTests
{
    [Fact]
    public void ToTarget_maps_user_and_machine()
    {
        Assert.Equal(EnvironmentVariableTarget.User, EnvTypeConverter.ToTarget(EnvironmentalVariableType.User));
        Assert.Equal(EnvironmentVariableTarget.Machine, EnvTypeConverter.ToTarget(EnvironmentalVariableType.Machine));
    }

    [Fact]
    public void ToTarget_throws_on_an_unknown_type() =>
        Assert.Throws<ArgumentOutOfRangeException>(
            () => EnvTypeConverter.ToTarget((EnvironmentalVariableType)999));

    [Fact]
    public void ToRegistryKeyPath_maps_user_and_machine()
    {
        Assert.Equal(@"HKEY_CURRENT_USER\Environment", EnvTypeConverter.ToRegistryKeyPath(EnvironmentalVariableType.User));
        Assert.Equal(
            @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Environment",
            EnvTypeConverter.ToRegistryKeyPath(EnvironmentalVariableType.Machine));
    }

    [Fact]
    public void ToRegistryKeyPath_throws_on_an_unknown_type() =>
        Assert.Throws<ArgumentOutOfRangeException>(
            () => EnvTypeConverter.ToRegistryKeyPath((EnvironmentalVariableType)999));
}
