using System.Text;
using System.Text.Json;
using enviro.Services;

namespace enviro.Static;

/// <summary>
/// The shared file-IO plumbing of the config and variable-file services: atomic text writes,
/// the one recoverable-IO predicate, the variable-file read cap and the variable-file error
/// envelope, so no service carries its own copy of them.
/// </summary>
internal static class AtomicFile
{
    /// <summary>
    /// Upper bound on the size of a variable file a <c>Read</c> will parse, shared by the JSON
    /// and the .reg reader. The length check reads metadata, so it is free; a crafted
    /// multi-gigabyte document is refused there instead of being deserialised until the heap
    /// runs out. Real exports stay far below it (a 100k-entry file is about 3 MB).
    /// </summary>
    public const long MaxFileBytes = 64 * 1024 * 1024;

    /// <summary>
    /// Writes a file atomically: the text goes to <c>path + ".tmp"</c> first and is then moved
    /// over the target, so a failed write leaves the previous file intact.
    /// </summary>
    /// <param name="path">The file to write.</param>
    /// <param name="text">The text to write.</param>
    /// <param name="encoding">The encoding to write with; null writes UTF-8 without a BOM.</param>
    public static void WriteText(string path, string text, Encoding? encoding = null)
    {
        var tempPath = path + ".tmp";
        File.WriteAllText(tempPath, text, encoding ?? new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(tempPath, path, overwrite: true);
    }

    /// <summary>
    /// The one predicate that decides whether a file operation failed in a recoverable way:
    /// an IO or access failure, a malformed path, or a JSON format error. The variable-file
    /// readers already treated all of these as a message instead of a crash, so the config
    /// reader shares the same union.
    /// </summary>
    /// <param name="ex">The exception a file operation threw.</param>
    /// <returns>True when the failure is recoverable and becomes a user-facing message.</returns>
    public static bool IsRecoverableIo(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or ArgumentException;

    /// <summary>
    /// Builds the one error message the shell shows for a variable file, naming the file.
    /// </summary>
    /// <param name="path">The file involved.</param>
    /// <param name="reason">Why the operation failed.</param>
    /// <returns>The user-facing message.</returns>
    public static string DescribeFailure(string path, string reason) =>
        $"The variables could not be processed:\n{path}\n\n{reason}";

    /// <summary>
    /// Records a format failure that has no exception behind it and builds the message for it.
    /// </summary>
    /// <param name="log">Where the failure is recorded.</param>
    /// <param name="path">The file that was read.</param>
    /// <param name="reason">The user-facing reason.</param>
    /// <returns>The message to show.</returns>
    public static string Fail(IAppLog log, string path, string reason)
    {
        log.Error($"Could not read variables from {path}: {reason}");
        return DescribeFailure(path, reason);
    }
}
