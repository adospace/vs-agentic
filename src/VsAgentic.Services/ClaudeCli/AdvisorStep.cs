using System.Text.Json;

namespace VsAgentic.Services.ClaudeCli;

/// <summary>
/// Reads the answer of an advisor call, an <c>advisor_tool_result</c> block,
/// for the step in the transcript. Its <c>content.type</c> is one of:
/// <list type="bullet">
/// <item><c>advisor_result</c>: the advice as <c>text</c>, for advisor models
/// whose answer the API returns in clear (per the API documentation).</item>
/// <item><c>advisor_redacted_result</c>: the advice as <c>encrypted_content</c>,
/// which only the model can read. Measured with Opus 5.5 on CLI 2.1.332.</item>
/// <item><c>advisor_tool_result_error</c>: no advice, and an <c>error_code</c>
/// (measured: <c>overloaded</c>, on CLI 2.1.302).</item>
/// </list>
/// </summary>
public static class AdvisorStep
{
    public const string RedactedBody = "The advice reached Claude encrypted, so it cannot be shown here.";

    /// <summary>Whether the advisor answered, and what the step shows below its title.</summary>
    public static (bool Answered, string? Body) ReadResult(JsonElement block)
    {
        if (!block.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Object)
            return (true, null);

        switch (CliProcessInfo.ReadString(content, "type"))
        {
            case "advisor_result":
                var text = CliProcessInfo.ReadString(content, "text");
                return (true, string.IsNullOrWhiteSpace(text) ? null : text);

            case "advisor_redacted_result":
                return (true, RedactedBody);

            case "advisor_tool_result_error":
                var code = CliProcessInfo.ReadString(content, "error_code");
                return (false, string.IsNullOrEmpty(code) ? "The API returned an error." : $"The API returned the error `{code}`.");

            default:
                // A kind added after 2.1.332: the call still happened.
                return (true, null);
        }
    }
}
