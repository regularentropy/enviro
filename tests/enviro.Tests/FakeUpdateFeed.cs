using enviro.Services;
using enviro.Static;

namespace enviro.Tests;

internal sealed class FakeUpdateFeed : IUpdateFeed
{
    public int CheckCount { get; private set; }

    public List<IUpdateHandle> Downloaded { get; } = [];

    public int ApplyCount { get; private set; }

    public IUpdateHandle? NextUpdate { get; set; }

    public IUpdateHandle? StagedHandle { get; set; }

    public Exception? ApplyFailure { get; set; }

    public Exception? WaitExitFailure { get; set; }

    public bool WaitExitResult { get; set; } = true;

    public bool DiscardResult { get; set; }

    public Exception? DiscardFailure { get; set; }

    public Task<IUpdateHandle?> CheckAsync(CancellationToken cancellationToken)
    {
        CheckCount++;
        return Task.FromResult(NextUpdate);
    }

    public Task DownloadAsync(IUpdateHandle update, Action<double> progress, CancellationToken cancellationToken)
    {
        Downloaded.Add(update);
        progress(1.0);
        StagedHandle = update;
        return Task.CompletedTask;
    }

    public IUpdateHandle? Staged => StagedHandle;

    public void ApplyAndRestart(IUpdateHandle staged)
    {
        ApplyCount++;

        if (ApplyFailure is not null)
            throw ApplyFailure;
    }

    public bool WaitExitThenApply(IUpdateHandle staged) =>
        WaitExitFailure is null ? WaitExitResult : throw WaitExitFailure;

    public bool DiscardStaged()
    {
        if (DiscardFailure is not null)
            throw DiscardFailure;

        if (!DiscardResult)
            return false;

        StagedHandle = null;
        return true;
    }
}

internal sealed class FakeUpdateHandle(string version) : IUpdateHandle
{
    public string Version { get; } = version;
}

internal sealed class FakeAdmin(bool isAdmin) : IAdminChecker
{
    public bool IsAdmin { get; } = isAdmin;
}

internal sealed class FakeReleaseMetadata : IReleaseMetadata
{
    public List<string> Queried { get; } = [];

    public CancellationToken LastToken { get; private set; }

    public Task<(string Tag, string Url, string Notes)> ForVersionAsync(string version, CancellationToken cancellationToken)
    {
        LastToken = cancellationToken;
        Queried.Add(version);
        return Task.FromResult((
            UpdateChecker.NormalizeTag(version),
            $"https://example.com/releases/tag/v{version}",
            "notes"));
    }
}

internal sealed class UpdateTestBed
{
    private readonly InstallMode _installMode;
    private readonly FakeAdmin _admin;

    public UpdateTestBed(bool installed = true, bool admin = false)
    {
        _installMode = new InstallMode(installed);
        _admin = new FakeAdmin(admin);
    }

    public MetadataRepository Metadata { get; } = new();

    public FakeLog Log { get; } = new();

    public FakeUpdateFeed Feed { get; } = new();

    public IReleaseMetadata ReleaseMetadata { get; set; } = new FakeReleaseMetadata();

    public HttpClient Client { get; set; } = new();

    private UpdateFeedProvider Provider => new(Metadata, _installMode, Feed);

    public UpdateChecker Checker => new(Metadata, Log, Provider, ReleaseMetadata, Client);

    public IUpdateInstaller Installer
    {
        get
        {
            var feeds = Provider;
            return new VelopackInstaller(feeds, _admin, Log);
        }
    }
}
