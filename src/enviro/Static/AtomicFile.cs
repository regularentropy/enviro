using System.Text;
using System.Text.Json;
using enviro.Services;

namespace enviro.Static;

internal static class AtomicFile
{
    public const long MaxFileBytes = 64 * 1024 * 1024;

    public static void WriteText(string path, string text, Encoding? encoding = null)
    {
        // Write to a unique temp file in the same directory and atomically replace target so concurrent saves never collide.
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

    public static bool IsRecoverableIo(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or ArgumentException;

    public static string DescribeFailure(string path, string reason) =>
        $"The variables could not be processed:\n{path}\n\n{reason}";

    public static string Fail(IAppLog log, string path, string reason)
    {
        log.Error($"Could not read variables from {path}: {reason}");
        return DescribeFailure(path, reason);
    }
}
