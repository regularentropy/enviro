using System.Text.Json;
using enviro.Services;
using Xunit;

namespace enviro.Tests.Services;

/// <summary>
/// <see cref="LogRedactor"/> is the single place where everything headed for the log is
/// scrubbed: user paths become placeholders, secrets in key=value pairs / URL query strings /
/// long tokens are masked, control characters are escaped, records are capped, and exceptions
/// are rendered without input-file fragments (<see cref="JsonException"/>).
/// </summary>
public class LogRedactorTests
{
    private static string ProfilePath => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    [Fact]
    public void User_profile_path_becomes_a_placeholder()
    {
        var input = ProfilePath + Path.DirectorySeparatorChar + "Documents" + Path.DirectorySeparatorChar + "secrets.txt";

        var redacted = LogRedactor.Redact(input);

        Assert.Contains("%USERPROFILE%", redacted);
        Assert.DoesNotContain(ProfilePath, redacted);
    }

    [Fact]
    public void Password_assignment_is_masked_but_the_key_stays()
    {
        var redacted = LogRedactor.Redact("password=hunter2");

        Assert.Contains("password=***", redacted);
        Assert.DoesNotContain("hunter2", redacted);
    }

    [Fact]
    public void Json_style_api_key_is_masked()
    {
        var redacted = LogRedactor.Redact("\"api_key\": \"sk-123\"");

        Assert.Contains("api_key", redacted);
        Assert.Contains("***", redacted);
        Assert.DoesNotContain("sk-123", redacted);
    }

    [Fact]
    public void Url_query_string_is_masked_but_scheme_host_and_path_stay_visible()
    {
        var redacted = LogRedactor.Redact("see https://example.com/callback?token=abc123&state=xyz for details");

        Assert.Contains("https://example.com/callback?<redacted>", redacted);
        Assert.DoesNotContain("abc123", redacted);
    }

    [Fact]
    public void Long_high_entropy_token_is_masked()
    {
        var token = new string('a', 20) + new string('1', 20); // 40 chars, base64url/hex alphabet

        var redacted = LogRedactor.Redact("bearer " + token);

        Assert.DoesNotContain(token, redacted);
        Assert.Contains("***", redacted);
    }

    [Fact]
    public void Bearer_scheme_and_token_are_both_masked()
    {
        var redacted = LogRedactor.Redact("Authorization: Bearer abc123");

        Assert.DoesNotContain("abc123", redacted);
        Assert.DoesNotContain("Bearer", redacted);
        Assert.Contains("Authorization", redacted);
        Assert.Equal("Authorization: ***", redacted);
    }

    [Fact]
    public void Multi_word_quoted_secret_is_fully_masked()
    {
        var redacted = LogRedactor.Redact("\"password\": \"two words secret\"");

        Assert.DoesNotContain("two", redacted);
        Assert.DoesNotContain("words", redacted);
        Assert.DoesNotContain("secret", redacted);
        Assert.Contains("\"password\": \"***\"", redacted);
    }

    [Fact]
    public void Control_characters_are_escaped()
    {
        Assert.Contains("a\\u000d\\u000b", LogRedactor.Redact("a\r\u000b"));
        Assert.Contains("a\\u0007b", LogRedactor.Redact("a\u0007b"));
        Assert.Contains("a\\u009fb", LogRedactor.Redact("a\u009fb"));
    }

    [Fact]
    public void Long_record_is_truncated_with_a_marker()
    {
        // No 32-char alnum run, so the token mask does not fire and the length cap does.
        var input = string.Concat(Enumerable.Repeat("lorem ipsum ", 1000));

        var redacted = LogRedactor.Redact(input);

        Assert.EndsWith("…<truncated>", redacted);
        Assert.True(redacted.Length <= LogRedactor.MaxEntryLength + "…<truncated>".Length);
    }

    [Fact]
    public void JsonException_renders_structure_only_without_the_input_fragment()
    {
        const string secretFragment = "s3cr3t-value";
        var ex = new JsonException(
            $"Unexpected character '{secretFragment}' while parsing", 
            path: "$.password", lineNumber: 3, bytePositionInLine: 12);

        var rendered = LogRedactor.RenderException(ex);

        Assert.Contains("System.Text.Json.JsonException", rendered);
        Assert.Contains("line 3", rendered);
        Assert.Contains("byte 12", rendered);
        Assert.Contains("$.password", rendered);
        Assert.DoesNotContain(secretFragment, rendered);
    }

    [Fact]
    public void Inner_exceptions_are_rendered_recursively_with_redacted_messages()
    {
        var inner = new InvalidOperationException("inner password=x1");
        var outer = new Exception("outer failed", inner);

        var rendered = LogRedactor.RenderException(outer);

        Assert.Contains("System.Exception: outer failed", rendered);
        Assert.Contains("--->", rendered);
        Assert.Contains("System.InvalidOperationException: inner password=***", rendered);
        Assert.DoesNotContain("x1", rendered);
    }

    [Fact]
    public void Inner_exception_chain_is_capped_at_three_levels()
    {
        Exception ex = new Exception("depth-4");
        ex = new Exception("depth-3", ex);
        ex = new Exception("depth-2", ex);
        ex = new Exception("depth-1", ex);
        ex = new Exception("depth-0", ex);

        var rendered = LogRedactor.RenderException(ex);

        Assert.Contains("depth-0", rendered);
        Assert.Contains("depth-3", rendered);
        Assert.DoesNotContain("depth-4", rendered);
    }

    private sealed class StubStackTraceException(string message, string stackTrace) : Exception(message)
    {
        public override string StackTrace => stackTrace;
    }

    [Fact]
    public void Stack_trace_and_message_are_redacted()
    {
        var ex = new StubStackTraceException(
            "boom password=msgsecret",
            $"at Foo.Bar() in {ProfilePath}\\src\\file.cs:line 1");

        var rendered = LogRedactor.RenderException(ex);

        Assert.DoesNotContain("msgsecret", rendered);
        Assert.Contains("password=***", rendered);
        Assert.DoesNotContain(ProfilePath, rendered);
        Assert.Contains("%USERPROFILE%", rendered);
    }
}
