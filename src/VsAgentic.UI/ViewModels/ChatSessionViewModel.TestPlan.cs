using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using VsAgentic.Services.TestPlans;
using VsAgentic.UI.ViewModels.Banners;

namespace VsAgentic.UI.ViewModels;

/// <summary>
/// The manual test plan above the input box (<see cref="TestPlanViewModel"/>).
/// Claude shows and updates it with the <c>show_test_plan</c> and
/// <c>update_test_step</c> tools; the chat shows it and saves it with the
/// session, so it comes back when the session opens again.
/// </summary>
public partial class ChatSessionViewModel
{
    /// <summary>The plan shown, or null.</summary>
    [ObservableProperty]
    private TestPlanViewModel? _testPlan;

    /// <summary>
    /// Raised when a button on the plan put a report in the input box, so the
    /// view moves the focus there for the user to finish or send it.
    /// </summary>
    public event Action? InputFocusRequested;

    private TestPlanBroker? _testPlans;

    /// <summary>The chat's test plan, from its services. Set once, by the host.</summary>
    public TestPlanBroker? TestPlans
    {
        get => _testPlans;
        set
        {
            if (_testPlans is not null) _testPlans.Changed -= OnTestPlanChanged;
            _testPlans = value;
            if (_testPlans is not null) _testPlans.Changed += OnTestPlanChanged;
        }
    }

    // Raised inside the broker's lock, so in order: the save is queued here,
    // and the view is updated on the UI thread.
    private void OnTestPlanChanged(TestPlan? plan, TestPlanChange change)
    {
        if (change != TestPlanChange.Restored)
            PersistTestPlan(plan);

        Dispatch(() =>
        {
            if (plan is null)
            {
                TestPlan = null;
                return;
            }

            var view = TestPlan;
            if (view is null)
            {
                view = new TestPlanViewModel(PutReportInInputBox);
                view.SetQuestionWaiting(IsWaitingForUserAboveInput);
            }
            var currentMoved = view.Apply(plan);
            TestPlan = view;
            // The same object after an update: the view still has to hear of
            // it, to read the new state to a screen reader and to bring the
            // new current step into view.
            TestPlanUpdated?.Invoke(currentMoved);
        });
    }

    /// <summary>
    /// Raised after the plan shown changed, on the UI thread. True when the
    /// plan is new or its current step changed.
    /// </summary>
    public event Action<bool>? TestPlanUpdated;

    // Anything above the input box that waits for the user (the pinned
    // question, an AskUserQuestion card, a permission banner) folds the plan
    // to its header until it goes, so it is not lost among the steps and the
    // chat keeps its room.
    private bool IsWaitingForUserAboveInput => PinnedQuestion is not null || IsAwaitingUser;

    private void UpdateTestPlanFold() => TestPlan?.SetQuestionWaiting(IsWaitingForUserAboveInput);

    partial void OnPinnedQuestionChanged(PinnedQuestionViewModel? value) => UpdateTestPlanFold();

    private void PersistTestPlan(TestPlan? plan)
    {
        var store = ActiveStore;
        var folder = ActiveFolder;
        var sessionId = ActiveSessionId;
        if (store is null || folder is null || !sessionId.HasValue) return;

        // The message queue, so the writes keep the order of the changes.
        EnqueueMessageWrite(() => store.SaveTestPlanAsync(folder, sessionId.Value, plan));
    }

    private async Task RestoreTestPlanAsync()
    {
        var store = ActiveStore;
        var folder = ActiveFolder;
        var sessionId = ActiveSessionId;
        if (store is null || folder is null || !sessionId.HasValue || _testPlans is null) return;

        try
        {
            if (await store.GetTestPlanAsync(folder, sessionId.Value) is { } plan)
                _testPlans.Restore(plan);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[VM] Could not restore the test plan");
        }
    }

    /// <summary>
    /// A button on a step: the report goes into the input box, after what the
    /// user was typing, and is not sent. The user adds a note or sends it.
    /// A report already in the box is not added again: a second click, often
    /// when the first seemed to do nothing, only takes the focus there.
    /// </summary>
    private void PutReportInInputBox(string report)
    {
        var draft = InputText ?? "";
        if (!HasReport(draft, report))
            InputText = string.IsNullOrWhiteSpace(draft) ? report : draft.TrimEnd() + Environment.NewLine + report;
        InputFocusRequested?.Invoke();
    }

    // A line of the draft that starts with the report, so "Test 2: does not
    // work — " counts once the user has written the reason after it.
    internal static bool HasReport(string draft, string report)
    {
        var start = report.TrimEnd();
        foreach (var line in draft.Split('\n'))
            if (line.Trim().StartsWith(start, StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>The × on the plan. Claude hears of it when it next updates a step.</summary>
    [RelayCommand]
    private void CloseTestPlan() => _testPlans?.Close();
}
