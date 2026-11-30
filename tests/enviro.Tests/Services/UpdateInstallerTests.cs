using enviro.Services;
using Xunit;

namespace enviro.Tests.Services;

/// <summary>
/// Covers staging, applying and discarding: the outcomes the callers switch on, and the portable
/// null installer that makes "can I install here?" a capability instead of a flag.
/// </summary>
public class UpdateInstallerTests
{
    [Fact]
    public async Task Download_stages_the_handle_from_the_check()
    {
        var bed = new UpdateTestBed();
        bed.Feed.NextUpdate = new FakeUpdateHandle("2.0.0");

        var check = await bed.Checker.CheckForUpdatesAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(check);

        var staged = await bed.Installer.DownloadAsync(check, new Progress<double>(), TestContext.Current.CancellationToken);

        Assert.Equal("2.0.0", staged);

        // The feed is queried once for the check; the download reuses the handle it returned.
        Assert.Equal(1, bed.Feed.CheckCount);
        Assert.Same(bed.Feed.NextUpdate, Assert.Single(bed.Feed.Downloaded));
    }

    [Fact]
    public async Task Download_without_a_check_handle_stages_nothing()
    {
        var bed = new UpdateTestBed();

        // A result that carries no handle cannot identify a package, and the download never
        // queries the feed on its own — the check is the only thing that asks.
        var staged = await bed.Installer.DownloadAsync(
            new UpdateResponse("2.0.0", "https://example.com/r", "notes", "1.0.0"),
            new Progress<double>(),
            TestContext.Current.CancellationToken);

        Assert.Null(staged);
        Assert.Equal(0, bed.Feed.CheckCount);
        Assert.Empty(bed.Feed.Downloaded);
    }

    [Fact]
    public async Task Download_is_refused_in_an_elevated_process()
    {
        var bed = new UpdateTestBed(admin: true);

        var outcome = await bed.Installer.DownloadAsync(
            Announcement("2.0.0"),
            new Progress<double>(),
            TestContext.Current.CancellationToken);

        Assert.Null(outcome);
        Assert.Empty(bed.Feed.Downloaded);
        Assert.Null(bed.Feed.StagedHandle);
        Assert.Contains(bed.Log.Infos, entry => entry.Contains("elevated", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Portable_installer_is_a_no_op()
    {
        var installer = new UpdateTestBed(installed: false).Installer;

        Assert.False(installer.IsAvailable);
        Assert.False(installer.CanStage);
        Assert.False(installer.HasPendingUpdate);
        Assert.Null(installer.PendingVersion);
        Assert.Null(await installer.DownloadAsync(
            Announcement("2.0.0"),
            new Progress<double>(),
            TestContext.Current.CancellationToken));
        Assert.Equal(UpdateOutcome.NothingToDo, installer.ApplyAndRestart());
        Assert.False(installer.WaitExitThenApply());
        Assert.Equal(UpdateOutcome.NothingToDo, installer.DiscardPending());
    }

    [Fact]
    public void Can_stage_is_false_in_an_elevated_installed_process()
    {
        Assert.True(new UpdateTestBed().Installer.CanStage);
        Assert.False(new UpdateTestBed(admin: true).Installer.CanStage);
        Assert.False(new UpdateTestBed(installed: false).Installer.CanStage);
    }

    [Fact]
    public void Apply_reports_nothing_staged_without_a_package()
    {
        var bed = new UpdateTestBed();

        Assert.Equal(UpdateOutcome.NothingToDo, bed.Installer.ApplyAndRestart());
        Assert.Equal(0, bed.Feed.ApplyCount);
    }

    [Fact]
    public void Apply_reports_failure_when_it_returns_without_applying()
    {
        var bed = new UpdateTestBed();
        bed.Feed.StagedHandle = new FakeUpdateHandle("2.0.0");

        // The process survived, so nothing was applied: the caller must hear about it.
        Assert.Equal(UpdateOutcome.Failed, bed.Installer.ApplyAndRestart());
        Assert.Equal(1, bed.Feed.ApplyCount);
    }

    [Fact]
    public void Apply_reports_failure_and_logs_when_it_throws()
    {
        var bed = new UpdateTestBed();
        bed.Feed.StagedHandle = new FakeUpdateHandle("2.0.0");
        bed.Feed.ApplyFailure = new InvalidOperationException("cannot apply");

        Assert.Equal(UpdateOutcome.Failed, bed.Installer.ApplyAndRestart());
        Assert.Single(bed.Log.Entries);
    }

    [Fact]
    public void Apply_reports_elevated_in_an_elevated_process()
    {
        var bed = new UpdateTestBed(admin: true);
        bed.Feed.StagedHandle = new FakeUpdateHandle("2.0.0");

        Assert.Equal(UpdateOutcome.Elevated, bed.Installer.ApplyAndRestart());

        // An elevated process never touches the staged package.
        Assert.Equal(0, bed.Feed.ApplyCount);
    }

    [Fact]
    public void Wait_exit_reports_false_when_arming_fails()
    {
        var bed = new UpdateTestBed();
        bed.Feed.StagedHandle = new FakeUpdateHandle("2.0.0");
        bed.Feed.WaitExitResult = false;

        Assert.False(bed.Installer.WaitExitThenApply());
    }

    [Fact]
    public void Wait_exit_reports_failure_and_logs_when_it_throws()
    {
        var bed = new UpdateTestBed();
        bed.Feed.StagedHandle = new FakeUpdateHandle("2.0.0");
        bed.Feed.WaitExitFailure = new InvalidOperationException("cannot arm");

        Assert.False(bed.Installer.WaitExitThenApply());
        Assert.Single(bed.Log.Entries);
    }

    [Fact]
    public void Wait_exit_is_false_without_a_staged_package()
    {
        Assert.False(new UpdateTestBed().Installer.WaitExitThenApply());
    }

    [Fact]
    public void Discard_removes_the_staged_package()
    {
        var bed = new UpdateTestBed();
        bed.Feed.StagedHandle = new FakeUpdateHandle("2.0.0");
        bed.Feed.DiscardResult = true;

        Assert.True(bed.Installer.HasPendingUpdate);
        Assert.Equal(UpdateOutcome.Succeeded, bed.Installer.DiscardPending());
        Assert.False(bed.Installer.HasPendingUpdate);
    }

    [Fact]
    public void Discard_reports_nothing_removed_when_the_feed_keeps_the_package()
    {
        var bed = new UpdateTestBed();
        bed.Feed.StagedHandle = new FakeUpdateHandle("2.0.0");
        bed.Feed.DiscardResult = false;

        Assert.Equal(UpdateOutcome.NothingToDo, bed.Installer.DiscardPending());
        Assert.Contains(bed.Log.Infos, entry => entry.Contains("No downloaded update", StringComparison.Ordinal));
    }

    [Fact]
    public void Discard_reports_failure_and_logs_when_it_throws()
    {
        var bed = new UpdateTestBed();
        bed.Feed.StagedHandle = new FakeUpdateHandle("2.0.0");
        bed.Feed.DiscardFailure = new IOException("file in use");

        Assert.Equal(UpdateOutcome.Failed, bed.Installer.DiscardPending());
        Assert.Single(bed.Log.Entries);
    }

    [Fact]
    public void Pending_version_reports_the_staged_package()
    {
        var bed = new UpdateTestBed();
        Assert.Null(bed.Installer.PendingVersion);

        bed.Feed.StagedHandle = new FakeUpdateHandle("2.0.0");

        Assert.Equal("2.0.0", bed.Installer.PendingVersion);
    }

    /// <summary>A check result for an announced version, as the checker would return it.</summary>
    /// <param name="version">The announced version.</param>
    private static UpdateResponse Announcement(string version) =>
        new(version, "https://example.com/releases/tag/v" + version, "notes", "1.0.0", new FakeUpdateHandle(version));
}
