using System.Net;
using System.Text.Json;

namespace enviro.Services;

internal sealed class UpdateChecker : IUpdateChecker
{
    internal static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    private readonly MetadataRepository _metadata;
    private readonly IAppLog _log;
    private readonly UpdateFeedProvider _feeds;
    private readonly IReleaseMetadata _releaseMetadata;
    private readonly HttpClient _client;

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

    internal static UpdateResponse ResponseFromTag(string tag, string url, string notes, Version current) =>
        new(tag, url, notes, $"{current.Major}.{current.Minor}.{current.Build}");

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

    internal static string NormalizeTag(string? rawTag)
    {
        var tag = (rawTag ?? string.Empty).Trim();
        return tag.Length > 0 && tag[0] is 'v' or 'V' ? tag[1..] : tag;
    }

    internal static bool IsNewerVersion(string? tag, Version current) =>
        Version.TryParse(NormalizeTag(tag), out var version) && version > current;

    internal static bool ShouldShowUpdate(string? ignoredTag, string? latestTag) =>
        !string.IsNullOrEmpty(latestTag) && NormalizeTag(ignoredTag) != NormalizeTag(latestTag);

    internal static bool IsSameRelease(string? recorded, Version current) =>
        Version.TryParse(recorded, out var version)
        && version.Major == current.Major
        && version.Minor == current.Minor
        && version.Build == current.Build;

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

    internal static string ReadString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;
}
