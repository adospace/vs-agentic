using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using VsAgentic.Services.Abstractions;
using VsAgentic.Services.ClaudeCli;
using Xunit;

namespace VsAgentic.Services.Tests;

/// <summary>
/// The setup check's line for the settings files. CLI 2.1.332 ignores a whole
/// file for a comment, a trailing comma or a setting of the wrong type
/// (measured 28. 11. with get_settings); the check must not call such a file
/// fine. CLAUDE_CONFIG_DIR points at an empty folder, so the user's own
/// settings do not take part.
/// </summary>
[Collection(ProcessEnvironmentCollection.Name)]
public sealed class SettingsFilesCheckTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vsagentic-settings-check-" + Guid.NewGuid().ToString("N"));
    private readonly string? _oldConfigDir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");

    public SettingsFilesCheckTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "project", ".claude"));
        Directory.CreateDirectory(Path.Combine(_root, "user"));
        Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", Path.Combine(_root, "user"));
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", _oldConfigDir);
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string Project => Path.Combine(_root, "project");
    private string LocalFile => Path.Combine(Project, ".claude", "settings.local.json");

    private IReadOnlyList<SetupCheckItem> Check(string text, IReadOnlyList<SettingsFileError>? cliErrors = null)
    {
        File.WriteAllText(LocalFile, text);
        return ClaudeSetupCheck.CheckSettingsFiles(Project, cliErrors);
    }

    [Fact]
    public void A_valid_file_is_called_valid_json_outside_a_chat()
    {
        var item = Assert.Single(Check("{ \"model\": \"haiku\" }"));
        Assert.Equal(SetupCheckStatus.Ok, item.Status);
        Assert.Contains("valid JSON", item.Detail);
        // Without the CLI the types are not checked, and the line says so.
        Assert.Contains("/doctor", item.Detail);
    }

    [Theory]
    [InlineData("{ \"model\": \"haiku\" }", SetupCheckStatus.Ok)]
    [InlineData("{ \"model\": \"haiku\", }", SetupCheckStatus.Error)]
    public void A_file_that_is_both_the_user_and_the_project_settings_is_named_once(string text, SetupCheckStatus status)
    {
        // As for a chat in the home folder.
        var folder = Path.Combine(Project, ".claude");
        Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", folder);
        var file = Path.Combine(folder, "settings.json");
        File.WriteAllText(file, text);

        var item = Assert.Single(ClaudeSetupCheck.CheckSettingsFiles(Project + Path.DirectorySeparatorChar));

        Assert.Equal(status, item.Status);
        Assert.Equal(2, item.Detail.Split(new[] { file }, StringSplitOptions.None).Length);
    }

    [Theory]
    [InlineData("{ \"model\": \"haiku\", }")]                  // trailing comma
    [InlineData("// note\n{ \"model\": \"haiku\" }")]          // comment
    [InlineData("{ \"model\": \"haiku\"")]                    // missing brace
    [InlineData("[]")]                                        // not an object
    public void A_file_claude_code_cannot_parse_is_an_error(string text)
    {
        var item = Assert.Single(Check(text));
        Assert.Equal(SetupCheckStatus.Error, item.Status);
        Assert.Contains(LocalFile, item.Detail);
        Assert.Contains("ignores all of it", item.Detail);
    }

    [Fact]
    public void A_setting_of_the_wrong_type_comes_from_the_cli()
    {
        var items = Check("{ \"permissions\": { \"allow\": \"x\" } }",
            new[] { new SettingsFileError(LocalFile, "permissions.allow", "Expected array, but received string") });

        var item = Assert.Single(items);
        Assert.Equal(SetupCheckStatus.Error, item.Status);
        Assert.Contains("`permissions.allow`", item.Detail);
        Assert.Contains("Expected array, but received string", item.Detail);
        Assert.Contains("ignores all of it", item.Detail);
    }

    [Fact]
    public void A_file_the_cli_also_rejects_for_its_syntax_is_reported_once()
    {
        var items = Check("{ \"model\": \"haiku\", }",
            new[] { new SettingsFileError(LocalFile, "", "Invalid or malformed JSON") });

        Assert.Single(items);
        Assert.Contains("not valid JSON", items[0].Detail);
    }

    [Fact]
    public void Several_errors_of_one_file_are_one_line()
    {
        var items = Check("{ \"model\": 1, \"permissions\": { \"allow\": \"x\" } }", new[]
        {
            new SettingsFileError(LocalFile, "permissions.allow", "Expected array, but received string"),
            new SettingsFileError(LocalFile, "model", "Expected string, but received number"),
        });

        var item = Assert.Single(items);
        Assert.Contains("`permissions.allow`", item.Detail);
        Assert.Contains("`model`", item.Detail);
    }

    [Fact]
    public void A_file_only_the_cli_knows_is_reported_too()
    {
        var other = Path.Combine(_root, "elsewhere", "settings.json");
        var items = Check("{ }", new[] { new SettingsFileError(other, "", "Invalid or malformed JSON") });

        var item = Assert.Single(items);
        Assert.Equal(SetupCheckStatus.Error, item.Status);
        Assert.Contains(other, item.Detail);
    }

    [Fact]
    public void No_errors_from_the_cli_means_accepted()
    {
        var item = Assert.Single(Check("{ \"model\": \"haiku\" }", Array.Empty<SettingsFileError>()));
        Assert.Equal(SetupCheckStatus.Ok, item.Status);
        Assert.Contains("accepted by Claude Code", item.Detail);
    }

    [Fact]
    public void A_backtick_in_a_setting_does_not_break_the_code_span()
    {
        var item = Assert.Single(Check("{ }",
            new[] { new SettingsFileError(LocalFile, "env.a`b", "Invalid input") }));
        Assert.Contains("`env.a'b`", item.Detail);
    }

    [Fact]
    public void The_errors_are_read_from_a_get_settings_answer()
    {
        // As CLI 2.1.332 answered for a file with "allow": "x" (t20-settings-errors.js).
        using var doc = JsonDocument.Parse(
            "{\"effective\":{},\"sources\":[],\"errors\":[{\"file\":\"C:\\\\p\\\\.claude\\\\settings.local.json\"," +
            "\"path\":\"permissions.allow\",\"message\":\"Expected array, but received string\"}],\"applied\":{}}");

        var error = Assert.Single(ClaudeSetupCheck.ReadSettingsErrors(doc.RootElement));
        Assert.Equal(@"C:\p\.claude\settings.local.json", error.File);
        Assert.Equal("permissions.allow", error.Setting);
        Assert.Equal("Expected array, but received string", error.Message);
    }

    [Fact]
    public void An_answer_without_errors_has_none()
    {
        using var doc = JsonDocument.Parse("{\"effective\":{\"model\":\"haiku\"},\"sources\":[],\"applied\":{}}");
        Assert.Empty(ClaudeSetupCheck.ReadSettingsErrors(doc.RootElement));
    }
}
