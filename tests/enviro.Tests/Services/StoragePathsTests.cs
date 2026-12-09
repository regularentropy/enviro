using enviro.Services;
using Xunit;

namespace enviro.Tests.Services;

/// <summary>
/// Storage path selection: the portable layout keeps config and log inside the app folder's
/// data\ subfolder; the installed layout keeps them under %APPDATA%\Enviro.
/// </summary>
public class StoragePathsTests() : TempDirTestBase("enviro-storage-")
{
    [Fact]
    public void Portable_layout_puts_config_and_log_into_the_data_subfolder()
    {
        Assert.Equal(Path.Combine(Dir, "data", "config.json"), StoragePaths.ConfigFile(Dir, isPortable: true));
        Assert.Equal(Path.Combine(Dir, "data", "enviro.log"), StoragePaths.LogFile(Dir, isPortable: true));
    }

    [Fact]
    public void Installed_layout_keeps_config_and_log_under_appdata()
    {
        var appData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Enviro");

        Assert.Equal(Path.Combine(appData, "config.json"), StoragePaths.ConfigFile(Dir, isPortable: false));
        Assert.Equal(Path.Combine(appData, "enviro.log"), StoragePaths.LogFile(Dir, isPortable: false));
    }

    [Fact]
    public void A_writable_folder_is_reported_writable_and_created_on_demand()
    {
        var data = TempFile("data");

        Assert.True(StoragePaths.IsWritable(data));
        Assert.True(Directory.Exists(data));
        Assert.Empty(Directory.GetFiles(data)); // the probe file was deleted
    }

    [Fact]
    public void A_folder_that_cannot_be_created_is_reported_not_writable()
    {
        var blocker = TempFile("blocker");
        File.WriteAllText(blocker, "a file, not a directory");

        Assert.False(StoragePaths.IsWritable(Path.Combine(blocker, "data")));
    }
}
