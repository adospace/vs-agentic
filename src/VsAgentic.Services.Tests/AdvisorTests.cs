using System.Text.Json;
using VsAgentic.Services.Abstractions;
using VsAgentic.Services.ClaudeCli;
using VsAgentic.Services.Configuration;
using Xunit;

namespace VsAgentic.Services.Tests;

/// <summary>
/// The advisor as the CLI reports it. The JSON is what CLI 2.1.332 sent on raw
/// stream-json (5. 12. 2026), shortened to the fields read.
/// </summary>
public class AdvisorTests
{
    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement;

    // ── get_settings ──────────────────────────────────────────────────────

    [Fact]
    public void Applied_advisor_is_read()
    {
        var status = AdvisorStatus.Read(Json("""{"applied":{"model":"claude-sonnet-5-5","effort":"medium","advisor":"claude-opus-5-5"}}"""));
        Assert.True(status.Known);
        Assert.True(status.IsOn);
        Assert.Equal("claude-opus-5-5", status.Model);
    }

    [Fact]
    public void Null_advisor_is_known_and_off()
    {
        var status = AdvisorStatus.Read(Json("""{"applied":{"model":"claude-sonnet-5-5","advisor":null}}"""));
        Assert.True(status.Known);
        Assert.False(status.IsOn);
    }

    [Theory]
    [InlineData("""{"applied":{"model":"claude-sonnet-5-5"}}""")]
    [InlineData("""{"effective":{}}""")]
    [InlineData("""{"applied":{"advisor":5}}""")]
    public void A_CLI_without_the_field_has_not_said(string json)
    {
        var status = AdvisorStatus.Read(Json(json));
        Assert.False(status.Known);
        Assert.False(status.IsOn);
    }

    // ── The models offered ────────────────────────────────────────────────

    [Fact]
    public void Choices_come_from_the_command_hint_without_off()
    {
        var commands = new[]
        {
            new ClaudeCommandInfo("model", null, "[model]", IsBuiltin: true),
            new ClaudeCommandInfo("advisor", "Let Claude consult a stronger model at key moments", "[fable|opus|sonnet|off]", IsBuiltin: true),
        };
        Assert.Equal(new[] { "fable", "opus", "sonnet" }, ClaudeAdvisor.Choices(commands));
    }

    [Fact]
    public void No_command_means_no_advisor()
    {
        Assert.Null(ClaudeAdvisor.Choices(new[] { new ClaudeCommandInfo("model", null, null, IsBuiltin: true) }));
        Assert.Null(ClaudeAdvisor.Choices(null));
    }

    [Fact]
    public void A_skill_of_the_same_name_is_not_the_command()
    {
        var commands = new[] { new ClaudeCommandInfo("advisor", null, "[x|y]", IsBuiltin: false) };
        Assert.Null(ClaudeAdvisor.Choices(commands));
    }

    [Theory]
    [InlineData("opus", "Opus 5.5")]
    [InlineData("claude-opus-5-5", "Opus 5.5")]
    [InlineData("fable", "Fable")]
    [InlineData("claude-fable-5-2", "Fable 5.2")]
    public void Names_come_from_the_model_list_when_it_has_them(string model, string expected)
    {
        var models = new[]
        {
            new ClaudeModelInfo("", "Default (recommended)", null, null, null),
            new ClaudeModelInfo("opus", "Opus 5.5", null, "claude-opus-5-5", null),
        };
        Assert.Equal(expected, ClaudeAdvisor.DisplayName(model, models));
    }

    // ── The step in the transcript ────────────────────────────────────────

    [Fact]
    public void Encrypted_advice_is_an_answer_without_text()
    {
        var (answered, body) = AdvisorStep.ReadResult(Json(
            """{"type":"advisor_tool_result","tool_use_id":"srvtoolu_01","content":{"type":"advisor_redacted_result","encrypted_content":"Et4I"}}"""));
        Assert.True(answered);
        Assert.Equal(AdvisorStep.RedactedBody, body);
    }

    [Fact]
    public void Clear_advice_is_shown()
    {
        var (answered, body) = AdvisorStep.ReadResult(Json(
            """{"type":"advisor_tool_result","tool_use_id":"srvtoolu_01","content":{"type":"advisor_result","text":"Check the null case first."}}"""));
        Assert.True(answered);
        Assert.Equal("Check the null case first.", body);
    }

    [Fact]
    public void An_error_names_its_code()
    {
        var (answered, body) = AdvisorStep.ReadResult(Json(
            """{"type":"advisor_tool_result","tool_use_id":"srvtoolu_01","content":{"type":"advisor_tool_result_error","error_code":"overloaded"}}"""));
        Assert.False(answered);
        Assert.Contains("overloaded", body);
    }

    [Fact]
    public void An_unknown_kind_still_counts_as_a_call()
    {
        var (answered, body) = AdvisorStep.ReadResult(Json(
            """{"type":"advisor_tool_result","tool_use_id":"srvtoolu_01","content":{"type":"advisor_something_new"}}"""));
        Assert.True(answered);
        Assert.Null(body);
    }
}
