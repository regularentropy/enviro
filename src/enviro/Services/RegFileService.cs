using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using enviro.Models;
using enviro.Static;

namespace enviro.Services;

internal interface IRegFileService : IVariableFileService;

internal sealed class RegFileService(IAppLog log, IVariableFileService variableFiles) : IRegFileService
{
    private const string Header = "Windows Registry Editor Version 5.00";

    private static readonly UTF8Encoding Utf8Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly Regex ValueLine = new("""^"((?:[^"\\]|\\.)*)"\s*=\s*(.*)$""");

    public VariableFile Snapshot(IEnvService service) => variableFiles.Snapshot(service);

    public IReadOnlyList<VariableFileEntry> Entries(VariableFile file) => variableFiles.Entries(file);

    public IReadOnlyList<VariableFileEntry> Compare(
        VariableFile file, IEnvService service, bool canImportMachine) =>
        variableFiles.Compare(file, service, canImportMachine);

    public (VariableFile? File, string? Error) Read(string path)
    {
        // Bound the read before decoding: a hostile file must not be read until the process
        // runs out of memory, so an oversized one is refused with the usual message.
        var (bytes, error) = AtomicFile.ReadCappedBytes(log, path);

        if (bytes is null)
            return (null, error);

        string text;

        try
        {
            text = DetectEncoding(bytes).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return (null, AtomicFile.Fail(log, path, "The file is not valid UTF-8 or UTF-16 text. An ANSI REGEDIT4 export with non-ASCII characters must be re-saved as Unicode (UTF-16) or UTF-8 before import."));
        }

        var lines = text.Replace("\r\n", "\n").Split('\n');
        var headerIndex = Array.FindIndex(lines, line => line.TrimStart(' ', '\uFEFF', '\t').Trim().Length > 0);

        if (headerIndex < 0)
            return (null, AtomicFile.Fail(log, path, "The file is empty."));

        var header = lines[headerIndex].Trim().TrimStart('\uFEFF');

        if (header is not (Header or "REGEDIT4"))
            return (null, AtomicFile.Fail(log, path, "The file is not a registry export (missing the 'Windows Registry Editor Version 5.00' or 'REGEDIT4' header)."));

        return (ParseLogicalLines(path, lines[(headerIndex + 1)..], header == "REGEDIT4"), null);
    }

    public string? Save(string path, VariableFile file) =>
        AtomicFile.WriteTextLogged(log, path, Render(file), "write variables to", Encoding.Unicode);

    private string Render(VariableFile file)
    {
        var builder = new StringBuilder();
        builder.Append(Header).Append("\r\n\r\n");
        AppendSection(builder, EnvTypeConverter.ToRegistryKeyPath(EnvironmentalVariableType.User), file.User);
        AppendSection(builder, EnvTypeConverter.ToRegistryKeyPath(EnvironmentalVariableType.Machine), file.Machine);
        return builder.ToString();
    }

    private void AppendSection(StringBuilder builder, string section, Dictionary<string, string>? entries)
    {
        if (entries is null || entries.Count == 0)
            return;

        builder.Append('[').Append(section).Append("]\r\n");

        foreach (var (name, value) in entries.OrderBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase))
        {
            // Skip names with control/line-break chars: .reg quoted names have no CR/LF escape and could inject section headers.
            if (ValidationHelper.HasInvalidNameCharacters(name))
            {
                var shown = new string(name.Select(c => char.IsControl(c) ? '?' : c).ToArray());
                log.Error($"Could not write variables: skipped '{shown}' — its name cannot be written as a single .reg line.");
                continue;
            }

            builder.Append(ValueLineText(name, value)).Append("\r\n");
        }

        builder.Append("\r\n");
    }

    private static string ValueLineText(string name, string value)
    {
        var nameText = $"\"{Escape(name)}\"";

        if (!value.Contains('%') && !value.Any(IsControl))
            return $"{nameText}=\"{Escape(value)}\"";

        var bytes = Encoding.Unicode.GetBytes(value).Concat([(byte)0, (byte)0]).ToArray();
        var builder = new StringBuilder(nameText).Append("=hex(2):");

        // regedit wraps long hex lines at 24 bytes with a trailing backslash continuation.
        for (var offset = 0; offset < bytes.Length; offset += 24)
        {
            var pairs = bytes.Skip(offset).Take(24)
                .Select(b => b.ToString("x2", CultureInfo.InvariantCulture));

            if (offset > 0)
                builder.Append("    ");

            builder.Append(string.Join(",", pairs));

            if (offset + 24 < bytes.Length)
                builder.Append(",\\\r\n");
        }

        return builder.ToString();
    }

    private VariableFile ParseLogicalLines(string path, string[] physicalLines, bool isRegedit4)
    {
        var user = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var machine = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var userSection = EnvTypeConverter.ToRegistryKeyPath(EnvironmentalVariableType.User);
        var machineSection = EnvTypeConverter.ToRegistryKeyPath(EnvironmentalVariableType.Machine);
        EnvironmentalVariableType? scope = null;

        var lineNumber = 0;

        foreach (var line in ContinuationsJoined(physicalLines))
        {
            lineNumber++;

            var trimmed = line.Trim();

            if (trimmed.Length == 0 || trimmed.StartsWith(';'))
                continue;

            if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
            {
                var key = Section(trimmed);
                scope = string.Equals(key, userSection, StringComparison.OrdinalIgnoreCase) ? EnvironmentalVariableType.User
                    : string.Equals(key, machineSection, StringComparison.OrdinalIgnoreCase) ? EnvironmentalVariableType.Machine
                    : null;
                continue;
            }

            if (scope is null)
                continue;

            var match = ValueLine.Match(line);
            if (!match.Success)
            {
                // Line number and length only — never the line itself: an unrecognised line can
                // still carry a value (e.g. @="secret"), and values must not reach the plaintext log.
                log.Error($"Could not read variables from {path}: skipped unrecognised line {lineNumber} ({line.Length} chars).");
                continue;
            }

            var name = Unescape(match.Groups[1].Value);
            var body = match.Groups[2].Value.TrimEnd();
            var target = scope == EnvironmentalVariableType.User ? user : machine;

            // Deletion directives ("name"=-) are skipped on purpose: importing never deletes,
            // so a .reg export round-trips only the values it carries.
            if (body == "-")
            {
                log.Error($"Could not read variables from {path}: skipped the deletion directive for '{name}'.");
                continue;
            }

            if (body.Length >= 2 && body[0] == '"' && body[^1] == '"')
            {
                target[name] = Unescape(body[1..^1]);
                continue;
            }

            if (body.StartsWith("hex(2):", StringComparison.OrdinalIgnoreCase))
            {
                var value = DecodeHex2(body["hex(2):".Length..], isRegedit4);
                if (value is not null)
                    target[name] = value;
                else
                    log.Error($"Could not read variables from {path}: skipped a malformed hex(2) value for '{name}'.");

                continue;
            }

            if (body.StartsWith("dword:", StringComparison.OrdinalIgnoreCase)
                || body.StartsWith("hex:", StringComparison.OrdinalIgnoreCase)
                || body.StartsWith("hex(", StringComparison.OrdinalIgnoreCase))
            {
                log.Error($"Could not read variables from {path}: skipped the unsupported value type of '{name}'.");
                continue;
            }

            log.Error($"Could not read variables from {path}: skipped the malformed value of '{name}'.");
        }

        return new VariableFile
        {
            Version = VariableFile.CurrentVersion,
            User = user.Count > 0 ? user : null,
            Machine = machine.Count > 0 ? machine : null,
        };
    }

    private static string? DecodeHex2(string body, bool isRegedit4)
    {
        var bytes = new List<byte>();

        foreach (var token in body.Split(','))
        {
            var pair = token.Trim();

            if (pair.Length != 2
                || !int.TryParse(pair, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value)
                || value is < 0 or > 255)
                return null;

            bytes.Add((byte)value);
        }

        Encoding encoding;
        if (isRegedit4)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            encoding = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.ANSICodePage);
        }
        else
        {
            // An odd byte count would truncate the last UTF-16LE code unit; refuse instead.
            if (bytes.Count % 2 != 0)
                return null;

            encoding = Encoding.Unicode;
        }

        var text = encoding.GetString([.. bytes]);
        return text.EndsWith('\0') ? text[..^1] : text;
    }

    private static IEnumerable<string> ContinuationsJoined(string[] physicalLines)
    {
        var pending = new StringBuilder();

        foreach (var physical in physicalLines)
        {
            if (pending.Length == 0 && physical.TrimStart().StartsWith(';'))
            {
                yield return physical;
                continue;
            }

            if (physical.EndsWith('\\'))
            {
                pending.Append(physical, 0, physical.Length - 1);
                continue;
            }

            pending.Append(physical);
            yield return pending.ToString();
            pending.Clear();
        }

        // A truncated file may end on a continuation; the partial line still gets a chance to parse.
        if (pending.Length > 0)
            yield return pending.ToString();
    }

    private static string Section(string line) => line[1..^1].Trim();

    private static Encoding DetectEncoding(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE ? Encoding.Unicode
        : bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF ? Encoding.BigEndianUnicode
        : Utf8Strict;

    private static string Unescape(string text)
    {
        var builder = new StringBuilder(text.Length);

        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] == '\\' && index + 1 < text.Length && (text[index + 1] == '\\' || text[index + 1] == '"'))
            {
                builder.Append(text[index + 1]);
                index++;
            }
            else
                builder.Append(text[index]);
        }

        return builder.ToString();
    }

    private static string Escape(string text) =>
        text.Replace("\\", "\\\\").Replace("\"", "\\\"");

    private static bool IsControl(char character) => character is < (char)0x20 or (char)0x7F;

}
