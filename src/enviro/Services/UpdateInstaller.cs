using enviro.Static;

namespace enviro.Services;

/// <summary>
/// Stages, applies and discards updates through Velopack. In the portable layout there is no
/// Update.exe to apply a package, so every operation is a no-op and <see cref="IsAvailable"/> is
/// false — callers read the capability instead of asking which layout they are in.
/// </summary>
/// <param name="feeds">The feed every operation goes through; null in portable mode.</param>
/// <param name="admin">The elevation check: an elevated process never stages or applies.</param>
/// <param name="log">Where a refused staging or a failed operation is recorded.</param>
internal sealed class VelopackInstaller(UpdateFeedProvider feeds, IAdminChecker admin, IAppLog log) : IUpdateInstaller
{
    /// <inheritdoc />
    public bool IsAvailable => feeds.IsInstalled;

    /// <inheritdoc />
    public bool CanStage => feeds.IsInstalled && !admin.IsAdmin;

    /// <inheritdoc />
    public bool HasPendingUpdate => feeds.Feed?.Staged is not null;

    /// <inheritdoc />
    public string? PendingVersion => feeds.Feed?.Staged?.Version;

    /// <inheritdoc />
    public async Task<string?> DownloadAsync(
        UpdateResponse update,
        IProgress<double> progress,
        CancellationToken cancellationToken = default)
    {
        // An elevated process never stages: the update applies on the next normal launch.
        if (admin.IsAdmin)
        {
            log.Info("Update staging skipped: the process is elevated; it applies on a normal launch.");
            return null;
        }

        // Only a check announces a package, and only its handle says which one to fetch.
        if (feeds.Feed is not { } feed || update.Handle is not { } handle)
            return null;

        // Velopack verifies each package against the SHA-256 in RELEASES over HTTPS here.
        await feed.DownloadAsync(handle, progress.Report, cancellationToken).ConfigureAwait(false);

        log.Info($"Update v{handle.Version} staged; it will be applied on the next restart.");
        return handle.Version;
    }

    /// <inheritdoc />
    public UpdateOutcome ApplyAndRestart()
    {
        if (feeds.Feed is not { Staged: { } pending } feed)
            return UpdateOutcome.NothingToDo;

        if (admin.IsAdmin)
            return UpdateOutcome.Elevated;

        try
        {
            feed.ApplyAndRestart(pending);

            // ApplyAndRestart exits the process on success; reaching this line means it returned
            // without applying, which the caller reports as a failure.
            return UpdateOutcome.Failed;
        }
        catch (Exception ex)
        {
            // A failed apply must not brick-loop every startup: log and keep running the
            // current version instead of throwing out of OnShown.
            log.Error("Applying the staged update failed; continuing with the current version.", ex);
            return UpdateOutcome.Failed;
        }
    }

    /// <inheritdoc />
    public bool WaitExitThenApply()
    {
        if (feeds.Feed is not { Staged: { } pending } feed)
            return false;

        if (admin.IsAdmin)
            return false;

        try
        {
            return feed.WaitExitThenApply(pending);
        }
        catch (Exception ex)
        {
            // Update.exe could not be armed: the caller must not exit, or the staged package
            // would sit unapplied while the app is gone.
            log.Error("Handing the staged update to Update.exe failed; the app keeps running.", ex);
            return false;
        }
    }

    /// <inheritdoc />
    public UpdateOutcome DiscardPending()
    {
        if (feeds.Feed is not { } feed)
            return UpdateOutcome.NothingToDo;

        try
        {
            if (!feed.DiscardStaged())
            {
                log.Info("No downloaded update could be discarded.");
                return UpdateOutcome.NothingToDo;
            }

            log.Info("The downloaded update was discarded; nothing is applied on the next start.");
            return UpdateOutcome.Succeeded;
        }
        catch (Exception ex)
        {
            // A package that cannot be deleted keeps failing the startup apply; say so instead
            // of throwing out of the caller's error path.
            log.Error("Discarding the downloaded update failed.", ex);
            return UpdateOutcome.Failed;
        }
    }
}
