using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VsAgentic.Services.ClaudeCli.Permissions;

namespace VsAgentic.UI.ViewModels.Banners;

public partial class PermissionBannerViewModel : ObservableObject, IQueuedPrompt
{
    private readonly PermissionRequest _request;
    private readonly Action<PermissionDecision> _onResolved;

    /// <summary>Broker id of the request this banner stands for. Lets the chat
    /// match a cancellation back to the banner on screen.</summary>
    public string RequestId => _request.Id;

    public string ToolName => _request.ToolName;

    /// <summary>The tool call this prompt is about; its step in the
    /// transcript has the same id.</summary>
    public string? ToolUseId => _request.ToolUseId;

    /// <summary>Title of the subagent that asks, or null for the main
    /// conversation. Can be filled in after the banner is shown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Header))]
    private string? _askedBy;

    public string Header => AskedBy is { Length: > 0 } agent
        ? $"Subagent “{agent}” wants to use {_request.ToolName}"
        : $"Claude wants to use {_request.ToolName}";
    public string BodyText { get; }
    public bool HasBodyText => !string.IsNullOrEmpty(BodyText);

    /// <summary>Toggles the banner between the initial Allow/Deny/Other... row
    /// and the alternative-instructions input row.</summary>
    [ObservableProperty]
    private bool _isOtherMode;

    public bool IsInitialMode => !IsOtherMode;

    [ObservableProperty]
    private string _alternativeText = "";

    // The CLI takes rules back on an allow response and stops asking for
    // anything they match, so remembering is not modelled here: the rules are
    // handed over and the CLI's own rule engine does the matching.
    private readonly IReadOnlyList<PermissionRule> _rules;
    private readonly IReadOnlyList<PermissionRule> _similarRules;

    /// <summary>Whether this request can be turned into rules at all.</summary>
    public bool CanAllowForSession => _rules.Count > 0;

    /// <summary>
    /// Whether the rules may be written to the user's settings. Not when one of
    /// them may hold a credential: it would be stored there in plain text.
    /// </summary>
    public bool CanAllowAlways { get; }

    /// <summary>Whether the similar choices grant anything beyond the specific ones.</summary>
    public bool CanAllowSimilar { get; }

    /// <summary>Whether "Always allow similar" is offered as well; see <see cref="CanAllowAlways"/>.</summary>
    public bool CanAllowSimilarAlways { get; }

    private readonly IReadOnlyList<PermissionRule> _fileTypeRules;
    private readonly string? _fileTypeName;

    /// <summary>
    /// Whether "Always allow reading images" (or e.g. .md files) is offered: a
    /// read of a file whose type is on the short list that rarely holds secrets.
    /// </summary>
    public bool CanAllowFileTypeAlways { get; }

    /// <summary>The menu label, e.g. <c>Always allow reading images</c>.</summary>
    public string AllowFileTypeAlwaysLabel => $"Always allow reading {_fileTypeName}";

    /// <summary>Says how far the rule reaches: every such file, anywhere.</summary>
    public string AllowFileTypeAlwaysTooltip =>
        $"Claude reads all {_fileTypeName} on this computer without asking, in every project, "
        + $"until you remove the rule. Adds {Describe(_fileTypeRules)} to ~/.claude/settings.json";

    /// <summary>Whether the menu next to the session button has anything in it.</summary>
    public bool HasMoreAllowChoices => CanAllowAlways || CanAllowSimilar || CanAllowFileTypeAlways;

    /// <summary>
    /// Names every rule about to be granted, e.g. <c>Bash(cd:*) Bash(git push:*)</c>.
    /// This reads on the banner itself, next to the command: a compound command
    /// can carry several rules, and what a click grants has to be visible
    /// without hovering anything.
    /// </summary>
    public string SessionRulesText => Describe(_rules);

    /// <summary>The start of the rule line: which buttons add the rules.</summary>
    public string RulesLineLead => CanAllowAlways
        ? "Allow for this session and Always allow add "
        : "Allow for this session adds ";

    /// <summary>Says how long the rules last, which the line on the banner does not.</summary>
    public string AllowForSessionTooltip =>
        "The CLI stops asking for calls these rules match. They live in the CLI "
        + "process, so they are gone when it restarts and nothing is written to disk.";

    /// <summary>Says where the rules go and how far they reach.</summary>
    public string AllowAlwaysTooltip =>
        "The CLI writes these rules to ~/.claude/settings.json. They apply in every "
        + "project from now on, until you remove them there.";

    // The similar rules are not the ones on the banner line, so their tooltips
    // name them.
    public string AllowSimilarForSessionTooltip => $"Allow {Describe(_similarRules)} for the rest of this session";
    public string AllowSimilarAlwaysTooltip => $"Allow {Describe(_similarRules)} from now on, in every project. Written to ~/.claude/settings.json";

    private readonly Func<Task<string?>>? _viewDiff;

    /// <summary>True for a file edit whose change can be shown before Allow.</summary>
    public bool CanViewDiff => _viewDiff is not null;

    /// <summary>Why the last View diff opened nothing, e.g. the edit no
    /// longer matches the file. Empty when it opened.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDiffNotice))]
    private string _diffNotice = "";

    public bool HasDiffNotice => !string.IsNullOrEmpty(DiffNotice);

    /// <summary>
    /// What is unusual about this call, one short line each: "Deletes folders
    /// with everything in them", "Changes a file outside the solution folder".
    /// Empty when no pattern matched.
    /// </summary>
    public IReadOnlyList<string> RiskNotes { get; }

    public bool HasRiskNotes => RiskNotes.Count > 0;

    /// <summary>Says where the notes come from, and that their absence does
    /// not make a command safe.</summary>
    public string RiskNotesTooltip =>
        "VsAgentic checks the command against a fixed list of patterns. "
        + "A command without a warning can still be risky.";

    /// <param name="viewDiff">Opens the diff of a file edit, read against the
    /// file at the moment of the click. Returns what to tell the user when it
    /// opened nothing. Null for a call that edits no file.</param>
    /// <param name="workingDirectory">The folder the session works in, so a
    /// file change outside it gets a warning. Null says nothing about where
    /// a file is.</param>
    public PermissionBannerViewModel(
        PermissionRequest request,
        Action<PermissionDecision> onResolved,
        Func<Task<string?>>? viewDiff = null,
        string? workingDirectory = null)
    {
        _request = request;
        _onResolved = onResolved;
        _viewDiff = viewDiff;
        BodyText = FormatBody(request);
        RiskNotes = ToolRiskNotes.For(request.ToolName, request.Input, workingDirectory);
        _rules = PermissionRuleBuilder.Build(request.ToolName, request.Input);
        _similarRules = PermissionRuleBuilder.BuildSimilar(request.ToolName, request.Input);

        // A warning describes this one command. A rule kept in the settings,
        // or a wider "similar" rule, would allow it again later without the
        // warning; so a banner with warnings offers neither. Allow once and
        // Allow for this session stay.
        var warned = RiskNotes.Count > 0;
        CanAllowSimilar = !warned && PermissionRuleBuilder.HasDistinctSimilar(request.ToolName, request.Input);
        CanAllowAlways = !warned && _rules.Count > 0 && !PermissionRuleBuilder.MayHoldSecret(_rules);
        CanAllowSimilarAlways = CanAllowSimilar && !PermissionRuleBuilder.MayHoldSecret(_similarRules);
        _fileTypeRules = PermissionRuleBuilder.BuildFileType(request.ToolName, request.Input, out _fileTypeName);
        CanAllowFileTypeAlways = _fileTypeRules.Count > 0;
    }

    private static string Describe(IReadOnlyList<PermissionRule> rules) =>
        string.Join("   ", rules.Select(r => r.Display));

    /// <summary>Opens the file as it is now against the file with the edit
    /// applied. The banner stays: the user decides after looking.</summary>
    /// <remarks>Not a decision: it answers nothing, so it works while the
    /// answer buttons are held. It stops once the banner is answered, because
    /// the edit then runs or is refused and the diff would show a change that
    /// is no longer waiting.</remarks>
    [RelayCommand(CanExecute = nameof(CanOpenDiff))]
    private async Task ViewDiffAsync()
    {
        if (_viewDiff is null) return;
        DiffNotice = "";
        DiffNotice = await _viewDiff() ?? "";
    }

    private bool CanOpenDiff() => !_resolved;

    /// <summary>True once the user has answered. Checked again before the
    /// viewer opens: the file is read off the UI thread, and the answer may
    /// come while it is read.</summary>
    public bool IsAnswered => _resolved;

    // Set by the first decision. A second click or a held Enter must not
    // answer again: the next banner in the queue would be taken down unread.
    private bool _resolved;

    /// <summary>True for a moment after the banner comes up from the queue or
    /// right after another prompt was answered, while the buttons stay disabled. See <see cref="HoldInput"/>.</summary>
    [ObservableProperty]
    private bool _isInputHeld;

    partial void OnIsInputHeldChanged(bool value) => NotifyDecisionCommands();

    /// <summary>
    /// Keeps the buttons disabled for a moment. A banner that replaces an
    /// answered one appears under the pointer and the keyboard focus, so the
    /// second click of a double-click, or Enter held a little too long, would
    /// otherwise answer it before the user has read it.
    /// </summary>
    public void HoldInput(TimeSpan time)
    {
        IsInputHeld = true;
        var timer = new DispatcherTimer { Interval = time };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            IsInputHeld = false;
        };
        timer.Start();
    }

    /// <summary>True until the banner is answered, except while its input is
    /// held. Every command that answers the banner checks this.</summary>
    protected bool CanDecide() => !_resolved && !IsInputHeld;

    protected void Resolve(PermissionDecision decision)
    {
        if (!CanDecide()) return;
        _resolved = true;
        NotifyDecisionCommands();
        ViewDiffCommand.NotifyCanExecuteChanged();
        _onResolved(decision);
    }

    /// <summary>Refreshes the commands that check <see cref="CanDecide"/>.
    /// A subclass with its own answer commands adds them here.</summary>
    protected virtual void NotifyDecisionCommands()
    {
        AllowCommand.NotifyCanExecuteChanged();
        AllowForSessionCommand.NotifyCanExecuteChanged();
        AllowAlwaysCommand.NotifyCanExecuteChanged();
        AllowSimilarForSessionCommand.NotifyCanExecuteChanged();
        AllowSimilarAlwaysCommand.NotifyCanExecuteChanged();
        AllowFileTypeAlwaysCommand.NotifyCanExecuteChanged();
        DenyCommand.NotifyCanExecuteChanged();
        OtherCommand.NotifyCanExecuteChanged();
        SubmitCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsOtherModeChanged(bool value)
    {
        OnPropertyChanged(nameof(IsInitialMode));
        SubmitCommand.NotifyCanExecuteChanged();
    }

    partial void OnAlternativeTextChanged(string value) => SubmitCommand.NotifyCanExecuteChanged();

    [RelayCommand(CanExecute = nameof(CanDecide))]
    private void Allow() => Resolve(PermissionDecision.Allow(InputJson()));

    /// <summary>Allow, and stop asking for calls of this shape until the CLI
    /// process exits.</summary>
    [RelayCommand(CanExecute = nameof(CanDecide))]
    private void AllowForSession() => AllowWith(_rules, PermissionRuleScope.Session);

    /// <summary>
    /// Allow, and have the CLI write the rule to the user's own settings.
    ///
    /// User settings rather than the project's, for two reasons. The CLI
    /// ignores project settings until the workspace is trusted, so a rule
    /// written there can be silently inert. And a personal choice should not
    /// end up in a repository and travel into someone else's checkout. The
    /// cost is reach: the rule applies in every project, which the tooltip
    /// says.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanDecide))]
    private void AllowAlways()
    {
        if (CanAllowAlways) AllowWith(_rules, PermissionRuleScope.User);
    }

    [RelayCommand(CanExecute = nameof(CanDecide))]
    private void AllowSimilarForSession()
    {
        if (CanAllowSimilar) AllowWith(_similarRules, PermissionRuleScope.Session);
    }

    [RelayCommand(CanExecute = nameof(CanDecide))]
    private void AllowSimilarAlways()
    {
        if (CanAllowSimilarAlways) AllowWith(_similarRules, PermissionRuleScope.User);
    }

    /// <summary>
    /// Allow, and write rules for every file of this type to the user's
    /// settings. No session variant: whoever picks this does not want to be
    /// asked about such files again.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanDecide))]
    private void AllowFileTypeAlways()
    {
        if (CanAllowFileTypeAlways) AllowWith(_fileTypeRules, PermissionRuleScope.User);
    }

    private void AllowWith(IReadOnlyList<PermissionRule> rules, PermissionRuleScope scope)
    {
        if (rules.Count > 0) Resolve(PermissionDecision.AllowWithRules(InputJson(), rules, scope));
    }

    private string InputJson() =>
        _request.Input.ValueKind == JsonValueKind.Undefined
            ? "{}"
            : _request.Input.GetRawText();

    [RelayCommand(CanExecute = nameof(CanDecide))]
    private void Deny()
    {
        Resolve(PermissionDecision.Deny("User denied this action"));
    }

    /// <summary>Switches the banner into alt-input mode.</summary>
    [RelayCommand(CanExecute = nameof(CanDecide))]
    private void Other() => IsOtherMode = true;

    /// <summary>Returns to the initial Allow/Deny/Other row, preserving any
    /// text the user already typed in case they hit Other again.</summary>
    [RelayCommand]
    private void Back() => IsOtherMode = false;

    private bool CanSubmit() =>
        CanDecide() && IsOtherMode && !string.IsNullOrWhiteSpace(AlternativeText);

    /// <summary>Wire-level we send a Deny — that's how the CLI's permission
    /// protocol surfaces "don't run this" — but the message wraps the user's
    /// alternative so Claude reads it as the tool_result and follows the new
    /// instructions instead of re-asking.</summary>
    [RelayCommand(CanExecute = nameof(CanSubmit))]
    private void Submit()
    {
        var alt = (AlternativeText ?? "").Trim();
        Resolve(PermissionDecision.Deny(
            "The user declined to run this tool and asked you to do the following instead: " + alt));
    }

    private static string FormatBody(PermissionRequest request)
    {
        if (request.Input.ValueKind == JsonValueKind.Undefined) return "";
        try
        {
            if (request.Input.TryGetProperty("command", out var cmd))
                return cmd.GetString() ?? "";
            if (request.Input.TryGetProperty("file_path", out var fp))
                return fp.GetString() ?? "";
            if (request.Input.TryGetProperty("pattern", out var pat))
                return pat.GetString() ?? "";
            var raw = request.Input.GetRawText();
            return raw.Length > 400 ? raw.Substring(0, 400) + "..." : raw;
        }
        catch
        {
            return "";
        }
    }
}
