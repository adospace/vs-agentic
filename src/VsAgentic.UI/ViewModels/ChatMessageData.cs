using VsAgentic.Services.Abstractions;

namespace VsAgentic.UI.ViewModels;

/// <summary>
/// Lightweight DTO for passing message data to the ChatWebView JS layer.
/// Property names must match the JS expectations in chat-template.html.
/// </summary>
public class ChatMessageData
{
    public string Id { get; init; } = "";
    public string Type { get; init; } = "";
    public string Content { get; init; } = "";
    public string? ToolName { get; init; }
    public string Title { get; init; } = "";
    public string Status { get; init; } = "Pending";
    public string ExpanderTitle { get; init; } = "";
    public string BodyMode { get; init; } = "Markdown";
    public string? Body { get; init; }
    public bool IsStreaming { get; init; }

    /// <summary>
    /// For an assistant-type row that VsAgentic wrote itself, not Claude: the
    /// heading it gets in place of Claude's bullet (as "YOU" on a prompt).
    /// Null for Claude's own text.
    /// </summary>
    public string? Label { get; init; }

    /// <summary>
    /// Buttons under a row VsAgentic wrote (the setup check's fixes). Null
    /// for every other row.
    /// </summary>
    public IReadOnlyList<ChatNoticeAction>? Actions { get; init; }

    /// <summary>
    /// The id of the Agent step a subagent's step goes under. Null for the
    /// main conversation.
    /// </summary>
    public string? ParentId { get; init; }

    /// <summary>
    /// On the line for a background task that ended, and on the mark of the
    /// turn the CLI starts for it: the id of the step that started the task.
    /// The web view shows the two as one line when they match.
    /// </summary>
    public string? TaskStepId { get; init; }

    /// <summary>
    /// Data URIs for images attached to a user message, rendered inside the
    /// prompt block, or returned by a tool step, rendered under its body.
    /// Null when the message has none.
    /// </summary>
    public List<string>? Images { get; init; }

    /// <summary>
    /// When a user message was sent. Null for every other row, and for a
    /// message stored without a time.
    /// </summary>
    public MessageTime? Sent { get; init; }

    /// <summary>
    /// True for a step that changed a file, so it offers a diff. Set on
    /// restore; in a live session the step gets it later.
    /// </summary>
    public bool HasFileChange { get; init; }

    /// <summary>
    /// Shown in place of the Diff button when the change was too large to
    /// keep, e.g. "file created, 12000 lines". Null when there is a diff.
    /// </summary>
    public string? FileChangeSummary { get; init; }
}

/// <summary>
/// A button under a row VsAgentic wrote. A click sends <see cref="Id"/> back;
/// <see cref="Enabled"/> is false while the action runs.
/// </summary>
public sealed class ChatNoticeAction
{
    public string Id { get; init; } = "";
    public string Label { get; init; } = "";
    public bool Enabled { get; init; } = true;
}
