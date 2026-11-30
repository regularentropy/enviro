namespace enviro.Services;

/// <summary>
/// How much the log keeps: <see cref="Off"/> drops everything, <see cref="Errors"/> keeps only
/// failures and unhandled exceptions, <see cref="Full"/> also keeps the audit entries.
/// </summary>
internal enum LogLevel
{
    Off,
    Errors,
    Full,
}

/// <summary>
/// Single funnel for failures the app survives, for unhandled exceptions and for audit entries.
/// </summary>
internal interface IAppLog
{
    /// <summary>
    /// The log file; named to the user when an unhandled exception is reported.
    /// </summary>
    string FilePath { get; }

    /// <summary>
    /// The active level; entries below it are dropped. Defaults to <see cref="LogLevel.Full"/>
    /// and is driven by the persisted settings.
    /// </summary>
    LogLevel Level { get; set; }

    /// <summary>
    /// Appends one entry, with the exception's details when there is one.
    /// </summary>
    /// <param name="message">What failed, in one sentence. Never pass variable values here:
    /// paths, URLs and exceptions are redacted centrally by <see cref="LogRedactor"/>.</param>
    /// <param name="exception">The failure to attach, or null when there is nothing to attach.</param>
    void Error(string message, Exception? exception = null);

    /// <summary>
    /// Appends one audit entry: a noteworthy event that is not a failure, e.g. a variable that
    /// changed outside enviro.
    /// </summary>
    /// <param name="message">What happened, in one sentence. Never pass variable values here:
    /// paths, URLs and exceptions are redacted centrally by <see cref="LogRedactor"/>.</param>
    void Info(string message);
}

/// <summary>
/// Append-only text log at <c>%APPDATA%\Enviro\enviro.log</c> with one rotated backup and a size cap.
/// </summary>
/// <remarks>
/// It is written from crash handlers, so a logging failure is swallowed: the log must never
/// produce a second failure on a path that is already reporting one. Every entry is redacted
/// on the way in by <see cref="LogRedactor"/>: control characters are escaped (newlines that
/// came from logged text can never forge another entry line — only an exception block's own
/// separators start new lines), paths become placeholders, secrets in key=value pairs, URL
/// query strings and long tokens are masked, and exceptions are rendered without input-file
/// fragments.
/// </remarks>
internal sealed class AppLog : IAppLog
{
    /// <summary>
    /// Size at which the current file becomes <c>enviro.log.old</c> before the next append.
    /// </summary>
    public const long MaxBytes = 1024 * 1024;

    private readonly object _gate = new();

    /// <summary>
    /// The default location under <c>%APPDATA%</c>.
    /// </summary>
    public AppLog() : this(DefaultFilePath)
    {
    }

    /// <summary>
    /// Writes to <paramref name="filePath"/>; the seam tests use to stay off the real log file.
    /// </summary>
    /// <remarks>
    /// The path is injected rather than read from an overridden <c>APPDATA</c>/
    /// <c>XDG_CONFIG_HOME</c>: on Windows <see cref="Environment.GetFolderPath(Environment.SpecialFolder)"/>
    /// resolves the known folder from the registry, so redirecting those variables works on
    /// Linux only.
    /// </remarks>
    internal AppLog(string filePath) => FilePath = filePath;

    private static string DefaultFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Enviro", "enviro.log");

    /// <inheritdoc />
    public string FilePath { get; }

    /// <inheritdoc />
    public LogLevel Level { get; set; } = LogLevel.Full;

    /// <inheritdoc />
    public void Error(string message, Exception? exception = null) => Write(LogLevel.Errors, "ERROR", message, exception);

    /// <inheritdoc />
    public void Info(string message) => Write(LogLevel.Full, "INFO", message, null);

    /// <summary>
    /// Builds one tagged, fully redacted entry and appends it, unless the active
    /// <see cref="Level"/> drops it. The whole body is inside the
    /// try: even a redaction failure must not escape into the crash path.
    /// </summary>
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

    /// <summary>
    /// Moves the live file to <c>enviro.log.old</c> once it reaches <see cref="MaxBytes"/>.
    /// </summary>
    /// <remarks>
    /// A failed rotation is dropped on purpose: the entry is still written, so a locked or
    /// read-only backup costs the older entries rather than this one and every later one.
    /// </remarks>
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

    /// <summary>
    /// Appends the entry, falling back to rewriting the file when the append itself fails.
    /// </summary>
    private void Append(string entry)
    {
        try
        {
            File.AppendAllText(FilePath, entry);
        }
        catch (Exception)
        {
            try
            {
                File.WriteAllText(FilePath, entry);
            }
            catch (Exception)
            {
                // Logging must never break the caller, least of all the crash path.
            }
        }
    }
}
