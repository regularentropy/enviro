using System.Text;
using System.Text.Json;
using enviro.Static;
using Xunit;

namespace enviro.Tests.Static;

/// <summary>
/// AtomicFile owns the shared file-IO plumbing: the atomic write, the recoverable-IO
/// predicate, the 64 MB variable-file cap and the variable-file error envelope.
/// </summary>
public class AtomicFileTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "enviro-atomic-" + Guid.NewGuid().ToString("N"));
    private readonly FakeLog _log = new();

    public AtomicFileTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string TempFile(string name) => Path.Combine(_dir, name);

    [Fact]
    public void WriteText_overwrites_an_existing_file()
    {
        var path = TempFile("out.txt");
        File.WriteAllText(path, "old");

        AtomicFile.WriteText(path, "new");

        Assert.Equal("new", File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(_dir, "out.txt*.tmp"));
    }

    [Fact]
    public void WriteText_round_trips_and_leaves_no_temp_file_beside_the_target()
    {
        var path = TempFile("roundtrip.txt");

        AtomicFile.WriteText(path, "payload");

        Assert.Equal("payload", File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(_dir, "roundtrip.txt*.tmp"));
    }

    [Fact]
    public async Task WriteText_parallel_writes_to_the_same_path_stay_whole_and_leave_no_temp_files()
    {
        var path = TempFile("parallel.txt");
        var contents = Enumerable.Range(0, 8).Select(i => $"content-{i}").ToArray();

        // Windows can deny a move that races another replace of the same target
        // (MoveFileEx -> ERROR_ACCESS_DENIED); the product classifies that as recoverable
        // IO, so a concurrent writer may fail that way instead of landing. Any other
        // exception is a bug, and a landed file must always be one whole write.
        await Task.WhenAll(contents.Select(c => Task.Run(() =>
        {
            try { AtomicFile.WriteText(path, c); }
            catch (UnauthorizedAccessException) { /* the Windows move race, not a bug */ }
        })));

        Assert.True(File.Exists(path));
        Assert.Contains(File.ReadAllText(path), contents);
        Assert.Empty(Directory.GetFiles(_dir, "parallel.txt*.tmp"));
    }

    [Fact]
    public void WriteText_defaults_to_utf8_without_a_bom()
    {
        var path = TempFile("out.txt");

        AtomicFile.WriteText(path, "ä");

        Assert.Equal([0xC3, 0xA4], File.ReadAllBytes(path)); // 'ä' in UTF-8, no BOM
    }

    [Fact]
    public void WriteText_honours_an_explicit_encoding()
    {
        var path = TempFile("out.reg");

        AtomicFile.WriteText(path, "ab", Encoding.Unicode);

        Assert.Equal([0xFF, 0xFE, (byte)'a', 0, (byte)'b', 0], File.ReadAllBytes(path)); // UTF-16LE with BOM
    }

    [Theory]
    [InlineData(typeof(IOException), true)]
    [InlineData(typeof(FileNotFoundException), true)] // an IOException subclass
    [InlineData(typeof(UnauthorizedAccessException), true)]
    [InlineData(typeof(JsonException), true)]
    [InlineData(typeof(NotSupportedException), true)]
    [InlineData(typeof(ArgumentException), true)]
    [InlineData(typeof(InvalidOperationException), false)]
    public void IsRecoverableIo_is_the_union_of_the_recoverable_failures(Type type, bool expected) =>
        Assert.Equal(expected, AtomicFile.IsRecoverableIo((Exception)Activator.CreateInstance(type)!));

    [Fact]
    public void Fail_logs_the_reason_and_returns_the_envelope()
    {
        var message = AtomicFile.Fail(_log, "vars.reg", "The file is empty.");

        Assert.Equal("The variables could not be processed:\nvars.reg\n\nThe file is empty.", message);
        Assert.Equal(["Could not read variables from vars.reg: The file is empty."], _log.Entries);
    }

    [Fact]
    public void WriteTextLogged_with_createDirectory_handles_bare_filename()
    {
        var fileName = $"enviro-bare-{Guid.NewGuid():N}.json";

        try
        {
            var error = AtomicFile.WriteTextLogged(_log, fileName, "{}", "write test to", createDirectory: true);

            Assert.Null(error);
            Assert.Empty(_log.Entries);
            Assert.Equal("{}", File.ReadAllText(fileName));
        }
        finally
        {
            if (File.Exists(fileName))
                File.Delete(fileName);
        }
    }
}
