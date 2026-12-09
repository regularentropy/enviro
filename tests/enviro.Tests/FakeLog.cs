using enviro.Services;

namespace enviro.Tests;

internal sealed class FakeLog : IAppLog
{
    public string FilePath => string.Empty;

    public LogLevel Level { get; set; } = LogLevel.Full;

    public List<string> Entries { get; } = [];

    public List<string> Infos { get; } = [];

    public void Error(string message, Exception? exception = null) => Entries.Add(message);

    public void Info(string message)
    {
        Entries.Add(message);
        Infos.Add(message);
    }
}
