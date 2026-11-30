using enviro.Services;
using Xunit;

namespace enviro.Tests.Services;

/// <summary>
/// Covers the pure update logic — tag normalization, version comparison, the startup
/// notification de-dup, and the portable-mode gate. The GitHub API and Velopack paths are
/// not exercised here: they need a network and an installed layout.
/// </summary>
public class UpdateServiceTests
{
    [Theory]
    [InlineData("v1.2.0", "1.2.0")]
    [InlineData("V1.2.0", "1.2.0")]
    [InlineData(" 1.2.0 ", "1.2.0")]
    [InlineData("1.2.0", "1.2.0")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void NormalizeTag_trims_and_strips_one_leading_v(string? raw, string expected) =>
        Assert.Equal(expected, UpdateService.NormalizeTag(raw));

    [Theory]
    [InlineData("v1.0.2", "1.0.1", true)]
    [InlineData("1.0.2", "1.0.1", true)]
    [InlineData("1.0.1", "1.0.1", false)]
    [InlineData("v1.0.0", "1.0.1", false)]
    [InlineData("not-a-version", "1.0.1", false)]
    [InlineData(null, "1.0.1", false)]
    public void IsNewerVersion_compares_against_the_running_version(string? tag, string current, bool expected) =>
        Assert.Equal(expected, UpdateService.IsNewerVersion(tag, new Version(current)));

    [Fact]
    public void ShouldNotify_is_false_when_the_version_was_already_announced()
    {
        Assert.False(UpdateService.ShouldNotify("1.0.2", "v1.0.2"));
        Assert.False(UpdateService.ShouldNotify("v1.0.2", "1.0.2"));
    }

    [Fact]
    public void ShouldNotify_is_true_for_a_new_version_or_when_nothing_was_announced()
    {
        Assert.True(UpdateService.ShouldNotify(null, "1.0.2"));
        Assert.True(UpdateService.ShouldNotify("1.0.1", "v1.0.2"));
    }

    [Fact]
    public void ShouldNotify_is_false_without_a_latest_tag()
    {
        // No update found: there is nothing to announce, whatever was announced before.
        Assert.False(UpdateService.ShouldNotify(null, null));
        Assert.False(UpdateService.ShouldNotify("1.0.2", ""));
    }

    [Fact]
    public async Task Portable_mode_cannot_stage_and_reports_no_pending_update()
    {
        // The metadata repository is never dereferenced on the portable path, so null is safe here.
        var service = new UpdateService(null!, new FakeLog(), new InstallMode(false));

        Assert.False(service.IsInstalledMode);
        Assert.False(service.CanStageUpdates);
        Assert.False(service.HasPendingRestartUpdate);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.DownloadUpdateAsync(new Progress<double>(), TestContext.Current.CancellationToken));
    }
}
