using enviro.Models;
using enviro.Static;
using System.ComponentModel;
using System.Text.Json;

namespace enviro.Services;

internal interface IConfigService
{
    ConfigModel Config { get; }
    bool IsDirty { get; }

    event EventHandler<string>? SaveFailed;

    void Init();
    void Save();
}

internal class ConfigService : IConfigService
{
    public bool IsDirty { get; private set; } = false;

    public ConfigModel Config { get; private set; } = new();

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly IAppLog _log;

    private readonly string ConfigPath;

    private readonly string LegacyConfigPath;

    public event EventHandler<string>? SaveFailed;

    public ConfigService(IAppLog log) : this(log, null)
    {
    }

    internal ConfigService(IAppLog log, string? configPath, string? legacyPath = null)
    {
        _log = log;

        var baseDirectory = AppContext.BaseDirectory;
        var portable = configPath is null && Program.IsPortableLayout(baseDirectory);

        ConfigPath = configPath ?? StoragePaths.ConfigFile(baseDirectory, portable);
        LegacyConfigPath = legacyPath ?? (portable
            ? Path.Combine(StoragePaths.AppDataFolder, StoragePaths.ConfigFileName)
            : Path.Combine(baseDirectory, StoragePaths.ConfigFileName));

        Init();
    }

    public void Init()
    {
        var loaded = Load(ConfigPath);
        var migrated = false;

        // First run at the new location: adopt the old file once, and let the next save move it.
        if (loaded is null && !File.Exists(ConfigPath))
        {
            loaded = Load(LegacyConfigPath);
            migrated = loaded is not null;
        }

        IsDirty = loaded is null || migrated;
        Config = loaded ?? new ConfigModel { EnableCorruptedValidation = true };

        ApplyLogLevel();
        Config.PropertyChanged += OnConfigChanged;
    }

    public void Save()
    {
        // The folder need not exist yet, and the log must not be what creates it.
        var error = AtomicFile.WriteTextLogged(
            _log, ConfigPath, JsonSerializer.Serialize(Config, JsonOptions),
            "save settings to", createDirectory: true);

        if (error is not null)
        {
            // Settings are not worth crashing the app on exit; the previous file stays intact.
            // One non-modal notice, so a failed save is not silent; the surface decides how to show it.
            SaveFailed?.Invoke(this, "Settings could not be saved; changes apply to this session only.");
            return;
        }

        // The file now matches the model, so the exit hook must not rewrite it needlessly.
        IsDirty = false;
    }

    private ConfigModel? Load(string path)
    {
        try
        {
            using var openStream = File.OpenRead(path);
            return JsonSerializer.Deserialize<ConfigModel>(openStream);
        }
        catch (Exception ex) when (AtomicFile.IsRecoverableIo(ex))
        {
            // A missing file or missing parent folder is the ordinary first run; anything else
            // (including a regular file blocking the parent path) is worth an entry.
            var missingOnFirstRun = ex is FileNotFoundException
                || (ex is DirectoryNotFoundException && !File.Exists(Path.GetDirectoryName(path)));

            if (!missingOnFirstRun)
                _log.Error($"Could not read settings from {path}; using defaults.", ex);

            return null;
        }
    }

    private void OnConfigChanged(object? sender, PropertyChangedEventArgs e)
    {
        IsDirty = true;

        if (e.PropertyName is nameof(ConfigModel.LogErrors) or nameof(ConfigModel.LogAudit))
            ApplyLogLevel();
    }

    private void ApplyLogLevel() =>
        _log.Level = Config switch
        {
            { LogErrors: true, LogAudit: true } => LogLevel.Full,
            { LogErrors: true } => LogLevel.Errors,
            _ => LogLevel.Off,
        };
}
