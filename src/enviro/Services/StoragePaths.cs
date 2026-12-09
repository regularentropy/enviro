namespace enviro.Services;

internal static class StoragePaths
{
    public const string PortableDataFolder = "data";

    public const string ConfigFileName = "config.json";
    public const string LogFileName = "enviro.log";

    public static string AppDataFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Enviro");

    public static string PortableDataDirectory(string baseDirectory) =>
        Path.Combine(baseDirectory, PortableDataFolder);

    public static string ConfigFile(string baseDirectory, bool isPortable) => isPortable
        ? Path.Combine(PortableDataDirectory(baseDirectory), ConfigFileName)
        : Path.Combine(AppDataFolder, ConfigFileName);

    public static string LogFile(string baseDirectory, bool isPortable) => isPortable
        ? Path.Combine(PortableDataDirectory(baseDirectory), LogFileName)
        : Path.Combine(AppDataFolder, LogFileName);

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
