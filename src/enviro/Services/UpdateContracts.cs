namespace enviro.Services;

internal record UpdateResponse(
    string Tag,
    string LastReleaseURL,
    string ReleaseNotes,
    string CurrentVersion,
    IUpdateHandle? Handle = null);

// Installed = Velopack layout; portable = zip/unpack where updates are only announced, never staged.
internal sealed record InstallMode(bool IsInstalled);

internal enum UpdateOutcome
{
    Succeeded,

    NothingToDo,

    Elevated,

    Failed,
}

internal interface IUpdateChecker
{
    Task<UpdateResponse?> CheckForUpdatesAsync(CancellationToken cancellationToken = default);
}

internal interface IUpdateInstaller
{
    bool IsAvailable { get; }

    // False when elevated: elevated sessions never stage or apply updates.
    bool CanStage { get; }

    bool HasPendingUpdate { get; }

    string? PendingVersion { get; }

    Task<string?> DownloadAsync(UpdateResponse update, IProgress<double> progress, CancellationToken cancellationToken = default);

    UpdateOutcome ApplyAndRestart();

    bool WaitExitThenApply();

    UpdateOutcome DiscardPending();
}
