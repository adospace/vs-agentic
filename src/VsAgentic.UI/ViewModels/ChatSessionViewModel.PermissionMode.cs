using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using VsAgentic.Services.Abstractions;
using VsAgentic.Services.Configuration;
using VsAgentic.Services.Services;

namespace VsAgentic.UI.ViewModels;

/// <summary>
/// The permission mode picker in the status bar under the chat input.
///
/// The picker changes this session only. Unlike the model and effort it is
/// not remembered: a Plan or Bypass picked for one task should not decide how
/// the next chat starts. That stays with Tools → Options.
/// </summary>
public partial class ChatSessionViewModel
{
    /// <summary>Per-session copies, because the CLI setting row relabels itself.</summary>
    public IReadOnlyList<PermissionModeOption> PermissionModeOptions { get; } =
        PermissionModeOption.Order.Select(m => new PermissionModeOption(m)).ToList();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PermissionModeTooltip))]
    [NotifyPropertyChangedFor(nameof(PermissionModeInForce))]
    private PermissionModeOption _selectedPermissionMode = null!;

    /// <summary>The mode the CLI last reported, in its own spelling.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PermissionModeTooltip))]
    [NotifyPropertyChangedFor(nameof(PermissionModeInForce))]
    private string? _reportedPermissionMode;

    /// <summary>
    /// The mode the closed picker draws as its icon. For the CLI setting row
    /// it is the mode the CLI reported, as the row's name says; before it
    /// has, the row's own icon.
    /// </summary>
    public CliPermissionMode PermissionModeInForce =>
        SelectedPermissionMode is not { Mode: CliPermissionMode.CliSetting } selected
            ? SelectedPermissionMode?.Mode ?? CliPermissionMode.Default
            : ReportedPermissionMode is { } reported && CliPermissionModeExtensions.FromCliValue(reported) is { } mode
                ? mode
                : CliPermissionMode.CliSetting;

    /// <summary>Set while the picker follows the service, so that is not taken for a pick.</summary>
    private bool _suppressPermissionModeApply;

    /// <summary>
    /// "Run unattended", the switch under the permission modes: deny a tool
    /// call that would wait for approval, and let Claude keep going. This chat
    /// only, like the mode.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PermissionModeTooltip))]
    private bool _denyPermissionPrompts;

    partial void OnDenyPermissionPromptsChanged(bool value)
    {
        if (_suppressPermissionModeApply || _chatService is null) return;

        try
        {
            _chatService.ApplyDenyPermissionPrompts(value);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[VM] Could not apply the approval prompt setting");
        }
    }

    public string DenyPermissionPromptsTooltip =>
        "Claude keeps going without you. A tool call that needs your approval\n"
        + "is skipped; its step says so, and Claude goes on with the rest.\n"
        + "Claude also cannot ask you questions or present a plan for approval.\n"
        + "Applies after a restart before the next message; the conversation is kept.\n"
        + "This chat only.";

    private void InitializePermissionMode(IChatService chatService)
    {
        chatService.PermissionModeChanged += OnChatServicePermissionModeChanged;
        chatService.PermissionModeRejected += OnChatServicePermissionModeRejected;
        SyncPermissionMode();
    }

    partial void OnSelectedPermissionModeChanged(PermissionModeOption value)
    {
        if (_suppressPermissionModeApply || _chatService is null || value is null) return;

        try
        {
            _chatService.ApplyPermissionMode(value.Mode);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[VM] Could not apply permission mode change");
        }
    }

    private void OnChatServicePermissionModeChanged() => Dispatch(SyncPermissionMode);

    private void OnChatServicePermissionModeRejected(string error) => Dispatch(() =>
        AddNotice($"_The permission mode was not changed. The CLI said: {MarkdownText.Escape(error)}_"));

    /// <summary>Points the picker at what the service now asks for and reports.</summary>
    private void SyncPermissionMode()
    {
        if (_chatService is null) return;

        var mode = _chatService.PermissionMode;
        ReportedPermissionMode = _chatService.ReportedPermissionMode;

        // Only while that row is selected: with another mode picked, the mode
        // in force says nothing about what the CLI setting would give, and the
        // row has to stay findable as "CLI setting".
        var cliRow = PermissionModeOptions.First(o => o.Mode == CliPermissionMode.CliSetting);
        cliRow.DisplayName = mode == CliPermissionMode.CliSetting && ReportedPermissionMode is { } reported
            ? $"{PermissionModeOption.LabelFor(reported)} (CLI)"
            : PermissionModeOption.LabelFor(CliPermissionMode.CliSetting);

        _suppressPermissionModeApply = true;
        try
        {
            SelectedPermissionMode = PermissionModeOptions.FirstOrDefault(o => o.Mode == mode)
                ?? PermissionModeOptions[0];
            DenyPermissionPrompts = _chatService.DenyPermissionPrompts;
        }
        finally
        {
            _suppressPermissionModeApply = false;
        }
    }

    public string PermissionModeTooltip
    {
        get
        {
            var inForce = ReportedPermissionMode is { } reported
                ? PermissionModeOption.LabelFor(reported)
                : SelectedPermissionMode is { Mode: not CliPermissionMode.CliSetting } selected
                    ? selected.DisplayName
                    : "not reported yet";

            // No hard line breaks inside a paragraph: the tooltip wraps.
            var advice = SelectedPermissionMode is { } option ? option.Description + "\n\n" : "";

            return $"Permission mode: {inForce}\n"
                + (DenyPermissionPrompts ? "Run unattended: calls that need your approval are skipped.\n" : "")
                + advice
                + "Takes effect at once, also during a reply. CLI setting and Bypass "
                + "apply after a restart before the next message; the conversation is kept. "
                + "Changes this chat only. New chats start in the mode set under "
                + "Tools → Options → VsAgentic.";
        }
    }
}

/// <summary>One row of the permission mode dropdown.</summary>
public partial class PermissionModeOption : ObservableObject
{
    public static readonly IReadOnlyList<CliPermissionMode> Order = new[]
    {
        CliPermissionMode.CliSetting,
        CliPermissionMode.Default,
        CliPermissionMode.AcceptEdits,
        CliPermissionMode.Plan,
        CliPermissionMode.Auto,
        CliPermissionMode.BypassPermissions,
    };

    public PermissionModeOption(CliPermissionMode mode)
    {
        Mode = mode;
        _displayName = LabelFor(mode);
    }

    public CliPermissionMode Mode { get; }

    [ObservableProperty]
    private string _displayName;

    /// <summary>What the mode does, in a few words, under the name in the menu.</summary>
    public string Summary => SummaryFor(Mode);

    /// <summary>
    /// After the name in the menu, not on the closed picker, which has little
    /// room. Null for a mode without one.
    /// </summary>
    public string? NameNote => Mode == CliPermissionMode.BypassPermissions ? NotRecommended : null;

    /// <summary>When to choose the mode. The row's tooltip, so it is named as the shared row tooltip expects.</summary>
    public string Description => AdviceFor(Mode);

    // Constants so that the Tools → Options description can be built from
    // the same text: an attribute argument has to be a constant.
    public const string ManualSummary = "Asks before every change and command";
    public const string AcceptEditsSummary = "Edits files on its own, asks before commands";
    public const string PlanSummary = "Only reads and proposes a plan";
    public const string AutoSummary = "Asks only before risky actions";
    public const string BypassSummary = "Never asks";
    public const string NotRecommended = "(not recommended)";
    public const string CliSettingSummary = "Uses your Claude Code setting";

    public const string ManualAdvice =
        "Choose it when you want to see and approve every change. The safe choice to start with.";
    public const string AcceptEditsAdvice =
        "Choose it when you trust Claude to edit code but want the last word on commands. The most common choice for everyday work.";
    public const string PlanAdvice =
        "Choose it when you are not sure yet what you want. Claude first looks at the code and proposes a plan, and changes nothing until you approve it.";
    public const string AutoAdvice =
        "Choose it when you do not want to answer every question. Claude decides what is safe and asks only before risky actions.";
    public const string BypassAdvice =
        "Almost never. Claude does everything without asking, also commands that can delete files. Only a rule set to ask in your Claude Code settings still asks.";
    public const string CliSettingAdvice =
        "For those who already use Claude Code in a terminal and have a default mode set there. A repository's own .claude/settings.json can set the mode too, so an unfamiliar repository can start the chat in a mode that edits without asking.";

    public static string SummaryFor(CliPermissionMode mode) => mode switch
    {
        CliPermissionMode.CliSetting => CliSettingSummary,
        CliPermissionMode.AcceptEdits => AcceptEditsSummary,
        CliPermissionMode.Plan => PlanSummary,
        CliPermissionMode.Auto => AutoSummary,
        CliPermissionMode.BypassPermissions => BypassSummary,
        _ => ManualSummary,
    };

    public static string AdviceFor(CliPermissionMode mode) => mode switch
    {
        CliPermissionMode.CliSetting => CliSettingAdvice,
        CliPermissionMode.AcceptEdits => AcceptEditsAdvice,
        CliPermissionMode.Plan => PlanAdvice,
        CliPermissionMode.Auto => AutoAdvice,
        CliPermissionMode.BypassPermissions => BypassAdvice,
        _ => ManualAdvice,
    };

    /// <summary>
    /// "Manual" rather than "Default" for the CLI's default mode: the model
    /// picker's Default means "the CLI decides", which here is the CLI setting
    /// row. The CLI itself accepts "manual" as a name for it.
    /// </summary>
    public static string LabelFor(CliPermissionMode mode) => mode switch
    {
        CliPermissionMode.CliSetting => "CLI setting",
        CliPermissionMode.AcceptEdits => "Accept edits",
        CliPermissionMode.Plan => "Plan",
        CliPermissionMode.Auto => "Auto",
        CliPermissionMode.BypassPermissions => "Bypass",
        _ => "Manual",
    };

    /// <summary>A reported mode by its label, or its raw name for one this picker does not offer.</summary>
    public static string LabelFor(string cliValue) =>
        CliPermissionModeExtensions.FromCliValue(cliValue) is { } mode ? LabelFor(mode) : cliValue;

    public override string ToString() => DisplayName;
}
