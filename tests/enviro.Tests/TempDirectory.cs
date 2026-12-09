namespace enviro.Tests;

public sealed class TempDirectory : IDisposable
{
    public string Root { get; }

    public TempDirectory(string prefix = "enviro-tests-")
    {
        Root = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    public string File(string name) => Path.Combine(Root, name);

    public string SubDir(string name)
    {
        var path = Path.Combine(Root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    public void Dispose()
    {
        try { Directory.Delete(Root, recursive: true); }
        catch (IOException) { }
    }
}

public abstract class TempDirTestBase(string prefix = "enviro-tests-") : IDisposable
{
    private readonly TempDirectory _temp = new(prefix);

    protected string Dir => _temp.Root;

    protected string TempFile(string name) => _temp.File(name);

    protected string TempDir(string name) => _temp.SubDir(name);

    public virtual void Dispose() => _temp.Dispose();
}
