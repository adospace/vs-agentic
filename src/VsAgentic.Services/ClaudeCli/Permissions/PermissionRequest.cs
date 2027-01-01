using System.Text.Json;

namespace VsAgentic.Services.ClaudeCli.Permissions;

/// <summary>
/// A pending request from the Claude CLI for permission to use a tool
/// (a <c>can_use_tool</c> control request).
/// </summary>
public sealed class PermissionRequest
{
    public string Id { get; }
    public string ToolName { get; }
    public JsonElement Input { get; }

    /// <summary>
    /// The tool call the CLI is asking about. Its step in the transcript has
    /// the same id, which tells whether a subagent is the one asking. Null
    /// when the CLI did not send it.
    /// </summary>
    public string? ToolUseId { get; }

    /// <summary>
    /// Why the CLI asks, in its own words (<c>decision_reason</c>). Null when
    /// it gave none, as for an ordinary prompt or an <c>ask</c> rule. A safety
    /// check gives one, and those ask in every permission mode, also in
    /// <c>bypassPermissions</c> (measured on CLI 2.1.358).
    /// </summary>
    public string? Reason { get; }

    public PermissionRequest(string id, string toolName, JsonElement input, string? toolUseId = null, string? reason = null)
    {
        Id = id;
        ToolName = toolName;
        Input = input;
        ToolUseId = toolUseId;
        Reason = string.IsNullOrWhiteSpace(reason) ? null : reason;
    }
}

public enum PermissionBehavior
{
    Allow,
    Deny
}

/// <summary>
/// User's reply to a <see cref="PermissionRequest"/>. For Allow, supply the
/// (possibly modified) tool input as raw JSON. For Deny, supply a message
/// Claude will see in the tool_result.
/// </summary>
public sealed class PermissionDecision
{
    public PermissionBehavior Behavior { get; }
    public string? UpdatedInputJson { get; }
    public string? Message { get; }

    /// <summary>
    /// Permission mode the CLI switches to as it allows the call, e.g.
    /// <c>acceptEdits</c> when the user approves a plan and lets Claude edit
    /// without asking. Null leaves the mode to the CLI.
    /// </summary>
    public string? Mode { get; }

    /// <summary>
    /// Rules the CLI should add so it stops asking for calls they match. Empty
    /// for a one-off allow. <see cref="Scope"/> says how long they last.
    /// </summary>
    public IReadOnlyList<PermissionRule> Rules { get; }

    public PermissionRuleScope Scope { get; }

    private PermissionDecision(
        PermissionBehavior behavior,
        string? updatedInputJson,
        string? message,
        IReadOnlyList<PermissionRule>? rules = null,
        PermissionRuleScope scope = PermissionRuleScope.Session,
        string? mode = null)
    {
        Behavior = behavior;
        UpdatedInputJson = updatedInputJson;
        Message = message;
        Rules = rules ?? Array.Empty<PermissionRule>();
        Scope = scope;
        Mode = mode;
    }

    public static PermissionDecision Allow(string updatedInputJson)
        => new PermissionDecision(PermissionBehavior.Allow, updatedInputJson, null);

    /// <summary>Allow the call, and switch the session to <paramref name="mode"/>.</summary>
    public static PermissionDecision AllowAndSetMode(string updatedInputJson, string mode)
        => new PermissionDecision(PermissionBehavior.Allow, updatedInputJson, null, mode: mode);

    /// <summary>
    /// Allow this call and stop asking for anything matching <paramref name="rules"/>,
    /// for as long as <paramref name="scope"/> says.
    /// </summary>
    public static PermissionDecision AllowWithRules(
        string updatedInputJson,
        IReadOnlyList<PermissionRule> rules,
        PermissionRuleScope scope)
        => new PermissionDecision(PermissionBehavior.Allow, updatedInputJson, null, rules, scope);

    public static PermissionDecision Deny(string message)
        => new PermissionDecision(PermissionBehavior.Deny, null, message);
}

/// <summary>
/// How long an accepted rule lasts. Maps to the CLI's <c>destination</c>.
/// </summary>
public enum PermissionRuleScope
{
    /// <summary>Kept in the CLI process only; gone when it exits.</summary>
    Session,

    /// <summary>
    /// Written by the CLI to the user's own settings (<c>~/.claude/settings.json</c>),
    /// so it applies in every project until the user removes it.
    /// </summary>
    User
}

/// <summary>
/// One permission rule, in the form the CLI's rule engine already understands:
/// a tool name plus an optional specifier, e.g. <c>Bash</c> with <c>git log:*</c>
/// for "any git log command".
/// </summary>
public sealed class PermissionRule
{
    public string ToolName { get; }
    public string? RuleContent { get; }

    public PermissionRule(string toolName, string? ruleContent = null)
    {
        ToolName = toolName;
        RuleContent = string.IsNullOrWhiteSpace(ruleContent) ? null : ruleContent;
    }

    /// <summary>How the rule reads in settings files, e.g. <c>Bash(git log:*)</c>.</summary>
    public string Display => RuleContent is null ? ToolName : $"{ToolName}({RuleContent})";
}
