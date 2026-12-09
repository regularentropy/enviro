using System.Net;
using enviro.Services;
using Xunit;

namespace enviro.Tests.Services;

/// <summary>
/// Covers the check paths: the installed one maps the feed's version and carries the handle a
/// download needs, the portable one parses the GitHub latest release, and the release metadata
/// lookup resolves the tag and falls back to the constructed page.
/// </summary>
public class UpdateCheckerTests
{
    [Fact]
    public async Task Installed_check_maps_the_feed_version_into_the_response()
    {
        var metadata = new FakeReleaseMetadata();
        var bed = new UpdateTestBed { ReleaseMetadata = metadata };
        bed.Feed.NextUpdate = new FakeUpdateHandle("2.0.0");

        var result = await bed.Checker.CheckForUpdatesAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal("2.0.0", result.Tag);
        Assert.Equal("https://example.com/releases/tag/v2.0.0", result.LastReleaseURL);
        Assert.Equal("notes", result.ReleaseNotes);

        // The metadata lookup is keyed by the version the feed announced, and the handle the
        // download needs is the one the feed returned.
        Assert.Equal(["2.0.0"], metadata.Queried);
        Assert.Same(bed.Feed.NextUpdate, result.Handle);
    }

    [Fact]
    public async Task Installed_check_reports_no_update_when_the_feed_returns_nothing()
    {
        var metadata = new FakeReleaseMetadata();
        var bed = new UpdateTestBed { ReleaseMetadata = metadata };
        bed.Feed.NextUpdate = null;

        Assert.Null(await bed.Checker.CheckForUpdatesAsync(TestContext.Current.CancellationToken));

        // No announced version means no metadata lookup at all.
        Assert.Empty(metadata.Queried);
    }

    [Fact]
    public async Task Portable_check_maps_a_newer_release_and_carries_no_handle()
    {
        var handler = new StubHttpHandler(_ => StubHttpHandler.Json(
            """{"tag_name": "v2.0.0", "html_url": "https://example.com/r/v2.0.0", "body": "hi"}"""));
        var bed = new UpdateTestBed(installed: false) { Client = new HttpClient(handler) };

        var result = await bed.Checker.CheckForUpdatesAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal("2.0.0", result.Tag);
        Assert.Equal("https://example.com/r/v2.0.0", result.LastReleaseURL);
        Assert.Equal("hi", result.ReleaseNotes);

        // Portable never stages, so there is nothing to hand to an installer.
        Assert.Null(result.Handle);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Portable_check_surfaces_a_missing_repository()
    {
        var handler = new StubHttpHandler(_ => StubHttpHandler.Status(HttpStatusCode.NotFound));
        var bed = new UpdateTestBed(installed: false) { Client = new HttpClient(handler) };

        var failure = await Assert.ThrowsAsync<HttpRequestException>(
            () => bed.Checker.CheckForUpdatesAsync(TestContext.Current.CancellationToken));

        Assert.Equal(HttpStatusCode.NotFound, failure.StatusCode);
    }

    [Fact]
    public async Task Installed_check_uses_the_tag_the_api_reports()
    {
        // The repository may tag without the "v" prefix; the second spelling is the one that exists.
        var handler = new StubHttpHandler(request =>
            request.RequestUri!.AbsolutePath.Contains("/tags/v2.0.0", StringComparison.Ordinal)
                ? StubHttpHandler.Status(HttpStatusCode.NotFound)
                : StubHttpHandler.Json("""{"tag_name": "2.0.0", "html_url": "https://example.com/r/2.0.0", "body": "notes"}"""));

        var bed = new UpdateTestBed();
        bed.ReleaseMetadata = new GitHubReleaseMetadata(bed.Metadata, bed.Log, new HttpClient(handler));
        bed.Feed.NextUpdate = new FakeUpdateHandle("2.0.0");

        var result = await bed.Checker.CheckForUpdatesAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal("2.0.0", result.Tag);
        Assert.Equal("https://example.com/r/2.0.0", result.LastReleaseURL);

        // Both spellings were tried, in the "v" first order.
        Assert.Equal(2, handler.Requests.Count);
        Assert.Contains("/tags/v2.0.0", handler.Requests[0], StringComparison.Ordinal);
        Assert.Contains("/tags/2.0.0", handler.Requests[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Metadata_falls_back_to_the_constructed_page_when_the_api_has_no_release()
    {
        var handler = new StubHttpHandler(_ => StubHttpHandler.Status(HttpStatusCode.NotFound));
        var bed = new UpdateTestBed();
        var metadata = new GitHubReleaseMetadata(bed.Metadata, bed.Log, new HttpClient(handler));

        var (tag, url, notes) = await metadata.ForVersionAsync("2.0.0", TestContext.Current.CancellationToken);

        Assert.Equal("2.0.0", tag);
        Assert.Equal(bed.Metadata.ReleaseByTagLink("v2.0.0"), url);
        Assert.Equal(string.Empty, notes);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Metadata_logs_and_falls_back_when_the_host_is_unreachable()
    {
        var handler = new StubHttpHandler(_ => throw new HttpRequestException("no such host"));
        var bed = new UpdateTestBed();
        var metadata = new GitHubReleaseMetadata(bed.Metadata, bed.Log, new HttpClient(handler));

        var (tag, url, notes) = await metadata.ForVersionAsync("2.0.0", TestContext.Current.CancellationToken);

        Assert.Equal("2.0.0", tag);
        Assert.Equal(bed.Metadata.ReleaseByTagLink("v2.0.0"), url);
        Assert.Equal(string.Empty, notes);

        // An unreachable host is not asked for the second spelling, and the fallback is logged.
        Assert.Single(handler.Requests);
        Assert.Contains(bed.Log.Infos, entry => entry.Contains("unavailable", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("v1.2.0", "1.2.0")]
    [InlineData("V1.2.0", "1.2.0")]
    [InlineData(" 1.2.0 ", "1.2.0")]
    [InlineData("1.2.0", "1.2.0")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void NormalizeTag_trims_and_strips_one_leading_v(string? raw, string expected) =>
        Assert.Equal(expected, UpdateChecker.NormalizeTag(raw));

    [Theory]
    [InlineData("v1.0.2", "1.0.1", true)]
    [InlineData("1.0.2", "1.0.1", true)]
    [InlineData("1.0.1", "1.0.1", false)]
    [InlineData("v1.0.0", "1.0.1", false)]
    [InlineData("not-a-version", "1.0.1", false)]
    [InlineData(null, "1.0.1", false)]
    public void IsNewerVersion_compares_against_the_running_version(string? tag, string current, bool expected) =>
        Assert.Equal(expected, UpdateChecker.IsNewerVersion(tag, new Version(current)));

    [Theory]
    // The running version keeps its Revision, so a 3-part tag is never "newer" than the same
    // 4-part version, and only a strictly greater 4-part tag counts.
    [InlineData("v1.1.0.0", "1.1.0.0", false)]
    [InlineData("v1.1.0.1", "1.1.0.0", true)]
    [InlineData("1.1.0", "1.1.0", false)]
    [InlineData("v1.1.0", "1.1.0.0", false)]
    public void IsNewerVersion_handles_four_part_versions(string? tag, string current, bool expected) =>
        Assert.Equal(expected, UpdateChecker.IsNewerVersion(tag, new Version(current)));

    [Fact]
    public void ParseRelease_returns_the_response_for_a_newer_release()
    {
        const string json = """{"tag_name": "v1.2.0", "html_url": "https://example.com/releases/v1.2.0", "body": "notes here"}""";

        var response = UpdateChecker.ParseRelease(json, new Version(1, 1, 0, 0), new FakeLog());

        Assert.NotNull(response);
        Assert.Equal("1.2.0", response.Tag);
        Assert.Equal("https://example.com/releases/v1.2.0", response.LastReleaseURL);
        Assert.Equal("notes here", response.ReleaseNotes);
        // The display form stays Major.Minor.Build even though the comparison uses 4 parts.
        Assert.Equal("1.1.0", response.CurrentVersion);
    }

    [Fact]
    public void ParseRelease_returns_null_and_logs_once_for_malformed_json()
    {
        var log = new FakeLog();

        Assert.Null(UpdateChecker.ParseRelease("{ not json", new Version(1, 1, 0, 0), log));

        Assert.Single(log.Entries);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("\"just a string\"")]
    [InlineData("42")]
    [InlineData("true")]
    public void ParseRelease_returns_null_without_throwing_for_a_non_object_root(string json)
    {
        var log = new FakeLog();

        Assert.Null(UpdateChecker.ParseRelease(json, new Version(1, 1, 0, 0), log));

        Assert.Empty(log.Entries);
    }

    [Fact]
    public void ParseRelease_returns_null_when_tag_name_is_missing() =>
        Assert.Null(UpdateChecker.ParseRelease("{}", new Version(1, 1, 0, 0), new FakeLog()));

    [Theory]
    [InlineData("{\"tag_name\": 123}")]
    [InlineData("{\"tag_name\": null}")]
    [InlineData("{\"tag_name\": [\"1.2.0\"]}")]
    public void ParseRelease_returns_null_for_a_non_string_tag_name(string json) =>
        Assert.Null(UpdateChecker.ParseRelease(json, new Version(1, 1, 0, 0), new FakeLog()));

    [Theory]
    [InlineData("v1.1.0")]
    [InlineData("v1.0.9")]
    [InlineData("not-a-version")]
    public void ParseRelease_returns_null_when_the_tag_is_not_newer(string tag)
    {
        var json = $$"""{"tag_name": "{{tag}}"}""";

        Assert.Null(UpdateChecker.ParseRelease(json, new Version(1, 1, 0, 0), new FakeLog()));
    }

    [Theory]
    [InlineData("{\"tag_name\": \"v1.2.0\"}")]
    [InlineData("{\"tag_name\": \"v1.2.0\", \"html_url\": null, \"body\": null}")]
    [InlineData("{\"tag_name\": \"v1.2.0\", \"html_url\": 42, \"body\": [\"x\"]}")]
    public void ParseRelease_treats_missing_or_null_fields_as_empty_strings(string json)
    {
        var response = UpdateChecker.ParseRelease(json, new Version(1, 1, 0, 0), new FakeLog());

        Assert.NotNull(response);
        Assert.Equal(string.Empty, response.LastReleaseURL);
        Assert.Equal(string.Empty, response.ReleaseNotes);
    }

    [Fact]
    public void ShouldShowUpdate_is_false_for_the_ignored_tag()
    {
        Assert.False(UpdateChecker.ShouldShowUpdate("1.0.2", "v1.0.2"));
        Assert.False(UpdateChecker.ShouldShowUpdate("v1.0.2", "1.0.2"));
    }

    [Fact]
    public void ShouldShowUpdate_is_true_for_a_new_tag_or_when_nothing_is_ignored()
    {
        Assert.True(UpdateChecker.ShouldShowUpdate(null, "1.0.2"));
        Assert.True(UpdateChecker.ShouldShowUpdate("1.0.1", "v1.0.2"));
    }

    [Fact]
    public void ShouldShowUpdate_is_false_without_a_latest_tag()
    {
        // No update found: there is nothing to show, whatever was ignored before.
        Assert.False(UpdateChecker.ShouldShowUpdate(null, null));
        Assert.False(UpdateChecker.ShouldShowUpdate("1.0.2", ""));
    }

    [Fact]
    public void An_ignored_tag_stays_quiet_until_a_newer_release_appears()
    {
        // The ignore is per release: it survives any running version, and only a new tag speaks up.
        Assert.False(UpdateChecker.ShouldShowUpdate("1.2.0", "v1.2.0"));
        Assert.True(UpdateChecker.ShouldShowUpdate("1.2.0", "v1.3.0"));
    }

    [Theory]
    [InlineData("1.1.0", true)]
    [InlineData("1.1.0.0", true)]
    [InlineData("1.2.0", false)]
    [InlineData("1.1.1", false)]
    [InlineData("not-a-version", false)]
    [InlineData(null, false)]
    public void IsSameRelease_matches_regardless_of_a_fourth_version_component(string? recorded, bool expected) =>
        Assert.Equal(expected, UpdateChecker.IsSameRelease(recorded, new Version(1, 1, 0, 0)));

    [Fact]
    public void ReleasePageLinkFor_builds_the_release_page_url_of_a_tag() =>
        Assert.Equal(
            "https://github.com/regularentropy/enviro/releases/tag/v1.2.0",
            MetadataRepository.ReleasePageLinkFor("https://github.com/regularentropy/enviro", "v1.2.0"));

    [Fact]
    public void ReleaseApiLinkFor_replaces_latest_with_the_tag() =>
        Assert.Equal(
            "https://api.github.com/repos/regularentropy/enviro/releases/tags/v1.2.0",
            MetadataRepository.ReleaseApiLinkFor("https://api.github.com/repos/regularentropy/enviro/releases/latest", "v1.2.0"));

    [Fact]
    public void ResponseFromTag_builds_the_response_with_a_three_part_current_version()
    {
        var response = UpdateChecker.ResponseFromTag(
            "1.2.0",
            "https://github.com/regularentropy/enviro/releases/tag/v1.2.0",
            "notes",
            new Version(1, 1, 0, 0));

        Assert.Equal("1.2.0", response.Tag);
        Assert.Equal("https://github.com/regularentropy/enviro/releases/tag/v1.2.0", response.LastReleaseURL);
        Assert.Equal("notes", response.ReleaseNotes);
        Assert.Equal("1.1.0", response.CurrentVersion);
    }

    [Fact]
    public async Task Installed_check_bounds_the_metadata_lookup_with_the_same_timeout()
    {
        var metadata = new FakeReleaseMetadata();
        var bed = new UpdateTestBed { ReleaseMetadata = metadata };
        bed.Feed.NextUpdate = new FakeUpdateHandle("2.0.0");
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        await bed.Checker.CheckForUpdatesAsync(caller.Token);

        // The lookup must run under the checker's linked timeout token, not the raw caller
        // token: two tag spellings against the shared 10 s client could otherwise take ~30 s
        // with the menu entry disabled.
        Assert.NotEqual(caller.Token, metadata.LastToken);
    }
}
