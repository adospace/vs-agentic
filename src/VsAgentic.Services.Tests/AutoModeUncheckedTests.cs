using System.Text.Json;
using VsAgentic.Services.ClaudeCli;
using Xunit;

namespace VsAgentic.Services.Tests;

/// <summary>
/// Calls that auto mode refused because its safety check could not run. The
/// events are those CLI 2.1.340 sent with the check unavailable (a proxy that
/// dropped the server-side check and failed the local one).
/// </summary>
public class AutoModeUncheckedTests
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement;

    private const string Denied =
        "{\"type\":\"system\",\"subtype\":\"permission_denied\",\"tool_name\":\"Bash\",\"tool_use_id\":\"toolu_016xSbNapT8FSi5WFuyxfb1i\","
        + "\"decision_reason_type\":\"classifier\",\"decision_reason\":\"Classifier unavailable\","
        + "\"message\":\"claude-sonnet-5[1m] is temporarily unavailable (server error), so auto mode cannot determine the safety of Bash right now.\"}";

    private const string Result =
        "{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":true,"
        + "\"result\":\"I couldn't run the command, so it isn't done.\","
        + "\"errors\":[\"Auto mode could not check some actions Claude tried, so they did not run: Bash (2 calls). To run them, try again or use another permission mode. [auto_mode_unchecked]\"],"
        + "\"permission_denials\":[{\"tool_name\":\"Bash\",\"tool_use_id\":\"toolu_016xSbNapT8FSi5WFuyxfb1i\",\"tool_input\":{\"command\":\"curl -s https://example.com -o a30-page.html\"},\"auto_mode_unchecked\":\"no_verdict\"}],"
        + "\"stop_reason\":\"end_turn\",\"terminal_reason\":\"completed\"}";

    [Fact]
    public void Denial_without_a_check_is_recognised()
    {
        Assert.True(AutoModeUnchecked.TryReadDenial(Json(Denied), out var id));
        Assert.Equal("toolu_016xSbNapT8FSi5WFuyxfb1i", id);
    }

    [Fact]
    public void Denial_the_check_made_is_not()
    {
        var blocked = Denied.Replace("Classifier unavailable", "Downloads and runs a script from the internet");
        Assert.False(AutoModeUnchecked.TryReadDenial(Json(blocked), out _));
    }

    [Fact]
    public void Denial_by_a_rule_is_not()
    {
        var rule = Denied.Replace("\"classifier\"", "\"rule\"");
        Assert.False(AutoModeUnchecked.TryReadDenial(Json(rule), out _));
    }

    [Theory]
    [InlineData("claude-sonnet-5[1m] is temporarily unavailable (server error), so auto mode cannot determine the safety of Bash right now. Wait a moment and then try this action again.")]
    [InlineData("The server-side auto mode classifier gave no verdict (the server returned none), so auto mode cannot determine the safety of Bash. This is a hard failure, not a transient one.")]
    public void Tool_result_of_an_unchecked_call_is_recognised(string text) =>
        Assert.True(AutoModeUnchecked.IsUncheckedResult(text));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Permission for this action was denied by the Claude Code auto mode classifier. Reason: x. If you have other tasks")]
    [InlineData("Exit code 1\ncurl: (6) Could not resolve host: example.com")]
    public void Other_tool_results_are_not(string? text) =>
        Assert.False(AutoModeUnchecked.IsUncheckedResult(text));

    [Fact]
    public void Result_gives_the_advice_without_its_tag()
    {
        Assert.True(AutoModeUnchecked.TryReadResultNotice(Json(Result), out var notice));
        Assert.Equal(
            "Auto mode could not check some actions Claude tried, so they did not run: Bash (2 calls). To run them, try again or use another permission mode.",
            notice);
    }

    [Fact]
    public void Result_without_errors_gives_a_notice_of_its_own()
    {
        var noErrors = Result.Replace(
            "\"errors\":[\"Auto mode could not check some actions Claude tried, so they did not run: Bash (2 calls). To run them, try again or use another permission mode. [auto_mode_unchecked]\"],",
            "");
        Assert.True(AutoModeUnchecked.TryReadResultNotice(Json(noErrors), out var notice));
        Assert.StartsWith("Auto mode could not check some actions", notice);
    }

    [Fact]
    public void Result_with_another_error_is_a_failure()
    {
        var other = Result.Replace("\"errors\":[", "\"errors\":[\"Request timed out\",");
        Assert.False(AutoModeUnchecked.TryReadResultNotice(Json(other), out _));
    }

    [Fact]
    public void Result_without_unchecked_denials_is_a_failure()
    {
        var checkedDenial = Result.Replace(",\"auto_mode_unchecked\":\"no_verdict\"", "");
        Assert.False(AutoModeUnchecked.TryReadResultNotice(Json(checkedDenial), out _));
        Assert.False(AutoModeUnchecked.TryReadResultNotice(Json("{\"type\":\"result\",\"is_error\":true,\"result\":\"API Error: 500\"}"), out _));
    }

    [Fact]
    public void Check_ends_warning_is_recognised_by_its_tag()
    {
        Assert.True(AutoModeUnchecked.IsCheckEndsNotice(Json(
            "{\"type\":\"system\",\"subtype\":\"informational\",\"tag\":\"auto_mode_check_ends\",\"level\":\"warning\",\"content\":\"Auto mode's built-in safety check ends by January 15, 2027.\"}")));
        Assert.False(AutoModeUnchecked.IsCheckEndsNotice(Json(
            "{\"type\":\"system\",\"subtype\":\"informational\",\"level\":\"warning\",\"content\":\"x\"}")));
    }
}
