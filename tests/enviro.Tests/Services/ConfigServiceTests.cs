using enviro.Models;
using enviro.Services;
using Xunit;

namespace enviro.Tests.Services;

/// <summary>
/// ConfigService takes an explicit config path through its internal constructor, so the tests
/// run against a temp file instead of the real %APPDATA% one.
/// </summary>
public class ConfigServiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "enviro-cfg-" + Guid.NewGuid().ToString("N"));
    private readonly string _configPath;
    private readonly FakeLog _log = new();

    public ConfigServiceTests()
    {
        Directory.CreateDirectory(_dir);
        _configPath = Path.Combine(_dir, "config.json");
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private ConfigService NewService() => new(_log, _configPath);

    [Fact]
    public void A_missing_file_loads_defaults_and_marks_them_dirty()
    {
        var service = NewService();

        Assert.True(service.Config.EnableCorruptedValidation);
        Assert.True(service.IsDirty);
        Assert.False(File.Exists(_configPath));
    }

    [Fact]
    public void Logging_toggles_default_to_on_and_drive_the_log_level()
    {
        var service = NewService();

        Assert.True(service.Config.LogErrors);
        Assert.True(service.Config.LogAudit);
        Assert.Equal(LogLevel.Full, _log.Level);

        service.Config.LogAudit = false;
        Assert.Equal(LogLevel.Errors, _log.Level);

        service.Config.LogErrors = false;
        Assert.Equal(LogLevel.Off, _log.Level);

        service.Config.LogErrors = true;
        Assert.Equal(LogLevel.Errors, _log.Level);
    }

    [Fact]
    public void A_config_file_without_the_logging_keys_loads_them_as_on()
    {
        File.WriteAllText(_configPath, """{ "ActiveTab": 1 }""");

        var service = NewService();

        Assert.True(service.Config.LogErrors);
        Assert.True(service.Config.LogAudit);
        Assert.Equal(LogLevel.Full, _log.Level);
    }

    [Fact]
    public void Update_check_defaults_to_off_and_nothing_is_ignored()
    {
        var service = NewService();

        Assert.False(service.Config.CheckUpdatesOnStartup);
        Assert.Null(service.Config.IgnoredUpdateTag);
    }

    [Fact]
    public void A_config_file_without_the_update_keys_loads_them_as_off_and_unignored()
    {
        File.WriteAllText(_configPath, """{ "ActiveTab": 1 }""");

        var service = NewService();

        Assert.False(service.Config.CheckUpdatesOnStartup);
        Assert.Null(service.Config.IgnoredUpdateTag);
    }

    [Fact]
    public void Last_applied_version_defaults_to_null()
    {
        var service = NewService();

        Assert.Null(service.Config.LastAppliedVersion);
    }

    [Fact]
    public void A_config_file_without_the_last_applied_key_loads_it_as_null()
    {
        File.WriteAllText(_configPath, """{ "ActiveTab": 1 }""");

        var service = NewService();

        Assert.Null(service.Config.LastAppliedVersion);
    }

    [Fact]
    public void Last_applied_version_survives_a_save_and_reload()
    {
        var service = NewService();
        service.Config.LastAppliedVersion = "1.1.1";

        service.Save();

        var reloaded = NewService();
        Assert.Equal("1.1.1", reloaded.Config.LastAppliedVersion);
    }

    [Fact]
    public void Ignored_update_tag_survives_a_save_and_reload()
    {
        var service = NewService();
        service.Config.IgnoredUpdateTag = "1.0.2";

        service.Save();

        var reloaded = NewService();
        Assert.Equal("1.0.2", reloaded.Config.IgnoredUpdateTag);
        Assert.False(reloaded.Config.CheckUpdatesOnStartup);
    }

    [Fact]
    public void Save_persists_the_config_and_a_new_instance_reads_it_back_clean()
    {
        var service = NewService();
        service.Config.Theme = ThemePreference.Dark;
        service.Config.EnableCorruptedValidation = false;

        service.Save();

        Assert.True(File.Exists(_configPath));
        Assert.Contains("\"Dark\"", File.ReadAllText(_configPath)); // theme persisted as a string

        var reloaded = NewService();
        Assert.False(reloaded.IsDirty);
        Assert.Equal(ThemePreference.Dark, reloaded.Config.Theme);
        Assert.False(reloaded.Config.EnableCorruptedValidation);
    }

    [Fact]
    public void Save_writes_atomically_and_leaves_no_temp_file_behind()
    {
        var service = NewService();

        service.Save();

        Assert.True(File.Exists(_configPath));
        Assert.False(File.Exists(_configPath + ".tmp"));
    }

    [Fact]
    public void A_failed_save_logs_raises_SaveFailed_and_writes_nothing()
    {
        var blocker = Path.Combine(_dir, "blocker");
        File.WriteAllText(blocker, "a file, not a directory");
        var blockedPath = Path.Combine(blocker, "config.json");
        var service = new ConfigService(_log, blockedPath);
        _log.Entries.Clear(); // the unreadable path was already logged during Init

        string? message = null;
        service.SaveFailed += (_, m) => message = m;
        service.Save();

        Assert.Equal("Settings could not be saved; changes apply to this session only.", message);
        Assert.Single(_log.Entries);
        Assert.False(File.Exists(blockedPath));
    }

    [Fact]
    public void Editing_a_property_marks_the_config_dirty()
    {
        NewService().Save();
        var clean = NewService();
        Assert.False(clean.IsDirty);

        clean.Config.Theme = ThemePreference.Light;

        Assert.True(clean.IsDirty);
    }

    [Fact]
    public void Save_clears_IsDirty_and_a_later_edit_marks_it_again()
    {
        var service = NewService();

        service.Save();

        Assert.False(service.IsDirty);

        service.Config.Theme = ThemePreference.Dark;

        Assert.True(service.IsDirty);
    }

    [Fact]
    public void An_unreadable_config_path_loads_defaults_and_logs_the_failure()
    {
        var blocker = Path.Combine(_dir, "blocker");
        File.WriteAllText(blocker, "a file, not a directory");
        var blockedPath = Path.Combine(blocker, "config.json");

        var service = new ConfigService(_log, blockedPath);

        Assert.True(service.Config.EnableCorruptedValidation); // defaults
        Assert.True(service.IsDirty);
        Assert.Single(_log.Entries); // not a missing file: worth an entry
    }

    [Fact]
    public void An_invalid_file_falls_back_to_defaults_and_stays_dirty()
    {
        File.WriteAllText(_configPath, "{ nope");

        var service = NewService();

        Assert.True(service.Config.EnableCorruptedValidation);
        Assert.True(service.IsDirty);
        Assert.Single(_log.Entries); // the broken file was logged
    }

    [Fact]
    public void A_legacy_config_beside_the_executable_is_adopted_once()
    {
        var legacy = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.json");
        File.WriteAllText(legacy, """{"EnableCorruptedValidation": false, "Theme": "Light"}""");

        try
        {
            var service = NewService();

            Assert.False(service.Config.EnableCorruptedValidation);
            Assert.Equal(ThemePreference.Light, service.Config.Theme);
            Assert.True(service.IsDirty); // migrated: the next save moves it to the new location
            Assert.False(File.Exists(_configPath));
        }
        finally
        {
            File.Delete(legacy);
        }
    }

    [Fact]
    public void A_portable_first_run_adopts_the_appdata_config_once_and_saves_into_data()
    {
        // Portable shape: primary = <appdir>\data\config.json, adoption source = %APPDATA% one.
        var dataDir = Path.Combine(_dir, "data");
        var portableConfig = Path.Combine(dataDir, "config.json");
        var appDataConfig = Path.Combine(_dir, "appdata-config.json");
        File.WriteAllText(appDataConfig, """{"EnableCorruptedValidation": false, "Theme": "Dark"}""");

        var service = new ConfigService(_log, portableConfig, appDataConfig);

        Assert.False(service.Config.EnableCorruptedValidation);
        Assert.Equal(ThemePreference.Dark, service.Config.Theme);
        Assert.True(service.IsDirty); // adopted: the next save moves it to the portable location
        Assert.False(File.Exists(portableConfig));

        service.Save();

        Assert.True(File.Exists(portableConfig));
        Assert.True(File.Exists(appDataConfig)); // adopted, never overwritten or deleted
        Assert.Contains("\"Dark\"", File.ReadAllText(appDataConfig));

        var reloaded = new ConfigService(_log, portableConfig, appDataConfig);
        Assert.False(reloaded.IsDirty);
        Assert.Equal(ThemePreference.Dark, reloaded.Config.Theme);
    }

    [Fact]
    public void A_portable_config_already_in_data_wins_over_the_appdata_one()
    {
        var dataDir = Path.Combine(_dir, "data");
        Directory.CreateDirectory(dataDir);
        var portableConfig = Path.Combine(dataDir, "config.json");
        File.WriteAllText(portableConfig, """{"Theme": "Light"}""");
        var appDataConfig = Path.Combine(_dir, "appdata-config.json");
        File.WriteAllText(appDataConfig, """{"Theme": "Dark"}""");

        var service = new ConfigService(_log, portableConfig, appDataConfig);

        Assert.Equal(ThemePreference.Light, service.Config.Theme);
        Assert.False(service.IsDirty);
    }

    [Fact]
    public void Window_and_view_state_round_trips_through_the_file()
    {
        var service = NewService();
        service.Config.WindowBounds = new WindowBounds(10, 20, 800, 600);
        service.Config.WindowMaximized = true;
        service.Config.ActiveTab = 1;
        service.Config.UserFilter = "path";
        service.Config.MachineFilter = "java";
        service.Config.UserSort = new SortPreference("Path", Descending: true);

        service.Save();

        var reloaded = NewService();
        Assert.Equal(new WindowBounds(10, 20, 800, 600), reloaded.Config.WindowBounds);
        Assert.True(reloaded.Config.WindowMaximized);
        Assert.Equal(1, reloaded.Config.ActiveTab);
        Assert.Equal("path", reloaded.Config.UserFilter);
        Assert.Equal("java", reloaded.Config.MachineFilter);
        Assert.Equal(new SortPreference("Path", true), reloaded.Config.UserSort);
        Assert.Null(reloaded.Config.MachineSort);
    }

    [Fact]
    public void An_older_config_without_view_state_loads_with_sensible_defaults()
    {
        File.WriteAllText(_configPath, """{"EnableCorruptedValidation": false, "Theme": "Light"}""");

        var service = NewService();

        Assert.Null(service.Config.WindowBounds);
        Assert.False(service.Config.WindowMaximized);
        Assert.Equal(0, service.Config.ActiveTab);
        Assert.Equal(string.Empty, service.Config.UserFilter);
        Assert.Null(service.Config.UserSort);
    }
}
