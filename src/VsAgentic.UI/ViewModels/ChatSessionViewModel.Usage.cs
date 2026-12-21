using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using VsAgentic.Services.Abstractions;
using VsAgentic.Services.ClaudeCli;
using VsAgentic.Services.Configuration;

namespace VsAgentic.UI.ViewModels;

/// <summary>
/// The usage readings and the model / effort pickers shown in the status bar
/// under the chat input.
///
/// Split out from the main view model because it is a self-contained surface —
/// nothing else in the session depends on it, and keeping it here leaves the
/// conversation logic readable.
/// </summary>
public partial class ChatSessionViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ContextDisplay))]
    [NotifyPropertyChangedFor(nameof(ContextFraction))]
    [NotifyPropertyChangedFor(nameof(ContextLevel))]
    [NotifyPropertyChangedFor(nameof(ContextRow))]
    [NotifyPropertyChangedFor(nameof(SessionTokensDisplay))]
    [NotifyPropertyChangedFor(nameof(ShortWindowDisplay))]
    [NotifyPropertyChangedFor(nameof(ShortWindowLevel))]
    [NotifyPropertyChangedFor(nameof(LongWindowDisplay))]
    [NotifyPropertyChangedFor(nameof(LongWindowLevel))]
    [NotifyPropertyChangedFor(nameof(HasWindowMeters))]
    [NotifyPropertyChangedFor(nameof(LimitRows))]
    [NotifyPropertyChangedFor(nameof(HasLimitRows))]
    [NotifyPropertyChangedFor(nameof(LimitsNote))]
    [NotifyPropertyChangedFor(nameof(SessionCostDisplay))]
    [NotifyPropertyChangedFor(nameof(CacheHitDisplay))]
    [NotifyPropertyChangedFor(nameof(InputTokensDisplay))]
    [NotifyPropertyChangedFor(nameof(OutputTokensDisplay))]
    [NotifyPropertyChangedFor(nameof(CacheReadTokensDisplay))]
    [NotifyPropertyChangedFor(nameof(CacheWriteTokensDisplay))]
    [NotifyPropertyChangedFor(nameof(UsageSummary))]
    [NotifyPropertyChangedFor(nameof(ContextPercentDisplay))]
    [NotifyPropertyChangedFor(nameof(ShowShortWindowInRow))]
    [NotifyPropertyChangedFor(nameof(ShowLongWindowInRow))]
    [NotifyPropertyChangedFor(nameof(UsageTooltip))]
    private SessionUsage _usage = SessionUsage.Empty;

    /// <summary>
    /// The model this session runs on, as best known: what the CLI reported
    /// (<see cref="IChatService.CurrentModel"/>) or, before it has, a preview from
    /// <see cref="ClaudeModelResolver"/>. Null when neither can say.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ModelDisplay))]
    [NotifyPropertyChangedFor(nameof(ContextDisplay))]
    [NotifyPropertyChangedFor(nameof(ContextFraction))]
    [NotifyPropertyChangedFor(nameof(ContextLevel))]
    [NotifyPropertyChangedFor(nameof(ContextRow))]
    [NotifyPropertyChangedFor(nameof(UsageSummary))]
    [NotifyPropertyChangedFor(nameof(ContextPercentDisplay))]
    [NotifyPropertyChangedFor(nameof(UsageTooltip))]
    private string? _modelId;

    // ── Model / effort pickers ────────────────────────────────────────────

    /// <summary>
    /// Per-session copies rather than the shared catalog, because the entry for
    /// "whatever the CLI picks" relabels itself to the model that actually
    /// turned up — and two sessions can be on different models.
    ///
    /// The rows are the models the CLI offered (<see cref="ClaudeModelCatalog.Reported"/>),
    /// or the built-in aliases until a CLI has answered. The panel shows them
    /// as <see cref="CurrentModelOptions"/> and <see cref="OtherModelOptions"/>.
    /// </summary>
    private List<ModelOption> _modelOptions = BuildModelOptions(null);

    // The reported list the rows were built from; null for the built-in one.
    private IReadOnlyList<ClaudeModelInfo>? _modelOptionsSource;

    private static List<ModelOption> BuildModelOptions(IReadOnlyList<ClaudeModelInfo>? reported)
    {
        var rows = (reported ?? ClaudeModelCatalog.All).Select(m => new ModelOption(m)).ToList();

        // Default goes first, and must exist: a configured empty alias selects it.
        var cliDefault = rows.FirstOrDefault(r => r.IsCliDefault) ?? new ModelOption(ClaudeModelCatalog.Default);
        rows.Remove(cliDefault);
        rows.Insert(0, cliDefault);
        return rows;
    }

    /// <summary>
    /// The levels the selected model accepts, after Default. The selected
    /// level stays in the list even when the model does not accept it, so
    /// switching models does not quietly change the user's choice; the CLI
    /// lowers it, and <see cref="EffortHint"/> says so.
    /// </summary>
    public IReadOnlyList<EffortOption> EffortOptions => _effortOptions;

    private IReadOnlyList<EffortOption> _effortOptions = Array.Empty<EffortOption>();

    // One instance per level, so a level keeps its marks when the list is
    // rebuilt.
    private readonly Dictionary<ClaudeEffort, EffortOption> _effortOptionCache = new();

    private EffortOption OptionOf(ClaudeEffort effort)
    {
        if (!_effortOptionCache.TryGetValue(effort, out var option))
            _effortOptionCache[effort] = option = new EffortOption(effort);
        return option;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ModelDisplay))]
    private ModelOption _selectedModel = null!;

    [ObservableProperty]
    private ClaudeEffort _selectedEffort = ClaudeEffort.Default;

    /// <summary>
    /// False for a model the CLI reports without effort levels (Haiku 4.5 on
    /// CLI 2.1.296). The panel then has no effort section rather than
    /// offering levels the CLI would drop.
    /// </summary>
    public bool HasEffort => SelectedModel?.SupportedEfforts is not { Count: 0 };

    /// <summary>
    /// The level the CLI uses, as it reports it. Null while not known, and for
    /// a model without effort.
    /// </summary>
    [ObservableProperty]
    private ClaudeEffort? _appliedEffort;

    /// <summary>
    /// Set while seeding the pickers from saved settings, so restoring a value
    /// does not look like the user picking it and needlessly reach the CLI.
    /// </summary>
    private bool _suppressModelEffortApply;

    /// <summary>
    /// Raised when the user picks a model or effort, with the values to store.
    /// The view model only holds them for the life of the session; making the
    /// choice stick across restarts is the host's job, because only the host
    /// knows where its settings live (the VS options page, in the extension's
    /// case). Raised on the UI thread.
    /// </summary>
    public event Action<string, ClaudeEffort>? ModelEffortChanged;

    partial void OnSelectedModelChanged(ModelOption value)
    {
        RefreshResolvedModelLabel();
        RefreshEffortOptions();
        OnPropertyChanged(nameof(ShowFastMode));
        OnPropertyChanged(nameof(FastModeTooltip));
        if (_suppressModelEffortApply) return;

        ApplyModelAndEffort();
        // A preview taken for the previous choice no longer applies. This also
        // covers the case the service cannot signal: no model reported yet, so
        // clearing it raises nothing.
        RefreshModelPreview();
    }

    partial void OnSelectedEffortChanged(ClaudeEffort value)
    {
        RefreshEffortOptions();
        RefreshDefaultEffortLabel();
        ApplyModelAndEffort();
    }

    partial void OnModelIdChanged(string? value) => RefreshResolvedModelLabel();

    partial void OnAppliedEffortChanged(ClaudeEffort? value)
    {
        RefreshDefaultEffortLabel();
        RefreshPicker();
    }

    private void RefreshEffortOptions()
    {
        var levels = SelectedModel?.SupportedEfforts
            ?? ((ClaudeEffort[])Enum.GetValues(typeof(ClaudeEffort))).Where(e => e != ClaudeEffort.Default).ToList();

        var shown = new[] { ClaudeEffort.Default }
            .Concat(levels)
            .Append(SelectedEffort)
            .Distinct()
            .OrderBy(e => e)
            .Select(OptionOf)
            .ToList();

        if (!shown.SequenceEqual(_effortOptions))
        {
            _effortOptions = shown;
            OnPropertyChanged(nameof(EffortOptions));
        }

        OnPropertyChanged(nameof(HasEffort));
        RefreshPicker();
    }

    /// <summary>
    /// Names the level Default stands for, as the model row names the model:
    /// "Default (medium)". Only while the CLI has said.
    /// </summary>
    private void RefreshDefaultEffortLabel() =>
        OptionOf(ClaudeEffort.Default).DisplayName = AppliedEffort is { } applied && SelectedEffort == ClaudeEffort.Default
            ? $"Default ({applied.ToCliValue()})"
            : EffortOption.DefaultLabel;

    // ── One picker for model, effort and Fast mode ────────────────────────
    // The status bar shows a single button, "Opus 5.5 · Medium", that opens a
    // panel with all three. The dropdown lists above stay the source; this is
    // their view for the panel.

    /// <summary>The CLI's aliases (Default, Opus …), which follow the newest model of their family.</summary>
    public IReadOnlyList<ModelOption> CurrentModelOptions => _modelOptions.Where(m => !m.IsPinnedVersion).ToList();

    /// <summary>Fixed model versions the CLI also offers, under "Other models".</summary>
    public IReadOnlyList<ModelOption> OtherModelOptions => _modelOptions.Where(m => m.IsPinnedVersion).ToList();

    public bool HasOtherModels => _modelOptions.Any(m => m.IsPinnedVersion);

    public string OtherModelsLabel => $"Other models ({_modelOptions.Count(m => m.IsPinnedVersion)})";

    /// <summary>
    /// Whether the panel lists the fixed versions. Opens by itself when one of
    /// them is the session's model, so the check mark is never hidden.
    /// </summary>
    [ObservableProperty]
    private bool _showOtherModels;

    /// <summary>What the button reads: the model, and the effort in use when the model has one.</summary>
    public string ModelPickerLabel
    {
        get
        {
            var model = SelectedModel?.DisplayName ?? ModelOption.UnresolvedLabel;
            if (!HasEffort) return model;

            var effort = SelectedEffort != ClaudeEffort.Default
                ? SelectedEffort.ToString()
                : AppliedEffort?.ToString() ?? EffortOption.DefaultLabel;
            return $"{model} · {effort}";
        }
    }

    /// <summary>The model's name on the button; the effort is drawn as bars beside it.</summary>
    public string ModelPickerName => SelectedModel?.DisplayName ?? ModelOption.UnresolvedLabel;

    /// <summary>
    /// Five bars that grow from Low to Max, filled up to the effort in use.
    /// None are filled while Default stands for a level not reported yet.
    /// Empty for a model without effort.
    /// </summary>
    public IReadOnlyList<EffortBar> EffortBars
    {
        get
        {
            if (!HasEffort) return Array.Empty<EffortBar>();

            var effort = SelectedEffort != ClaudeEffort.Default ? SelectedEffort : AppliedEffort ?? ClaudeEffort.Default;
            return Enumerable.Range(1, 5)
                .Select(i => new EffortBar(height: 1 + 2 * i, isOn: (int)effort >= i))
                .ToList();
        }
    }

    /// <summary>The effort the bars show, by name; null for a model without effort.</summary>
    private string? EffortDisplay => !HasEffort ? null
        : SelectedEffort != ClaudeEffort.Default ? SelectedEffort.ToString()
        : AppliedEffort is { } applied ? $"Default ({applied})"
        : EffortOption.DefaultLabel;

    public string ModelPickerTooltip =>
        $"Model: {ModelDisplay}\n"
        + (EffortDisplay is { } effort ? $"Reasoning effort: {effort}\n" : "")
        + (AdvisorName is { } advisor ? $"Advisor: {advisor}\n" : "")
        + "Model, reasoning effort, Fast mode and advisor for this chat.\n"
        + "Changes take effect on the next request, also during a reply.";

    /// <summary>Under the effort buttons: what Default stands for, or why a level is faded.</summary>
    public string EffortHint
    {
        get
        {
            if (SelectedEffort == ClaudeEffort.Default)
                return AppliedEffort is { } applied
                    ? $"Default = {applied}, as reported by Claude Code."
                    : "Default leaves the level to Claude Code.";

            return SelectedModel?.SupportedEfforts is { } levels && !levels.Contains(SelectedEffort)
                ? $"This model has no {SelectedEffort} level. Claude Code uses a lower one."
                : "";
        }
    }

    [RelayCommand]
    private void PickModel(ModelOption? option)
    {
        if (option is not null) SelectedModel = option;
    }

    [RelayCommand]
    private void PickEffort(EffortOption? option)
    {
        if (option is not null) SelectedEffort = option.Value;
    }

    /// <summary>Brings the panel's marks and the button's text up to date.</summary>
    private void RefreshPicker()
    {
        foreach (var option in _modelOptions)
            option.IsSelected = ReferenceEquals(option, SelectedModel);

        var levels = SelectedModel?.SupportedEfforts;
        foreach (var option in _effortOptions)
        {
            option.IsSelected = option.Value == SelectedEffort;
            option.IsSupported = option.Value == ClaudeEffort.Default || levels is null || levels.Contains(option.Value);
        }

        if (SelectedModel is { IsPinnedVersion: true })
            ShowOtherModels = true;

        OnPropertyChanged(nameof(ModelPickerLabel));
        OnPropertyChanged(nameof(ModelPickerName));
        OnPropertyChanged(nameof(EffortBars));
        OnPropertyChanged(nameof(ModelPickerTooltip));
        OnPropertyChanged(nameof(EffortHint));
    }

    private void RaiseModelListsChanged()
    {
        OnPropertyChanged(nameof(CurrentModelOptions));
        OnPropertyChanged(nameof(OtherModelOptions));
        OnPropertyChanged(nameof(HasOtherModels));
        OnPropertyChanged(nameof(OtherModelsLabel));
    }

    private void ApplyModelAndEffort()
    {
        if (_suppressModelEffortApply || _chatService is null) return;

        var alias = SelectedModel?.Alias ?? "";

        try
        {
            _chatService.ApplyModelAndEffort(alias, SelectedEffort);
        }
        catch (Exception ex)
        {
            // A failed switch leaves the session on its current model, which is
            // a working state — not worth tearing the UI down over.
            _logger.LogError(ex, "[VM] Could not apply model/effort change");
            return;
        }

        try { ModelEffortChanged?.Invoke(alias, SelectedEffort); }
        catch (Exception ex) { _logger.LogError(ex, "[VM] ModelEffortChanged handler threw"); }
    }

    /// <summary>
    /// Seeds the pickers from saved settings and starts tracking usage and the
    /// model. Called from the constructor once the chat service is known.
    /// </summary>
    private void InitializeUsage(IChatService chatService, VsAgenticOptions options)
    {
        _modelOptionsSource = ClaudeModelCatalog.Reported;
        _modelOptions = BuildModelOptions(_modelOptionsSource);

        _suppressModelEffortApply = true;
        try
        {
            SelectedModel = OptionFor(options.Model);
            SelectedEffort = options.Effort;
        }
        finally
        {
            _suppressModelEffortApply = false;
        }

        chatService.UsageChanged += OnChatServiceUsageChanged;
        Usage = chatService.GetUsage();

        chatService.ModelChanged += OnChatServiceModelChanged;
        RefreshModelPreview();

        chatService.AppliedEffortChanged += OnChatServiceAppliedEffortChanged;
        AppliedEffort = chatService.AppliedEffort;

        chatService.FastModeChanged += OnChatServiceFastModeChanged;
        FastModeStatus = chatService.FastMode;
        IsFastModeOn = chatService.FastModeRequested;

        InitializeAdvisor(chatService);

        ClaudeModelCatalog.ReportedChanged += OnReportedModelsChanged;
        // The list may have arrived between building ours and subscribing.
        if (!ReferenceEquals(_modelOptionsSource, ClaudeModelCatalog.Reported))
            RebuildModelOptions();
    }

    private void OnChatServiceAppliedEffortChanged(ClaudeEffort? effort) => Dispatch(() => AppliedEffort = effort);

    private void OnChatServiceFastModeChanged(FastModeStatus status) => Dispatch(() => FastModeStatus = status);

    // ── Fast mode ─────────────────────────────────────────────────────────

    /// <summary>
    /// The user's switch. For this session only: fast mode costs more, so a
    /// new session does not inherit it.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowFastMode))]
    [NotifyPropertyChangedFor(nameof(CanToggleFastMode))]
    [NotifyPropertyChangedFor(nameof(FastModeTooltip))]
    private bool _isFastModeOn;

    /// <summary>What the CLI reports, which can differ from the switch.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanToggleFastMode))]
    [NotifyPropertyChangedFor(nameof(FastModeTooltip))]
    private FastModeStatus _fastModeStatus = FastModeStatus.Unknown;

    partial void OnIsFastModeOnChanged(bool value)
    {
        try { _chatService?.SetFastMode(value); }
        catch (Exception ex) { _logger.LogError(ex, "[VM] Could not change fast mode"); }
    }

    /// <summary>
    /// Shown for a model the CLI offers fast mode for, and while it is on, so
    /// it can be turned off after a switch to a model without it.
    /// </summary>
    public bool ShowFastMode => SelectedModel?.SupportsFastMode == true || IsFastModeOn;

    /// <summary>
    /// Off only when something outside VsAgentic blocks fast mode and it is
    /// not on; turning it off always works.
    /// </summary>
    public bool CanToggleFastMode => IsFastModeOn || !FastModeStatus.IsBlocked;

    public string FastModeTooltip
    {
        get
        {
            var text = "Fast mode: faster output from the same model, billed at a higher rate.\n"
                       + "For this session only. Takes effect on the next request.";

            if (FastModeStatus.BlockedText is { } blocked)
                return text + "\n\n" + blocked;
            if (!IsFastModeOn)
                return text;
            if (FastModeStatus.IsCoolingDown)
                return text + "\n\nPaused after a rate limit. Requests run at standard speed until it resumes.";
            if (SelectedModel?.SupportsFastMode == false)
                return text + "\n\nThe selected model has no fast mode. It applies again on a model that has.";
            if (FastModeStatus.IsOn)
                return text + "\n\nOn.";
            return text;
        }
    }

    private void OnReportedModelsChanged(IReadOnlyList<ClaudeModelInfo> models) => Dispatch(() =>
    {
        RebuildModelOptions();
        // The advisor buttons take their names from the same list.
        RebuildAdvisorOptions();
    });

    /// <summary>
    /// Replaces the rows with the list the CLI reported, keeping the selection
    /// on the same alias. Not a user choice, so nothing is sent to the CLI.
    /// </summary>
    private void RebuildModelOptions()
    {
        var alias = SelectedModel?.Alias ?? "";

        _suppressModelEffortApply = true;
        try
        {
            _modelOptionsSource = ClaudeModelCatalog.Reported;
            _modelOptions = BuildModelOptions(_modelOptionsSource);
            RaiseModelListsChanged();
            SelectedModel = OptionFor(alias);
        }
        finally
        {
            _suppressModelEffortApply = false;
        }
    }

    /// <summary>
    /// The picker row for a configured alias, adding one when the alias is not
    /// in the catalog. The Model setting is free text under Tools → Options, and
    /// the host passes whatever it holds to <c>--model</c>. Folding an unknown
    /// value back to Default, as the catalog does, would leave the picker naming
    /// a model the CLI is not being asked for: with a typo every message fails
    /// while the status bar reads Default, and nothing points at the setting.
    /// A row of its own names what is actually being sent.
    /// </summary>
    private ModelOption OptionFor(string? configuredAlias)
    {
        var alias = (configuredAlias ?? "").Trim();

        var known = _modelOptions.FirstOrDefault(
            m => string.Equals(m.Alias, alias, StringComparison.OrdinalIgnoreCase));
        if (known is not null) return known;
        if (alias.Length == 0) return _modelOptions[0];

        // A full model id ("claude-opus-5", a fixed version picked from the
        // CLI's list before the CLI has answered this time) gets its readable
        // name, as the button shows it. Anything else stays as typed, so a typo
        // in the setting is still visible.
        var name = alias.StartsWith("claude-", StringComparison.OrdinalIgnoreCase)
            ? ClaudeModelCatalog.DisplayNameFor(alias)
            : alias;
        var custom = new ModelOption(new ClaudeModelInfo(alias, name));
        _modelOptions.Add(custom);
        RaiseModelListsChanged();
        return custom;
    }

    private void OnChatServiceUsageChanged(SessionUsage usage) => Dispatch(() => Usage = usage);

    private void OnChatServiceModelChanged(string? model) => Dispatch(() =>
    {
        if (model is not null)
        {
            // The real value supersedes any preview still being computed.
            Interlocked.Increment(ref _modelPreviewGeneration);
            ModelId = model;
        }
        else
        {
            // Cleared by a model switch or a new conversation: what was reported
            // no longer applies, so fall back to a preview.
            RefreshModelPreview();
        }
    });

    private int _modelPreviewGeneration;

    /// <summary>
    /// Fills <see cref="ModelId"/> before the CLI has reported it. The CLI emits
    /// <c>system/init</c> with the first message, not at process start, and every
    /// way of forcing it earlier costs an API call — so this reads the same files
    /// the CLI would.
    ///
    /// Which source is right depends on whether the session has run before:
    /// <c>--resume</c> keeps a session on the model it was created with, so the
    /// configured default only answers for a new session. A restored one needs
    /// its transcript.
    ///
    /// Only asked when the user has left the model to the CLI. A picked alias is
    /// passed as <c>--model</c> and the dropdown already names it.
    ///
    /// Runs off the UI thread: it reads settings files and possibly a transcript
    /// many megabytes long.
    /// </summary>
    private void RefreshModelPreview()
    {
        var generation = Interlocked.Increment(ref _modelPreviewGeneration);

        var chatService = _chatService;
        if (chatService is null) return;

        // Start again from what the CLI has reported, dropping any earlier preview.
        ModelId = chatService.CurrentModel;
        if (ModelId is not null) return;
        if (SelectedModel is not { IsCliDefault: true }) return;

        var sessionId = chatService.CliSessionId;
        var workingDirectory = WorkingDirectory;

        Task.Run(() =>
        {
            string? preview;
            try
            {
                preview = ClaudeModelResolver.ResolveSessionModel(sessionId, _logger)
                    ?? ClaudeModelResolver.ResolveConfiguredModel(workingDirectory, _logger);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "[VM] Model preview failed");
                return;
            }

            if (preview is null) return;

            Dispatch(() =>
            {
                // Do not overwrite a better answer: the CLI's own value, or a
                // later preview that had the session id this one lacked.
                if (Volatile.Read(ref _modelPreviewGeneration) != generation) return;
                if (_chatService?.CurrentModel is not null) return;
                ModelId = preview;
            });
        });
    }

    /// <summary>
    /// Relabels the "let the CLI decide" entry to the model it resolves to, so
    /// the dropdown reads "Opus 5" rather than "Default". Only while that entry
    /// is selected: with an alias picked, the model in force says nothing about
    /// what the CLI would choose on its own.
    /// </summary>
    private void RefreshResolvedModelLabel()
    {
        var resolved = SelectedModel is { IsCliDefault: true } && ModelId is { Length: > 0 }
            ? ClaudeModelCatalog.DisplayNameFor(ModelId)
            : null;

        foreach (var option in _modelOptions)
        {
            if (option.IsCliDefault)
                option.DisplayName = resolved ?? ModelOption.UnresolvedLabel;
        }
        RefreshPicker();
    }

    // ── Status bar text ───────────────────────────────────────────────────

    /// <summary>What the model tooltip names: what is running, when that is known.</summary>
    public string ModelDisplay => ModelId is { Length: > 0 }
        ? ClaudeModelCatalog.DisplayNameFor(ModelId)
        : SelectedModel?.DisplayName ?? ClaudeModelCatalog.Default.DisplayName;

    /// <summary>
    /// The window the CLI reported for this session's model. Before it has,
    /// the window is estimated from the model id, which only recognizes the
    /// <c>[1m]</c> suffix and so reads too low for models with a long default.
    /// </summary>
    public long ContextWindowTokens =>
        Usage.ContextWindowTokens ?? ClaudeModelCatalog.ContextWindowFor(ModelId);

    public double ContextFraction => SessionUsage.Fraction(Usage.ContextTokens, ContextWindowTokens);

    public UsageLevel ContextLevel => SessionUsage.LevelOf(ContextFraction);

    public string ContextDisplay =>
        $"{FormatTokens(Usage.ContextTokens)} / {FormatTokens(ContextWindowTokens)}";

    /// <summary>The context window as a row of the usage panel, drawn like the limits.</summary>
    public UsageLimitRow ContextRow => new(
        "Context window", ContextDisplay, FormatPercent(ContextFraction * 100d),
        ContextFraction, ContextLevel, showBar: true);

    public string SessionTokensDisplay => FormatTokens(Usage.TotalTokens);

    public bool HasWindowMeters => Usage.HasWindowBudget;

    // Each window shows the plan limit the CLI reported when there is one, and
    // the local estimate otherwise: before the first turn, with a CLI that
    // cannot report, or after the window has reset. When only the other window
    // is reported, the account has plan limits and the estimate means nothing,
    // so the meter shows a dash.

    private const string NotReportedDisplay = UsagePanelText.NotReportedDisplay;

    public string ShortWindowDisplay =>
        Usage.ShortWindowLimit is { } limit ? FormatPercent(limit.Percent)
        : Usage.ShortWindowNotReported ? NotReportedDisplay
        : FormatBudget(Usage.ShortWindowTokens, Usage.ShortWindowBudget);

    public UsageLevel ShortWindowLevel => Usage.ShortWindowLevel;

    public string LongWindowDisplay =>
        Usage.LongWindowLimit is { } limit ? FormatPercent(limit.Percent)
        : Usage.LongWindowNotReported ? NotReportedDisplay
        : FormatBudget(Usage.LongWindowTokens, Usage.LongWindowBudget);

    public UsageLevel LongWindowLevel => Usage.LongWindowLevel;

    // ── The readings in the row ───────────────────────────────────────────
    // The row shows the context as a ring and a percentage. The 5h and 7d
    // windows join it only near their limit; the tooltip and the panel have
    // every reading.

    /// <summary>The context as a percentage of the window, beside the ring.</summary>
    public string ContextPercentDisplay => FormatPercent(ContextFraction * 100d);

    public bool ShowShortWindowInRow => HasWindowMeters && ShortWindowLevel != UsageLevel.Normal;

    public bool ShowLongWindowInRow => HasWindowMeters && LongWindowLevel != UsageLevel.Normal;

    /// <summary>Every reading, one line each, for the tooltip over the ring.</summary>
    public string UsageTooltip
    {
        get
        {
            var lines = new List<string>
            {
                $"Context {ContextDisplay} ({ContextPercentDisplay})",
            };
            if (HasWindowMeters)
                lines.Add($"5h {ShortWindowDisplay} · 7d {LongWindowDisplay}");
            lines.Add($"This session {SessionTokensDisplay} tokens");
            lines.Add("Click for details");
            return string.Join("\n", lines);
        }
    }

    // ── Usage panel ───────────────────────────────────────────────────────
    // A click on the readings opens a panel with the details: each limit with
    // its reset time, the context window, and what this session has spent.

    /// <inheritdoc cref="UsagePanelText.LimitRows"/>
    public IReadOnlyList<UsageLimitRow> LimitRows => UsagePanelText.LimitRows(Usage, DateTimeOffset.Now);

    public bool HasLimitRows => LimitRows.Count > 0;

    /// <inheritdoc cref="UsagePanelText.LimitsNote"/>
    public string LimitsNote => UsagePanelText.LimitsNote(Usage);

    /// <inheritdoc cref="UsagePanelText.Cost"/>
    public string SessionCostDisplay => UsagePanelText.Cost(Usage);

    /// <summary>
    /// The share of input tokens served from the cache. Output is not input,
    /// so it does not count.
    /// </summary>
    public string CacheHitDisplay
    {
        get
        {
            var input = Usage.InputTokens + Usage.CacheReadTokens + Usage.CacheCreationTokens;
            return input > 0 ? FormatPercent(100d * Usage.CacheReadTokens / input) : "—";
        }
    }

    public string InputTokensDisplay => FormatTokens(Usage.InputTokens);

    public string OutputTokensDisplay => FormatTokens(Usage.OutputTokens);

    public string CacheReadTokensDisplay => FormatTokens(Usage.CacheReadTokens);

    public string CacheWriteTokensDisplay => FormatTokens(Usage.CacheCreationTokens);

    /// <inheritdoc cref="UsagePanelText.Summary"/>
    public string UsageSummary => UsagePanelText.Summary(Usage, LimitRows, ContextRow);

    // ── Formatting ────────────────────────────────────────────────────────

    private static string FormatTokens(long tokens) => UsagePanelText.Tokens(tokens);

    private static string FormatPercent(double percent) => UsagePanelText.Percent(percent);

    private static string FormatBudget(long used, long budget) => UsagePanelText.Budget(used, budget);
}

/// <summary>
/// One row of the model dropdown. A view-model type rather than the plain
/// <see cref="ClaudeModelInfo"/> because the "let the CLI decide" row renames
/// itself once the model it resolves to is known, and that has to raise a
/// change notification for the dropdown to redraw.
/// </summary>
public partial class ModelOption : ObservableObject
{
    /// <summary>
    /// Shown while the model the CLI will choose cannot be read from anywhere:
    /// no transcript, no setting, so the account default applies and only an API
    /// call would name it.
    /// </summary>
    public const string UnresolvedLabel = "Default";

    public ModelOption(ClaudeModelInfo info)
    {
        Alias = info.Alias;
        Description = info.Description;
        SupportedEfforts = info.SupportedEfforts;
        SupportsFastMode = info.SupportsFastMode;
        _displayName = info.IsCliDefault ? UnresolvedLabel : info.DisplayName;
        RowName = info.DisplayName;
    }

    public string Alias { get; }

    /// <summary>
    /// The name on the row in the model panel. Fixed, unlike
    /// <see cref="DisplayName"/>: the Default row keeps the CLI's own name
    /// ("Default (recommended)") rather than taking the model it resolves to,
    /// which would show the same model twice. Its description names that model.
    /// </summary>
    public string RowName { get; }

    /// <summary>
    /// A fixed model version ("claude-opus-4-8") rather than one of the CLI's
    /// aliases ("opus"), which move to the newest model of their family. The
    /// CLI lists the aliases first and the fixed versions after them; the
    /// picker puts the fixed ones under "Other models". A Bedrock or Vertex id
    /// carries the model name after a prefix ("us.anthropic.claude-…"), and a
    /// Bedrock inference profile is an ARN; none of the aliases has either.
    /// </summary>
    public bool IsPinnedVersion =>
        Alias.IndexOf("claude-", StringComparison.OrdinalIgnoreCase) >= 0
        || Alias.StartsWith("arn:", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether this is the session's model. Drives the check mark in the picker.</summary>
    [ObservableProperty]
    private bool _isSelected;

    /// <summary>The CLI's description of the model, shown as the row's tooltip.</summary>
    public string? Description { get; }

    /// <inheritdoc cref="ClaudeModelInfo.SupportedEfforts"/>
    public IReadOnlyList<ClaudeEffort>? SupportedEfforts { get; }

    /// <inheritdoc cref="ClaudeModelInfo.SupportsFastMode"/>
    public bool SupportsFastMode { get; }

    public bool IsCliDefault => Alias.Length == 0;

    [ObservableProperty]
    private string _displayName;

    public override string ToString() => DisplayName;
}

/// <summary>One of the effort bars on the model button: its height in pixels and whether it is filled.</summary>
public sealed class EffortBar
{
    public EffortBar(double height, bool isOn)
    {
        Height = height;
        IsOn = isOn;
    }

    public double Height { get; }

    public bool IsOn { get; }
}

/// <summary>
/// One row of the effort dropdown. An object rather than the bare enum for
/// the same reason as <see cref="ModelOption"/>: the Default row names the
/// level the CLI uses once it has said.
/// </summary>
public partial class EffortOption : ObservableObject
{
    public const string DefaultLabel = "Default";

    public EffortOption(ClaudeEffort value)
    {
        Value = value;
        _displayName = value == ClaudeEffort.Default ? DefaultLabel : value.ToString();
    }

    public ClaudeEffort Value { get; }

    /// <summary>The level's name alone, for the picker's buttons.</summary>
    public string ShortName => Value == ClaudeEffort.Default ? DefaultLabel : Value.ToString();

    /// <summary>Whether this is the session's level.</summary>
    [ObservableProperty]
    private bool _isSelected;

    /// <summary>
    /// False for a level the selected model does not take. It stays in the
    /// list while selected, so switching models does not change the user's
    /// choice; the CLI lowers it.
    /// </summary>
    [ObservableProperty]
    private bool _isSupported = true;

    [ObservableProperty]
    private string _displayName;

    public override string ToString() => DisplayName;
}
