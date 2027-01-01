using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using VsAgentic.Services.ClaudeCli.Questions;
using VsAgentic.Services.IdeContext;

namespace VsAgentic.Services.ClaudeCli.Permissions;

/// <summary>
/// Decides one permission request from the CLI: asks the user through the
/// brokers, or answers at once where no banner is needed. Also writes the
/// decision in the shape the CLI reads.
/// </summary>
internal sealed class PermissionDecider
{
    private readonly IPermissionBroker _broker;
    private readonly IUserQuestionBroker _questionBroker;
    private readonly IdeContextRegistry? _ideContext;
    private readonly ILogger _logger;

    public PermissionDecider(IPermissionBroker broker, IUserQuestionBroker questionBroker, IdeContextRegistry? ideContext, ILogger logger)
    {
        _broker = broker;
        _questionBroker = questionBroker;
        _ideContext = ideContext;
        _logger = logger;
    }

    /// <summary>
    /// Takes down the banner or question card of a request the CLI no longer
    /// needs answered. Ids are unique, and each broker ignores ones it does
    /// not hold.
    /// </summary>
    public void Withdraw(string id)
    {
        _broker.Withdraw(id);
        _questionBroker.Withdraw(id);
    }

    public async Task<PermissionDecision> DecideAsync(string id, string toolName, JsonElement input, string? toolUseId, string? reason, CancellationToken ct)
    {
        // AskUserQuestion is the documented Anthropic flow for clarifying
        // questions: the host gathers answers and returns them via the
        // permission "allow" decision's updatedInput { questions, answers }.
        // The CLI then runs the tool with that injected input and the model
        // sees the answers in the resulting tool_result. Returning a plain
        // "allow" with the raw input — or trying to write our own tool_result
        // afterwards — leaves the model with empty answers.
        if (toolName == "AskUserQuestion")
            return await HandleAskUserQuestionAsync(id, input, ct).ConfigureAwait(false);

        // An IDE tool the user turned off is refused without a banner: a banner
        // would ask to allow what the setting does not allow. Refused rather
        // than allowed, so turning access on in between cannot let the call
        // run without the banner.
        if (toolName.StartsWith(IdeContextRegistry.McpToolPrefix, StringComparison.Ordinal) &&
            _ideContext?.IsDisabled(toolName) == true)
        {
            _logger.LogInformation("[Permissions] refused turned-off IDE tool {Tool}", toolName);
            return PermissionDecision.Deny(IdeContextRegistry.TurnedOffNote);
        }

        // Our own read-only IDE tools need no banner (see IdeTool.IsReadOnly).
        if (toolName.StartsWith(IdeContextRegistry.McpToolPrefix, StringComparison.Ordinal) &&
            _ideContext?.Find(toolName) is { IsReadOnly: true })
        {
            _logger.LogInformation("[Permissions] allowed read-only IDE tool {Tool}", toolName);
            return PermissionDecision.Allow(input.ValueKind == JsonValueKind.Undefined ? "{}" : input.GetRawText());
        }

        var request = new PermissionRequest(id, toolName, input, toolUseId, reason);
        try
        {
            return await _broker.SubmitAsync(request, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[Permissions] broker.SubmitAsync threw");
            return PermissionDecision.Deny("Internal error");
        }
    }

    private async Task<PermissionDecision> HandleAskUserQuestionAsync(string id, JsonElement input, CancellationToken ct)
    {
        var questions = ParseQuestions(input);
        var request = new UserQuestionRequest(id, questions, input);

        IReadOnlyDictionary<string, string> answers;
        try
        {
            answers = await _questionBroker.SubmitAsync(request, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[Permissions] question broker threw");
            answers = new Dictionary<string, string>();
        }

        var updatedInputJson = BuildUpdatedInputJson(input, answers);
        _logger.LogInformation("[Permissions] AskUserQuestion answered (id={Id}) -> {Json}", id, updatedInputJson);
        return PermissionDecision.Allow(updatedInputJson);
    }

    private static IReadOnlyList<UserQuestion> ParseQuestions(JsonElement input)
    {
        var list = new List<UserQuestion>();
        if (input.ValueKind != JsonValueKind.Object) return list;
        if (!input.TryGetProperty("questions", out var qs) || qs.ValueKind != JsonValueKind.Array)
            return list;

        foreach (var q in qs.EnumerateArray())
        {
            var uq = new UserQuestion
            {
                Question = q.TryGetProperty("question", out var qt) ? qt.GetString() ?? "" : "",
                Header = q.TryGetProperty("header", out var hd) ? hd.GetString() ?? "" : "",
                MultiSelect = q.TryGetProperty("multiSelect", out var ms) && ms.ValueKind == JsonValueKind.True,
            };
            if (q.TryGetProperty("options", out var opts) && opts.ValueKind == JsonValueKind.Array)
            {
                foreach (var o in opts.EnumerateArray())
                {
                    uq.Options.Add(new UserQuestionOption
                    {
                        Label = o.TryGetProperty("label", out var lb) ? lb.GetString() ?? "" : "",
                        Description = o.TryGetProperty("description", out var dp) ? dp.GetString() ?? "" : "",
                    });
                }
            }
            list.Add(uq);
        }
        return list;
    }

    /// <summary>
    /// Build the <c>updatedInput</c> shape Anthropic's docs prescribe for the
    /// AskUserQuestion permission "allow" reply: original questions array passed
    /// through verbatim, plus an answers map keyed by each question's text and
    /// valued with the chosen option's label (or comma-joined labels for
    /// multi-select, or the user's free-text answer).
    /// </summary>
    private static string BuildUpdatedInputJson(JsonElement input, IReadOnlyDictionary<string, string> answers)
    {
        var sb = new StringBuilder();
        sb.Append("{\"questions\":");
        if (input.ValueKind == JsonValueKind.Object &&
            input.TryGetProperty("questions", out var qs))
            sb.Append(qs.GetRawText());
        else
            sb.Append("[]");
        sb.Append(",\"answers\":");
        sb.Append(JsonSerializer.Serialize(answers));
        sb.Append("}");
        return sb.ToString();
    }

    /// <summary>
    /// The decision as the CLI reads it:
    /// <c>{"behavior":"allow","updatedInput":{…},"updatedPermissions":[…]}</c> or
    /// <c>{"behavior":"deny","message":"…"}</c>.
    /// </summary>
    public static string ToJson(PermissionDecision decision)
    {
        var sb = new StringBuilder();
        if (decision.Behavior == PermissionBehavior.Allow)
        {
            // updatedInput is raw JSON; embedded as it is.
            sb.Append("{\"behavior\":\"allow\",\"updatedInput\":");
            sb.Append(decision.UpdatedInputJson ?? "{}");
            AppendUpdatedPermissions(sb, decision);
        }
        else
        {
            sb.Append("{\"behavior\":\"deny\",\"message\":");
            sb.Append(JsonSerializer.Serialize(decision.Message ?? "User denied"));
        }
        sb.Append('}');
        return sb.ToString();
    }

    /// <summary>
    /// Appends the <c>updatedPermissions</c> array the CLI reads off an allow
    /// response: a mode switch (plan approval), rules (Allow for this session,
    /// Always allow), or both.
    ///
    /// The mode always has destination <c>session</c>. Rules follow
    /// <see cref="PermissionDecision.Scope"/>: with <c>session</c> the CLI adds
    /// them to its permission context and writes nothing to disk, so they end
    /// with the CLI process. With <c>userSettings</c> it also writes them to
    /// <c>~/.claude/settings.json</c>, where the user can see and remove them.
    ///
    /// Mode: measured on CLI 2.1.316 for <c>ExitPlanMode</c>, the CLI switches
    /// before it runs the call and reports the new mode in
    /// <c>system/status</c>, so the mode picker follows.
    /// </summary>
    private static void AppendUpdatedPermissions(StringBuilder sb, PermissionDecision decision)
    {
        var hasMode = decision.Mode is not null;
        var hasRules = decision.Rules.Count > 0;
        if (!hasMode && !hasRules) return;

        sb.Append(",\"updatedPermissions\":[");

        if (hasMode)
        {
            sb.Append("{\"type\":\"setMode\",\"mode\":");
            sb.Append(JsonSerializer.Serialize(decision.Mode));
            sb.Append(",\"destination\":\"session\"}");
        }

        if (hasRules)
        {
            if (hasMode) sb.Append(',');
            var destination = decision.Scope == PermissionRuleScope.User ? "userSettings" : "session";
            sb.Append("{\"type\":\"addRules\",\"behavior\":\"allow\",\"destination\":");
            sb.Append(JsonSerializer.Serialize(destination));
            sb.Append(",\"rules\":[");

            for (var i = 0; i < decision.Rules.Count; i++)
            {
                if (i > 0) sb.Append(',');
                var rule = decision.Rules[i];
                sb.Append("{\"toolName\":");
                sb.Append(JsonSerializer.Serialize(rule.ToolName));
                if (rule.RuleContent is not null)
                {
                    sb.Append(",\"ruleContent\":");
                    sb.Append(JsonSerializer.Serialize(rule.RuleContent));
                }
                sb.Append('}');
            }

            sb.Append("]}");
        }

        sb.Append(']');
    }
}
