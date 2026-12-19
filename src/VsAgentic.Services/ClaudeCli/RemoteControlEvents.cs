using System.Text;
using System.Text.Json;
using VsAgentic.Services.Abstractions;

namespace VsAgentic.Services.ClaudeCli;

/// <summary>
/// Reads what the CLI reports about remote control: the answer to
/// <c>remote_control</c>, <c>system/bridge_state</c>, and the echo of a
/// message sent from the other device.
/// </summary>
public static class RemoteControlEvents
{
    /// <summary>
    /// Reads the answer to <c>remote_control</c> with enabled true:
    /// <c>{"session_url":…, "bridge_session_id":…, …}</c>.
    /// </summary>
    public static (string? SessionUrl, string? BridgeSessionId) ReadEnableAnswer(JsonElement? body)
    {
        if (body is not { ValueKind: JsonValueKind.Object } b) return (null, null);
        return (CliProcessInfo.ReadString(b, "session_url"), CliProcessInfo.ReadString(b, "bridge_session_id"));
    }

    /// <summary>
    /// The state in a <c>system/bridge_state</c> event: "ready" when the
    /// session is open, "connected" once the service has the connection.
    /// Null for a state not measured yet; the caller logs it.
    /// </summary>
    public static RemoteControlState? ReadBridgeState(JsonElement evt, out string? raw)
    {
        raw = CliProcessInfo.ReadString(evt, "state");
        return raw switch
        {
            "ready" => RemoteControlState.Ready,
            "connected" => RemoteControlState.Connected,
            _ => null,
        };
    }

    /// <summary>
    /// Whether a <c>user</c> event is the echo (<c>--replay-user-messages</c>)
    /// of a message a person typed: <c>isReplay</c>, <c>origin.kind</c>
    /// "human", no parent tool call, and no tool result. The message's own
    /// <paramref name="uuid"/> tells ours apart from one sent from the other
    /// device; the caller checks it.
    ///
    /// Our own messages come back without <c>origin</c> (measured on CLI
    /// 2.1.332), so this skips them even before the uuid check. So does a
    /// message the CLI writes itself, such as a task notification.
    ///
    /// <paramref name="text"/> is the message text without the
    /// <c>&lt;system-reminder&gt;</c> blocks; images are counted, not read.
    /// </summary>
    public static bool TryReadTypedMessage(JsonElement evt, out string uuid, out string text)
    {
        uuid = string.Empty;
        text = string.Empty;

        if (!evt.TryGetProperty("isReplay", out var replay) || replay.ValueKind != JsonValueKind.True) return false;
        if (evt.TryGetProperty("parent_tool_use_id", out var parent) && parent.ValueKind == JsonValueKind.String) return false;
        if (!evt.TryGetProperty("origin", out var origin) || origin.ValueKind != JsonValueKind.Object
            || CliProcessInfo.ReadString(origin, "kind") != "human")
            return false;
        if (!evt.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object) return false;
        if (!message.TryGetProperty("content", out var content)) return false;

        var sb = new StringBuilder();
        var images = 0;
        switch (content.ValueKind)
        {
            case JsonValueKind.String:
                sb.Append(content.GetString());
                break;

            case JsonValueKind.Array:
                foreach (var block in content.EnumerateArray())
                {
                    switch (CliProcessInfo.ReadString(block, "type"))
                    {
                        case "tool_result":
                            return false;
                        case "image":
                            images++;
                            break;
                        case "text":
                            var part = CliProcessInfo.ReadString(block, "text");
                            if (string.IsNullOrEmpty(part) || IsReminder(part!)) break;
                            if (sb.Length > 0) sb.Append("\n\n");
                            sb.Append(part);
                            break;
                    }
                }
                break;

            default:
                return false;
        }

        if (images > 0)
        {
            if (sb.Length > 0) sb.Append("\n\n");
            sb.Append(images == 1 ? "[1 image]" : $"[{images} images]");
        }

        uuid = CliProcessInfo.ReadString(evt, "uuid") ?? string.Empty;
        text = sb.ToString();
        return true;
    }

    private static bool IsReminder(string text)
    {
        var t = text.Trim();
        return t.StartsWith("<system-reminder>", StringComparison.Ordinal)
            && t.EndsWith("</system-reminder>", StringComparison.Ordinal);
    }
}
