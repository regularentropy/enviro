using System.Reflection;

namespace enviro.Services;

/// <summary>
/// Repository containing metadata information about the application and its repository.
/// Provides information for update checking and about dialog.
/// </summary>
internal class MetadataRepository
{
    /// <summary>
    /// Name of the program
    /// </summary>
    public string Title { get; init; }

    /// <summary>
    /// Author of the program
    /// </summary>
    public string Author { get; init; }

    /// <summary>
    /// Copyright notice of the program, falling back to the author when the assembly has none
    /// </summary>
    public string Copyright { get; init; }

    /// <summary>
    /// Full 4-part assembly version of the program, used for version comparisons.
    /// </summary>
    public Version Version { get; init; }

    /// <summary>
    /// Version of the program in `Major.Minor.Build` form, for display only.
    /// </summary>
    public string DisplayVersion { get; init; }

    /// <summary>
    /// Link to the current repository on a hosting serices
    /// </summary>
    public string RepositoryLink { get; init; }

    /// <summary>
    /// Link to the repository's issue tracker
    /// </summary>
    public string IssuesLink { get; init; }

    /// <summary>
    /// Link to the license the program is distributed under
    /// </summary>
    public string LicenseLink { get; init; }

    /// <summary>
    /// Link to an API link
    /// </summary>
    public string APILink { get; init; }

    /// <summary>
    /// Initializes a new instance of the <see cref="MetadataRepository"/> class.
    /// Extracts metadata from the assembly attributes and constructs repository URLs.
    /// </summary>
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

    /// <summary>
    /// The API endpoint of one release tag, derived from <see cref="APILink"/> by replacing
    /// "latest" with "tags/{tag}".
    /// </summary>
    /// <param name="tag">The release tag, with its leading "v" (e.g. "v1.2.0").</param>
    public string ReleaseApiLink(string tag) => ReleaseApiLinkFor(APILink, tag);

    /// <summary>
    /// The release page of one tag, derived from <see cref="RepositoryLink"/>; the fallback
    /// when the API fetch for the release metadata fails.
    /// </summary>
    /// <param name="tag">The release tag, with its leading "v" (e.g. "v1.2.0").</param>
    public string ReleaseByTagLink(string tag) => ReleasePageLinkFor(RepositoryLink, tag);

    /// <summary>Pure form of <see cref="ReleaseApiLink"/>, kept static for tests.</summary>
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

    /// <summary>Pure form of <see cref="ReleaseByTagLink"/>, kept static for tests.</summary>
    internal static string ReleasePageLinkFor(string repositoryLink, string tag) =>
        $"{repositoryLink}/releases/tag/{tag}";
}
