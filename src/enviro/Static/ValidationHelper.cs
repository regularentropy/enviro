namespace enviro.Static;

internal static class ValidationHelper
{
    public static bool ValidateEnvironmentVariableInput(string name, string path)
    {
        if (InputError(name, path) is { } error)
        {
            DialogHelper.ShowWarning(error, "Validation");
            return false;
        }

        return true;
    }

    public static bool IsValidEnvironmentVariableInput(string name, string path) =>
        InputError(name, path) is null;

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

    // Reject '=' (env block separator) and control chars (CR/LF would break quoted .reg lines).
    internal static bool HasInvalidNameCharacters(string name) =>
        name.Contains('=') || name.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029');

    private static bool ContainsInvalidValueCharacters(string value) => value.Contains('\0');

    public static bool IsPathList(string name, string value) =>
        string.Equals(name.Trim(), "PATH", StringComparison.OrdinalIgnoreCase)
        || value.Contains(';');

    public static IEnumerable<string> SplitPathList(string value) =>
        value.Split(';').Where(segment => !string.IsNullOrWhiteSpace(segment));

    public static string JoinPathList(IEnumerable<string> segments) =>
        string.Join(';', segments.Where(segment => !string.IsNullOrWhiteSpace(segment)));

    // Verbatim variants preserve empty segments and whitespace for the segment editor.
    public static IEnumerable<string> SplitPathListVerbatim(string value) =>
        value.Split(';');

    public static string JoinPathListVerbatim(IEnumerable<string?> segments) =>
        string.Join(';', segments.Select(segment => segment ?? string.Empty));

    public static bool IsMissingPath(string entry) => !IsValidEntry(entry);

    private static bool IsValidEntry(string path) =>
        !IsPathToDirectory(path) || IsDirectoryExist(path);

    public static bool IsExistingDirectory(string path) =>
        TryResolveFullPath(path, out var fullPath) && Directory.Exists(fullPath);

    private static bool IsDirectoryExist(string path) =>
        TryResolveFullPath(path, out var fullPath) && (Directory.Exists(fullPath) || File.Exists(fullPath));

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

    private static bool IsUncPath(string path) =>
        path.Length >= 2 && IsSlash(path[0]) && IsSlash(path[1]);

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
