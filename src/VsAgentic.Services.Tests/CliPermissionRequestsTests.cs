using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using VsAgentic.Services.ClaudeCli.Permissions;
using VsAgentic.Services.ClaudeCli.Questions;
using VsAgentic.UI.ViewModels.Banners;
using Xunit;

namespace VsAgentic.Services.Tests;

/// <summary>
/// Permission requests as the CLI sends them with <c>--permission-prompt-tool stdio</c>.
/// The request lines are shaped like the ones CLI 2.1.332 sent.
/// </summary>
public class CliPermissionRequestsTests
{
    private sealed class Harness
    {
        public readonly PermissionBroker Broker = new PermissionBroker(NullLogger<PermissionBroker>.Instance);
        public readonly UserQuestionBroker Questions = new UserQuestionBroker(NullLogger<UserQuestionBroker>.Instance);
        public readonly BlockingCollection<string> Written = new BlockingCollection<string>();
        public readonly List<PermissionRequest> Shown = new List<PermissionRequest>();
        public readonly List<string> Withdrawn = new List<string>();
        public readonly CancellationTokenSource Run = new CancellationTokenSource();
        public readonly CliPermissionRequests Requests;

        public Harness()
        {
            Broker.PermissionRequested += r => { lock (Shown) Shown.Add(r); };
            Broker.PendingWithdrawn += id => { lock (Withdrawn) Withdrawn.Add(id); };
            var decider = new PermissionDecider(Broker, Questions, null, NullLogger.Instance);
            Requests = new CliPermissionRequests(decider, line => { Written.Add(line); return default; }, NullLogger.Instance, Run.Token);
        }

        public bool Send(string json)
        {
            using var doc = JsonDocument.Parse(json);
            return Requests.TryHandle(doc.RootElement.Clone());
        }

        public JsonElement NextWritten()
        {
            Assert.True(Written.TryTake(out var line, TimeSpan.FromSeconds(5)), "no answer was written");
            using var doc = JsonDocument.Parse(line!);
            return doc.RootElement.Clone();
        }
    }

    private const string BashRequest =
        "{\"type\":\"control_request\",\"request_id\":\"req-1\",\"request\":{\"subtype\":\"can_use_tool\"," +
        "\"tool_name\":\"Bash\",\"display_name\":\"Bash\",\"input\":{\"command\":\"git push --dry-run nowhere-remote\"}," +
        "\"description\":\"Dry-run push\",\"decision_reason_type\":\"rule\",\"decision_reason_rule_source\":\"userSettings\"," +
        "\"tool_use_id\":\"toolu_1\"}}";

    [Fact]
    public void Request_raises_the_banner_with_its_tool_and_input()
    {
        var h = new Harness();

        Assert.True(h.Send(BashRequest));

        var shown = Assert.Single(h.Shown);
        Assert.Equal("req-1", shown.Id);
        Assert.Equal("Bash", shown.ToolName);
        Assert.Equal("toolu_1", shown.ToolUseId);
        Assert.Equal("git push --dry-run nowhere-remote", shown.Input.GetProperty("command").GetString());
        Assert.Empty(h.Written);
    }

    /// <summary>The request CLI 2.1.358 sent in bypassPermissions mode.</summary>
    [Fact]
    public void Reason_of_a_safety_check_reaches_the_banner()
    {
        const string reason = "Dangerous rm operation on '*': Claude Code can't follow the directory changes in this command, " +
                              "so it can't tell what that would remove";
        var h = new Harness();

        h.Send("{\"type\":\"control_request\",\"request_id\":\"req-rm\",\"request\":{\"subtype\":\"can_use_tool\"," +
               "\"tool_name\":\"Bash\",\"display_name\":\"Bash\",\"input\":{\"command\":\"cd $T/late; rm -f *\"}," +
               "\"permission_suggestions\":[],\"decision_reason\":\"" + reason + "\",\"decision_reason_type\":\"safetyCheck\"," +
               "\"classifier_approvable\":false,\"tool_use_id\":\"toolu_rm\",\"suppress_always_allow_rule\":true}}");

        var shown = Assert.Single(h.Shown);
        Assert.Equal(reason, shown.Reason);
        var banner = new PermissionBannerViewModel(shown, _ => { });
        Assert.True(banner.HasReason);
        Assert.Equal("Why it asks: " + reason, banner.ReasonText);
    }

    [Fact]
    public void Request_without_a_reason_shows_no_reason_line()
    {
        var h = new Harness();
        h.Send(BashRequest);

        var banner = new PermissionBannerViewModel(Assert.Single(h.Shown), _ => { });
        Assert.False(banner.HasReason);
        Assert.Equal("", banner.ReasonText);
    }

    [Fact]
    public void Allow_is_answered_as_a_control_response()
    {
        var h = new Harness();
        h.Send(BashRequest);

        h.Broker.Resolve("req-1", PermissionDecision.Allow("{\"command\":\"git push --dry-run nowhere-remote\"}"));

        var answer = h.NextWritten();
        Assert.Equal("control_response", answer.GetProperty("type").GetString());
        var response = answer.GetProperty("response");
        Assert.Equal("success", response.GetProperty("subtype").GetString());
        Assert.Equal("req-1", response.GetProperty("request_id").GetString());
        var decision = response.GetProperty("response");
        Assert.Equal("allow", decision.GetProperty("behavior").GetString());
        Assert.Equal("git push --dry-run nowhere-remote", decision.GetProperty("updatedInput").GetProperty("command").GetString());
        Assert.False(decision.TryGetProperty("updatedPermissions", out _));
    }

    [Fact]
    public void Deny_carries_its_message()
    {
        var h = new Harness();
        h.Send(BashRequest);

        h.Broker.Resolve("req-1", PermissionDecision.Deny("Use git status instead."));

        var decision = h.NextWritten().GetProperty("response").GetProperty("response");
        Assert.Equal("deny", decision.GetProperty("behavior").GetString());
        Assert.Equal("Use git status instead.", decision.GetProperty("message").GetString());
    }

    [Fact]
    public void Cancel_takes_the_banner_down_and_sends_no_answer()
    {
        var h = new Harness();
        h.Send(BashRequest);

        Assert.True(h.Send("{\"type\":\"control_cancel_request\",\"request_id\":\"req-1\"}"));

        Assert.Equal(new[] { "req-1" }, h.Withdrawn);
        Assert.False(h.Written.TryTake(out _, TimeSpan.FromMilliseconds(300)));
    }

    [Fact]
    public void Cancel_for_another_request_is_left_to_others()
    {
        var h = new Harness();
        h.Send(BashRequest);

        Assert.False(h.Send("{\"type\":\"control_cancel_request\",\"request_id\":\"req-elicitation\"}"));
        Assert.Empty(h.Withdrawn);
    }

    [Fact]
    public void Answered_request_is_not_cancelled_again()
    {
        var h = new Harness();
        h.Send(BashRequest);
        h.Broker.Resolve("req-1", PermissionDecision.Deny("no"));
        h.NextWritten();

        Assert.False(h.Send("{\"type\":\"control_cancel_request\",\"request_id\":\"req-1\"}"));
        Assert.Empty(h.Withdrawn);
    }

    [Theory]
    [InlineData("{\"type\":\"assistant\",\"message\":{\"content\":[]}}")]
    [InlineData("{\"type\":\"control_request\",\"request_id\":\"r\",\"request\":{\"subtype\":\"elicitation\"}}")]
    [InlineData("{\"type\":\"control_response\",\"response\":{\"subtype\":\"success\",\"request_id\":\"req-1\"}}")]
    public void Other_events_pass_through(string json)
    {
        var h = new Harness();
        Assert.False(h.Send(json));
        Assert.Empty(h.Shown);
    }

    [Fact]
    public void End_of_the_run_denies_without_an_answer_to_a_closed_stream()
    {
        var h = new Harness();
        var cancelled = new List<string>();
        h.Broker.PendingCancelled += id => cancelled.Add(id);
        h.Send(BashRequest);

        h.Run.Cancel();

        Assert.Equal(new[] { "req-1" }, cancelled);
    }

    [Fact]
    public void Rules_and_mode_go_into_updatedPermissions()
    {
        var json = PermissionDecider.ToJson(PermissionDecision.AllowWithRules(
            "{}",
            new[] { new PermissionRule("Bash", "git log:*"), new PermissionRule("Read") },
            PermissionRuleScope.User));

        using var doc = JsonDocument.Parse(json);
        var update = Assert.Single(doc.RootElement.GetProperty("updatedPermissions").EnumerateArray());
        Assert.Equal("addRules", update.GetProperty("type").GetString());
        Assert.Equal("userSettings", update.GetProperty("destination").GetString());
        Assert.Equal(new[] { "Bash:git log:*", "Read:" },
            update.GetProperty("rules").EnumerateArray()
                .Select(r => r.GetProperty("toolName").GetString() + ":" +
                             (r.TryGetProperty("ruleContent", out var c) ? c.GetString() : "")));

        var mode = PermissionDecider.ToJson(PermissionDecision.AllowAndSetMode("{}", "acceptEdits"));
        using var modeDoc = JsonDocument.Parse(mode);
        var setMode = Assert.Single(modeDoc.RootElement.GetProperty("updatedPermissions").EnumerateArray());
        Assert.Equal("setMode", setMode.GetProperty("type").GetString());
        Assert.Equal("acceptEdits", setMode.GetProperty("mode").GetString());
        Assert.Equal("session", setMode.GetProperty("destination").GetString());
    }

    [Fact]
    public void AskUserQuestion_goes_to_the_question_card_and_returns_the_answers()
    {
        var h = new Harness();
        UserQuestionRequest? asked = null;
        h.Questions.QuestionRequested += r => asked = r;

        h.Send("{\"type\":\"control_request\",\"request_id\":\"req-q\",\"request\":{\"subtype\":\"can_use_tool\"," +
               "\"tool_name\":\"AskUserQuestion\",\"input\":{\"questions\":[{\"question\":\"Which?\",\"header\":\"Pick\"," +
               "\"multiSelect\":false,\"options\":[{\"label\":\"A\",\"description\":\"\"},{\"label\":\"B\",\"description\":\"\"}]}]}," +
               "\"tool_use_id\":\"toolu_q\"}}");

        Assert.NotNull(asked);
        Assert.Empty(h.Shown);
        h.Questions.Resolve("req-q", new Dictionary<string, string> { ["Which?"] = "B" });

        var decision = h.NextWritten().GetProperty("response").GetProperty("response");
        Assert.Equal("allow", decision.GetProperty("behavior").GetString());
        Assert.Equal("B", decision.GetProperty("updatedInput").GetProperty("answers").GetProperty("Which?").GetString());
    }
}
