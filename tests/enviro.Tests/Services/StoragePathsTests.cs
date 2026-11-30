using enviro.Services;
using Xunit;

namespace enviro.Tests.Services;

/// <summary>
/// Storage path selection: the portable layout keeps config and log inside the app folder's
/// data\ subfolder; the installed layout keeps them under %APPDATA%\Enviro.
/// </summary>
public class StoragePathsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "enviro-storage-" + Guid.NewGuid().ToString("N"));

    public StoragePathsTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Portable_layout_puts_config_and_log_into_the_data_subfolder()
    {
        Assert.Equal(Path.Combine(_dir, "data", "config.json"), StoragePaths.ConfigFile(_dir, isPortable: true));
        Assert.Equal(Path.Combine(_dir, "data", "enviro.log"), StoragePaths.LogFile(_dir, isPortable: true));
    }

    [Fact]
    public void Installed_layout_keeps_config_and_log_under_appdata()
    {
        var appData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Enviro");

        Assert.Equal(Path.Combine(appData, "config.json"), StoragePaths.ConfigFile(_dir, isPortable: false));
        Assert.Equal(Path.Combine(appData, "enviro.log"), StoragePaths.LogFile(_dir, isPortable: false));
    }

    [Fact]
    public void A_writable_folder_is_reported_writable_and_created_on_demand()
    {
        var data = Path.Combine(_dir, "data");

        Assert.True(StoragePaths.IsWritable(data));
        Assert.True(Directory.Exists(data));
        Assert.Empty(Directory.GetFiles(data)); // the probe file was deleted
    }

    [Fact]
    public void A_folder_that_cannot_be_created_is_reported_not_writable()
    {
        var blocker = Path.Combine(_dir, "blocker");
        File.WriteAllText(blocker, "a file, not a directory");

        Assert.False(StoragePaths.IsWritable(Path.Combine(blocker, "data")));
    }
}
