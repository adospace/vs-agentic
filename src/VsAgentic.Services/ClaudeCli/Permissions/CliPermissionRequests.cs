using System;
using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace VsAgentic.Services.ClaudeCli.Permissions;

/// <summary>
/// The permission requests of one CLI process, as the CLI sends them with
/// <c>--permission-prompt-tool stdio</c> (the Agent SDK's path):
///
///   CLI → host  {"type":"control_request","request_id":"…","request":{"subtype":"can_use_tool",
///                "tool_name":"Bash","input":{…},"tool_use_id":"toolu_…", …}}
///   host → CLI  {"type":"control_response","response":{"subtype":"success","request_id":"…",
///                "response":{"behavior":"allow","updatedInput":{…}}}}
///   CLI → host  {"type":"control_cancel_request","request_id":"…"}
///
/// The CLI cancels a request when it no longer needs the answer: the turn was
/// interrupted, the subagent that asked has stopped, or the request was
/// answered elsewhere, for example in the Claude app through Remote Control
/// (measured on CLI 2.1.332). A cancelled request gets no answer.
/// </summary>
internal sealed class CliPermissionRequests
{
    private readonly PermissionDecider _decider;
    private readonly Func<string, ValueTask> _writeLine;
    private readonly ILogger _logger;
    private readonly CancellationToken _runToken;

    // Requests still waiting for the user. An id that is gone when the
    // decision arrives was cancelled by the CLI.
    private readonly ConcurrentDictionary<string, byte> _open = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);

    public CliPermissionRequests(PermissionDecider decider, Func<string, ValueTask> writeLine, ILogger logger, CancellationToken runToken)
    {
        _decider = decider;
        _writeLine = writeLine;
        _logger = logger;
        _runToken = runToken;
    }

    /// <summary>
    /// Takes the event when it is a permission request or its cancellation.
    /// Returns false for every other event. Never waits for the user: the
    /// decision is written when it comes.
    /// </summary>
    public bool TryHandle(JsonElement evt)
    {
        var type = CliProcessInfo.ReadString(evt, "type");
        if (type == "control_cancel_request")
        {
            var cancelledId = CliProcessInfo.ReadString(evt, "request_id");
            if (string.IsNullOrEmpty(cancelledId) || !_open.TryRemove(cancelledId!, out _))
                return false;

            _logger.LogInformation("[Permissions] CLI cancelled permission request {Id}", cancelledId);
            _decider.Withdraw(cancelledId!);
            return true;
        }

        if (type != "control_request"
            || !evt.TryGetProperty("request", out var request) || request.ValueKind != JsonValueKind.Object
            || CliProcessInfo.ReadString(request, "subtype") != "can_use_tool")
            return false;

        var id = CliProcessInfo.ReadString(evt, "request_id");
        if (string.IsNullOrEmpty(id))
        {
            _logger.LogWarning("[Permissions] can_use_tool without a request_id; not answered");
            return true;
        }

        var toolName = CliProcessInfo.ReadString(request, "tool_name") ?? "";
        var input = request.TryGetProperty("input", out var inp) ? inp.Clone() : default;
        var toolUseId = CliProcessInfo.ReadString(request, "tool_use_id");
        var reason = CliProcessInfo.ReadString(request, "decision_reason");

        _open[id!] = 0;

        // Called here, not on a task of its own: the broker registers the
        // request before this returns, so a cancellation on the next line
        // always finds the banner to take down.
        Task<PermissionDecision> decision;
        try
        {
            decision = _decider.DecideAsync(id!, toolName, input, toolUseId, reason, _runToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[Permissions] could not decide {Id}", id);
            decision = Task.FromResult(PermissionDecision.Deny("Internal error in Visual Studio"));
        }

        _ = AnswerAsync(id!, decision);
        return true;
    }

    private async Task AnswerAsync(string id, Task<PermissionDecision> decisionTask)
    {
        PermissionDecision decision;
        try
        {
            decision = await decisionTask.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[Permissions] deciding {Id} failed", id);
            decision = PermissionDecision.Deny("Internal error in Visual Studio");
        }

        if (!_open.TryRemove(id, out _))
        {
            _logger.LogInformation("[Permissions] request {Id} was cancelled; its decision is dropped", id);
            return;
        }

        try
        {
            await _writeLine(BuildResponse(id, decision)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // The process is ending; a new one asks again.
            _logger.LogWarning(ex, "[Permissions] could not send the decision for {Id}", id);
        }
    }

    internal static string BuildResponse(string requestId, PermissionDecision decision) =>
        "{\"type\":\"control_response\",\"response\":{\"subtype\":\"success\",\"request_id\":" +
        JsonSerializer.Serialize(requestId) + ",\"response\":" + PermissionDecider.ToJson(decision) + "}}";
}
