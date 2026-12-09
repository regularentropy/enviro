using Xunit;

namespace enviro.Tests;

public class ProgramTests() : TempDirTestBase("enviro-detect-")
{
    [Theory]
    [InlineData("flat", true, false, null, true)]
    [InlineData("zip", true, true, null, false)]
    [InlineData("pack", true, false, false, false)]
    [InlineData("real", true, false, true, true)]
    [InlineData("marker", true, true, true, false)]
    [InlineData("bare-locator", false, false, true, false)]
    public void IsInstalledLayout_resolves_markers_and_locator(
        string folderName,
        bool hasUpdateExe,
        bool hasPortableMarker,
        bool? locatorRecognizesInstall,
        bool expected)
    {
        var baseDir = TempDir(folderName);
        if (hasUpdateExe)
            File.WriteAllText(Path.Combine(baseDir, "Update.exe"), "updater");
        if (hasPortableMarker)
            File.WriteAllText(Path.Combine(baseDir, ".portable"), string.Empty);

        var actual = locatorRecognizesInstall is { } recognized
            ? Program.IsInstalledLayout(baseDir, updateExePath: null, recognized)
            : Program.IsInstalledLayout(baseDir, updateExePath: null);

        Assert.Equal(expected, actual);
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
    public void No_update_exe_anywhere_means_portable()
    {
        var baseDir = TempDir("bare");

        Assert.False(Program.IsInstalledLayout(baseDir, updateExePath: null));
        Assert.False(Program.IsInstalledLayout(baseDir, string.Empty));
        Assert.False(Program.IsInstalledLayout(baseDir, Path.Combine(Dir, "missing", "Update.exe")));
    }
}
