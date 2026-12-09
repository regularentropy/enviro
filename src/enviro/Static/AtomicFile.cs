using System.Text;
using System.Text.Json;
using enviro.Services;

namespace enviro.Static;

/// <summary>
/// The shared file-IO plumbing of the config and variable-file services: atomic text writes,
/// the capped read, the one recoverable-IO predicate, the variable-file read cap and the
/// variable-file error envelope, so no service carries its own copy of them.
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
    /// Writes a file atomically: the text goes to a per-write temporary file next to the target
    /// (a unique name, so two instances saving at once never move each other's content) and is
    /// then moved over the target, so a failed write leaves the previous file intact. The write
    /// goes through with <c>WriteThrough</c> and a flush-to-disk, so the temporary file's content
    /// is on the storage device before the move, not still in the OS cache. A failed write's
    /// orphaned temporary file is removed best-effort.
    /// </summary>
    /// <param name="path">The file to write.</param>
    /// <param name="text">The text to write.</param>
    /// <param name="encoding">The encoding to write with; null writes UTF-8 without a BOM.</param>
    public static void WriteText(string path, string text, Encoding? encoding = null)
    {
        var tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var enc = encoding ?? new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            var preamble = enc.GetPreamble();
            var bytes = new byte[preamble.Length + enc.GetByteCount(text)];
            preamble.CopyTo(bytes, 0);
            enc.GetBytes(text, bytes.AsSpan(preamble.Length));
            using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 4096, FileOptions.WriteThrough))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(flushToDisk: true);
            }
            File.Move(tempPath, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(tempPath); } catch { /* best effort */ }
            throw;
        }
    }

    /// <summary>
    /// Reads one file whole, refusing anything over <see cref="MaxFileBytes"/>: the length check
    /// reads metadata, so it is free, and a crafted multi-gigabyte document is refused there
    /// instead of being read until the heap runs out. Recoverable IO failures become a message.
    /// </summary>
    /// <param name="log">Where read failures are recorded.</param>
    /// <param name="path">The file to read.</param>
    /// <returns>The file's bytes, or null and the user-facing message.</returns>
    public static (byte[]? Bytes, string? Error) ReadCappedBytes(IAppLog log, string path)
    {
        try
        {
            using var stream = File.OpenRead(path);

            if (stream.Length > MaxFileBytes)
                return (null, Fail(log, path, $"The file is larger than {MaxFileBytes / (1024 * 1024)} MB and was not read."));

            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            return (bytes, null);
        }
        catch (Exception ex) when (IsRecoverableIo(ex))
        {
            log.Error($"Could not read variables from {path}.", ex);
            return (null, DescribeFailure(path, ex.Message));
        }
    }

    /// <summary>
    /// Atomic <see cref="WriteText"/> with the one recoverable-IO envelope shared by the callers:
    /// a failure is logged and comes back as the user-facing message instead of an exception.
    /// </summary>
    /// <param name="log">Where write failures are recorded.</param>
    /// <param name="path">The file to write.</param>
    /// <param name="text">The text to write.</param>
    /// <param name="logPhrase">The verb phrase for the log entry, e.g. "write variables to".</param>
    /// <param name="encoding">The encoding to write with; null writes UTF-8 without a BOM.</param>
    /// <param name="createDirectory">Whether the file's folder is created when missing first.</param>
    /// <returns>Null on success, otherwise the user-facing message.</returns>
    public static string? WriteTextLogged(
        IAppLog log, string path, string text, string logPhrase, Encoding? encoding = null, bool createDirectory = false)
    {
        try
        {
            if (createDirectory && Path.GetDirectoryName(path) is { Length: > 0 } dir)
                Directory.CreateDirectory(dir);

            WriteText(path, text, encoding);
            return null;
        }
        catch (Exception ex) when (IsRecoverableIo(ex))
        {
            log.Error($"Could not {logPhrase} {path}.", ex);
            return DescribeFailure(path, ex.Message);
        }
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
