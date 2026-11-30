using System.Text.Json;
using enviro.Static;
using Velopack;
using Velopack.Sources;

namespace enviro.Services;

/// <summary>
/// The response from a GitHub release check.
/// </summary>
/// <param name="Tag">The version tag of the release, without a leading "v".</param>
/// <param name="LastReleaseURL">The URL to the release page.</param>
/// <param name="ReleaseNotes">The release notes/description.</param>
/// <param name="CurrentVersion">The installed version, in `Major.Minor.Build` form.</param>
internal record UpdateResponse(string Tag, string LastReleaseURL, string ReleaseNotes, string CurrentVersion);

/// <summary>
/// The detected update layout. Installed means Velopack's Update.exe sits next to the exe;
/// anything else (zip artifact, detection failure) is portable, where files are never
/// replaced in place.
/// </summary>
internal sealed record InstallMode(bool IsInstalled);

/// <summary>
/// Service interface for checking for application updates.
/// </summary>
internal interface IUpdateService
{
    /// <summary>
    /// Checks for available updates from the GitHub repository.
    /// </summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>An UpdateResponse if a newer version is available, null if up to date or the release data is unusable.</returns>
    /// <exception cref="HttpRequestException">Thrown when the request fails or the repository is unavailable.</exception>
    /// <exception cref="OperationCanceledException">Thrown when the request is cancelled or times out.</exception>
    Task<UpdateResponse?> CheckForUpdatesAsync(CancellationToken cancellationToken = default);

    /// <summary>True when the Velopack installed layout was detected (Update.exe beside the exe).</summary>
    bool IsInstalledMode { get; }

    /// <summary>
    /// True when this process may stage an update: installed layout and not elevated. An
    /// elevated process never stages or applies updates — they apply on a normal launch.
    /// </summary>
    bool CanStageUpdates { get; }

    /// <summary>True when a downloaded update is staged and waits for the next restart.</summary>
    bool HasPendingRestartUpdate { get; }

    /// <summary>
    /// Downloads and stages the latest update through Velopack (installed layout only).
    /// The downloaded package is never executed; Velopack verifies it against the SHA-256
    /// in RELEASES over HTTPS while downloading, and applies it by file replacement at restart.
    /// </summary>
    /// <param name="progress">Reports download progress as a fraction from 0 to 1.</param>
    /// <param name="cancellationToken">Cancels the download.</param>
    /// <returns>True when an update was staged, false when there is nothing new or staging is refused.</returns>
    /// <exception cref="InvalidOperationException">Thrown in portable mode.</exception>
    Task<bool> DownloadUpdateAsync(IProgress<double> progress, CancellationToken cancellationToken = default);

    /// <summary>
    /// Applies the staged update and restarts the app. Never returns: the process exits.
    /// No-op in portable mode, when nothing is staged, or in an elevated process.
    /// </summary>
    void ApplyPendingUpdateAndRestart();

    /// <summary>
    /// Hands the staged update to Update.exe, which waits for this process to exit, applies
    /// the update and relaunches. The caller must exit the process right after.
    /// </summary>
    void WaitExitThenApplyAndRestart();
}

/// <summary>
/// Service for checking for application updates via the GitHub API, and — in the installed
/// layout only — staging/applying them through Velopack.
/// </summary>
/// <param name="_mr">The metadata repository containing version and API information.</param>
/// <param name="_log">Where an unusable release response or a refused staging is recorded.</param>
/// <param name="_installMode">The detected update layout.</param>
internal sealed class UpdateService(MetadataRepository _mr, IAppLog _log, InstallMode _installMode) : IUpdateService
{
    /// <summary>Upper bound for the whole request, so an unresponsive host cannot hang the check.</summary>
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The client every check shares: one connection pool for the process lifetime, never disposed.
    /// The user agent is set per request, because it carries the running title.
    /// </summary>
    private static readonly HttpClient Client = new() { Timeout = RequestTimeout };

    /// <summary>The Velopack manager, created lazily and only for the installed layout.</summary>
    private UpdateManager? _manager;

    /// <summary>
    /// The Velopack manager, or null in portable mode: there is no Update.exe to apply a
    /// package, so portable never stages anything and stays link-only.
    /// </summary>
    private UpdateManager? Manager => _installMode.IsInstalled
        ? _manager ??= new UpdateManager(new GithubSource(_mr.RepositoryLink, null, false))
        : null;

    /// <inheritdoc />
    public bool IsInstalledMode => _installMode.IsInstalled;

    /// <inheritdoc />
    public bool CanStageUpdates => Manager is not null && !AdminChecker.IsAdmin();

    /// <inheritdoc />
    public bool HasPendingRestartUpdate => Manager?.UpdatePendingRestart is not null;

    /// <summary>
    /// Checks for available updates by querying the GitHub API for the latest release.
    /// Compares the latest version with the current application version.
    /// </summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>An UpdateResponse if a newer version is available, null if the application is up to date.</returns>
    /// <exception cref="HttpRequestException">Thrown when the API request fails or returns an error status code.</exception>
    /// <exception cref="OperationCanceledException">Thrown when the request is cancelled or times out.</exception>
    public async Task<UpdateResponse?> CheckForUpdatesAsync(CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, _mr.APILink);
        request.Headers.UserAgent.ParseAdd(_mr.Title);

        using var response = await Client.SendAsync(request, cancellationToken).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"Request failed: {response.ReasonPhrase}",
                null,
                response.StatusCode);
        }

        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        // A malformed body means "cannot tell", not a crash: treat it as no update.
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            _log.Error("Update check returned a response that is not valid JSON.", ex);
            return null;
        }

        using (doc)
        {
            if (!doc.RootElement.TryGetProperty("tag_name", out var tagElement))
            {
                return null;
            }

            var tag = NormalizeTag(tagElement.GetString());
            if (!IsNewerVersion(tag, _mr.Version))
            {
                return null;
            }

            return new UpdateResponse(
                tag,
                ReadString(doc.RootElement, "html_url"),
                ReadString(doc.RootElement, "body"),
                _mr.Version.ToString());
        }
    }

    /// <inheritdoc />
    public async Task<bool> DownloadUpdateAsync(IProgress<double> progress, CancellationToken cancellationToken = default)
    {
        if (Manager is not { } manager)
            throw new InvalidOperationException("Updates can only be staged in the installed layout.");

        // An elevated process never stages: the update applies on the next normal launch.
        if (AdminChecker.IsAdmin())
        {
            _log.Info("Update staging skipped: the process is elevated; it applies on a normal launch.");
            return false;
        }

        var update = await manager.CheckForUpdatesAsync().ConfigureAwait(false);
        if (update is null)
            return false;

        // Velopack verifies each package against the SHA-256 in RELEASES over HTTPS here.
        await manager.DownloadUpdatesAsync(update, p => progress.Report(p / 100.0), cancellationToken).ConfigureAwait(false);

        _log.Info($"Update v{update.TargetFullRelease.Version} staged; it will be applied on the next restart.");
        return true;
    }

    /// <inheritdoc />
    public void ApplyPendingUpdateAndRestart()
    {
        // UpdatePendingRestart means a staged package is waiting; applying exits the process.
        if (Manager is { UpdatePendingRestart: { } pending } manager && !AdminChecker.IsAdmin())
            manager.ApplyUpdatesAndRestart(pending);
    }

    /// <inheritdoc />
    public void WaitExitThenApplyAndRestart()
    {
        if (Manager is { UpdatePendingRestart: { } pending } manager)
            manager.WaitExitThenApplyUpdates(pending, silent: true, restart: true);
    }

    /// <summary>
    /// Trims a release tag and strips one leading "v"/"V", so "v0.9.0" parses as a version.
    /// </summary>
    internal static string NormalizeTag(string? rawTag)
    {
        var tag = (rawTag ?? string.Empty).Trim();
        return tag.Length > 0 && tag[0] is 'v' or 'V' ? tag[1..] : tag;
    }

    /// <summary>
    /// True when <paramref name="tag"/> parses as a version strictly newer than the running one.
    /// </summary>
    internal static bool IsNewerVersion(string? tag, Version current) =>
        Version.TryParse(NormalizeTag(tag), out var version) && version > current;

    /// <summary>
    /// True when the startup notification should show: an update exists and this exact version
    /// was not already announced (so one version is not re-announced on every start).
    /// </summary>
    internal static bool ShouldNotify(string? lastNotifiedVersion, string? latestTag) =>
        !string.IsNullOrEmpty(latestTag) && NormalizeTag(lastNotifiedVersion) != NormalizeTag(latestTag);

    /// <summary>
    /// Reads a string property, treating a missing or null property as an empty string.
    /// </summary>
    private static string ReadString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) ? value.GetString() ?? string.Empty : string.Empty;
}
