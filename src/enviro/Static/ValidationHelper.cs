namespace enviro.Static;

/// <summary>
/// Static helper class for validating environmental variable input.
/// </summary>
internal static class ValidationHelper
{
    /// <summary>
    /// Validates that both name and path are not empty or whitespace, and that neither holds a forbidden character.
    /// Displays a warning dialog if validation fails.
    /// </summary>
    /// <param name="name">The environmental variable name to validate.</param>
    /// <param name="path">The environmental variable path to validate.</param>
    /// <returns>True if both name and path are valid, false otherwise.</returns>
    public static bool ValidateEnvironmentVariableInput(string name, string path)
    {
        if (InputError(name, path) is { } error)
        {
            DialogHelper.ShowWarning(error, "Validation");
            return false;
        }

        return true;
    }

    /// <summary>
    /// Silent version of <see cref="ValidateEnvironmentVariableInput"/>; same rules, no dialog.
    /// </summary>
    /// <param name="name">The environmental variable name to check.</param>
    /// <param name="path">The environmental variable path to check.</param>
    /// <returns>True if the input may be submitted, false otherwise.</returns>
    public static bool IsValidEnvironmentVariableInput(string name, string path) =>
        InputError(name, path) is null;

    /// <summary>
    /// The same rules as <see cref="ValidateEnvironmentVariableInput"/>, but returns why the input
    /// is rejected instead of showing a dialog, so a form can show the reason inline.
    /// </summary>
    /// <param name="name">The environmental variable name to check.</param>
    /// <param name="path">The environmental variable path to check.</param>
    /// <returns>The rejection message, or null when the input is valid.</returns>
    public static string? InputError(string name, string path)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(path))
            return "Name and value cannot be empty or consist only of spaces.";

        if (HasInvalidNameCharacters(name))
            return "Name cannot contain '=' or a control character.";

        if (ContainsInvalidValueCharacters(path))
            return "Value cannot contain a null character.";

        return null;
    }

    /// <summary>
    /// Checks a variable name for characters Windows cannot accept: '=' separates name from value in the
    /// environment block (.NET throws on it), and a control character — above all CR/LF — would break the
    /// name into physical lines in a .reg export and could smuggle a section header into it.
    /// </summary>
    /// <param name="name">The name to check.</param>
    /// <returns>True if the name contains a forbidden character, false otherwise.</returns>
    internal static bool HasInvalidNameCharacters(string name) =>
        name.Contains('=') || name.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029');

    /// <summary>
    /// Checks a variable value for characters Windows cannot accept. Only NUL is forbidden; '=', ';', quotes
    /// and the shell metacharacters are legal inside a value.
    /// </summary>
    /// <param name="value">The value to check.</param>
    /// <returns>True if the value contains a forbidden character, false otherwise.</returns>
    private static bool ContainsInvalidValueCharacters(string value) => value.Contains('\0');

    /// <summary>
    /// Whether a variable is worth editing as a <c>;</c>-separated list of entries: its name is
    /// <c>PATH</c> (case-insensitive) or its value already contains a separator.
    /// </summary>
    /// <param name="name">The variable name.</param>
    /// <param name="value">The variable value.</param>
    /// <returns>True when the segment editor applies.</returns>
    public static bool IsPathList(string name, string value) =>
        string.Equals(name.Trim(), "PATH", StringComparison.OrdinalIgnoreCase)
        || value.Contains(';');

    /// <summary>
    /// Splits a value into its <c>;</c>-separated entries, dropping blank ones.
    /// </summary>
    /// <param name="value">The variable value to split.</param>
    /// <returns>The non-blank segments, in order.</returns>
    public static IEnumerable<string> SplitPathList(string value) =>
        value.Split(';').Where(segment => !string.IsNullOrWhiteSpace(segment));

    /// <summary>
    /// Joins entries into a <c>;</c>-separated value, dropping blank ones.
    /// </summary>
    /// <param name="segments">The entries to join.</param>
    /// <returns>The joined value.</returns>
    public static string JoinPathList(IEnumerable<string> segments) =>
        string.Join(';', segments.Where(segment => !string.IsNullOrWhiteSpace(segment)));

    /// <summary>
    /// Splits a value into its <c>;</c>-separated entries exactly as written: every piece is
    /// kept, including empty ones, and no segment is trimmed — <c>"C:\a;;C:\b;"</c> yields
    /// <c>"C:\a"</c>, <c>""</c>, <c>"C:\b"</c>, <c>""</c>. Unlike <see cref="SplitPathList"/> this
    /// never drops or alters a segment, so together with <see cref="JoinPathListVerbatim"/> it
    /// round-trips any value: split then join returns the original string unchanged.
    /// </summary>
    /// <param name="value">The variable value to split.</param>
    /// <returns>Every segment, in order, including empty ones.</returns>
    public static IEnumerable<string> SplitPathListVerbatim(string value) =>
        value.Split(';');

    /// <summary>
    /// Joins entries into a <c>;</c>-separated value exactly as given: blank entries are kept
    /// and no segment is trimmed — <c>["C:\a", "", "C:\b", ""]</c> yields <c>"C:\a;;C:\b;"</c>.
    /// Unlike <see cref="JoinPathList"/> this never drops or alters a segment, so together with
    /// <see cref="SplitPathListVerbatim"/> it round-trips any value: split then join returns the
    /// original string unchanged. A null entry joins as empty.
    /// </summary>
    /// <param name="segments">The entries to join.</param>
    /// <returns>The joined value, with every segment kept verbatim.</returns>
    public static string JoinPathListVerbatim(IEnumerable<string?> segments) =>
        string.Join(';', segments.Select(segment => segment ?? string.Empty));

    /// <summary>
    /// Checks whether a single <c>;</c>-separated segment points at a missing location.
    /// The segment must already be expanded; non-path text is never missing.
    /// </summary>
    /// <param name="entry">The expanded segment to check.</param>
    /// <returns>True when the segment looks like a path but does not exist.</returns>
    public static bool IsMissingPath(string entry) => !IsValidEntry(entry);

    /// <summary>
    /// Validating entry (whether the variable has corrupted path or a simple text)
    /// </summary>
    /// <param name="path">The already expanded segment to check.</param>
    /// <returns>True when the segment is not a missing path.</returns>
    private static bool IsValidEntry(string path) =>
        !IsPathToDirectory(path) || IsDirectoryExist(path);

    /// <summary>
    /// Tells a folder from a file for a location the caller already knows exists; a path that cannot
    /// be resolved is not a folder.
    /// </summary>
    /// <param name="path">A path that <see cref="IsDirectoryExist"/> reported as existing.</param>
    /// <returns>True for a directory, false for a file or an unresolvable path.</returns>
    public static bool IsExistingDirectory(string path) =>
        TryResolveFullPath(path, out var fullPath) && Directory.Exists(fullPath);

    /// <summary>
    /// Check if the directory or file exists inside the given path
    /// </summary>
    /// <param name="path"></param>
    /// <returns>True if directory exists</returns>
    private static bool IsDirectoryExist(string path) =>
        TryResolveFullPath(path, out var fullPath) && (Directory.Exists(fullPath) || File.Exists(fullPath));

    /// <summary>
    /// Resolves a path to its full form, treating a malformed path as one that cannot point anywhere.
    /// A network (UNC) path resolves to nothing, so an existence check never probes the network.
    /// </summary>
    /// <param name="path">The path to resolve.</param>
    /// <param name="fullPath">The resolved path, empty when resolution failed.</param>
    /// <returns>True when the path could be resolved to a local location.</returns>
    private static bool TryResolveFullPath(string path, out string fullPath)
    {
        try
        {
            fullPath = Path.GetFullPath(path);

            // GetFullPath normalises "//host/share" to "\\host\share"; refuse the UNC root so no
            // Directory.Exists/File.Exists ever reaches the network — SMB would authenticate to
            // the named host and disclose the user's NTLM hash.
            if (fullPath.StartsWith(@"\\", StringComparison.Ordinal))
            {
                fullPath = string.Empty;
                return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            fullPath = string.Empty;
            return false;
        }
    }

    private static bool IsSlash(char c) => c is '\\' or '/';

    /// <summary>
    /// Whether the path is a UNC network path (<c>\\host\share</c>, in any slash or mixed-slash
    /// style). Such a path is never probed for existence: the probe would open an SMB session to
    /// the named host.
    /// </summary>
    /// <param name="path">The path as written.</param>
    /// <returns>True when the path names a network share.</returns>
    private static bool IsUncPath(string path) =>
        path.Length >= 2 && IsSlash(path[0]) && IsSlash(path[1]);

    /// <summary>
    /// Checks whether the given string is a fully qualified local directory path. Network (UNC)
    /// paths and <c>/</c>-prefixed flags (e.g. <c>/MP /W4</c>) are not local directory paths here.
    /// </summary>
    /// <param name="path"></param>
    /// <returns>True if is the path</returns>
    public static bool IsPathToDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        // A UNC root (\\host\share, //host/share, \/host\share, /\host\share) names a network
        // share, never a local folder; treat it as simple text so the scan never opens SMB.
        if (IsUncPath(path))
            return false;

        // Require a fully qualified local path (e.g. C:\...) rather than Path.IsPathRooted, which
        // also matches single-slash strings like compiler flags (/MP /W4).
        return Path.IsPathFullyQualified(path);
    }
}
