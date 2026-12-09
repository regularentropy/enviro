namespace enviro.Services;

internal enum LogLevel
{
    Off,
    Errors,
    Full,
}

internal interface IAppLog
{
    string FilePath { get; }

    LogLevel Level { get; set; }

    void Error(string message, Exception? exception = null);

    void Info(string message);
}

internal sealed class AppLog : IAppLog
{
    public const long MaxBytes = 1024 * 1024;

    private readonly object _gate = new();

    internal AppLog(string filePath) => FilePath = filePath;

    public string FilePath { get; }

    public LogLevel Level { get; set; } = LogLevel.Full;

    public void Error(string message, Exception? exception = null) => Write(LogLevel.Errors, "ERROR", message, exception);

    public void Info(string message) => Write(LogLevel.Full, "INFO", message, null);

    private void Write(LogLevel required, string tag, string message, Exception? exception)
    {
        if (Level < required)
            return;

        try
        {
            var entry = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{tag}] {LogRedactor.Redact(message)}{Environment.NewLine}";

            if (exception is not null)
                entry += LogRedactor.RenderException(exception) + Environment.NewLine;

            lock (_gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                Rotate();
                Append(entry);
            }
        }
        catch (Exception)
        {
            // Logging must never break the caller, least of all the crash path.
        }
    }

    private void Rotate()
    {
        try
        {
            if (File.Exists(FilePath) && new FileInfo(FilePath).Length >= MaxBytes)
                File.Move(FilePath, FilePath + ".old", overwrite: true);
        }
        catch (Exception)
        {
            // The live file keeps growing past the threshold instead of the log stalling at it.
        }
    }

    private void Append(string entry)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                File.AppendAllText(FilePath, entry);
                return;
            }
            catch (Exception)
            {
                // Logging must never break the caller, least of all the crash path.
            }
        }
    }
}
