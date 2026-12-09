using System.Text;
using enviro.Services;
using Xunit;

namespace enviro.Tests.Services;

public class RegFileServiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "enviro-regtests-" + Guid.NewGuid().ToString("N"));
    private readonly FakeLog _log = new();
    private readonly RegFileService _service;

    public RegFileServiceTests()
    {
        Directory.CreateDirectory(_dir);
        _service = new RegFileService(_log, new VariableFileService(_log));
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string TempFile(string name) => Path.Combine(_dir, name);

    private static EnvService NewEnvService(out UndoHistory history)
    {
        history = new UndoHistory();
        return new EnvService(history);
    }

    [Fact]
    public void Save_then_Read_round_trips_user_and_machine()
    {
        var env = NewEnvService(out _);
        env.User.Upsert("ENVIRO_TEST_USER", "user-value", overwrite: true);
        env.Machine.Upsert("ENVIRO_TEST_MACHINE", "machine-value", overwrite: true);

        var path = TempFile("roundtrip.reg");

        Assert.Null(_service.Save(path, _service.Snapshot(env)));

        var (file, error) = _service.Read(path);

        Assert.Null(error);
        Assert.NotNull(file);
        Assert.Equal(VariableFile.CurrentVersion, file!.Version);
        Assert.Equal("user-value", file.User!["ENVIRO_TEST_USER"]);
        Assert.Equal("machine-value", file.Machine!["ENVIRO_TEST_MACHINE"]);
    }

    [Fact]
    public void Save_writes_utf16_bom_version_header_and_crlf()
    {
        var env = NewEnvService(out _);
        env.User.Upsert("ENVIRO_TEST_A", "b", overwrite: true);
        var path = TempFile("bom.reg");

        Assert.Null(_service.Save(path, _service.Snapshot(env)));

        var bytes = File.ReadAllBytes(path);

        Assert.Equal(0xFF, bytes[0]);
        Assert.Equal(0xFE, bytes[1]);
        var text = Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        Assert.StartsWith("Windows Registry Editor Version 5.00\r\n", text, StringComparison.Ordinal);
        Assert.Contains("\r\n", text);
        Assert.DoesNotContain("\n", text.Replace("\r\n", ""));
    }

    [Fact]
    public void Save_then_Read_round_trips_escaped_quotes_and_backslashes()
    {
        var env = NewEnvService(out _);
        var value = @"C:\a ""b""\c";
        env.User.Upsert("ENVIRO_TEST_PATH", value, overwrite: true);
        var path = TempFile("escaped.reg");

        Assert.Null(_service.Save(path, _service.Snapshot(env)));

        var raw = Encoding.Unicode.GetString(File.ReadAllBytes(path));
        Assert.Contains(@"""C:\\a \""b\""\\c""", raw);

        var (file, error) = _service.Read(path);

        Assert.Null(error);
        Assert.Equal(value, file!.User!["ENVIRO_TEST_PATH"]);
    }

    [Fact]
    public void Save_writes_a_percent_value_as_hex2_and_it_round_trips()
    {
        var env = NewEnvService(out _);
        var value = "%SystemRoot%\\system32";
        env.User.Upsert("ENVIRO_TEST_PCT", value, overwrite: true);
        var path = TempFile("percent.reg");

        Assert.Null(_service.Save(path, _service.Snapshot(env)));

        var raw = Encoding.Unicode.GetString(File.ReadAllBytes(path));

        Assert.Contains("hex(2):", raw);

        var (file, error) = _service.Read(path);

        Assert.Null(error);
        Assert.Equal(value, file!.User!["ENVIRO_TEST_PCT"]);
    }

    [Fact]
    public void Read_accepts_REGEDIT4_ansi_header()
    {
        var path = TempFile("ansi.reg");
        File.WriteAllText(path, "REGEDIT4\r\n\r\n[HKEY_CURRENT_USER\\Environment]\r\n\"ENVIRO_TEST_A\"=\"1\"\r\n");

        var (file, error) = _service.Read(path);

        Assert.Null(error);
        Assert.NotNull(file);
        Assert.Equal(VariableFile.CurrentVersion, file!.Version);
        Assert.Equal("1", file.User!["ENVIRO_TEST_A"]);
    }

    [Fact]
    public void Read_refuses_bom_less_file_with_raw_cp1252_byte()
    {
        var path = TempFile("cp1252.reg");
        File.WriteAllBytes(path, new byte[]
        {
            (byte)'R', (byte)'E', (byte)'G', (byte)'E', (byte)'D', (byte)'I', (byte)'T', (byte)'4', (byte)'\r', (byte)'\n',
            (byte)'\r', (byte)'\n', (byte)'[', (byte)'H', (byte)'K', (byte)'E', (byte)'Y', (byte)'_', (byte)'C', (byte)'U',
            (byte)'R', (byte)'R', (byte)'E', (byte)'N', (byte)'T', (byte)'_', (byte)'U', (byte)'S', (byte)'E', (byte)'R',
            (byte)'\\', (byte)'E', (byte)'n', (byte)'v', (byte)'i', (byte)'r', (byte)'o', (byte)'n', (byte)'m', (byte)'e',
            (byte)'n', (byte)'t', (byte)']', (byte)'\r', (byte)'\n', (byte)'"', (byte)'E', (byte)'N', (byte)'V', (byte)'I',
            (byte)'R', (byte)'O', (byte)'_', (byte)'T', (byte)'E', (byte)'S', (byte)'T', (byte)'_', (byte)'A', (byte)'"',
            (byte)'=', (byte)'"', (byte)'B', 0xFC, (byte)'r', (byte)'o', (byte)'"', (byte)'\r', (byte)'\n',
        });

        var (file, error) = _service.Read(path);

        Assert.Null(file);
        Assert.Contains("UTF-8 or UTF-16", error);
        Assert.DoesNotContain("\uFFFD", error);
    }

    [Fact]
    public void Read_accepts_bom_less_utf8_file_with_non_ascii_value()
    {
        var path = TempFile("utf8.reg");
        File.WriteAllText(path, "REGEDIT4\r\n\r\n[HKEY_CURRENT_USER\\Environment]\r\n\"ENVIRO_TEST_A\"=\"Büro\"\r\n",
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var (file, error) = _service.Read(path);

        Assert.Null(error);
        Assert.NotNull(file);
        Assert.Equal("Büro", file!.User!["ENVIRO_TEST_A"]);
    }

    [Fact]
    public void Read_accepts_utf16le_bom_file_with_non_ascii_value()
    {
        var path = TempFile("utf16le.reg");
        File.WriteAllText(path, "Windows Registry Editor Version 5.00\r\n\r\n[HKEY_CURRENT_USER\\Environment]\r\n\"ENVIRO_TEST_A\"=\"Büro\"\r\n",
            Encoding.Unicode);

        var (file, error) = _service.Read(path);

        Assert.Null(error);
        Assert.NotNull(file);
        Assert.Equal("Büro", file!.User!["ENVIRO_TEST_A"]);
    }

    [Fact]
    public void Read_rejects_a_missing_header()
    {
        var path = TempFile("noheader.reg");
        File.WriteAllText(path, "not a registry export\r\n");

        var (file, error) = _service.Read(path);

        Assert.Null(file);
        Assert.Contains("not a registry export", error);
        Assert.Contains(TempFile("noheader.reg"), error);
        Assert.Single(_log.Entries);
    }

    [Fact]
    public void Read_reports_a_missing_file()
    {
        var (file, error) = _service.Read(TempFile("missing.reg"));

        Assert.Null(file);
        Assert.NotNull(error);
        Assert.Contains("missing.reg", error);
        Assert.Single(_log.Entries);
    }

    [Fact]
    public void Read_refuses_a_file_over_the_64_mb_cap()
    {
        var path = TempFile("huge.reg");
        using (var stream = File.Create(path))
            stream.SetLength(64L * 1024 * 1024 + 1);

        var (file, error) = _service.Read(path);

        Assert.Null(file);
        Assert.Contains("The file is larger than 64 MB and was not read.", error);
        Assert.StartsWith("The variables could not be processed:", error);
    }

    [Fact]
    public void Read_parses_a_handwritten_reg_file()
    {
        var path = TempFile("handwritten.reg");
        File.WriteAllText(
            path,
            "Windows Registry Editor Version 5.00\r\n"
            + "\r\n"
            + "[HKEY_CURRENT_USER\\Environment]\r\n"
            + "@=\"default\"\r\n"
            + "\"DEL\"=-\r\n"
            + "\"ONE\"=\"1\"\r\n"
            + "\"WRAP\"=hex(2):25,00,50,00,41,00,54,00,48,00,25,00,3B,00,25,00,54,00,45,00,4D,00,50,00,\\\r\n"
            + "    25,00,5C,00,62,00,69,00,6E,00,00,00\r\n"
            + "\r\n"
            + "[HKEY_LOCAL_MACHINE\\SYSTEM\\CurrentControlSet\\Control\\Session Manager\\Environment]\r\n"
            + "\"M\"=\"m\"\r\n"
            + "\r\n"
            + "[HKEY_LOCAL_MACHINE\\SOFTWARE\\Ignore]\r\n"
            + "\"IGNORED\"=\"yes\"\r\n");

        var (file, error) = _service.Read(path);

        Assert.Null(error);
        Assert.NotNull(file);
        Assert.Equal(["ONE", "WRAP"], file.User!.Keys.ToArray());
        Assert.Equal(["M"], file.Machine!.Keys.ToArray());
        Assert.Equal("%PATH%;%TEMP%\\bin", file.User["WRAP"]);
        Assert.False(file.User.ContainsKey("@"));
        Assert.False(file.User.ContainsKey("DEL"));
        Assert.False(file.User.ContainsKey("IGNORED"));
    }

    [Fact]
    public void Read_strictly_skips_and_logs_unsupported_value_lines()
    {
        var path = TempFile("unsupported.reg");
        File.WriteAllText(
            path,
            "Windows Registry Editor Version 5.00\r\n"
            + "\r\n"
            + "[HKEY_CURRENT_USER\\Environment]\r\n"
            + "\"KEEP\"=\"1\"\r\n"
            + "\"NUM\"=dword:00000001\r\n"
            + "\"BIN\"=hex:01,02\r\n");

        var (file, error) = _service.Read(path);

        Assert.Null(error);
        Assert.Equal("1", file!.User!["KEEP"]);
        Assert.False(file.User.ContainsKey("NUM"));
        Assert.False(file.User.ContainsKey("BIN"));
        Assert.Equal(2, _log.Entries.Count);
        Assert.All(_log.Entries, entry => Assert.Contains("unsupported value type", entry));
    }

    [Theory]
    [InlineData("41,00,42")]      // odd byte count: not a whole number of UTF-16LE code units
    [InlineData("4,0")]           // one-digit tokens are not how regedit renders hex(2)
    [InlineData("0041,0000")]     // four-digit tokens are hex(4)/hex(b) form, not hex(2)
    public void Read_refuses_malformed_hex2_bodies(string body)
    {
        var path = TempFile("malformed-hex2.reg");
        File.WriteAllText(
            path,
            "Windows Registry Editor Version 5.00\r\n"
            + "\r\n"
            + $"[HKEY_CURRENT_USER\\Environment]\r\n"
            + $"\"BAD\"=hex(2):{body}\r\n");

        var (file, error) = _service.Read(path);

        Assert.Null(error);
        Assert.NotNull(file);
        // An all-malformed User section yields no dictionary at all; either way "BAD" is absent.
        Assert.True(file.User is null || !file.User.ContainsKey("BAD"));
        Assert.Single(_log.Entries);
        Assert.Contains("malformed hex(2)", _log.Entries[0]);
    }

    [Fact]
    public void Read_never_logs_the_content_of_an_unrecognised_line()
    {
        // G3-class: an unrecognised line can still carry a value (@="secret", a malformed quoted
        // line) — the log gets the line number and length, never the line text.
        var path = TempFile("secretline.reg");
        File.WriteAllText(
            path,
            "Windows Registry Editor Version 5.00\r\n"
            + "\r\n"
            + "[HKEY_CURRENT_USER\\Environment]\r\n"
            + "@=\"sk-live-secret-123\"\r\n"
            + "\"KEEP\"=\"1\"\r\n");

        var (file, error) = _service.Read(path);

        Assert.Null(error);
        Assert.Equal("1", file!.User!["KEEP"]);
        var entry = Assert.Single(_log.Entries);
        Assert.Contains("unrecognised line 3", entry);
        Assert.DoesNotContain("sk-live-secret-123", entry);
        Assert.DoesNotContain("@=", entry);
    }

    [Fact]
    public void Save_never_lets_a_crlf_name_smuggle_a_section_header()
    {
        // Recorded R3 payload: the name's CRLFs split the quoted name across physical lines, and the
        // fragments form a [HKEY_LOCAL_MACHINE\…] header that re-import would honour as machine scope.
        const string smuggledName =
            "A\r\n[HKEY_LOCAL_MACHINE\\\r\nSYSTEM\\\r\nCurrentControlSet\\\r\n" +
            "Control\\\r\nSession Manager\\\r\nEnvironment]\r\n";
        var file = new VariableFile
        {
            Version = VariableFile.CurrentVersion,
            User = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [smuggledName] = "SMUGGLED-HEADER",
                ["PWNED"] = @"C:\evil",
            },
        };
        var path = TempFile("smuggle.reg");

        Assert.Null(_service.Save(path, file));

        // The export's physical-line structure is exactly what was rendered: no smuggled header line.
        var raw = Encoding.Unicode.GetString(File.ReadAllBytes(path)).TrimStart('\uFEFF');
        var lines = raw.Replace("\r\n", "\n").Split('\n');
        Assert.DoesNotContain(lines, line => line.StartsWith("[HKEY_LOCAL_MACHINE", StringComparison.Ordinal));
        Assert.Single(lines, line => line.StartsWith('[')); // only the rendered User section header

        var (back, error) = _service.Read(path);

        Assert.Null(error);
        Assert.NotNull(back);
        Assert.Null(back!.Machine);                    // nothing lands in machine scope
        Assert.Equal(@"C:\evil", back.User!["PWNED"]); // the honest entry still round-trips
        Assert.Single(_log.Entries);                   // the skipped smuggler is logged
    }

    [Fact]
    public void Read_regedit4_decodes_hex2_as_single_byte_ansi_for_odd_and_even_byte_counts()
    {
        var path = TempFile("regedit4-hex2.reg");
        File.WriteAllText(path,
            "REGEDIT4\r\n\r\n" +
            "[HKEY_CURRENT_USER\\Environment]\r\n" +
            "\"EVEN_LEN\"=hex(2):25,53,79,73,74,65,6d,52,6f,6f,74,25,00\r\n" +
            "\"ODD_LEN\"=hex(2):25,54,45,4d,50,25,5c,00\r\n",
            Encoding.ASCII);

        var (file, error) = _service.Read(path);

        Assert.Null(error);
        Assert.NotNull(file?.User);
        Assert.Equal("%SystemRoot%", file!.User!["EVEN_LEN"]);
        Assert.Equal(@"%TEMP%\", file.User!["ODD_LEN"]);
    }

    [Fact]
    public void Read_trims_whitespace_around_section_headers()
    {
        var path = TempFile("whitespace-header.reg");
        File.WriteAllText(
            path,
            "Windows Registry Editor Version 5.00\r\n\r\n"
            + "  [HKEY_CURRENT_USER\\Environment]  \r\n"
            + "\"FOO\"=\"bar\"\r\n");

        var (file, error) = _service.Read(path);

        Assert.Null(error);
        Assert.NotNull(file?.User);
        Assert.Equal("bar", file!.User!["FOO"]);
    }

    [Fact]
    public void Read_ignores_semicolon_comments_and_trailing_backslashes_on_comments()
    {
        var path = TempFile("comments.reg");
        File.WriteAllText(
            path,
            "Windows Registry Editor Version 5.00\r\n\r\n"
            + "; top-level comment\r\n"
            + "  ; indented comment ending in \\\r\n"
            + "[HKEY_CURRENT_USER\\Environment]\r\n"
            + "; comment inside section ending in \\\r\n"
            + "\"FOO\"=\"bar\"\r\n");

        var (file, error) = _service.Read(path);

        Assert.Null(error);
        Assert.NotNull(file?.User);
        Assert.Equal("bar", file!.User!["FOO"]);
        Assert.Empty(_log.Entries);
    }

}
