using System.Collections.Generic;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using VsAgentic.Services.Abstractions;
using VsAgentic.Services.ClaudeCli;
using VsAgentic.Services.ClaudeCli.Permissions;
using VsAgentic.Services.ClaudeCli.Questions;
using VsAgentic.Services.Configuration;
using Xunit;

namespace VsAgentic.Services.Tests;

public class SubagentContextTests
{
    private static long? Read(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return SubagentLabel.ReadContext(doc.RootElement);
    }

    private static string Progress(string usage) =>
        "{\"type\":\"system\",\"subtype\":\"task_progress\",\"task_id\":\"t1\",\"tool_use_id\":\"toolu_1\"" +
        (usage.Length > 0 ? ",\"usage\":" + usage : "") + ",\"last_tool_name\":\"Read\"}";

    // ---- parsing

    [Fact]
    public void Context_is_the_total_tokens_of_the_usage()
    {
        Assert.Equal(70_000, Read(Progress("{\"total_tokens\":70000,\"tool_uses\":4,\"duration_ms\":9000}")));
    }

    [Fact]
    public void A_report_without_usage_has_no_context()
    {
        Assert.Null(Read(Progress("")));
        Assert.Null(Read(Progress("null")));
        Assert.Null(Read(Progress("{\"tool_uses\":4}")));
        Assert.Null(Read(Progress("{\"total_tokens\":0}")));
        Assert.Null(Read(Progress("{\"total_tokens\":\"70000\"}")));
    }

    // ---- current and peak

    [Fact]
    public void The_peak_stays_when_the_context_drops_after_compaction()
    {
        var label = new SubagentLabel("Fix it", "implementer");

        Assert.True(label.NoteContext(18_700));
        Assert.True(label.NoteContext(70_000));
        Assert.True(label.NoteContext(46_700));

        Assert.Equal(46_700, label.Context);
        Assert.Equal(70_000, label.PeakContext);
    }

    [Fact]
    public void A_missing_context_changes_nothing()
    {
        var label = new SubagentLabel("Fix it", null);
        label.NoteContext(70_000);

        Assert.False(label.NoteContext(null));
        Assert.False(label.NoteContext(0));
        Assert.False(label.NoteContext(70_000));

        Assert.Equal(70_000, label.Context);
        Assert.Equal(70_000, label.PeakContext);
    }

    [Fact]
    public void The_peak_shows_in_the_title_only_with_the_totals()
    {
        using var result = JsonDocument.Parse("{\"agentType\":\"implementer\",\"totalTokens\":20400,\"totalDurationMs\":5000}");
        var label = new SubagentLabel("Fix it", "implementer");
        label.NoteContext(367_000);
        label.NoteContext(250_000);

        Assert.Equal("Fix it · implementer", label.ToString());

        label.NoteResult(result.RootElement);
        Assert.Equal("Fix it · implementer · 20k tokens · peak context 367k · 5 s", label.ToString());
    }

    [Fact]
    public void A_subagent_that_ended_in_the_background_shows_the_peak_without_totals()
    {
        var label = new SubagentLabel("Fix it", "implementer");
        label.NoteContext(367_000);
        label.Finished = true;

        Assert.Equal("Fix it · implementer · peak context 367k", label.ToString());
    }

    [Fact]
    public void A_subagent_that_reported_no_context_has_no_peak_in_the_title()
    {
        using var result = JsonDocument.Parse("{\"totalTokens\":20400,\"totalDurationMs\":5000}");
        var label = new SubagentLabel("Fix it", "Explore");
        label.NoteResult(result.RootElement);

        Assert.Equal("Fix it · Explore · 20k tokens · 5 s", label.ToString());
    }

    // ---- the event

    private static ClaudeCliChatService NewService()
    {
        var options = Options.Create(new VsAgenticOptions());
        var host = new ClaudeCliProcessHost(
            options,
            new PermissionBroker(NullLogger<PermissionBroker>.Instance),
            new UserQuestionBroker(NullLogger<UserQuestionBroker>.Instance),
            NullLogger<ClaudeCliProcessHost>.Instance);
        return new ClaudeCliChatService(options, new NullListener(), host, NullLogger<ClaudeCliChatService>.Instance);
    }

    private static void Report(ClaudeCliChatService service, string json)
    {
        using var doc = JsonDocument.Parse(json);
        service.HandleTaskProgress(doc.RootElement);
    }

    [Fact]
    public void A_report_for_an_unknown_task_raises_no_event()
    {
        using var service = NewService();
        var raised = new List<(string, long)>();
        service.SubagentContextChanged += (id, tokens) => raised.Add((id, tokens));

        Report(service, Progress("{\"total_tokens\":70000}"));

        Assert.Empty(raised);
    }

    [Fact]
    public void A_known_subagent_raises_the_event_only_when_the_context_changes()
    {
        using var service = NewService();
        var label = new SubagentLabel("Fix it", "implementer");
        service.TrackSubagent("toolu_1", label);
        var raised = new List<(string, long)>();
        service.SubagentContextChanged += (id, tokens) => raised.Add((id, tokens));

        Report(service, Progress("{\"total_tokens\":70000}"));
        Report(service, Progress("{\"total_tokens\":70000}"));
        Report(service, Progress("{\"total_tokens\":46700}"));
        Report(service, Progress(""));

        Assert.Equal(new[] { ("toolu_1", 70_000L), ("toolu_1", 46_700L) }, raised);
        Assert.Equal(70_000, label.PeakContext);
    }

    private sealed class NullListener : IOutputListener
    {
        public void OnStepStarted(OutputItem item) { }
        public void OnStepUpdated(OutputItem item) { }
        public void OnStepCompleted(OutputItem item) { }
    }

    // ---- amber

    [Theory]
    [InlineData(150_000, 149_999, false)]
    [InlineData(150_000, 150_000, true)]
    [InlineData(150_000, 367_000, true)]
    [InlineData(0, 367_000, false)]
    [InlineData(100_000, 46_700, false)]
    public void The_context_is_amber_from_the_large_context_threshold(long threshold, long context, bool amber)
    {
        var warning = new LargeContextWarning { Threshold = threshold };
        Assert.Equal(amber, warning.IsLarge(context));
    }
}
