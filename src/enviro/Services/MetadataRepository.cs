using System.Reflection;

namespace enviro.Services;

internal class MetadataRepository
{
    public string Title { get; init; }

    public string Author { get; init; }

    public string Copyright { get; init; }

    public Version Version { get; init; }

    public string DisplayVersion { get; init; }

    public string RepositoryLink { get; init; }

    public string IssuesLink { get; init; }

    public string LicenseLink { get; init; }

    public string APILink { get; init; }

    public MetadataRepository()
    {
        var assembly = Assembly.GetExecutingAssembly();

        Title = assembly.GetName().Name;
        Author = assembly.GetCustomAttribute<AssemblyCompanyAttribute>().Company;
        Copyright = assembly.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright is { Length: > 0 } copyright
            ? copyright
            : Author;
        // Keep the full 4-part version for comparisons (dropping Revision made "1.1.0.0" look
        // older than a "1.1.0" tag); the 3-part form is kept separately for display.
        Version = assembly.GetName().Version ?? new Version(0, 0, 0, 0);
        DisplayVersion = $"{Version.Major}.{Version.Minor}.{Version.Build}";

        RepositoryLink = $"https://github.com/{Author}/{Title}";
        IssuesLink = $"{RepositoryLink}/issues";
        LicenseLink = "https://www.gnu.org/licenses/gpl-3.0";
        APILink = $"https://api.github.com/repos/{Author}/{Title}/releases/latest";
    }

    public string ReleaseApiLink(string tag) => ReleaseApiLinkFor(APILink, tag);

    public string ReleaseByTagLink(string tag) => ReleasePageLinkFor(RepositoryLink, tag);

    internal static string ReleaseApiLinkFor(string apiLink, string tag)
    {
        // The link points at the "latest" endpoint; the tag endpoint hangs off its "/releases"
        // parent. Trimming that suffix by name keeps a different link shape from corrupting the
        // result, which slicing a fixed number of characters silently would.
        const string latest = "/latest";
        var releases = apiLink.EndsWith(latest, StringComparison.OrdinalIgnoreCase)
            ? apiLink[..^latest.Length]
            : apiLink.TrimEnd('/');

        return $"{releases}/tags/{tag}";
    }

    internal static string ReleasePageLinkFor(string repositoryLink, string tag) =>
        $"{repositoryLink}/releases/tag/{tag}";
}
