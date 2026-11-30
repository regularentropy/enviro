using System.Net;

namespace enviro.Tests;

/// <summary>
/// An HTTP handler that answers from a delegate, so the portable check and the release-metadata
/// lookup can be tested without a network. Every request URI is recorded, so a test can see which
/// spellings were tried.
/// </summary>
internal sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    /// <summary>The request URIs this handler saw, in order.</summary>
    public List<string> Requests { get; } = [];

    /// <summary>Builds a JSON response with the given body.</summary>
    /// <param name="json">The response body.</param>
    public static HttpResponseMessage Json(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };

    /// <summary>Builds an empty response with the given status.</summary>
    /// <param name="status">The status code to return.</param>
    public static HttpResponseMessage Status(HttpStatusCode status) => new(status);

    /// <inheritdoc />
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request.RequestUri?.AbsoluteUri ?? string.Empty);
        return Task.FromResult(respond(request));
    }
}
