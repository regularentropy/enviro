using System.ComponentModel;
using enviro.Models;
using enviro.Services;
using enviro.Static;
using Xunit;

namespace enviro.Tests.Services;

public class CorruptedPathServiceTests
{
    private sealed class FakeConfig(bool enabled) : IConfigService
    {
        public ConfigModel Config { get; } = new() { EnableCorruptedValidation = enabled };
        public bool IsDirty => false;
        public event EventHandler<string>? SaveFailed { add { } remove { } }
        public void Init() { }
        public void Save() { }
    }

    private static CorruptedPathService NewService(IEnvService env, bool enabled = true) =>
        new(env, new FakeConfig(enabled), new FakeLog());

    /// <summary>
    /// xunit v3 no longer installs a <see cref="SynchronizationContext"/> on the test thread (v2 did),
    /// and <see cref="CorruptedPathService.RequestScan"/> refuses to scan without one. Installs a plain
    /// context for the duration of a test, mimicking the WinForms UI thread.
    /// </summary>
    private sealed class UiContext : IDisposable
    {
        private readonly SynchronizationContext? _previous;

        private UiContext()
        {
            _previous = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());
        }

        public static UiContext Install() => new();

        public void Dispose() => SynchronizationContext.SetSynchronizationContext(_previous);
    }

    [Fact]
    public void ValidateSegment_classifies_existing_missing_text_and_unc()
    {
        var svc = NewService(new EnvService(new UndoHistory()));
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        var missing = Path.Combine(dir.FullName, "nope");

        try
        {
            Assert.Equal(PathSegmentState.Exists, svc.ValidateSegment(dir.FullName));
            Assert.Equal(PathSegmentState.Missing, svc.ValidateSegment(missing));
            Assert.Equal(PathSegmentState.NotPath, svc.ValidateSegment("plain text"));
            Assert.Equal(PathSegmentState.NotPath, svc.ValidateSegment(@"\\host\share")); // never probed
            Assert.Equal(PathSegmentState.NotPath, svc.ValidateSegment("//host/share"));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void ValidateSegment_expands_environment_references_first()
    {
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        Environment.SetEnvironmentVariable("ENVIRO_TEST_SEG", dir.FullName);

        try
        {
            var svc = NewService(new EnvService(new UndoHistory()));

            Assert.Equal(PathSegmentState.Exists, svc.ValidateSegment("%ENVIRO_TEST_SEG%"));
            Assert.Equal(PathSegmentState.Missing, svc.ValidateSegment("%ENVIRO_TEST_SEG%\\missing-sub"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("ENVIRO_TEST_SEG", null);
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void IsCorrupted_flags_only_missing_path_segments()
    {
        var svc = NewService(new EnvService(new UndoHistory()));
        var missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

        Assert.True(svc.IsCorrupted(missing));
        Assert.True(svc.IsCorrupted($"some text;{missing};more text")); // one bad segment is enough
        Assert.False(svc.IsCorrupted("plain;text;only"));
        Assert.False(svc.IsCorrupted(@"\\host\share;also fine"));       // UNC is never probed
        Assert.False(svc.IsCorrupted(""));
        Assert.False(svc.IsCorrupted(";;;"));
        Assert.False(svc.IsCorrupted(Path.GetTempPath()));               // existing dir
    }

    [Fact]
    public async Task RequestScan_applies_the_overlay_after_the_debounce()
    {
        using var ui = UiContext.Install();
        var env = new EnvService(new UndoHistory());
        var missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        env.User.Upsert("ENVIRO_TEST_BAD", missing, overwrite: true);
        env.User.Upsert("ENVIRO_TEST_OK", Path.GetTempPath(), overwrite: true);
        var svc = NewService(env);

        svc.RequestScan(env.User);

        var bad = env.User.GetByName("ENVIRO_TEST_BAD")!;
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!bad.IsCorrupted && DateTime.UtcNow < deadline)
            await Task.Delay(25, TestContext.Current.CancellationToken);

        Assert.True(bad.IsCorrupted);
        Assert.False(env.User.GetByName("ENVIRO_TEST_OK")!.IsCorrupted);
    }

    [Fact]
    public async Task RequestScan_is_a_noop_while_validation_is_disabled()
    {
        using var ui = UiContext.Install();
        var env = new EnvService(new UndoHistory());
        env.User.Upsert("ENVIRO_TEST_BAD", Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")), overwrite: true);
        var svc = NewService(env, enabled: false);

        svc.RequestScan(env.User);
        await Task.Delay(500, TestContext.Current.CancellationToken); // well past the 150 ms debounce

        Assert.False(env.User.GetByName("ENVIRO_TEST_BAD")!.IsCorrupted);
    }

    [Fact]
    public void A_verdict_is_dropped_when_the_row_was_edited_while_the_scan_ran()
    {
        var scope = new EnvScope(EnvironmentalVariableType.User, new UndoHistory());
        var edited = Workspace.Row("EDITED", @"C:\missing-1");
        var unchanged = Workspace.Row("UNCHANGED", @"C:\missing-2");
        scope.Replace([edited, unchanged]);
        scope.Upsert("REMOVED", @"C:\missing-3", overwrite: true);
        var removed = scope.GetByName("REMOVED")!;

        List<(EnvModel Row, string Value, bool Corrupted)> verdicts =
        [
            (edited, edited.Path, true),
            (unchanged, unchanged.Path, true),
            (removed, removed.Path, true),
        ];

        scope.Update(edited, Path.GetTempPath());
        scope.Delete(removed);

        CorruptedPathService.Apply(scope, verdicts, CancellationToken.None);

        Assert.False(edited.IsCorrupted);
        Assert.True(unchanged.IsCorrupted);
        Assert.False(removed.IsCorrupted);
    }

    /// <summary>
    /// A scope that counts how often its <see cref="IEnvScope.Rows"/> list was read, so a test can
    /// assert that a burst of scan requests does not read the rows once per request.
    /// </summary>
    private sealed class CountingScope : IEnvScope
    {
        private readonly BindingList<EnvModel> _rows = [];

        public int RowReads;

        public EnvironmentalVariableType Type => EnvironmentalVariableType.User;

        public IBindingList Rows
        {
            get
            {
                RowReads++;
                return _rows;
            }
        }

        public void AddRow(EnvModel row) => _rows.Add(row);

        public void Add(EnvModel pm) => throw new NotSupportedException();
        public void AddExternal(IReadOnlyList<EnvModel> rows) => throw new NotSupportedException();
        public void RemoveExternal(IReadOnlyList<EnvModel> rows) => throw new NotSupportedException();
        public void BatchOverlayWrites(Func<bool> writes) => throw new NotSupportedException();
        public void BatchWrites(Action writes) => throw new NotSupportedException();
        public void Update(EnvModel model, string newValue) => throw new NotSupportedException();
        public UpsertOutcome Upsert(string name, string value, bool overwrite) => throw new NotSupportedException();
        public ImportOutcome Import(IReadOnlyList<KeyValuePair<string, string>> entries) => throw new NotSupportedException();
        public (EnvModel? Model, string? Rejection) ApplyEdit(EnvModel model, string newName, string newValue) => throw new NotSupportedException();
        public void Delete(EnvModel pm) => throw new NotSupportedException();
        public bool Contains(string name) => throw new NotSupportedException();
        public EnvModel? GetByName(string name) => throw new NotSupportedException();
        public EnvModel? GetByNameOrBaseline(string name) => throw new NotSupportedException();
        public void Reset(EnvModel pm) => throw new NotSupportedException();
        public void Restore(EnvModel pm) => throw new NotSupportedException();
        public void MarkApplied(EnvModel model, EnvironmentalVariableState appliedState) => throw new NotSupportedException();
        public void AcceptDrift(EnvModel pm) => throw new NotSupportedException();
        public void Sort(string propertyName, ListSortDirection direction) => throw new NotSupportedException();
    }

    [Fact]
    public async Task Burst_of_requests_takes_one_snapshot_after_the_debounce()
    {
        using var ui = UiContext.Install();
        var scope = new CountingScope();
        var row = new EnvModel
        {
            Name = "ENVIRO_TEST_BAD",
            OriginalName = "ENVIRO_TEST_BAD",
            Path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")),
            OriginalPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")),
            State = EnvironmentalVariableState.Unchanged,
        };
        scope.AddRow(row);
        var svc = new CorruptedPathService(new EnvService(new UndoHistory()), new FakeConfig(true), new FakeLog());

        for (var i = 0; i < 100; i++)
            svc.RequestScan(scope);

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!row.IsCorrupted && DateTime.UtcNow < deadline)
            await Task.Delay(25, TestContext.Current.CancellationToken);

        Assert.True(row.IsCorrupted);
        Assert.True(scope.RowReads < 10, $"Expected few row reads, got {scope.RowReads}.");
    }

    [Fact]
    public async Task Cancel_suppresses_a_pending_scan()
    {
        using var ui = UiContext.Install();
        var env = new EnvService(new UndoHistory());
        env.User.Upsert("ENVIRO_TEST_BAD", Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")), overwrite: true);
        var row = env.User.GetByName("ENVIRO_TEST_BAD")!;
        var svc = NewService(env);

        svc.RequestScan(env.User);
        svc.Cancel();

        await Task.Delay(500, TestContext.Current.CancellationToken);

        Assert.False(row.IsCorrupted);
    }

    [Fact]
    public void ClearOverlay_resets_the_flags_on_both_scopes()
    {
        var env = new EnvService(new UndoHistory());
        env.User.Upsert("ENVIRO_TEST_A", "x", overwrite: true);
        env.Machine.Upsert("ENVIRO_TEST_B", "y", overwrite: true);
        env.User.GetByName("ENVIRO_TEST_A")!.IsCorrupted = true;
        env.Machine.GetByName("ENVIRO_TEST_B")!.IsCorrupted = true;
        var svc = NewService(env);

        svc.ClearOverlay();

        Assert.False(env.User.GetByName("ENVIRO_TEST_A")!.IsCorrupted);
        Assert.False(env.Machine.GetByName("ENVIRO_TEST_B")!.IsCorrupted);
    }
}
