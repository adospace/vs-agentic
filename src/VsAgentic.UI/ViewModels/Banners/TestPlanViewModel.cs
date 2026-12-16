using System;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VsAgentic.Services.TestPlans;

namespace VsAgentic.UI.ViewModels.Banners;

/// <summary>
/// The manual test plan above the input box: a checklist of the steps Claude
/// gave with <c>show_test_plan</c> and the result of each. The first step
/// without a result is open and shows its details; the user can open any
/// other. Only Claude sets the results; the buttons on a step only put a
/// report in the input box.
/// </summary>
public sealed partial class TestPlanViewModel : ObservableObject
{
    // Also for a permission banner, which waits for a decision, not an answer.
    private const string WaitingNote = " · waiting for you";

    private readonly Action<string> _report;

    // While a question is pinned above the plan, the plan folds to its
    // header, so the question is the one open card and the chat keeps its
    // room. It opens again when the question goes, unless the user opened
    // or closed it themselves in the meantime.
    private bool _questionWaiting;
    private bool _collapsedForQuestion;

    public TestPlanViewModel(Action<string> report)
    {
        _report = report;
    }

    /// <summary>The id of the plan shown, to tell an update from a new plan.</summary>
    public string? PlanId { get; private set; }

    [ObservableProperty]
    private string _title = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeaderStatus))]
    private string _progress = "";

    /// <summary>The progress, and a note while a question waits for the user.</summary>
    public string HeaderStatus => _questionWaiting ? Progress + WaitingNote : Progress;

    /// <summary>What a screen reader says when the plan changes.</summary>
    [ObservableProperty]
    private string _automationName = "";

    /// <summary>True shows only the header.</summary>
    [ObservableProperty]
    private bool _isCollapsed;

    public ObservableCollection<TestPlanStepViewModel> Steps { get; } = new();

    /// <summary>The first step without a result, or null when all have one.</summary>
    public TestPlanStepViewModel? CurrentStep => Steps.FirstOrDefault(s => s.IsCurrent);

    /// <summary>
    /// Shows <paramref name="plan"/>. An update of the same plan changes the
    /// steps in place, so the list keeps its scroll position, the steps the
    /// user opened stay open, and the step that became current opens. A new
    /// plan starts again. Returns true when the current step changed or the
    /// plan is new, so the view brings the current step into view.
    /// </summary>
    public bool Apply(TestPlan plan)
    {
        var samePlan = plan.Id == PlanId && plan.Steps.Count == Steps.Count;
        var previousCurrent = CurrentStep?.Number;
        var current = plan.CurrentNumber;

        PlanId = plan.Id;
        Title = plan.Title;

        if (samePlan)
        {
            for (var i = 0; i < plan.Steps.Count; i++)
            {
                var number = i + 1;
                var step = Steps[i];
                var wasCurrent = step.IsCurrent;
                step.Update(plan.Steps[i].Title, plan.Steps[i].Details, plan.Steps[i].Status, number == current);
                // The step that became current opens; the one that stopped
                // being current closes, unless it still needs the user.
                if (step.IsCurrent && !wasCurrent) step.IsExpanded = true;
                else if (wasCurrent && !step.IsCurrent) step.IsExpanded = false;
            }
        }
        else
        {
            Steps.Clear();
            for (var i = 0; i < plan.Steps.Count; i++)
            {
                var number = i + 1;
                var step = plan.Steps[i];
                Steps.Add(new TestPlanStepViewModel(number, step.Title, step.Details, step.Status, number == current, _report)
                {
                    IsExpanded = number == current,
                });
            }
            _collapsedForQuestion = _questionWaiting;
            IsCollapsed = _questionWaiting;
        }
        OnPropertyChanged(nameof(CurrentStep));

        Progress = current is null
            ? $"{plan.DoneCount} of {plan.Steps.Count} done"
            : $"Step {current} of {plan.Steps.Count}";

        AutomationName = $"Test plan: {plan.Title}. {plan.DoneCount} of {plan.Steps.Count} steps have a result."
            + (current is { } n && n != previousCurrent ? $" Next: step {n}, {plan.Steps[n - 1].Title}." : "");

        return !samePlan || current != previousCurrent;
    }

    /// <summary>
    /// A question is pinned above the plan (true), or it went (false). The
    /// plan folds while the question waits and opens again after it.
    /// </summary>
    public void SetQuestionWaiting(bool waiting)
    {
        if (waiting == _questionWaiting) return;
        _questionWaiting = waiting;
        OnPropertyChanged(nameof(HeaderStatus));

        if (waiting)
        {
            if (IsCollapsed) return;
            _collapsedForQuestion = true;
            IsCollapsed = true;
        }
        else
        {
            if (_collapsedForQuestion) IsCollapsed = false;
            _collapsedForQuestion = false;
        }
    }

    [RelayCommand]
    private void ToggleCollapsed()
    {
        // The user decided: the question going does not undo it.
        _collapsedForQuestion = false;
        IsCollapsed = !IsCollapsed;
    }
}

/// <summary>One step on the test plan card.</summary>
public sealed partial class TestPlanStepViewModel : ObservableObject
{
    private readonly Action<string> _report;

    public TestPlanStepViewModel(int number, string title, string? details, TestStepStatus status, bool isCurrent, Action<string> report)
    {
        Number = number;
        _report = report;
        Update(title, details, status, isCurrent);
    }

    public int Number { get; }

    [ObservableProperty]
    private string _title = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDetails))]
    private string? _details;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusGlyph), nameof(StatusText), nameof(AutomationName))]
    private TestStepStatus _status;

    /// <summary>The first step without a result.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(AutomationName))]
    private bool _isCurrent;

    public void Update(string title, string? details, TestStepStatus status, bool isCurrent)
    {
        Title = title;
        Details = details;
        Status = status;
        IsCurrent = isCurrent;
        OnPropertyChanged(nameof(AutomationName));
    }

    public bool HasDetails => !string.IsNullOrEmpty(Details);

    public string NumberLabel => Number + ".";

    /// <summary>
    /// The mark before the title. Text, so it follows the theme's text
    /// color: ✓ and ✗ rather than ✔ and ✘, which Windows draws as colored
    /// emoji.
    /// </summary>
    public string StatusGlyph => Status switch
    {
        TestStepStatus.Passed => "✓",
        TestStepStatus.Failed => "✗",
        TestStepStatus.Skipped => "–",
        _ => "○",
    };

    public string StatusText => Status switch
    {
        TestStepStatus.Passed => "passed",
        TestStepStatus.Failed => "failed",
        TestStepStatus.Skipped => "skipped",
        _ => IsCurrent ? "next" : "no result yet",
    };

    public string AutomationName => $"Step {Number}, {StatusText}: {Title}";

    [ObservableProperty]
    private bool _isExpanded;

    [RelayCommand]
    private void ToggleExpanded() => IsExpanded = !IsExpanded;

    /// <summary>Puts "Test N: works" in the input box, for the user to send.</summary>
    [RelayCommand]
    private void ReportWorks() => _report($"Test {Number}: works");

    /// <summary>Puts "Test N: does not work — " in the input box, for the user to finish.</summary>
    [RelayCommand]
    private void ReportFails() => _report($"Test {Number}: does not work — ");
}
