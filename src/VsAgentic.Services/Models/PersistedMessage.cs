using System.Text.Json.Serialization;
using VsAgentic.Services.Abstractions;

namespace VsAgentic.Services.Models;

public class PersistedMessage
{
    public int Ordinal { get; set; }
    public string ItemType { get; set; } = "";
    public string Content { get; set; } = "";
    public string? ToolName { get; set; }
    public string? Title { get; set; }
    public string? Body { get; set; }
    public string? BodyMode { get; set; }
    public string? ExpanderTitle { get; set; }
    public string StatusText { get; set; } = "Success";

    /// <summary>
    /// The step's own id and that of the Agent step it ran under, so a
    /// restored transcript can put a subagent's steps back under their Agent
    /// step. A step is saved when it completes, which for an Agent step is
    /// after all of its own steps; the ids are what tie them together again.
    /// Both null in sessions saved before subagent steps were shown.
    /// </summary>
    public string? StepId { get; set; }
    public string? ParentId { get; set; }

    /// <summary>
    /// Names of image files stored in the session's <c>images</c> folder. Only
    /// the names are kept here so <c>messages.json</c> stays small — the bytes
    /// would otherwise add megabytes per screenshot.
    /// </summary>
    public List<string>? ImageFileNames { get; set; }

    /// <summary>
    /// What the step's Edit, MultiEdit or Write call did to its file, for the
    /// step's diff. Null for other steps and in sessions saved before diffs.
    /// </summary>
    public FileChange? FileChange { get; set; }

    /// <summary>
    /// On the line for a background task that ended, and on the mark of the
    /// turn the CLI started for it: the <see cref="StepId"/> of the step that
    /// started the task. Not the <see cref="StepId"/> of this message, which
    /// names a step. Null for every other message and in sessions saved
    /// before, and then left out of the JSON.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TaskStepId { get; set; }

    /// <summary>
    /// On the card of the files a turn changed: the <see cref="StepId"/>s of
    /// the turn's steps that changed a file, oldest first. The card is built
    /// again from their file changes. Null for every other message, and then
    /// left out of the JSON.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? TurnStepIds { get; set; }

    /// <summary>
    /// On a user message sent with attachments: the text the user typed, which
    /// the content holds below the attachments. Empty when nothing was typed.
    /// Null when the content is what was typed, for every other message and in
    /// sessions saved before, and then left out of the JSON.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TypedText { get; set; }

    public DateTime CreatedUtc { get; set; }
}
