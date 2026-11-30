namespace enviro.Services;

/// <summary>
/// Where settings and the log live. The installed layout keeps them under
/// <c>%APPDATA%\Enviro</c>, so a read-only install folder can still save; the portable layout
/// keeps everything inside the app folder's <c>data</c> subfolder, so the whole setup travels
/// with the folder.
/// </summary>
internal static class StoragePaths
{
    /// <summary>The subfolder of a portable app folder that holds the config and the log.</summary>
    public const string PortableDataFolder = "data";

    public const string ConfigFileName = "config.json";
    public const string LogFileName = "enviro.log";

    /// <summary>The installed layout's folder under <c>%APPDATA%</c>.</summary>
    public static string AppDataFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Enviro");

    /// <summary>The <c>data</c> subfolder of a portable app folder.</summary>
    public static string PortableDataDirectory(string baseDirectory) =>
        Path.Combine(baseDirectory, PortableDataFolder);

    /// <summary>The config file for the given layout.</summary>
    public static string ConfigFile(string baseDirectory, bool isPortable) => isPortable
        ? Path.Combine(PortableDataDirectory(baseDirectory), ConfigFileName)
        : Path.Combine(AppDataFolder, ConfigFileName);

    /// <summary>The log file for the given layout (rotation adds <c>.old</c> next to it).</summary>
    public static string LogFile(string baseDirectory, bool isPortable) => isPortable
        ? Path.Combine(PortableDataDirectory(baseDirectory), LogFileName)
        : Path.Combine(AppDataFolder, LogFileName);

    /// <summary>
    /// True when <paramref name="directory"/> can be created when missing and written to.
    /// A probe file is written and deleted, so a read-only folder is detected up front.
    /// </summary>
    public static bool IsWritable(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            var probe = Path.Combine(directory, Path.GetRandomFileName());
            File.WriteAllText(probe, string.Empty);
            File.Delete(probe);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
