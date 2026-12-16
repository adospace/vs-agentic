using System.Text.Json.Serialization;

namespace VsAgentic.Services.TestPlans;

/// <summary>The result the user reported for one step of a test plan.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TestStepStatus
{
    /// <summary>No result yet.</summary>
    Pending,
    Passed,
    Failed,
    Skipped,
}

/// <summary>One step the user runs by hand.</summary>
public sealed class TestPlanStep
{
    /// <summary>A short title, shown on the step's row.</summary>
    public string Title { get; set; } = "";

    /// <summary>What to do and what the user should see. Plain text; null when the title says it all.</summary>
    public string? Details { get; set; }

    public TestStepStatus Status { get; set; }

    public TestPlanStep Clone() => new() { Title = Title, Details = Details, Status = Status };
}

/// <summary>
/// The steps of a manual test that Claude gave the user, with the result of
/// each. Shown above the input box, so the steps stay in view while the chat
/// goes on. Saved with the session as <c>test-plan.json</c>.
/// </summary>
public sealed class TestPlan
{
    /// <summary>
    /// New for each plan Claude shows, so the view can tell a new plan from
    /// an update of the same one.
    /// </summary>
    public string Id { get; set; } = "";

    public string Title { get; set; } = "";

    public List<TestPlanStep> Steps { get; set; } = new();

    /// <summary>The 1-based number of the first step without a result, or null when all have one.</summary>
    [JsonIgnore]
    public int? CurrentNumber
    {
        get
        {
            var index = Steps.FindIndex(s => s.Status == TestStepStatus.Pending);
            return index < 0 ? null : index + 1;
        }
    }

    [JsonIgnore]
    public int DoneCount => Steps.Count(s => s.Status != TestStepStatus.Pending);

    public TestPlan Clone() => new()
    {
        Id = Id,
        Title = Title,
        Steps = Steps.Select(s => s.Clone()).ToList(),
    };
}
