namespace enviro.Services;

/// <summary>
/// The response from a release check, and the handle a download needs. Nothing is cached between
/// calls, so a stale check can never be staged.
/// </summary>
/// <param name="Tag">The version tag of the release, without a leading "v".</param>
/// <param name="LastReleaseURL">The URL to the release page.</param>
/// <param name="ReleaseNotes">The release notes/description.</param>
/// <param name="CurrentVersion">The installed version, in `Major.Minor.Build` form.</param>
/// <param name="Handle">The announced update a download has to reuse; null in portable mode,
/// where nothing can be staged.</param>
internal record UpdateResponse(
    string Tag,
    string LastReleaseURL,
    string ReleaseNotes,
    string CurrentVersion,
    IUpdateHandle? Handle = null);

/// <summary>
/// The detected update layout. Installed means a Velopack layout the locator recognizes:
/// no `.portable` marker beside the exe, Update.exe beside the exe or at the locator's
/// updater path, and a locator-reported installed version. Anything else (zip artifact,
/// pack directory, detection failure) is portable, where files are never replaced in place.
/// </summary>
internal sealed record InstallMode(bool IsInstalled);

/// <summary>
/// What happened when the staged update was applied or the download discarded.
/// </summary>
internal enum UpdateOutcome
{
    /// <summary>The operation took effect: the update applied, or the package was removed.</summary>
    Succeeded,

    /// <summary>There was nothing to do: nothing staged, or nothing downloaded.</summary>
    NothingToDo,

    /// <summary>The process is elevated and never applies; the update applies on a normal launch.</summary>
    Elevated,

    /// <summary>The operation failed; the failure is logged and the app keeps running.</summary>
    Failed,
}

/// <summary>
/// Checks whether an update exists. Available in every layout: the installed one asks the feed,
/// the portable one asks the GitHub latest-release endpoint.
/// </summary>
internal interface IUpdateChecker
{
    /// <summary>
    /// Checks for available updates. In the installed layout the Velopack feed is the single
    /// source of truth for "an update exists", so an announced update is always downloadable;
    /// in portable mode the GitHub latest-release endpoint is queried instead.
    /// </summary>
    /// <param name="cancellationToken">Cancels the portable GitHub request. The installed-layout
    /// feed query has no cancellation support in the Velopack client, so it — and the release
    /// metadata lookup that follows it — are bounded by the checker's own request timeout instead.</param>
    /// <returns>The announced update, or null when the running version is current (or the
    /// release data is unusable).</returns>
    /// <exception cref="HttpRequestException">Thrown when the portable request fails or the
    /// repository is unavailable.</exception>
    /// <exception cref="OperationCanceledException">Thrown when the request is cancelled or times out.</exception>
    Task<UpdateResponse?> CheckForUpdatesAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Stages, applies and discards updates. Portable mode gets the same implementation with
/// <see cref="IsAvailable"/> false, so callers never ask "can I install here?" before calling.
/// </summary>
internal interface IUpdateInstaller
{
    /// <summary>True for an installed layout; false in portable mode, where nothing can be staged.</summary>
    bool IsAvailable { get; }

    /// <summary>
    /// True when this process may stage an update: installed layout and not elevated. An
    /// elevated process never stages or applies updates — they apply on a normal launch.
    /// </summary>
    bool CanStage { get; }

    /// <summary>True when a downloaded update is staged and waits for the next restart.</summary>
    bool HasPendingUpdate { get; }

    /// <summary>The version of the staged package waiting for a restart; null when none is staged.</summary>
    string? PendingVersion { get; }

    /// <summary>
    /// Downloads and stages the package announced by <paramref name="update"/>. The package is
    /// never executed; Velopack verifies it against the SHA-256 in RELEASES over HTTPS while
    /// downloading.
    /// </summary>
    /// <param name="update">The check result whose handle identifies the package.</param>
    /// <param name="progress">Reports download progress as a fraction from 0 to 1.</param>
    /// <param name="cancellationToken">Cancels the download.</param>
    /// <returns>The staged version; null when nothing was staged (already current, or this
    /// process may not stage — the reason is logged).</returns>
    Task<string?> DownloadAsync(UpdateResponse update, IProgress<double> progress, CancellationToken cancellationToken = default);

    /// <summary>
    /// Applies the staged update and restarts the app. Exits the process on success; on failure
    /// logs the error and returns <see cref="UpdateOutcome.Failed"/>, so the app keeps running
    /// with the current version.
    /// </summary>
    UpdateOutcome ApplyAndRestart();

    /// <summary>
    /// Hands the staged update to Update.exe, which waits for this process to exit, applies
    /// the update and relaunches. The caller must exit the process right after.
    /// </summary>
    /// <returns>True when Update.exe was armed; false when there is nothing staged or arming failed.</returns>
    bool WaitExitThenApply();

    /// <summary>
    /// Removes the downloaded package(s) from the package directory, so a package that cannot be
    /// applied is not retried on every launch. Leaves the installed version untouched.
    /// </summary>
    UpdateOutcome DiscardPending();
}
