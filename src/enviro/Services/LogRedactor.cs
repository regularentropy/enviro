using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace enviro.Services;

/// <summary>
/// Central redactor applied to everything that reaches the log: both the message and the
/// rendered exception. Call sites must not pre-redact — they never pass variable values;
/// paths, URLs and exception text are scrubbed here, in one place.
/// </summary>
internal static class LogRedactor
{
    /// <summary>
    /// Hard cap on one redacted record, so a single huge message (e.g. a dumped file
    /// content inside an exception message) cannot flood the log.
    /// </summary>
    public const int MaxEntryLength = 4000;

    private const int MaxExceptionDepth = 3;
    private const int MaxStackLines = 20;

    /// <summary>
    /// "key=value" / "key": "value" pairs whose key is sensitive. The key stays readable,
    /// the value becomes <c>***</c>. Covers both <c>password=hunter2</c> and JSON-style
    /// <c>"api_key": "sk-..."</c>, quoted multi-word values, and auth scheme + token
    /// (e.g. <c>Authorization: Bearer abc123</c> masks scheme and token together).
    /// </summary>
    private static readonly Regex SensitivePairRegex = new(
        @"(?<q1>[""']?)(?<key>\b(?:pass(?:word|wd)?|pwd|secret|token|api[-_]?key|access[-_]?key|auth(?:orization)?|credentials?|client[-_]?secret|private[-_]?key)\b)(?<q2>[""']?)(?<sep>\s*[=:]\s*)(?<val>""[^""]*""|'[^']*'|(?:Bearer|Basic|Digest|Token)\s+[^""'\s,;&}]+|[^""'\s,;&}]+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.ExplicitCapture);

    /// <summary>
    /// Query string of an URL: scheme, host and path stay visible, everything after
    /// <c>?</c> is masked (tokens and other secrets travel in query strings).
    /// </summary>
    private static readonly Regex UrlQueryRegex = new(
        @"(?<pre>\bhttps?://[^\s?]+)\?[^\s]*",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.ExplicitCapture);

    /// <summary>
    /// Long runs (≥ 32 chars) over the base64url/hex alphabet — API tokens, keys, hashes.
    /// </summary>
    private static readonly Regex LongTokenRegex = new(
        @"\b[A-Za-z0-9_\-]{32,}\b",
        RegexOptions.Compiled);

    /// <summary>
    /// Well-known folders become placeholders, so the user's name and machine layout
    /// never reach the log. Longest path first, so nested roots win over their parents.
    /// </summary>
    private static readonly (string Path, string Placeholder)[] SpecialFolders = BuildSpecialFolders();

    /// <summary>
    /// Redacts one record: control characters are escaped (one entry stays one physical
    /// line), well-known paths become placeholders, sensitive key=value pairs and URL
    /// query strings are masked, long high-entropy tokens are masked, and the result is
    /// capped at <see cref="MaxEntryLength"/>.
    /// </summary>
    public static string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        var s = EscapeControlChars(text);

        foreach (var (path, placeholder) in SpecialFolders)
            s = s.Replace(path, placeholder, StringComparison.OrdinalIgnoreCase);

        s = SensitivePairRegex.Replace(s, m =>
        {
            var val = m.Groups["val"].Value;
            var masked = val.Length > 0 && val[0] is '"' or '\'' ? $"{val[0]}***{val[0]}" : "***";
            return m.Groups["q1"].Value + m.Groups["key"].Value + m.Groups["q2"].Value +
                   m.Groups["sep"].Value + masked;
        });

        s = UrlQueryRegex.Replace(s, m => m.Groups["pre"].Value + "?<redacted>");

        s = LongTokenRegex.Replace(s, "***");

        if (s.Length > MaxEntryLength)
            s = s.Substring(0, MaxEntryLength) + "…<truncated>";

        return s;
    }

    /// <summary>
    /// Renders an exception safely: <c>Type.FullName: message</c> with the message redacted,
    /// a redacted stack trace (≤ <see cref="MaxStackLines"/> lines) and inner exceptions
    /// recursively up to <see cref="MaxExceptionDepth"/>. <see cref="JsonException"/> is
    /// rendered structurally only (line/byte/path) — its <see cref="Exception.Message"/>
    /// embeds a fragment of the input file, which may contain secrets.
    /// </summary>
    public static string RenderException(Exception exception)
    {
        var sb = new StringBuilder();
        Append(sb, exception, depth: 0);
        return sb.ToString();
    }

    private static void Append(StringBuilder sb, Exception exception, int depth)
    {
        if (exception is JsonException json)
        {
            // Structural fields only: Message is deliberately skipped, it quotes the input.
            sb.Append(json.GetType().FullName)
                .Append(": line ").Append(json.LineNumber ?? 0)
                .Append(", byte ").Append(json.BytePositionInLine ?? 0)
                .Append(", path ").Append(Redact(json.Path));
        }
        else
        {
            sb.Append(exception.GetType().FullName).Append(": ").Append(Redact(exception.Message));
        }

        if (!string.IsNullOrWhiteSpace(exception.StackTrace))
        {
            var lines = exception.StackTrace.Split('\n')
                .Select(l => l.TrimEnd('\r'))
                .Where(l => l.Length > 0)
                .Take(MaxStackLines);

            foreach (var line in lines)
                sb.Append(Environment.NewLine).Append("   ").Append(Redact(line));
        }

        if (exception.InnerException is { } inner && depth < MaxExceptionDepth)
        {
            sb.Append(Environment.NewLine).Append(" ---> ");
            Append(sb, inner, depth + 1);
            sb.Append(Environment.NewLine).Append("   --- End of inner exception ---");
        }
    }

    /// <summary>
    /// Escapes C0/C1 control characters and DEL as <c>\uXXXX</c>, so one entry always stays
    /// one physical line: logged text cannot forge additional log lines.
    /// </summary>
    private static string EscapeControlChars(string text)
    {
        var first = IndexOfEscapable(text);
        if (first < 0)
            return text;

        var sb = new StringBuilder(text.Length + 16);
        sb.Append(text, 0, first);

        for (var i = first; i < text.Length; i++)
        {
            var c = text[i];
            if (NeedsEscape(c))
                sb.Append("\\u").Append(((int)c).ToString("x4"));
            else
                sb.Append(c);
        }

        return sb.ToString();
    }

    private static int IndexOfEscapable(string text)
    {
        for (var i = 0; i < text.Length; i++)
            if (NeedsEscape(text[i]))
                return i;
        return -1;
    }

    private static bool NeedsEscape(char c) =>
        c < ' ' || c == '\u007F' || (c >= '\u0080' && c <= '\u009F');

    private static (string Path, string Placeholder)[] BuildSpecialFolders()
    {
        var map = new (Environment.SpecialFolder Folder, string Placeholder)[]
        {
            (Environment.SpecialFolder.UserProfile, "%USERPROFILE%"),
            (Environment.SpecialFolder.LocalApplicationData, "%LOCALAPPDATA%"),
            (Environment.SpecialFolder.ApplicationData, "%APPDATA%"),
            (Environment.SpecialFolder.CommonApplicationData, "%PROGRAMDATA%"),
            (Environment.SpecialFolder.ProgramFiles, "%PROGRAMFILES%"),
            (Environment.SpecialFolder.Windows, "%WINDIR%"),
        };

        var folders = new List<(string Path, string Placeholder)>();

        foreach (var (folder, placeholder) in map)
            folders.Add((Environment.GetFolderPath(folder), placeholder));

        folders.Add((Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar), "%TEMP%"));

        return folders
            .Where(m => m.Path.Length > 0)
            .OrderByDescending(m => m.Path.Length)
            .ToArray();
    }
}
