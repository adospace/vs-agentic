using System;
using System.Collections.Generic;
using System.Text.Json;

namespace VsAgentic.Services.ClaudeCli;

/// <summary>
/// An action that auto mode refused because its safety check could not run:
/// an outage, or a proxy or gateway on the way to the API that drops the check.
/// The action was not judged unsafe. Measured on CLI 2.1.340:
/// <list type="bullet">
/// <item><c>system/permission_check_status</c> with <c>checking</c>, then
/// <c>done</c>, for the call; each check of a refused call takes about 10 s.</item>
/// <item><c>system/permission_denied</c> with <c>decision_reason_type</c>
/// "classifier" and <c>decision_reason</c> "Classifier unavailable", before
/// the tool result. Only with <c>--permission-prompt-tool stdio</c>; with the
/// MCP permission tool the text of the tool result is the only sign.</item>
/// <item>A result with <c>is_error</c>, Claude's reply in <c>result</c>, the
/// call in <c>permission_denials</c> with <c>auto_mode_unchecked</c>, and what
/// to do in <c>errors</c>, tagged <c>[auto_mode_unchecked]</c>. The CLI does
/// not exit.</item>
/// </list>
/// </summary>
public static class AutoModeUnchecked
{
    private const string UnavailableReason = "Classifier unavailable";
    private const string ErrorTag = "[auto_mode_unchecked]";

    /// <summary>The <c>tag</c> of the CLI's warning that its local check ends
    /// and the server-side check does not get through.</summary>
    public const string CheckEndsTag = "auto_mode_check_ends";

    /// <summary>Added to the title of a step while auto mode checks it.</summary>
    public const string CheckingSuffix = " · auto mode is checking";

    /// <summary>The line a refused step shows above its input.</summary>
    public const string BodyLine =
        "**Not checked by auto mode:** the safety check was not available, so this did not run. It was not judged unsafe.";

    public const string NoticeTitle = "Auto mode could not check some actions";

    private const string FallbackNotice =
        "Auto mode could not check some actions Claude tried, so they did not run. "
        + "To run them, try again or use another permission mode.";

    /// <summary>
    /// True when <paramref name="evt"/> is a <c>permission_denied</c> event for
    /// a call whose check could not run. A call the check refused as unsafe
    /// carries its own reason and is not one of these.
    /// </summary>
    public static bool TryReadDenial(JsonElement evt, out string toolUseId)
    {
        toolUseId = "";
        if (CliProcessInfo.ReadString(evt, "decision_reason_type") != "classifier") return false;
        if (CliProcessInfo.ReadString(evt, "decision_reason") != UnavailableReason) return false;
        if (CliProcessInfo.ReadString(evt, "tool_use_id") is not { Length: > 0 } id) return false;
        toolUseId = id;
        return true;
    }

    /// <summary>
    /// True when the error of a result is only that auto mode could not check
    /// some calls. <paramref name="notice"/> is then what the CLI says to do,
    /// without its tag. A result with any other error line is a real failure.
    /// </summary>
    public static bool TryReadResultNotice(JsonElement result, out string notice)
    {
        notice = "";
        if (!HasUncheckedDenial(result)) return false;

        var lines = new List<string>();
        if (result.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array)
        {
            foreach (var e in errors.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.String) continue;
                var line = e.GetString()?.Trim();
                if (string.IsNullOrEmpty(line)) continue;
                if (!line!.EndsWith(ErrorTag, StringComparison.Ordinal)) return false;
                lines.Add(line.Substring(0, line.Length - ErrorTag.Length).TrimEnd());
            }
        }

        notice = lines.Count > 0 ? string.Join("\n", lines) : FallbackNotice;
        return true;
    }

    // In the tool result of such a call, whatever the cause: "claude-sonnet-5[1m]
    // is temporarily unavailable (server error), so auto mode cannot determine
    // the safety of Bash right now. …" or "The server-side auto mode classifier
    // gave no verdict (the server returned none), so auto mode cannot determine
    // the safety of Bash. …"
    private const string ResultMarker = "so auto mode cannot determine the safety of ";

    /// <summary>
    /// True when <paramref name="toolResultText"/> is the result of a call that
    /// auto mode refused without a check. With an MCP permission tool this is
    /// the only sign: the CLI does not send <c>permission_denied</c> then.
    /// </summary>
    public static bool IsUncheckedResult(string? toolResultText) =>
        toolResultText is not null && toolResultText.IndexOf(ResultMarker, StringComparison.Ordinal) >= 0;

    /// <summary>True for the CLI's warning that its local check ends.</summary>
    public static bool IsCheckEndsNotice(JsonElement evt) =>
        CliProcessInfo.ReadString(evt, "tag") == CheckEndsTag;

    private static bool HasUncheckedDenial(JsonElement result)
    {
        if (!result.TryGetProperty("permission_denials", out var denials) || denials.ValueKind != JsonValueKind.Array)
            return false;
        foreach (var d in denials.EnumerateArray())
        {
            if (d.ValueKind == JsonValueKind.Object
                && d.TryGetProperty("auto_mode_unchecked", out var u)
                && u.ValueKind == JsonValueKind.String)
                return true;
        }
        return false;
    }
}
