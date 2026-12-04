using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using VsAgentic.Services.Abstractions;
using VsAgentic.Services.Configuration;
using VsAgentic.Services.Diagnostics;

namespace VsAgentic.UI.ViewModels;

/// <summary>One row of the menu under "/" in the chat input.</summary>
public sealed class SlashCommandOption
{
    // The CLI's builtin flag marks everything that ships with Claude Code,
    // its bundled skills (dataviz, verify …) as much as its commands; it is
    // absent for plugin, user and project skills. There is no field that
    // tells a command from a skill, so the groups say where a row comes from.
    public const string CommandsGroup = "Claude Code";
    public const string SkillsGroup = "Plugins and your own";

    // Commands that change what the model panel shows. Typed in the input,
    // the CLI would switch behind the panel's back; the menu opens the panel
    // instead.
    private static readonly HashSet<string> PanelCommands =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "model", "effort", "fast" };

    /// <summary>The setup check; typed without arguments it runs in VsAgentic.</summary>
    public const string SetupCheckName = "doctor";

    internal const string SetupCheckDescription =
        "Checks that VsAgentic and Claude Code are set up. Nothing is sent to Claude.";

    public SlashCommandOption(ClaudeCommandInfo info)
    {
        Name = info.Name;
        ArgumentHint = string.IsNullOrWhiteSpace(info.ArgumentHint) ? null : info.ArgumentHint;
        Group = info.IsBuiltin ? CommandsGroup : SkillsGroup;
        OpensModelPanel = info.IsBuiltin && PanelCommands.Contains(info.Name);
        var isSetupCheck = info.IsBuiltin && string.Equals(info.Name, SetupCheckName, StringComparison.OrdinalIgnoreCase);
        Description = OpensModelPanel
            ? "Opens the model panel (model, reasoning effort, Fast mode)"
            : isSetupCheck ? SetupCheckDescription : info.Description;
        if (isSetupCheck) ArgumentHint = null;
    }

    /// <summary>What follows the slash.</summary>
    public string Name { get; }

    public string Display => "/" + Name;

    public string? ArgumentHint { get; }

    public string? Description { get; }

    /// <summary>"Claude Code" for what ships with it, "Plugins and your own" for the rest.</summary>
    public string Group { get; }

    /// <summary>Picking it opens the model panel rather than inserting the command.</summary>
    public bool OpensModelPanel { get; }
}

public partial class ChatSessionViewModel
{
    private IReadOnlyList<SlashCommandOption> _slashCommands = Array.Empty<SlashCommandOption>();

    /// <summary>
    /// Every command the CLI reported, Claude Code's own first. Empty until a
    /// CLI has answered, in this session or another one in the same folder.
    /// </summary>
    public IReadOnlyList<SlashCommandOption> SlashCommands => _slashCommands;

    /// <summary>
    /// False until a CLI has listed its commands. <see cref="SlashCommands"/>
    /// then holds only the setup check.
    /// </summary>
    public bool HasReportedSlashCommands { get; private set; }

    private void InitializeSlashCommands()
    {
        ClaudeCommandCatalog.ReportedChanged += OnReportedCommandsChanged;
        RebuildSlashCommands();
    }

    // Another folder's list holds that project's skills, not ours.
    private void OnReportedCommandsChanged(string workingDirectory)
    {
        if (ClaudeCommandCatalog.SameDirectory(workingDirectory, WorkingDirectory))
            Dispatch(RebuildSlashCommands);
    }

    private void RebuildSlashCommands()
    {
        // Read here, not taken from the event: of two reports that race, the
        // catalog holds the one that came last.
        var commands = ClaudeCommandCatalog.Reported(WorkingDirectory);
        HasReportedSlashCommands = commands is { Count: > 0 };

        // The setup check is there before the CLI has answered, and when it
        // cannot: that is when it is needed.
        var all = (commands ?? Array.Empty<ClaudeCommandInfo>()).ToList();
        if (!all.Any(c => c.IsBuiltin && string.Equals(c.Name, SlashCommandOption.SetupCheckName, StringComparison.OrdinalIgnoreCase)))
            all.Insert(0, new ClaudeCommandInfo(SlashCommandOption.SetupCheckName, null, null, IsBuiltin: true));

        // Stable sort: within each group the CLI's own order stays.
        var options = all
            .Select(c => new SlashCommandOption(c))
            .OrderBy(c => c.Group == SlashCommandOption.CommandsGroup ? 0 : 1)
            .ToList();

        // The CLI does not list /btw (2.1.332); it is a request of its own,
        // which the input sends in place of the command. Only beside the
        // CLI's own list: before the CLI has answered, the menu holds only
        // the setup check.
        if (HasReportedSlashCommands
            && !options.Any(o => string.Equals(o.Name, SideQuestionCommand, StringComparison.OrdinalIgnoreCase))
            && SideQuestionMenuRow() is { } btw)
            options.Insert(options.FindLastIndex(o => o.Group == SlashCommandOption.CommandsGroup) + 1, btw);

        // Ours, so it is listed whatever the CLI reports. A CLI command of the
        // same name would never run: the message does not reach the CLI.
        if (ForkChat is not null)
        {
            options.RemoveAll(c => string.Equals(c.Name, ForkCommandName, StringComparison.OrdinalIgnoreCase));
            options.Insert(0, new SlashCommandOption(new ClaudeCommandInfo(
                ForkCommandName,
                "Continue this conversation in a new chat; this chat stays as it is",
                null,
                IsBuiltin: true)));
        }

        _slashCommands = options;
        OnPropertyChanged(nameof(SlashCommands));
    }

    // ── /fork ────────────────────────────────────────────────────────────

    private const string ForkCommandName = "fork";

    private static readonly Regex ForkCommandRe = new Regex(
        @"^/fork\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private Func<bool>? _forkChat;

    /// <summary>
    /// Opens a fork of this chat: a new chat that continues the conversation
    /// from its last answer. False when no fork started; the host has then
    /// told the user why. Set by the host, which owns the session list; while
    /// it is null "/fork" goes to the CLI.
    /// </summary>
    public Func<bool>? ForkChat
    {
        get => _forkChat;
        set
        {
            _forkChat = value;
            RebuildSlashCommands();
        }
    }

    /// <summary>
    /// Handles a message that is only "/fork". Null when it is not one (or the
    /// host cannot fork); otherwise whether a fork started. The input is
    /// emptied only then: a "/fork" that did nothing stays where it was.
    /// </summary>
    private bool? TryRunForkCommand(string message) =>
        ForkChat is { } fork && ForkCommandRe.IsMatch(message) ? fork() : null;

    // ── /model, /effort and /fast typed in full ───────────────────────────
    // Sent to the CLI, they would switch it behind the panel's back. They go
    // through the panel's own state instead, as a pick in the panel does.

    private static readonly Regex PanelCommandRe = new Regex(
        @"^/(model|effort|fast)(?:\s+(\S+))?\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Opens the model panel; false when the view cannot show it (its button
    /// is hidden in a narrow window). Set by the view.
    /// </summary>
    public Func<bool>? OpenModelPanel { get; set; }

    /// <summary>
    /// Handles a message that is only "/model", "/effort" or "/fast", with or
    /// without one argument. Without one the panel opens. "/model opus",
    /// "/effort high" and "/fast on" set the panel, which tells the CLI. False
    /// when the message is something else or the argument is not one the panel
    /// knows; the message then goes to the CLI as before.
    /// </summary>
    private bool TryRunPanelCommand(string message)
    {
        var match = PanelCommandRe.Match(message);
        if (!match.Success) return false;

        var arg = match.Groups[2].Success ? match.Groups[2].Value : null;
        if (arg is null) return OpenModelPanel?.Invoke() == true;

        switch (match.Groups[1].Value.ToLowerInvariant())
        {
            case "model":
                // The panel's Default row has no alias; the CLI calls it "default".
                if (string.Equals(arg, "default", StringComparison.OrdinalIgnoreCase))
                {
                    SelectedModel = OptionFor("");
                    return true;
                }
                // A model the panel lists, or a full id. For any other name
                // OptionFor would add a row, as it does for a typo in the Model
                // setting, and the next message would fail; the CLI answers a
                // name it does not know.
                if (!_modelOptions.Any(m => string.Equals(m.Alias, arg, StringComparison.OrdinalIgnoreCase))
                    && !arg.StartsWith("claude-", StringComparison.OrdinalIgnoreCase))
                    return false;
                SelectedModel = OptionFor(arg);
                return true;

            case "effort":
                if (char.IsDigit(arg[0]) || !Enum.TryParse<ClaudeEffort>(arg, ignoreCase: true, out var effort)
                    || !Enum.IsDefined(typeof(ClaudeEffort), effort))
                    return false;
                SelectedEffort = effort;
                return true;

            case "fast":
                bool on;
                if (arg.Equals("on", StringComparison.OrdinalIgnoreCase)) on = true;
                else if (arg.Equals("off", StringComparison.OrdinalIgnoreCase)) on = false;
                else return false;
                if (!CanToggleFastMode || (on && SelectedModel?.SupportsFastMode != true)) return false;
                IsFastModeOn = on;
                return true;
        }
        return false;
    }

    // ── /doctor ───────────────────────────────────────────────────────────
    // Typed alone it runs VsAgentic's setup check, which only reads and sends
    // nothing to Claude. With an argument it goes to the CLI, whose /doctor
    // in a session like ours is a skill that the model runs.

    private static readonly Regex SetupCheckRe = new Regex(
        @"^/" + SlashCommandOption.SetupCheckName + @"\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Runs the setup check; given this chat's service when it can describe
    /// its session. Set by the host, which knows the options and Visual Studio.
    /// </summary>
    public Func<ISessionSetupInfo?, Task<SetupCheckReport>>? RunSetupCheck { get; set; }

    // The report's heading: who wrote it, and that Claude did not see it.
    private const string SetupCheckLabel = "VSAGENTIC · NOT SENT TO CLAUDE";

    private bool TryStartSetupCheck(string message)
    {
        if (RunSetupCheck is null || !SetupCheckRe.IsMatch(message)) return false;
        _ = RunSetupCheckInChatAsync(RunSetupCheck);
        return true;
    }

    /// <summary>
    /// Shows the report as a row in the chat that is not part of the
    /// conversation: not sent, not stored with the session.
    /// </summary>
    private async Task RunSetupCheckInChatAsync(Func<ISessionSetupInfo?, Task<SetupCheckReport>> run)
    {
        var (id, item) = AddNotice("_Checking the setup…_", "setup-check", SetupCheckLabel);

        string content;
        try
        {
            var report = await run(_chatService as ISessionSetupInfo);
            content = report.ToMarkdown();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Setup check failed");
            content = $"**{SetupCheckReport.Title}** could not finish: {ex.Message}";
        }

        item.Content = content;
        MessageContentUpdated?.Invoke(id, content);
        RequestScroll();
    }

    /// <summary>
    /// The rows whose name holds what was typed after the slash, those that
    /// start with it first. Groups keep their order.
    /// </summary>
    public IReadOnlyList<SlashCommandOption> FilterSlashCommands(string typed)
    {
        if (string.IsNullOrEmpty(typed)) return _slashCommands;

        return _slashCommands
            .Where(c => c.Name.IndexOf(typed, StringComparison.OrdinalIgnoreCase) >= 0)
            .OrderBy(c => c.Group == SlashCommandOption.CommandsGroup ? 0 : 1)
            .ThenBy(c => c.Name.StartsWith(typed, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ToList();
    }
}
