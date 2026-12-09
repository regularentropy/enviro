using System.Net;
using System.Text.Json;

namespace enviro.Services;

/// <summary>
/// Checks for updates: the Velopack feed in the installed layout, the GitHub latest-release
/// endpoint in portable mode. Staging and applying live in <see cref="IUpdateInstaller"/>, so
/// this type never mutates the installation.
/// </summary>
internal sealed class UpdateChecker : IUpdateChecker
{
    /// <summary>
    /// Upper bound for one check: the portable requests get it from the HTTP client's timeout,
    /// and the installed feed query has none of its own, so it is bounded here.
    /// </summary>
    internal static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    private readonly MetadataRepository _metadata;
    private readonly IAppLog _log;
    private readonly UpdateFeedProvider _feeds;
    private readonly IReleaseMetadata _releaseMetadata;
    private readonly HttpClient _client;

    /// <summary>
    /// Creates the checker over the real installation.
    /// </summary>
    /// <param name="metadata">Where the version, repository and API links come from.</param>
    /// <param name="log">Where an unusable release response is recorded.</param>
    /// <param name="feeds">The feed of the detected layout; null in portable mode.</param>
    /// <param name="releaseMetadata">Where the release page URL and notes come from.</param>
    /// <param name="client">The HTTP client for the portable request.</param>
    public UpdateChecker(
        MetadataRepository metadata,
        IAppLog log,
        UpdateFeedProvider feeds,
        IReleaseMetadata releaseMetadata,
        HttpClient client)
    {
        _metadata = metadata;
        _log = log;
        _feeds = feeds;
        _releaseMetadata = releaseMetadata;
        _client = client;
    }

    /// <inheritdoc />
    public async Task<UpdateResponse?> CheckForUpdatesAsync(CancellationToken cancellationToken = default)
    {
        if (_feeds.Feed is { } feed)
        {
            // The feed is the single source of truth: whatever it returns is what can be staged.
            // The Velopack client cannot be cancelled, so the wait is bounded here; a slow feed
            // must not leave the menu entry disabled for minutes. The release-metadata lookup
            // shares the same budget.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(RequestTimeout);

            var update = await feed.CheckAsync(timeout.Token).ConfigureAwait(false);

            if (update is null)
                return null;

            // Notes and URL are presentation only: on any failure (including the shared request
            // timeout) the constructed release page link is used and the notes stay empty, so
            // an already-succeeded feed check is never aborted.
            string tag;
            string url;
            string notes;

            try
            {
                (tag, url, notes) = await _releaseMetadata
                    .ForVersionAsync(update.Version, timeout.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                _log.Info($"Release metadata for v{update.Version} timed out ({ex.Message}); using the constructed release page link.");
                tag = NormalizeTag(update.Version);
                url = _metadata.ReleaseByTagLink($"v{update.Version}");
                notes = string.Empty;
            }

            return UpdateChecker.ResponseFromTag(tag, url, notes, _metadata.Version) with { Handle = update };
        }

        var json = await SendGitHubGetAsync(
            _client,
            _metadata.APILink,
            _metadata.Title,
            throwOnErrorStatus: true,
            cancellationToken).ConfigureAwait(false);

        return json is not null && UpdateChecker.ParseRelease(json, _metadata.Version, _log) is { } portable
            ? portable
            : null;
    }

    /// <summary>
    /// Builds the response for a feed-announced version.
    /// </summary>
    /// <param name="tag">The announced tag, without a leading "v".</param>
    /// <param name="url">The release page URL.</param>
    /// <param name="notes">The release notes.</param>
    /// <param name="current">The running version.</param>
    internal static UpdateResponse ResponseFromTag(string tag, string url, string notes, Version current) =>
        new(tag, url, notes, $"{current.Major}.{current.Minor}.{current.Build}");

    /// <summary>
    /// Parses a GitHub release body into an <see cref="UpdateResponse"/>. A malformed body or a
    /// non-object root means "cannot tell", not a crash: null is returned and, for invalid JSON,
    /// the failure is logged.
    /// </summary>
    /// <param name="json">The raw response body.</param>
    /// <param name="current">The running version the tag is compared against.</param>
    /// <param name="log">Where an invalid-JSON body is recorded.</param>
    /// <returns>The update response when the release is newer, null otherwise.</returns>
    internal static UpdateResponse? ParseRelease(string json, Version current, IAppLog log)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            log.Error("Update check returned a response that is not valid JSON.", ex);
            return null;
        }

        using (doc)
        {
            // Anything but an object (array, string, number) is not a release: treat it as no
            // update instead of crashing on the property lookups below.
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return null;

            if (!doc.RootElement.TryGetProperty("tag_name", out var tagElement) ||
                tagElement.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            var tag = NormalizeTag(tagElement.GetString());
            if (!IsNewerVersion(tag, current))
            {
                return null;
            }

            return new UpdateResponse(
                tag,
                ReadString(doc.RootElement, "html_url"),
                ReadString(doc.RootElement, "body"),
                $"{current.Major}.{current.Minor}.{current.Build}");
        }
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
    /// True when the startup check should show the update window: an update exists and this exact
    /// version was not ignored, so an ignored release stays quiet until a newer one appears.
    /// </summary>
    internal static bool ShouldShowUpdate(string? ignoredTag, string? latestTag) =>
        !string.IsNullOrEmpty(latestTag) && NormalizeTag(ignoredTag) != NormalizeTag(latestTag);

    /// <summary>
    /// True when a recorded version string denotes the same release as the running version,
    /// compared as a <see cref="Version"/> so a staged "1.1.0.0" still matches the 3-part
    /// display version "1.1.0" (a string comparison would silently miss it).
    /// </summary>
    internal static bool IsSameRelease(string? recorded, Version current) =>
        Version.TryParse(recorded, out var version)
        && version.Major == current.Major
        && version.Minor == current.Minor
        && version.Build == current.Build;

    /// <summary>
    /// Issues a GitHub API GET request with the application user-agent and reads the response body.
    /// </summary>
    internal static async Task<string?> SendGitHubGetAsync(
        HttpClient client,
        string url,
        string userAgent,
        bool throwOnErrorStatus,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd(userAgent);

        using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            if (throwOnErrorStatus)
            {
                throw new HttpRequestException(
                    $"Request failed: {response.ReasonPhrase}",
                    null,
                    response.StatusCode);
            }

            return null;
        }

        return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads a string property, treating a missing, null or non-string property as an empty
    /// string — a number or array where text is expected is "cannot tell", not a crash.
    /// </summary>
    internal static string ReadString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;
}
