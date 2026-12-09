using System.Text.Json;
using Velopack;
using Velopack.Locators;
using Velopack.Sources;

namespace enviro.Services;

/// <summary>
/// One update the feed announced. Wraps Velopack's release handle so the service's mode logic
/// (check → download → apply) can be exercised without a feed or an installed layout.
/// </summary>
internal interface IUpdateHandle
{
    /// <summary>The version this update would install, without a leading "v".</summary>
    string Version { get; }
}

/// <summary>
/// The narrow slice of Velopack the updater uses. Everything above it — the mode branches, the
/// check→download cache, the apply result — is plain code a fake can drive in a test.
/// </summary>
internal interface IUpdateFeed
{
    /// <summary>Queries the feed; null when the running version is already current.</summary>
    Task<IUpdateHandle?> CheckAsync(CancellationToken cancellationToken);

    /// <summary>Downloads the package for <paramref name="update"/> into the local package directory.</summary>
    /// <param name="update">The handle returned by <see cref="CheckAsync"/>.</param>
    /// <param name="progress">Reports progress as a fraction from 0 to 1.</param>
    /// <param name="cancellationToken">Cancels the download.</param>
    Task DownloadAsync(IUpdateHandle update, Action<double> progress, CancellationToken cancellationToken);

    /// <summary>The downloaded package waiting for a restart, or null when none is staged.</summary>
    IUpdateHandle? Staged { get; }

    /// <summary>
    /// Applies the staged package and restarts the process. Exits on success, so returning at all
    /// means nothing was applied.
    /// </summary>
    /// <param name="staged">The package to apply.</param>
    void ApplyAndRestart(IUpdateHandle staged);

    /// <summary>Hands the staged package to Update.exe, which waits for this process to exit.</summary>
    /// <param name="staged">The package to apply.</param>
    /// <returns>True when Update.exe was armed.</returns>
    bool WaitExitThenApply(IUpdateHandle staged);

    /// <summary>Removes the downloaded package(s) so nothing is applied on the next start.</summary>
    /// <returns>True when a package was removed and none is pending any more.</returns>
    bool DiscardStaged();
}

/// <summary>
/// The installed-layout feed, created on first use from the detected install. Portable mode has
/// no feed at all: there is no Update.exe to apply a package, so nothing can be staged and the
/// UI stays link-only.
/// </summary>
internal sealed class UpdateFeedProvider
{
    private readonly MetadataRepository _metadata;
    private readonly InstallMode _installMode;
    private readonly IUpdateFeed? _injected;

    private UpdateManager? _manager;
    private IUpdateFeed? _feed;

    /// <summary>
    /// Creates the provider for the detected layout; the real Velopack feed is built on first use.
    /// </summary>
    /// <param name="metadata">Where the repository link for the feed comes from.</param>
    /// <param name="installMode">The detected update layout.</param>
    public UpdateFeedProvider(MetadataRepository metadata, InstallMode installMode)
        : this(metadata, installMode, null)
    {
    }

    /// <summary>Test wiring: the same provider over a fake feed.</summary>
    /// <param name="metadata">Where the repository link for the feed comes from.</param>
    /// <param name="installMode">The detected update layout.</param>
    /// <param name="feed">The feed to use instead of Velopack; null builds the real one on first use.</param>
    internal UpdateFeedProvider(MetadataRepository metadata, InstallMode installMode, IUpdateFeed? feed)
    {
        _metadata = metadata;
        _installMode = installMode;
        _injected = feed;
    }

    /// <summary>True when the Velopack installed layout was detected.</summary>
    public bool IsInstalled => _installMode.IsInstalled;

    /// <summary>The feed for this layout, or null in portable mode.</summary>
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

/// <summary>
/// The installed-layout feed: Velopack's own client, which is the source of truth for what can be
/// staged.
/// </summary>
/// <param name="manager">The Velopack manager for the detected install.</param>
internal sealed class VelopackFeed(UpdateManager manager) : IUpdateFeed
{
    /// <summary>How many packages a single discard may walk before it gives up.</summary>
    private const int MaxDiscardWalk = 8;

    /// <inheritdoc />
    public async Task<IUpdateHandle?> CheckAsync(CancellationToken cancellationToken)
    {
        // Velopack's check has no cancellation of its own; the caller bounds it with WaitAsync,
        // so the token only shortens the wait, it does not abort the request underneath.
        var update = await manager.CheckForUpdatesAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        return update is null ? null : new VelopackHandle(update);
    }

    /// <inheritdoc />
    public Task DownloadAsync(IUpdateHandle update, Action<double> progress, CancellationToken cancellationToken) =>
        manager.DownloadUpdatesAsync(
            // A staged handle has no announced update to download; only check results reach here.
            ((VelopackHandle)update).Info
                ?? throw new InvalidOperationException("The update was not announced by a feed check."),
            // Velopack reports 0-100; the service and the UI work in 0-1.
            p => progress(p / 100.0),
            cancellationToken);

    /// <inheritdoc />
    public IUpdateHandle? Staged => manager.UpdatePendingRestart is { } staged ? new VelopackHandle(staged) : null;

    /// <inheritdoc />
    public void ApplyAndRestart(IUpdateHandle staged) =>
        manager.ApplyUpdatesAndRestart(((VelopackHandle)staged).Asset);

    /// <inheritdoc />
    public bool WaitExitThenApply(IUpdateHandle staged)
    {
        manager.WaitExitThenApplyUpdates(((VelopackHandle)staged).Asset, silent: true, restart: true);
        return true;
    }

    /// <inheritdoc />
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

/// <summary>
/// A Velopack release as an <see cref="IUpdateHandle"/>: either an announced update (with the
/// <see cref="UpdateInfo"/> a download needs) or a package already staged on disk.
/// </summary>
internal sealed class VelopackHandle : IUpdateHandle
{
    /// <summary>The staged package, when this handle came from the package directory.</summary>
    private readonly VelopackAsset _asset;

    /// <summary>Wraps an announced update.</summary>
    /// <param name="info">The feed result for the announced version.</param>
    public VelopackHandle(UpdateInfo info)
        : this(info, info.TargetFullRelease)
    {
    }

    /// <summary>Wraps a package already on disk.</summary>
    /// <param name="asset">The staged package.</param>
    public VelopackHandle(VelopackAsset asset)
        : this(null, asset)
    {
    }

    private VelopackHandle(UpdateInfo? info, VelopackAsset asset)
    {
        Info = info;
        _asset = asset;
    }

    /// <summary>The announced update, or null when this handle came from disk.</summary>
    public UpdateInfo? Info { get; }

    /// <summary>The release asset this handle stands for.</summary>
    public VelopackAsset Asset => _asset;

    /// <inheritdoc />
    public string Version => _asset.Version.ToString();
}

/// <summary>
/// The release metadata the update window shows: the page URL, the notes, and the tag exactly as
/// the repository spells it. Kept behind an interface so the installed-mode check can be tested
/// without a network call.
/// </summary>
internal interface IReleaseMetadata
{
    /// <summary>
    /// Looks up one version's release metadata. Never throws: an unreachable API yields the
    /// constructed release page and empty notes.
    /// </summary>
    /// <param name="version">The announced version, without a leading "v".</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The release tag (normalized, without "v"), the page URL and the notes.</returns>
    Task<(string Tag, string Url, string Notes)> ForVersionAsync(string version, CancellationToken cancellationToken);
}

/// <summary>
/// Reads release metadata from the GitHub releases API. This is presentation only: the feed alone
/// decides whether an update exists.
/// </summary>
/// <param name="metadata">Where the repository and API links come from.</param>
/// <param name="log">Where a failed lookup is recorded.</param>
/// <param name="client">The HTTP client to use; shared by the process in production.</param>
internal sealed class GitHubReleaseMetadata(MetadataRepository metadata, IAppLog log, HttpClient client) : IReleaseMetadata
{
    /// <inheritdoc />
    public async Task<(string Tag, string Url, string Notes)> ForVersionAsync(string version, CancellationToken cancellationToken)
    {
        // The repository's tags may or may not carry a leading "v"; try the form CI produces
        // first, then the bare version, so a tag page is never guessed into a 404.
        foreach (var candidate in new[] { $"v{version}", version })
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, metadata.ReleaseApiLink(candidate));
                request.Headers.UserAgent.ParseAdd(metadata.Title);

                using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                    continue;

                var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);

                // The tag the API reports wins over the spelling this lookup tried.
                var tag = UpdateChecker.NormalizeTag(ReadString(doc.RootElement, "tag_name"));
                var url = ReadString(doc.RootElement, "html_url");

                return (
                    tag.Length > 0 ? tag : UpdateChecker.NormalizeTag(candidate),
                    url.Length > 0 ? url : metadata.ReleaseByTagLink(candidate),
                    ReadString(doc.RootElement, "body"));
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

    /// <summary>
    /// Reads a string property, treating a missing, null or non-string property as an empty
    /// string — a number or array where text is expected is "cannot tell", not a crash.
    /// </summary>
    private static string ReadString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;
}
