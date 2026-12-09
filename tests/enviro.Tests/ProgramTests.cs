using Xunit;

namespace enviro.Tests;

/// <summary>
/// Covers the installed-vs-portable layout detection: a Setup.exe install runs from the
/// `current` subfolder with Update.exe at the install root, so the base directory alone
/// cannot decide — the locator's updater path can. A `.portable` marker always wins.
/// </summary>
public class ProgramTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "enviro-detect-" + Guid.NewGuid().ToString("N"));

    public ProgramTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string TempDir(string name)
    {
        var path = Path.Combine(_dir, name);
        Directory.CreateDirectory(path);
        return path;
    }

    [Fact]
    public void Update_exe_next_to_the_exe_means_installed()
    {
        var baseDir = TempDir("flat");
        File.WriteAllText(Path.Combine(baseDir, "Update.exe"), "updater");

        Assert.True(Program.IsInstalledLayout(baseDir, updateExePath: null));
    }

    [Fact]
    public void Setup_install_running_from_current_is_installed_via_the_locator_path()
    {
        // Setup.exe layout: app runs from <root>\current, Update.exe sits at <root>.
        var root = TempDir("root");
        File.WriteAllText(Path.Combine(root, "Update.exe"), "updater");
        var current = TempDir(Path.Combine("root", "current"));
        var locatorPath = Path.Combine(root, "Update.exe");

        Assert.True(Program.IsInstalledLayout(current, locatorPath));
    }

    [Fact]
    public void Portable_marker_wins_even_when_update_exe_sits_next_to_the_exe()
    {
        var baseDir = TempDir("zip");
        File.WriteAllText(Path.Combine(baseDir, "Update.exe"), "updater");
        File.WriteAllText(Path.Combine(baseDir, ".portable"), string.Empty);

        Assert.False(Program.IsInstalledLayout(baseDir, updateExePath: null));
    }

    [Fact]
    public void No_update_exe_anywhere_means_portable()
    {
        var baseDir = TempDir("bare");

        Assert.False(Program.IsInstalledLayout(baseDir, updateExePath: null));
        Assert.False(Program.IsInstalledLayout(baseDir, string.Empty));
        Assert.False(Program.IsInstalledLayout(baseDir, Path.Combine(_dir, "missing", "Update.exe")));
    }

    [Fact]
    public void Storage_layout_follows_the_same_detection_as_the_update_layout()
    {
        var zip = TempDir("zip-storage");
        File.WriteAllText(Path.Combine(zip, ".portable"), string.Empty);
        Assert.True(Program.IsPortableLayout(zip, updateExePath: null));

        var flat = TempDir("flat-storage");
        File.WriteAllText(Path.Combine(flat, "Update.exe"), "updater");
        Assert.False(Program.IsPortableLayout(flat, updateExePath: null));

        var bare = TempDir("bare-storage");
        Assert.True(Program.IsPortableLayout(bare, updateExePath: null));
    }

    [Fact]
    public void Pack_dir_update_exe_without_a_locator_install_means_portable()
    {
        // vpk pack/publish dir: Update.exe beside the exe but no manifest, so the locator
        // reports no installed version and Velopack would throw NotInstalledException.
        var baseDir = TempDir("pack");
        File.WriteAllText(Path.Combine(baseDir, "Update.exe"), "updater");

        Assert.False(Program.IsInstalledLayout(baseDir, updateExePath: null, locatorRecognizesInstall: false));
    }

    [Fact]
    public void Locator_recognized_install_with_update_exe_stays_installed()
    {
        var baseDir = TempDir("real");
        File.WriteAllText(Path.Combine(baseDir, "Update.exe"), "updater");

        Assert.True(Program.IsInstalledLayout(baseDir, updateExePath: null, locatorRecognizesInstall: true));
    }

    [Fact]
    public void Portable_marker_wins_even_when_the_locator_recognizes_an_install()
    {
        var baseDir = TempDir("marker");
        File.WriteAllText(Path.Combine(baseDir, "Update.exe"), "updater");
        File.WriteAllText(Path.Combine(baseDir, ".portable"), string.Empty);

        Assert.False(Program.IsInstalledLayout(baseDir, updateExePath: null, locatorRecognizesInstall: true));
    }

    [Fact]
    public void Locator_verdict_alone_without_update_exe_means_portable()
    {
        var baseDir = TempDir("bare-locator");

        Assert.False(Program.IsInstalledLayout(baseDir, updateExePath: null, locatorRecognizesInstall: true));
    }
}
