using enviro.Models;
using enviro.Static;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace enviro.Services;

internal sealed record VariableFile
{
    public const int CurrentVersion = 1;

    public int Version { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? User { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? Machine { get; init; }

    public IReadOnlyList<KeyValuePair<string, string>> UserEntries() => Entries(User);

    public IReadOnlyList<KeyValuePair<string, string>> MachineEntries() => Entries(Machine);

    private static IReadOnlyList<KeyValuePair<string, string>> Entries(Dictionary<string, string>? section) =>
        section is null ? [] : [.. section];

    public static VariableFile FromEntries(IReadOnlyList<VariableFileEntry> entries) =>
        new()
        {
            Version = CurrentVersion,
            User = SectionOf(entries, EnvironmentalVariableType.User),
            Machine = SectionOf(entries, EnvironmentalVariableType.Machine),
        };

    private static Dictionary<string, string>? SectionOf(
        IReadOnlyList<VariableFileEntry> entries, EnvironmentalVariableType scope)
    {
        var selected = entries.Where(entry => entry.Scope == scope).ToList();

        return selected.Count == 0
            ? null
            : selected.ToDictionary(entry => entry.Name, entry => entry.Value);
    }
}

internal enum VariableFileEntryStatus
{
    New,

    Overwrites,

    Unchanged,

    Skipped,

    MachineSkipped,
}

internal sealed record VariableFileEntry(
    EnvironmentalVariableType Scope,
    string Name,
    string Value,
    VariableFileEntryStatus? Status,
    string? CurrentValue = null);

internal interface IVariableFileService
{
    VariableFile Snapshot(IEnvService service);

    IReadOnlyList<VariableFileEntry> Entries(VariableFile file);

    IReadOnlyList<VariableFileEntry> Compare(VariableFile file, IEnvService service, bool canImportMachine);

    (VariableFile? File, string? Error) Read(string path);

    string? Save(string path, VariableFile file);
}

internal sealed class VariableFileService(IAppLog _log) : IVariableFileService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public VariableFile Snapshot(IEnvService service) =>
        new()
        {
            Version = VariableFile.CurrentVersion,
            User = Section(service.User),
            Machine = Section(service.Machine),
        };

    public IReadOnlyList<VariableFileEntry> Entries(VariableFile file) =>
    [
        .. ExportEntries(EnvironmentalVariableType.User, file.User),
        .. ExportEntries(EnvironmentalVariableType.Machine, file.Machine),
    ];

    public IReadOnlyList<VariableFileEntry> Compare(
        VariableFile file, IEnvService service, bool canImportMachine) =>
    [
        .. ImportEntries(EnvironmentalVariableType.User, file.User, service.User, canImportMachine: true),
        .. ImportEntries(EnvironmentalVariableType.Machine, file.Machine, service.Machine, canImportMachine),
    ];

    public (VariableFile? File, string? Error) Read(string path)
    {
        // Bound the read before parsing: a hostile file must not be deserialised until the
        // process runs out of memory, so an oversized one is refused with the usual message.
        var (bytes, error) = AtomicFile.ReadCappedBytes(_log, path);

        if (bytes is null)
            return (null, error);

        VariableFile? file;

        try
        {
            file = JsonSerializer.Deserialize<VariableFile>(bytes, JsonOptions);
        }
        catch (Exception ex) when (AtomicFile.IsRecoverableIo(ex))
        {
            _log.Error($"Could not read variables from {path}.", ex);
            return (null, AtomicFile.DescribeFailure(path, ex.Message));
        }

        if (file is null)
            return (null, AtomicFile.Fail(_log, path, "The file is empty."));

        if (file.Version != VariableFile.CurrentVersion)
            return (null, AtomicFile.Fail(_log, path, $"Format version {file.Version} is not supported; this build reads version {VariableFile.CurrentVersion}."));

        return (Normalise(file), null);
    }

    public string? Save(string path, VariableFile file) =>
        AtomicFile.WriteTextLogged(_log, path, JsonSerializer.Serialize(file, JsonOptions), "write variables to");

    private static IEnumerable<VariableFileEntry> ExportEntries(
        EnvironmentalVariableType scope, Dictionary<string, string>? section) =>
        section is null
            ? []
            : section
                .OrderBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase)
                .Select(entry => new VariableFileEntry(scope, entry.Key, entry.Value, Status: null));

    private static IEnumerable<VariableFileEntry> ImportEntries(
        EnvironmentalVariableType scope,
        Dictionary<string, string>? section,
        IEnvScope workspace,
        bool canImportMachine) =>
        section is null
            ? []
            : section
                .OrderBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase)
                .Select(entry => CompareEntry(scope, entry, workspace, canImportMachine));

    private static VariableFileEntry CompareEntry(
        EnvironmentalVariableType scope,
        KeyValuePair<string, string> entry,
        IEnvScope workspace,
        bool canImportMachine)
    {
        var (name, value) = entry;

        if (scope == EnvironmentalVariableType.Machine && !canImportMachine)
            return new VariableFileEntry(scope, name, value, VariableFileEntryStatus.MachineSkipped);

        if (!ValidationHelper.IsValidEnvironmentVariableInput(name, value))
            return new VariableFileEntry(scope, name, value, VariableFileEntryStatus.Skipped);

        var existing = workspace.GetByNameOrBaseline(name);

        if (existing is null)
            return new VariableFileEntry(scope, name, value, VariableFileEntryStatus.New);

        // A pending deletion is restored by the merge, so it is an overwrite like any other row.
        if (existing.State != EnvironmentalVariableState.Deleted
            && string.Equals(existing.Path, value, StringComparison.Ordinal))
            return new VariableFileEntry(scope, name, value, VariableFileEntryStatus.Unchanged);

        // The entry carries a pending edit's baseline, so the merge would Reset it (cancel the
        // edit) — the review must not call that an overwrite. A pending deletion stays an
        // overwrite: the merge restores the row, which the review presents as overwriting.
        if (existing.State == EnvironmentalVariableState.Modified
            && EnvModel.SameName(existing.OriginalName, name)
            && string.Equals(existing.OriginalPath, value, StringComparison.Ordinal))
            return new VariableFileEntry(scope, name, value, VariableFileEntryStatus.Unchanged);

        return new VariableFileEntry(scope, name, value, VariableFileEntryStatus.Overwrites, existing.Path);
    }

    private static Dictionary<string, string> Section(IEnvScope scope)
    {
        var section = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var row in scope.Rows.Cast<EnvModel>()
                     .Where(row => row.State != EnvironmentalVariableState.Deleted)
                     .OrderBy(row => row.Name, StringComparer.OrdinalIgnoreCase))
        {
            section[row.Name] = row.Path;
        }

        return section;
    }

    private static VariableFile Normalise(VariableFile file) =>
        file with { User = Normalise(file.User), Machine = Normalise(file.Machine) };

    private static Dictionary<string, string> Normalise(Dictionary<string, string>? section)
    {
        var normalised = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (section is null)
            return normalised;

        foreach (var (name, value) in section)
        {
            if (name is not null && value is not null)
                normalised[name] = value;
        }

        return normalised;
    }

}
