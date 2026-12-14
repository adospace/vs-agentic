using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace VsAgentic.Services.ClaudeCli.Permissions;

/// <summary>
/// The rules the user allowed for this chat with "Allow for this session".
/// The CLI keeps such a rule in its own process only, so a restart (Run
/// unattended, a model or permission mode that needs one, the AGENTS.md
/// import) would forget it. The host remembers them here and gives them to
/// every new process of the chat as <c>permissions.allow</c> in its
/// <c>--settings</c> file. Measured on CLI 2.1.332: an allow rule given that
/// way lets the call run, also with <c>--permission-prompts none</c>.
///
/// Rules the user allowed for good ("Always allow") are not kept: the CLI
/// writes those to the user's settings file itself.
/// </summary>
public sealed class SessionRuleMemory
{
    private readonly object _gate = new();
    private readonly List<PermissionRule> _rules = new();

    /// <summary>The rules granted so far, oldest first, each once.</summary>
    public IReadOnlyList<PermissionRule> Rules
    {
        get { lock (_gate) return _rules.ToArray(); }
    }

    /// <summary>Records the session rules of an allow decision.</summary>
    public void Note(PermissionDecision decision)
    {
        if (decision.Behavior != PermissionBehavior.Allow || decision.Scope != PermissionRuleScope.Session) return;
        lock (_gate)
        {
            foreach (var rule in decision.Rules)
            {
                if (!_rules.Any(r => r.Display == rule.Display)) _rules.Add(rule);
            }
        }
    }

    /// <summary>A new conversation (Clear) starts without them.</summary>
    public void Forget()
    {
        lock (_gate) _rules.Clear();
    }

    /// <summary>
    /// A broker that passes everything to <paramref name="inner"/> and
    /// records the session rules of the decisions it hands back.
    /// </summary>
    public IPermissionBroker Wrap(IPermissionBroker inner) => new RecordingBroker(inner, this);

    /// <summary>
    /// The <c>--settings</c> JSON with the rules added to
    /// <c>permissions.allow</c>. <paramref name="settingsJson"/> is what the
    /// host would send without them (commit attribution), or null. Returns
    /// null when there is nothing to send.
    /// </summary>
    public static string? MergeIntoSettings(string? settingsJson, IReadOnlyList<PermissionRule> rules)
    {
        if (rules.Count == 0) return settingsJson;

        var root = (settingsJson is null ? null : JsonNode.Parse(settingsJson) as JsonObject) ?? new JsonObject();
        if (root["permissions"] is not JsonObject permissions)
        {
            permissions = new JsonObject();
            root["permissions"] = permissions;
        }
        if (permissions["allow"] is not JsonArray allow)
        {
            allow = new JsonArray();
            permissions["allow"] = allow;
        }
        foreach (var rule in rules)
            allow.Add(rule.Display);

        return root.ToJsonString();
    }

    private sealed class RecordingBroker : IPermissionBroker
    {
        private readonly IPermissionBroker _inner;
        private readonly SessionRuleMemory _memory;

        public RecordingBroker(IPermissionBroker inner, SessionRuleMemory memory)
        {
            _inner = inner;
            _memory = memory;
        }

        public event Action<PermissionRequest>? PermissionRequested
        {
            add => _inner.PermissionRequested += value;
            remove => _inner.PermissionRequested -= value;
        }

        public event Action<string>? PendingCancelled
        {
            add => _inner.PendingCancelled += value;
            remove => _inner.PendingCancelled -= value;
        }

        public event Action<string>? PendingWithdrawn
        {
            add => _inner.PendingWithdrawn += value;
            remove => _inner.PendingWithdrawn -= value;
        }

        public async Task<PermissionDecision> SubmitAsync(PermissionRequest request, CancellationToken cancellationToken)
        {
            var decision = await _inner.SubmitAsync(request, cancellationToken).ConfigureAwait(false);
            _memory.Note(decision);
            return decision;
        }

        public void Resolve(string requestId, PermissionDecision decision) => _inner.Resolve(requestId, decision);
        public void CancelAllPending() => _inner.CancelAllPending();
        public void Withdraw(string requestId) => _inner.Withdraw(requestId);
    }
}
