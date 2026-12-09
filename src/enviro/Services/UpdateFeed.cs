using System.Text.Json;
using Velopack;
using Velopack.Locators;
using Velopack.Sources;

namespace enviro.Services;

internal interface IUpdateHandle
{
    string Version { get; }
}

internal interface IUpdateFeed
{
    Task<IUpdateHandle?> CheckAsync(CancellationToken cancellationToken);

    Task DownloadAsync(IUpdateHandle update, Action<double> progress, CancellationToken cancellationToken);

    IUpdateHandle? Staged { get; }

    void ApplyAndRestart(IUpdateHandle staged);

    bool WaitExitThenApply(IUpdateHandle staged);

    bool DiscardStaged();
}

internal sealed class UpdateFeedProvider
{
    private readonly MetadataRepository _metadata;
    private readonly InstallMode _installMode;
    private readonly IUpdateFeed? _injected;

    private UpdateManager? _manager;
    private IUpdateFeed? _feed;

    public UpdateFeedProvider(MetadataRepository metadata, InstallMode installMode)
        : this(metadata, installMode, null)
    {
    }

    internal UpdateFeedProvider(MetadataRepository metadata, InstallMode installMode, IUpdateFeed? feed)
    {
        _metadata = metadata;
        _installMode = installMode;
        _injected = feed;
    }

    public bool IsInstalled => _installMode.IsInstalled;

    public IUpdateFeed? Feed
    {
        get
        {
            if (!_installMode.IsInstalled)
                return null;

            if (_injected is not null)
                return _injected;

            return _feed ??= new VelopackFeed(
                _manager ??= new UpdateManager(new GithubSource(_metadata.RepositoryLink, null, false)));
        }
    }
}

internal sealed class VelopackFeed(UpdateManager manager) : IUpdateFeed
{
    private const int MaxDiscardWalk = 8;

    public async Task<IUpdateHandle?> CheckAsync(CancellationToken cancellationToken)
    {
        // Velopack's check has no cancellation of its own; the caller bounds it with WaitAsync,
        // so the token only shortens the wait, it does not abort the request underneath.
        var update = await manager.CheckForUpdatesAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        return update is null ? null : new VelopackHandle(update);
    }

    public Task DownloadAsync(IUpdateHandle update, Action<double> progress, CancellationToken cancellationToken) =>
        manager.DownloadUpdatesAsync(
            // A staged handle has no announced update to download; only check results reach here.
            ((VelopackHandle)update).Info
                ?? throw new InvalidOperationException("The update was not announced by a feed check."),
            // Velopack reports 0-100; the service and the UI work in 0-1.
            p => progress(p / 100.0),
            cancellationToken);

    public IUpdateHandle? Staged => manager.UpdatePendingRestart is { } staged ? new VelopackHandle(staged) : null;

    public void ApplyAndRestart(IUpdateHandle staged) =>
        manager.ApplyUpdatesAndRestart(((VelopackHandle)staged).Asset);

    public bool WaitExitThenApply(IUpdateHandle staged)
    {
        manager.WaitExitThenApplyUpdates(((VelopackHandle)staged).Asset, silent: true, restart: true);
        return true;
    }

    public bool DiscardStaged()
    {
        var removed = false;

        if (VelopackLocator.Current.PackagesDir is not { Length: > 0 } packagesDir)
            throw new InvalidOperationException("The installed layout has no package directory.");

        // UpdatePendingRestart is the newest package on disk, so deleting it can expose an older
        // one; repeat until nothing newer than the running version is left. The walk is bounded
        // because a file that cannot be deleted must not turn this into a loop.
        for (var walk = 0; walk < MaxDiscardWalk && manager.UpdatePendingRestart is { } pending; walk++)
        {
            // The manager's own locator is not public, and its path helper is internal; the
            // package directory plus the asset's file name is where Velopack stores it.
            var path = Path.Combine(packagesDir, pending.FileName);
            if (!File.Exists(path))
                break;

            File.Delete(path);
            removed = true;
        }

        return removed && manager.UpdatePendingRestart is null;
    }
}

internal sealed class VelopackHandle : IUpdateHandle
{
    private readonly VelopackAsset _asset;

    public VelopackHandle(UpdateInfo info)
        : this(info, info.TargetFullRelease)
    {
    }

    public VelopackHandle(VelopackAsset asset)
        : this(null, asset)
    {
    }

    private VelopackHandle(UpdateInfo? info, VelopackAsset asset)
    {
        Info = info;
        _asset = asset;
    }

    public UpdateInfo? Info { get; }

    public VelopackAsset Asset => _asset;

    public string Version => _asset.Version.ToString();
}

internal interface IReleaseMetadata
{
    Task<(string Tag, string Url, string Notes)> ForVersionAsync(string version, CancellationToken cancellationToken);
}

internal sealed class GitHubReleaseMetadata(MetadataRepository metadata, IAppLog log, HttpClient client) : IReleaseMetadata
{
    public async Task<(string Tag, string Url, string Notes)> ForVersionAsync(string version, CancellationToken cancellationToken)
    {
        // The repository's tags may or may not carry a leading "v"; try the form CI produces
        // first, then the bare version, so a tag page is never guessed into a 404.
        foreach (var candidate in new[] { $"v{version}", version })
        {
            try
            {
                var json = await UpdateChecker.SendGitHubGetAsync(
                    client,
                    metadata.ReleaseApiLink(candidate),
                    metadata.Title,
                    throwOnErrorStatus: false,
                    cancellationToken).ConfigureAwait(false);
                if (json is null)
                    continue;

                using var doc = JsonDocument.Parse(json);

                // The tag the API reports wins over the spelling this lookup tried.
                var tag = UpdateChecker.NormalizeTag(UpdateChecker.ReadString(doc.RootElement, "tag_name"));
                var url = UpdateChecker.ReadString(doc.RootElement, "html_url");

                return (
                    tag.Length > 0 ? tag : UpdateChecker.NormalizeTag(candidate),
                    url.Length > 0 ? url : metadata.ReleaseByTagLink(candidate),
                    UpdateChecker.ReadString(doc.RootElement, "body"));
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                // An unreachable host will not answer the other spelling either.
                log.Info($"Release metadata for v{version} is unavailable ({ex.Message}); using the constructed release page link.");
                break;
            }
        }

        return (
            UpdateChecker.NormalizeTag(version),
            metadata.ReleaseByTagLink($"v{version}"),
            string.Empty);
    }
}
