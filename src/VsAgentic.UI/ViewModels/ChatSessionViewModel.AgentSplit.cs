using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using VsAgentic.Services.Abstractions;
using VsAgentic.Services.Agents;
using VsAgentic.UI.ViewModels.Banners;

namespace VsAgentic.UI.ViewModels;

// ── Splitting a task across agents ─────────────────────────────────────────
// The main conversation stays the orchestrator; the parts go to subagents on
// cheaper models. The ⚡ button and /split ask for a plan, the plan card lets
// the user change a model per part, and "Run with agents" sends the plan to
// the main conversation as an ordinary message. After a turn whose steps show
// a clear saving, a strip above the message box suggests it.
public partial class ChatSessionViewModel
{
    /// <summary>Makes split plans. Set by the host; null hides the feature.</summary>
    public IAgentSplitPlanner? SplitPlanner
    {
        get => _splitPlanner;
        set { _splitPlanner = value; OnPropertyChanged(nameof(CanSplit)); SplitAcrossAgentsCommand.NotifyCanExecuteChanged(); }
    }
    private IAgentSplitPlanner? _splitPlanner;

    /// <summary>Suggestions on or off, per project. Set by the host.</summary>
    public IAgentSplitSettings? SplitSettings { get; set; }

    public bool CanSplit => _splitPlanner is not null;

    /// <summary>The strip above the message box; null when hidden.</summary>
    [ObservableProperty]
    private SplitHintViewModel? _splitHint;

    // The last message the user sent: what a plan is made for.
    private string? _lastTask;
    private readonly AgentSplitText.TurnSignals _turnSignals = new AgentSplitText.TurnSignals();
    private bool _hintShownThisSession;
    private CancellationTokenSource? _planCts;

    // Set while a plan runs: the usage before it, for the summary after it.
    private (long Tokens, decimal Cost, int Parts)? _splitRun;
    private SplitEstimate? _splitEstimate;
    private System.Diagnostics.Stopwatch? _splitClock;

    /// <summary>
    /// The solution's name when the folder holds one solution file, which is
    /// what the user knows the project by ("VsAgentic", not "src");
    /// otherwise the folder's name.
    /// </summary>
    private string ProjectName
    {
        get
        {
            var folder = (WorkingDirectory ?? "").TrimEnd('\\', '/');
            try
            {
                var solutions = Directory.GetFiles(folder, "*.slnx").Concat(Directory.GetFiles(folder, "*.sln"))
                    .Select(Path.GetFileNameWithoutExtension).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (solutions.Count == 1) return solutions[0]!;
            }
            catch (Exception) { /* no access: the folder name will do */ }
            return Path.GetFileName(folder) is { Length: > 0 } n ? n : "this project";
        }
    }

    private static readonly Regex SplitCommandRe = new Regex(
        @"^/split(?:\s+([\s\S]+))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>"/split" plans the last task; "/split &lt;text&gt;" plans that text.</summary>
    private bool TryRunSplitCommand(string message)
    {
        var match = SplitCommandRe.Match(message);
        if (!match.Success) return false;
        var text = match.Groups[1].Success ? match.Groups[1].Value.Trim() : null;
        // Cleared first: a task that gets no plan goes back into the box.
        InputText = "";
        StartSplitPlan(text);
        return true;
    }

    /// <summary>
    /// The ⚡ button. What is typed in the message box is the task; with the
    /// box empty, the last message sent.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSplit))]
    private void SplitAcrossAgents()
    {
        var typed = InputText?.Trim();
        if (!string.IsNullOrEmpty(typed) && !typed!.StartsWith("/", StringComparison.Ordinal))
        {
            InputText = "";
            StartSplitPlan(typed, fromInput: true);
        }
        else
        {
            StartSplitPlan(null);
        }
    }

    private void StartSplitPlan(string? task, bool fromInput = false)
    {
        var typedTask = fromInput || !string.IsNullOrWhiteSpace(task);
        task = string.IsNullOrWhiteSpace(task) ? _lastTask : task;
        SplitHint = null;

        if (_splitPlanner is null) return;
        if (!IsTask(task))
        {
            AddNotice("_Type the task in the message box, then press ⚡, or send `/split` followed by the task. Splitting needs a task of a few words, and this chat has none yet._", "split");
            if (typedTask && string.IsNullOrWhiteSpace(InputText) && !string.IsNullOrWhiteSpace(task)) InputText = task!;
            return;
        }
        if (ActiveBanner is not null && ActiveBanner is not SplitPlanBannerViewModel)
        {
            AddNotice("_Answer the open request first, then split the task._", "split");
            if (typedTask) ReturnToMessageBox(task!);
            return;
        }

        SplitPlanBannerViewModel? card = null;
        card = new SplitPlanBannerViewModel(task!, SelectedModel?.DisplayName ?? "main model",
            onRun: parts => RunSplitPlan(task!, parts, card?.CurrentEstimate),
            onAlone: () =>
            {
                CloseSplitPlan();
                // A task that was sent already needs no second message.
                if (!typedTask) return;
                SendKeepingDraft(task!);
            },
            onCancel: () =>
            {
                CloseSplitPlan();
                // The task came out of the message box; it goes back there.
                if (typedTask) ReturnToMessageBox(task!);
            },
            estimate: EstimateSplit);
        ActiveBanner = card;

        // A long chat is planned from the task alone: a copy of the chat reads
        // all of it again, which made one plan cost dollars. The card says so
        // and offers the copy.
        // A reopened chat reports no size until its first reply; with messages
        // in it, its size is unknown rather than small.
        var context = _usage.ContextTokens;
        var hasHistory = Items.Any(i => i.Type == ChatItemType.User);
        var sizeKnown = context > 0 || !hasHistory;
        RunPlanner(card, task!, withChatHistory: sizeKnown && context <= PlanWithHistoryLimit, context);
    }

    // Above this much context a plan is made without the chat history unless
    // the user asks for it.
    private const long PlanWithHistoryLimit = 60_000;

    private void RunPlanner(SplitPlanBannerViewModel card, string task, bool withChatHistory, long contextTokens)
    {
        if (_splitPlanner is not { } planner) return;
        _planCts?.Cancel();
        _planCts = new CancellationTokenSource();
        var token = _planCts.Token;

        // Planning is well-scoped work: Sonnet, whatever the chat runs on.
        const string model = "sonnet";

        _ = Task.Run(async () =>
        {
            try
            {
                var plan = await planner.PlanAsync(task, model, withChatHistory, token).ConfigureAwait(false);
                Dispatch(() =>
                {
                    if (token.IsCancellationRequested) return;
                    card.ShowPlan(plan);
                    if (!withChatHistory)
                    {
                        var size = contextTokens > 0
                            ? $"The chat holds {FormatSplitTokens(contextTokens)} tokens"
                            : "The chat's size is not known until its next reply";
                        card.OfferChatHistory(
                            $"Planned from the task alone, without this chat's history. {size}, and a plan that reads a long chat again can cost a few dollars, even on Sonnet. The first stage finds what the others need.",
                            () =>
                            {
                                card.Restart("Planning with this chat's history…");
                                RunPlanner(card, task, withChatHistory: true, contextTokens);
                            });
                    }
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "[VM] Split plan failed");
                Dispatch(() => card.ShowError(ex.Message));
            }
        });
    }

    private void CloseSplitPlan()
    {
        _planCts?.Cancel();
        if (ActiveBanner is SplitPlanBannerViewModel)
            ShowNextPrompt();
        UpdateActivityIndicator();
    }

    /// <summary>
    /// The card's estimate for the models chosen now. Null without a price
    /// list (no host settings), which hides the comparison.
    /// </summary>
    private SplitEstimate? EstimateSplit(IReadOnlyList<AgentSplitTask> parts)
    {
        if (SplitSettings is not { } settings) return null;
        var context = _usage.ContextTokens;
        var input = new SplitEstimateInput
        {
            MainModel = SelectedModel?.Alias ?? SelectedModel?.DisplayName,
            ContextTokens = context,
            ContextUnknown = context <= 0 && Items.Any(i => i.Type == ChatItemType.User),
        };
        return AgentSplitEstimator.Estimate(parts, input, settings.Prices, settings.Calibration);
    }

    /// <param name="estimate">The card's estimate for the models the user ran it with.</param>
    private void RunSplitPlan(string task, IReadOnlyList<AgentSplitTask> parts, SplitEstimate? estimate)
    {
        // Queued behind a running reply, the plan's cost and time would take in
        // the rest of that reply. The card stays, so the user can run it after.
        if (IsBusy)
        {
            AddNotice("_Wait for the current reply to finish, then press Run with agents._", "split");
            return;
        }

        CloseSplitPlan();
        if (parts.Count == 0) return;

        _splitEstimate = estimate;
        // Before the chat's first reply there is no cost yet: it starts at 0.
        var usage = CurrentUsage();
        _splitRun = (usage.TotalTokens, usage.CostUsd ?? 0m, parts.Count);
        _splitClock = System.Diagnostics.Stopwatch.StartNew();
        _splitAgentTokens = 0;
        SendKeepingDraft(AgentSplitText.RunMessage(task, parts));
    }

    /// <summary>
    /// The service's usage now. <see cref="Usage"/> follows it through the
    /// dispatcher, and the cost arrives with the turn's last event, so at the
    /// end of a turn <see cref="Usage"/> can still hold the cost from before.
    /// </summary>
    private SessionUsage CurrentUsage()
    {
        try { return _chatService?.GetUsage() ?? _usage; }
        catch (Exception) { return _usage; }
    }

    /// <summary>A plan's run ended without a summary (stopped, failed).</summary>
    private void ForgetSplitRun()
    {
        _splitRun = null;
        _splitEstimate = null;
        _splitClock = null;
        _splitAgentTokens = 0;
    }

    // The plan card while a permission request, a question or the sign-in
    // notice is in its place. Those cannot wait for the card: Claude waits for
    // them. The card comes back after the last of them, with the plan that was
    // paid for and the task that left the message box.
    private SplitPlanBannerViewModel? _heldSplitPlan;

    /// <summary>Sets the plan card aside for a prompt. Must run on the UI thread.</summary>
    private void HoldSplitPlan()
    {
        if (ActiveBanner is SplitPlanBannerViewModel card) _heldSplitPlan = card;
    }

    /// <summary>The card that was set aside, once; null when there is none.</summary>
    private SplitPlanBannerViewModel? TakeHeldSplitPlan()
    {
        var card = _heldSplitPlan;
        _heldSplitPlan = null;
        card?.HoldInput(PromptHold);
        return card;
    }

    /// <summary>Sends a message of the card. What the user typed below the card stays in the message box.</summary>
    private void SendKeepingDraft(string message)
    {
        var draft = InputText;
        InputText = message;
        if (!SendCommand.CanExecute(null)) return;
        // Sending takes the message out of the box before it waits for anything.
        SendCommand.Execute(null);
        if (!string.IsNullOrWhiteSpace(draft) && string.IsNullOrEmpty(InputText)) InputText = draft;
    }

    /// <summary>Puts a task back into the message box, before what was typed there since.</summary>
    private void ReturnToMessageBox(string task) =>
        InputText = string.IsNullOrWhiteSpace(InputText) ? task : task + "\n\n" + InputText;

    // ── Signals, counted from the steps of the main conversation ─────────

    /// <summary>
    /// A message that asks for work, not "hi", "ok" or "thanks": the only
    /// kind worth a plan, and the one /split falls back to.
    /// </summary>
    private static bool IsTask(string? message) =>
        !string.IsNullOrWhiteSpace(message)
        && message!.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Length >= 4;

    private void BeginSplitTracking(string message)
    {
        // The plan's own message is not a new task, and neither is a greeting.
        if (_splitRun is null && IsTask(message)) _lastTask = message;
        _turnSignals.SearchSteps = _turnSignals.EditSteps = _turnSignals.AgentSteps = _turnSignals.TotalSteps = 0;
    }

    // Tokens of the subagents of a running plan, read from the totals their
    // finished steps carry in the header ("… · 31.3k tokens · 30 s").
    private long _splitAgentTokens;
    private static readonly Regex AgentTokensRe = new Regex(@"· ([\d.]+)(k?) tokens", RegexOptions.CultureInvariant);

    private void NoteFinishedStepForSplit(OutputItem item)
    {
        if (_splitRun is null || item.ToolName != "Agent" || item.ParentId is not null) return;
        var m = AgentTokensRe.Match(item.Title ?? "");
        if (!m.Success || !double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)) return;
        _splitAgentTokens += (long)(m.Groups[2].Value == "k" ? n * 1000 : n);
    }

    private void NoteStepForSplit(OutputItem item)
    {
        if (item.ParentId is not null) return;
        if (item.ToolName is "AI" or "Thinking" || SessionLineSteps.Contains(item.ToolName)) return;
        _turnSignals.TotalSteps++;
        if (item.ToolName == "Agent") _turnSignals.AgentSteps++;
        else if (AgentSplitText.IsSearchTool(item.ToolName)) _turnSignals.SearchSteps++;
        else if (AgentSplitText.IsEditTool(item.ToolName)) _turnSignals.EditSteps++;
    }

    /// <summary>After a turn: the summary of a plan that ran, or a suggestion.</summary>
    private void AfterTurnForSplit()
    {
        if (_splitRun is { } run)
        {
            _splitRun = null;
            var usage = CurrentUsage();
            var tokens = Math.Max(0, usage.TotalTokens - run.Tokens);
            var cost = usage.CostUsd is decimal after ? after - run.Cost : (decimal?)null;
            var agents = _splitAgentTokens;
            _splitAgentTokens = 0;
            var seconds = _splitClock?.Elapsed.TotalSeconds ?? 0;
            _splitClock = null;
            var estimate = _splitEstimate;
            _splitEstimate = null;

            if (estimate is not null)
            {
                AddNotice(AgentSplitEstimator.Summary(run.Parts, agents, tokens, cost, seconds, estimate), "split-done");
                // The measured run corrects the next estimate and the suggestion.
                if (cost is decimal paid && paid > 0 && seconds > 0 && estimate.Agents.CostUsd > 0 && estimate.Alone.CostUsd > 0)
                {
                    try { SplitSettings?.RecordOutcome(estimate.OutcomeFor(paid, seconds)); }
                    catch (Exception ex) { _logger?.LogWarning(ex, "[VM] Could not record the split run"); }
                }
                return;
            }

            var line = $"_Done with {run.Parts} {(run.Parts == 1 ? "agent" : "agents")}.";
            if (agents > 0) line += $" The agents used {FormatSplitTokens(agents)} tokens.";
            line += $" The whole turn used {FormatSplitTokens(tokens)}";
            if (cost is decimal c && c > 0) line += " ($" + c.ToString("0.00", CultureInfo.InvariantCulture) + ")";
            line += ", which includes the main conversation re-reading its context at each step. Each agent's model and tokens are in its step above._";
            AddNotice(line, "split-done");
            return;
        }

        if (_hintShownThisSession || SplitHint is not null || ActiveBanner is not null || _splitPlanner is null) return;
        if (SplitSettings is { } settings && (!settings.SuggestionsEnabled || settings.IsOffFor(WorkingDirectory))) return;

        var reason = AgentSplitText.SuggestionReason(_lastTask ?? "", _turnSignals, SelectedModel?.Alias ?? SelectedModel?.DisplayName,
            SplitSettings?.Calibration.MeasuredSaving);
        if (reason is null) return;

        _hintShownThisSession = true;
        SplitHint = SplitHintViewModel.Suggest(reason,
            showPlan: () => StartSplitPlan(null),
            dismiss: () => SplitHint = null,
            never: TurnOffSuggestions);
    }

    private void TurnOffSuggestions()
    {
        SplitSettings?.TurnOffFor(WorkingDirectory);
        SplitHint = SplitHintViewModel.TurnedOff(ProjectName,
            dismiss: () => SplitHint = null,
            undo: () =>
            {
                SplitSettings?.TurnOnFor(WorkingDirectory);
                SplitHint = null;
            });
    }

    private static string FormatSplitTokens(long tokens) =>
        tokens >= 1000
            ? (tokens / 1000.0).ToString("0.#", CultureInfo.InvariantCulture) + "k"
            : tokens.ToString(CultureInfo.InvariantCulture);
}
