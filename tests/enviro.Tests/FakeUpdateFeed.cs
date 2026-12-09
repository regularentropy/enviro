using enviro.Services;
using enviro.Static;

namespace enviro.Tests;

/// <summary>
/// A feed that answers from memory, so the installed-mode paths (check → download → apply) can
/// be exercised without Velopack, an installed layout or a network.
/// </summary>
internal sealed class FakeUpdateFeed : IUpdateFeed
{
    /// <summary>How many times the feed was checked.</summary>
    public int CheckCount { get; private set; }

    /// <summary>The updates that reached <see cref="DownloadAsync"/>.</summary>
    public List<IUpdateHandle> Downloaded { get; } = [];

    /// <summary>How many times a staged package was applied.</summary>
    public int ApplyCount { get; private set; }

    /// <summary>What <see cref="CheckAsync"/> returns; null means up to date.</summary>
    public IUpdateHandle? NextUpdate { get; set; }

    /// <summary>What <see cref="Staged"/> returns: the package waiting for a restart.</summary>
    public IUpdateHandle? StagedHandle { get; set; }

    /// <summary>When set, applying the staged package throws it, like a failed Update.exe arm.</summary>
    public Exception? ApplyFailure { get; set; }

    /// <summary>When set, arming Update.exe throws it.</summary>
    public Exception? WaitExitFailure { get; set; }

    /// <summary>What arming Update.exe reports when it does not throw.</summary>
    public bool WaitExitResult { get; set; } = true;

    /// <summary>What <see cref="DiscardStaged"/> reports.</summary>
    public bool DiscardResult { get; set; }

    /// <summary>When set, discarding throws it.</summary>
    public Exception? DiscardFailure { get; set; }

    /// <inheritdoc />
    public Task<IUpdateHandle?> CheckAsync(CancellationToken cancellationToken)
    {
        CheckCount++;
        return Task.FromResult(NextUpdate);
    }

    /// <inheritdoc />
    public Task DownloadAsync(IUpdateHandle update, Action<double> progress, CancellationToken cancellationToken)
    {
        Downloaded.Add(update);
        progress(1.0);
        StagedHandle = update;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public IUpdateHandle? Staged => StagedHandle;

    /// <inheritdoc />
    public void ApplyAndRestart(IUpdateHandle staged)
    {
        ApplyCount++;

        if (ApplyFailure is not null)
            throw ApplyFailure;
    }

    /// <inheritdoc />
    public bool WaitExitThenApply(IUpdateHandle staged) =>
        WaitExitFailure is null ? WaitExitResult : throw WaitExitFailure;

    /// <inheritdoc />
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

/// <summary>One announced update, as the feed would report it.</summary>
/// <param name="version">The version the update would install.</param>
internal sealed class FakeUpdateHandle(string version) : IUpdateHandle
{
    /// <inheritdoc />
    public string Version { get; } = version;
}

/// <summary>An elevation check whose answer the test decides.</summary>
/// <param name="isAdmin">Whether the process should look elevated.</param>
internal sealed class FakeAdmin(bool isAdmin) : IAdminChecker
{
    /// <inheritdoc />
    public bool IsAdmin { get; } = isAdmin;
}

/// <summary>
/// Release metadata without a network call: the tag is the queried version, so a test can see
/// which version the checker actually asked about.
/// </summary>
internal sealed class FakeReleaseMetadata : IReleaseMetadata
{
    /// <summary>The versions the checker looked up, in order.</summary>
    public List<string> Queried { get; } = [];

    /// <summary>The token the last lookup received; a test can see which budget it runs under.</summary>
    public CancellationToken LastToken { get; private set; }

    /// <inheritdoc />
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

/// <summary>
/// One checker, one installer and the fakes behind them, wired for a chosen layout and role.
/// </summary>
internal sealed class UpdateTestBed
{
    private readonly InstallMode _installMode;
    private readonly FakeAdmin _admin;

    /// <summary>Wires a bed for the installed layout in a standard-user process.</summary>
    /// <param name="installed">Whether the layout should look installed.</param>
    /// <param name="admin">Whether the process should look elevated.</param>
    public UpdateTestBed(bool installed = true, bool admin = false)
    {
        _installMode = new InstallMode(installed);
        _admin = new FakeAdmin(admin);
    }

    /// <summary>Where the version and links come from.</summary>
    public MetadataRepository Metadata { get; } = new();

    /// <summary>Where the checker and installer record what they did.</summary>
    public FakeLog Log { get; } = new();

    /// <summary>The feed every operation goes through.</summary>
    public FakeUpdateFeed Feed { get; } = new();

    /// <summary>The release metadata source; a fake unless a test supplies its own.</summary>
    public IReleaseMetadata ReleaseMetadata { get; set; } = new FakeReleaseMetadata();

    /// <summary>The HTTP client the portable check uses.</summary>
    public HttpClient Client { get; set; } = new();

    /// <summary>The feed of the chosen layout, over the fake.</summary>
    private UpdateFeedProvider Provider => new(Metadata, _installMode, Feed);

    /// <summary>The checker for the chosen layout.</summary>
    public UpdateChecker Checker => new(Metadata, Log, Provider, ReleaseMetadata, Client);

    /// <summary>The installer for the chosen layout: the real one, or the portable null object.</summary>
    public IUpdateInstaller Installer
    {
        get
        {
            var feeds = Provider;
            return new VelopackInstaller(feeds, _admin, Log);
        }
    }
}
