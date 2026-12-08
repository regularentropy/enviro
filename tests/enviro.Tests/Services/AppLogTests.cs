using enviro.Services;
using Xunit;

namespace enviro.Tests.Services;

/// <summary>
/// <see cref="AppLog"/> against a temp dir: the real log under %APPDATA% must never be touched
/// by tests, so the file path is injected. Redirecting APPDATA (Windows) / XDG_CONFIG_HOME
/// (Linux) does not work for that — Windows resolves <see cref="Environment.SpecialFolder.ApplicationData"/>
/// from the registry, not from the environment. Covers the G3 contract: logged text can never
/// forge an additional entry line (control characters escaped), and rotation caps the file size.
/// </summary>
public class AppLogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "enviro-applog-tests", Guid.NewGuid().ToString("N"));
    private readonly string _file;
    private readonly AppLog _log;

    public AppLogTests()
    {
        Directory.CreateDirectory(_dir);
        _file = Path.Combine(_dir, "Enviro", "enviro.log");
        _log = new AppLog(_file);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
    }

    [Fact]
    public void A_plain_message_is_written_verbatim()
    {
        _log.Info("Drift detected: User variable \"PATH\" was changed outside enviro");

        Assert.Contains("Drift detected: User variable \"PATH\" was changed outside enviro",
            File.ReadAllText(_file));
    }

    [Fact]
    public void Control_characters_are_escaped_so_one_entry_stays_one_physical_line()
    {
        _log.Info("value\r\nFORGED 2026-01-01 00:00:00 secret\u0007line");

        var body = File.ReadAllText(_file).TrimEnd('\r', '\n'); // drop the entry's own terminator
        Assert.DoesNotContain("\r", body);
        Assert.DoesNotContain("\n", body);
        Assert.Contains("value\\u000d\\u000aFORGED 2026-01-01 00:00:00 secret\\u0007line", body);
    }

    [Fact]
    public void Exception_text_is_escaped_too()
    {
        _log.Error("write failed", new InvalidOperationException("path\r\nFORGED"));

        // The exception block is multi-line on purpose (type, then the stack trace on its own
        // lines), so the structural terminator is a real newline — Environment.NewLine, i.e.
        // \r\n on Windows. What must never survive is a newline that came from the logged
        // text: that is what lets it forge an additional entry line.
        var lines = File.ReadAllText(_file).Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
        var body = string.Join('\n', lines);
        Assert.Contains("[ERROR] write failed", body);
        Assert.Contains("path\\u000d\\u000aFORGED", body);
        Assert.DoesNotContain("FORGED", lines);
    }

    [Fact]
    public void The_log_rotates_to_dot_old_once_it_reaches_the_size_cap()
    {
        // One record is capped at LogRedactor.MaxEntryLength, so push past MaxBytes with many
        // capped records (plain 'x' runs would be masked as long tokens instead).
        var filler = string.Concat(Enumerable.Repeat("ab ", LogRedactor.MaxEntryLength / 3));
        for (var i = 0; i < AppLog.MaxBytes / LogRedactor.MaxEntryLength + 2; i++)
            _log.Info(filler);
        _log.Info("after rotation");

        Assert.True(File.Exists(_file + ".old"));
        Assert.Contains("after rotation", File.ReadAllText(_file));
        Assert.DoesNotContain("after rotation", File.ReadAllText(_file + ".old"));
    }

    [Fact]
    public void Info_and_Error_entries_carry_level_tags()
    {
        _log.Info("audit note");
        _log.Error("failure note");

        var body = File.ReadAllText(_file);
        Assert.Contains("[INFO] audit note", body);
        Assert.Contains("[ERROR] failure note", body);
    }

    [Fact]
    public void Level_Off_drops_every_entry()
    {
        _log.Level = LogLevel.Off;

        _log.Error("failure");
        _log.Info("audit");

        Assert.False(File.Exists(_file));
    }

    [Fact]
    public void Level_Errors_keeps_failures_but_drops_audit_entries()
    {
        _log.Level = LogLevel.Errors;

        _log.Info("audit note");
        _log.Error("failure note");

        var body = File.ReadAllText(_file);
        Assert.Contains("[ERROR] failure note", body);
        Assert.DoesNotContain("audit note", body);
    }

    [Fact]
    public void A_locked_log_file_never_gets_truncated_by_the_append_fallback()
    {
        // Simulate a transient append failure: an external writer holds the file with no
        // sharing, so the log's append cannot open it. The fallback must not rewrite the
        // file (that would truncate it), only retry the append and drop the entry otherwise.
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        File.WriteAllText(_file, "original entries" + Environment.NewLine);
        using (new FileStream(_file, FileMode.Open, FileAccess.Write, FileShare.None))
        {
            _log.Info("held off");
            _log.Error("held off too");
        }

        Assert.Equal("original entries" + Environment.NewLine, File.ReadAllText(_file));
    }

    [Fact]
    public void Secrets_and_user_paths_in_an_exception_never_reach_the_file()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        _log.Error("import failed", new Exception($"api_key=sk-12345 while reading {profile}\\vars.json"));

        var body = File.ReadAllText(_file);
        Assert.Contains("[ERROR] import failed", body);
        Assert.Contains("System.Exception", body);
        Assert.DoesNotContain("sk-12345", body);
        Assert.DoesNotContain(profile, body);
        Assert.Contains("%USERPROFILE%", body);
    }
}
