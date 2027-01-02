using System.Text.Json;
using VsAgentic.Services.IdeContext;

namespace VsAgentic.Services.TestPlans;

/// <summary>
/// The tools that show a manual test as a checklist above the input box:
/// <c>show_test_plan</c> and <c>update_test_step</c>. They only change what
/// the chat shows, so they run without a permission banner. Host-neutral: the
/// plan lives in <see cref="TestPlanBroker"/> and any chat view can show it.
/// </summary>
public sealed class TestPlanIdeContextProvider : IIdeContextProvider, IConversationIdeState
{
    public const string ShowToolName = "show_test_plan";
    public const string UpdateToolName = "update_test_step";

    /// <summary>The most steps one plan takes; a longer test is better split.</summary>
    public const int MaxSteps = 30;

    private readonly TestPlanBroker _broker;

    public IReadOnlyList<IdeTool> Tools { get; }

    public TestPlanIdeContextProvider(TestPlanBroker broker)
    {
        _broker = broker;
        Tools = new[]
        {
            new IdeTool(
                ShowToolName,
                "Showing the test plan",
                "Shows a checklist of steps that the user runs by hand, for example a manual test of a " +
                "change in the running application, above the chat input box. The checklist stays in view " +
                "while the chat goes on, so the user does not scroll up to find the next step. Use it " +
                "whenever you ask the user to run two or more steps and report the results. Each call " +
                "replaces the plan shown before. Give each step a short title, and in details what to do " +
                "and what the user should see. Details are plain text; line breaks are kept. In your " +
                "answer, write only a short introduction and do not repeat the steps. When the user " +
                "reports a result, call " + UpdateToolName + ".",
                // maxItems is MaxSteps; a raw string cannot take it in among
                // the schema's own braces.
                """
                {"type":"object","required":["title","steps"],"properties":{
                  "title":{"type":"string","description":"What the test checks, in a few words."},
                  "steps":{"type":"array","minItems":1,"maxItems":30,"items":{"type":"object","required":["title"],"properties":{
                    "title":{"type":"string","description":"The step in a few words, e.g. 'Delete an empty location'."},
                    "details":{"type":"string","description":"What to do and what the user should see. Plain text."}
                  }}}
                }}
                """,
                ShowAsync,
                // It reads nothing and changes no file: the plan only appears
                // in the chat. No banner.
                isReadOnly: true),
            new IdeTool(
                UpdateToolName,
                "Updating the test plan",
                "Sets the result of one step of the plan shown with " + ShowToolName + ", after the user " +
                "reports it: passed, failed or skipped, or pending to run the step again. The checklist then " +
                "opens the next step without a result. With title or details, also replaces the text of the " +
                "step, for example when you give more detailed instructions for it: write them in the step, " +
                "not in your answer, so the chat does not hold two versions of the step. Call it once for " +
                "each step that has a result.",
                """
                {"type":"object","required":["step","status"],"properties":{
                  "step":{"type":"integer","minimum":1,"description":"The 1-based number of the step."},
                  "status":{"type":"string","enum":["pending","passed","failed","skipped"]},
                  "title":{"type":"string","description":"A new title for the step. Leave out to keep it."},
                  "details":{"type":"string","description":"New details for the step, plain text. Leave out to keep them; an empty string removes them."}
                }}
                """,
                UpdateAsync,
                isReadOnly: true),
        };
    }

    private Task<IdeToolResult> ShowAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        if (!TestPlanArguments.TryReadPlan(arguments, out var title, out var steps, out var error))
            return Task.FromResult(IdeToolResult.Error(error));

        var plan = _broker.Show(title, steps);
        return Task.FromResult(IdeToolResult.Success(JsonSerializer.Serialize(new
        {
            shown = plan.Steps.Count,
            note = "The plan is shown above the input box. Do not repeat the steps in your answer.",
        })));
    }

    private Task<IdeToolResult> UpdateAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        if (!TestPlanArguments.TryReadUpdate(arguments, out var number, out var status, out var title, out var details, out var error))
            return Task.FromResult(IdeToolResult.Error(error));

        var result = _broker.UpdateStep(number, status, title, details, out var plan);
        return Task.FromResult(result switch
        {
            // Not an error: the user closed the plan on purpose. A hint to
            // show it again brought back the card the user had just closed.
            TestStepUpdate.NoPlan => IdeToolResult.Success(JsonSerializer.Serialize(new
            {
                shown = false,
                note = "No test plan is shown: the user closed it. Do not call " + ShowToolName +
                       " again unless the user asks for the plan; continue in the chat.",
            })),
            TestStepUpdate.NoSuchStep => IdeToolResult.Error(
                $"The plan has {plan!.Steps.Count} steps; step {number} does not exist."),
            _ => IdeToolResult.Success(JsonSerializer.Serialize(new
            {
                step = number,
                status = status.ToString().ToLowerInvariant(),
                done = plan!.DoneCount,
                total = plan.Steps.Count,
                next = plan.CurrentNumber,
                note = plan.CurrentNumber is null ? "Every step has a result." : null,
            })),
        });
    }

    // A new conversation in the same chat window: its steps would have
    // nothing in the chat to explain them.
    public void ConversationCleared() => _broker.Close();
}

/// <summary>Reads the arguments of the test plan tools.</summary>
internal static class TestPlanArguments
{
    public static bool TryReadPlan(JsonElement arguments, out string title, out List<TestPlanStep> steps, out string error)
    {
        title = Text(arguments, "title") ?? "";
        steps = new List<TestPlanStep>();
        error = "";

        if (!arguments.TryGetProperty("steps", out var list) || list.ValueKind != JsonValueKind.Array)
        {
            error = "steps must be an array of objects with a title.";
            return false;
        }

        foreach (var item in list.EnumerateArray())
        {
            var stepTitle = item.ValueKind == JsonValueKind.String
                ? item.GetString()?.Trim()
                : Text(item, "title");
            if (string.IsNullOrEmpty(stepTitle))
            {
                error = $"Step {steps.Count + 1} has no title.";
                return false;
            }
            steps.Add(new TestPlanStep
            {
                Title = stepTitle!,
                Details = item.ValueKind == JsonValueKind.Object ? Text(item, "details") : null,
            });
        }

        if (steps.Count == 0)
        {
            error = "steps is empty; a plan needs at least one step.";
            return false;
        }
        if (steps.Count > TestPlanIdeContextProvider.MaxSteps)
        {
            error = $"A plan takes at most {TestPlanIdeContextProvider.MaxSteps} steps; split the test.";
            return false;
        }

        if (title.Length == 0) title = "Test plan";
        return true;
    }

    public static bool TryReadUpdate(
        JsonElement arguments, out int number, out TestStepStatus status, out string? title, out string? details, out string error)
    {
        number = 0;
        status = TestStepStatus.Pending;
        title = Text(arguments, "title");
        details = arguments.TryGetProperty("details", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
        error = "";

        if (!arguments.TryGetProperty("step", out var step)
            || !(step.ValueKind == JsonValueKind.Number && step.TryGetInt32(out number)
                 || step.ValueKind == JsonValueKind.String && int.TryParse(step.GetString(), out number)))
        {
            error = "step must be the 1-based number of the step.";
            return false;
        }

        var text = Text(arguments, "status")?.ToLowerInvariant();
        switch (text)
        {
            case "pending": status = TestStepStatus.Pending; break;
            case "passed": status = TestStepStatus.Passed; break;
            case "failed": status = TestStepStatus.Failed; break;
            case "skipped": status = TestStepStatus.Skipped; break;
            default:
                error = "status must be one of pending, passed, failed, skipped.";
                return false;
        }
        return true;
    }

    private static string? Text(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object
           && element.TryGetProperty(name, out var value)
           && value.ValueKind == JsonValueKind.String
           && value.GetString()?.Trim() is { Length: > 0 } text
            ? text
            : null;
}
