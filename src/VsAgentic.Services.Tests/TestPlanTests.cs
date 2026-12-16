using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using VsAgentic.Services.IdeContext;
using VsAgentic.Services.Services;
using VsAgentic.Services.TestPlans;
using Xunit;

namespace VsAgentic.Services.Tests;

/// <summary>
/// The manual test plan: the arguments of <c>show_test_plan</c> and
/// <c>update_test_step</c>, the plan they change (<see cref="TestPlanBroker"/>),
/// clearing it with the conversation, and saving it with the session.
/// </summary>
public sealed class TestPlanTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vsagentic-testplan-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private static JsonElement Json(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static (TestPlanBroker Broker, IdeContextRegistry Registry) Create()
    {
        var broker = new TestPlanBroker();
        var registry = new IdeContextRegistry(
            new IIdeContextProvider[] { new TestPlanIdeContextProvider(broker) },
            NullLogger<IdeContextRegistry>.Instance);
        return (broker, registry);
    }

    private static Task<IdeToolResult> Call(IdeContextRegistry registry, string tool, string json)
        => registry.InvokeAsync(IdeContextRegistry.McpToolPrefix + tool, Json(json), CancellationToken.None);

    private const string ThreeSteps = """
        {"title":"Locations","steps":[
          {"title":"Discard in two groups","details":"Change two groups.\nClick Discard."},
          {"title":"Timeline"},
          {"title":"Delete a location","details":"Create and delete it."}
        ]}
        """;

    [Fact]
    public async Task Show_creates_a_plan_with_every_step_pending()
    {
        var (broker, registry) = Create();

        var result = await Call(registry, "show_test_plan", ThreeSteps);

        Assert.False(result.IsError, result.Text);
        var plan = broker.Current!;
        Assert.Equal("Locations", plan.Title);
        Assert.Equal(new[] { "Discard in two groups", "Timeline", "Delete a location" }, plan.Steps.Select(s => s.Title));
        Assert.Equal("Change two groups.\nClick Discard.", plan.Steps[0].Details);
        Assert.Null(plan.Steps[1].Details);
        Assert.All(plan.Steps, s => Assert.Equal(TestStepStatus.Pending, s.Status));
        Assert.Equal(1, plan.CurrentNumber);
    }

    [Fact]
    public async Task Show_takes_steps_written_as_plain_strings()
    {
        var (broker, registry) = Create();

        var result = await Call(registry, "show_test_plan", """{"title":"T","steps":["One","Two"]}""");

        Assert.False(result.IsError, result.Text);
        Assert.Equal(new[] { "One", "Two" }, broker.Current!.Steps.Select(s => s.Title));
    }

    [Theory]
    [InlineData("""{"title":"T"}""")]
    [InlineData("""{"title":"T","steps":[]}""")]
    [InlineData("""{"title":"T","steps":[{"details":"no title"}]}""")]
    public async Task Show_rejects_a_plan_without_steps_or_titles(string json)
    {
        var (broker, registry) = Create();

        var result = await Call(registry, "show_test_plan", json);

        Assert.True(result.IsError);
        Assert.Null(broker.Current);
    }

    [Fact]
    public async Task Show_rejects_more_steps_than_the_limit()
    {
        var (_, registry) = Create();
        var steps = string.Join(",", Enumerable.Range(1, TestPlanIdeContextProvider.MaxSteps + 1).Select(i => $"\"Step {i}\""));

        var result = await Call(registry, "show_test_plan", $$"""{"title":"T","steps":[{{steps}}]}""");

        Assert.True(result.IsError);
    }

    [Fact]
    public async Task Show_without_a_title_uses_a_default()
    {
        var (broker, registry) = Create();

        await Call(registry, "show_test_plan", """{"steps":["One"]}""");

        Assert.Equal("Test plan", broker.Current!.Title);
    }

    [Fact]
    public async Task A_new_plan_replaces_the_old_one_and_gets_a_new_id()
    {
        var (broker, registry) = Create();
        await Call(registry, "show_test_plan", ThreeSteps);
        var first = broker.Current!.Id;

        await Call(registry, "show_test_plan", """{"title":"Other","steps":["Only"]}""");

        Assert.NotEqual(first, broker.Current!.Id);
        Assert.Single(broker.Current.Steps);
    }

    [Fact]
    public async Task Update_sets_the_status_and_moves_the_current_step()
    {
        var (broker, registry) = Create();
        await Call(registry, "show_test_plan", ThreeSteps);

        var result = await Call(registry, "update_test_step", """{"step":1,"status":"passed"}""");

        Assert.False(result.IsError, result.Text);
        Assert.Equal(TestStepStatus.Passed, broker.Current!.Steps[0].Status);
        Assert.Equal(2, broker.Current.CurrentNumber);
        using var doc = JsonDocument.Parse(result.Text);
        Assert.Equal(1, doc.RootElement.GetProperty("done").GetInt32());
        Assert.Equal(2, doc.RootElement.GetProperty("next").GetInt32());
    }

    [Fact]
    public async Task Update_replaces_the_text_of_a_step_and_keeps_the_rest()
    {
        var (broker, registry) = Create();
        await Call(registry, "show_test_plan", ThreeSteps);

        await Call(registry, "update_test_step", """{"step":3,"status":"pending","details":"1. Create an empty location.\n2. Delete it."}""");

        var step = broker.Current!.Steps[2];
        Assert.Equal("Delete a location", step.Title);
        Assert.Equal("1. Create an empty location.\n2. Delete it.", step.Details);
        Assert.Equal(TestStepStatus.Pending, step.Status);
    }

    [Fact]
    public async Task Update_with_empty_details_removes_them()
    {
        var (broker, registry) = Create();
        await Call(registry, "show_test_plan", ThreeSteps);

        await Call(registry, "update_test_step", """{"step":1,"status":"failed","details":""}""");

        Assert.Null(broker.Current!.Steps[0].Details);
        Assert.Equal(TestStepStatus.Failed, broker.Current.Steps[0].Status);
    }

    [Fact]
    public async Task When_every_step_has_a_result_there_is_no_current_step()
    {
        var (broker, registry) = Create();
        await Call(registry, "show_test_plan", """{"title":"T","steps":["One","Two"]}""");

        await Call(registry, "update_test_step", """{"step":1,"status":"passed"}""");
        var result = await Call(registry, "update_test_step", """{"step":2,"status":"skipped"}""");

        Assert.Null(broker.Current!.CurrentNumber);
        Assert.Contains("Every step has a result", result.Text);
    }

    [Theory]
    [InlineData("""{"step":4,"status":"passed"}""")]
    [InlineData("""{"step":0,"status":"passed"}""")]
    [InlineData("""{"step":1,"status":"done"}""")]
    [InlineData("""{"status":"passed"}""")]
    public async Task Update_rejects_a_wrong_step_or_status(string json)
    {
        var (broker, registry) = Create();
        await Call(registry, "show_test_plan", ThreeSteps);

        var result = await Call(registry, "update_test_step", json);

        Assert.True(result.IsError);
        Assert.All(broker.Current!.Steps, s => Assert.Equal(TestStepStatus.Pending, s.Status));
    }

    [Fact]
    public async Task Update_without_a_plan_tells_Claude_not_to_show_it_again()
    {
        var (broker, registry) = Create();
        await Call(registry, "show_test_plan", ThreeSteps);
        broker.Close();

        var result = await Call(registry, "update_test_step", """{"step":1,"status":"passed"}""");

        // Not an error: the user closed it on purpose.
        Assert.False(result.IsError);
        Assert.Contains("the user closed it", result.Text);
        Assert.Contains("Do not call show_test_plan again", result.Text);
        Assert.Null(broker.Current);
    }

    [Fact]
    public async Task Clearing_the_conversation_closes_the_plan()
    {
        var (broker, registry) = Create();
        await Call(registry, "show_test_plan", ThreeSteps);
        var changes = new List<TestPlanChange>();
        broker.Changed += (_, change) => changes.Add(change);

        registry.ConversationCleared();

        Assert.Null(broker.Current);
        Assert.Equal(new[] { TestPlanChange.Closed }, changes);
    }

    [Fact]
    public void The_tools_need_no_permission_banner()
    {
        var (_, registry) = Create();

        Assert.True(registry.Find("show_test_plan")!.IsReadOnly);
        Assert.True(registry.Find("update_test_step")!.IsReadOnly);
    }

    [Fact]
    public async Task Changes_reach_the_listener_with_a_copy_of_the_plan()
    {
        var (broker, registry) = Create();
        var seen = new List<(TestPlan? Plan, TestPlanChange Change)>();
        broker.Changed += (plan, change) => seen.Add((plan, change));

        await Call(registry, "show_test_plan", ThreeSteps);
        await Call(registry, "update_test_step", """{"step":1,"status":"passed"}""");

        Assert.Equal(new[] { TestPlanChange.Shown, TestPlanChange.Updated }, seen.Select(s => s.Change));
        // The first copy still shows the plan as it was then.
        Assert.Equal(TestStepStatus.Pending, seen[0].Plan!.Steps[0].Status);
        Assert.Equal(TestStepStatus.Passed, seen[1].Plan!.Steps[0].Status);
    }

    [Fact]
    public async Task The_store_saves_restores_and_removes_the_plan()
    {
        var store = new JsonSessionStore(_root);
        const string folder = @"C:\Some\Solution";
        var broker = new TestPlanBroker();
        broker.Show("Locations", new[] { new TestPlanStep { Title = "One", Details = "Do it" }, new TestPlanStep { Title = "Two" } });
        broker.UpdateStep(1, TestStepStatus.Failed, null, null, out var plan);

        await store.SaveTestPlanAsync(folder, 7, plan);
        var restored = await store.GetTestPlanAsync(folder, 7);

        Assert.NotNull(restored);
        Assert.Equal(plan!.Id, restored!.Id);
        Assert.Equal("Locations", restored.Title);
        Assert.Equal(TestStepStatus.Failed, restored.Steps[0].Status);
        Assert.Equal("Do it", restored.Steps[0].Details);
        Assert.Equal(2, restored.CurrentNumber);

        await store.SaveTestPlanAsync(folder, 7, null);
        Assert.Null(await store.GetTestPlanAsync(folder, 7));
    }

    [Fact]
    public async Task A_damaged_plan_file_does_not_stop_the_session()
    {
        var store = new JsonSessionStore(_root);
        const string folder = @"C:\Some\Solution";
        await store.SaveTestPlanAsync(folder, 3, new TestPlan { Id = "x", Title = "T", Steps = { new TestPlanStep { Title = "One" } } });
        var file = Directory.GetFiles(_root, "test-plan.json", SearchOption.AllDirectories).Single();
        File.WriteAllText(file, "{ not json");

        Assert.Null(await store.GetTestPlanAsync(folder, 3));
    }
}
