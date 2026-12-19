namespace VsAgentic.Services.TestPlans;

/// <summary>Why the plan changed.</summary>
public enum TestPlanChange
{
    /// <summary>Claude showed a new plan.</summary>
    Shown,

    /// <summary>Claude set the result or the text of a step.</summary>
    Updated,

    /// <summary>The saved plan of a reopened session came back. Nothing to save.</summary>
    Restored,

    /// <summary>The user closed the plan, or the conversation was cleared.</summary>
    Closed,
}

/// <summary>What <see cref="TestPlanBroker.UpdateStep"/> did.</summary>
public enum TestStepUpdate
{
    Updated,
    NoPlan,
    NoSuchStep,
}

/// <summary>
/// The test plan of one chat. The <c>show_test_plan</c> and
/// <c>update_test_step</c> tools change it off the UI thread; the chat
/// listens to <see cref="Changed"/>, shows the plan and saves it. Only Claude
/// sets the results, so the plan and what the chat says do not disagree.
/// </summary>
public sealed class TestPlanBroker
{
    private readonly object _gate = new();
    private TestPlan? _plan;

    /// <summary>
    /// Raised after each change with a copy of the plan (null when it
    /// closed). Raised inside the broker's lock, so two quick calls reach the
    /// listener in the order they were made; a listener must only hand the
    /// copy on, for example to the UI thread.
    /// </summary>
    public event Action<TestPlan?, TestPlanChange>? Changed;

    /// <summary>A copy of the plan, or null when none is shown.</summary>
    public TestPlan? Current
    {
        get
        {
            lock (_gate)
                return _plan?.Clone();
        }
    }

    /// <summary>Replaces the plan with a new one, every step without a result.</summary>
    public TestPlan Show(string title, IEnumerable<TestPlanStep> steps)
    {
        var plan = new TestPlan
        {
            Id = Guid.NewGuid().ToString("N"),
            Title = title,
            Steps = steps.Select(s => new TestPlanStep { Title = s.Title, Details = s.Details }).ToList(),
        };
        lock (_gate)
        {
            _plan = plan;
            Changed?.Invoke(plan.Clone(), TestPlanChange.Shown);
            return plan.Clone();
        }
    }

    /// <summary>
    /// Sets the result of the step with the 1-based <paramref name="number"/>
    /// and, when given, its title and details. <paramref name="plan"/> is a
    /// copy of the plan after the call, or null when there is none.
    /// </summary>
    public TestStepUpdate UpdateStep(int number, TestStepStatus status, string? title, string? details, out TestPlan? plan)
    {
        lock (_gate)
        {
            plan = _plan?.Clone();
            if (_plan is null) return TestStepUpdate.NoPlan;
            if (number < 1 || number > _plan.Steps.Count) return TestStepUpdate.NoSuchStep;

            var step = _plan.Steps[number - 1];
            step.Status = status;
            if (!string.IsNullOrWhiteSpace(title)) step.Title = title!.Trim();
            if (details is not null) step.Details = string.IsNullOrWhiteSpace(details) ? null : details.Trim();

            plan = _plan.Clone();
            Changed?.Invoke(_plan.Clone(), TestPlanChange.Updated);
            return TestStepUpdate.Updated;
        }
    }

    /// <summary>Puts back the saved plan of a reopened session.</summary>
    public void Restore(TestPlan? plan)
    {
        lock (_gate)
        {
            _plan = plan?.Clone();
            Changed?.Invoke(plan?.Clone(), TestPlanChange.Restored);
        }
    }

    /// <summary>Removes the plan: the user closed it, or the conversation was cleared.</summary>
    public void Close()
    {
        lock (_gate)
        {
            if (_plan is null) return;
            _plan = null;
            Changed?.Invoke(null, TestPlanChange.Closed);
        }
    }
}
