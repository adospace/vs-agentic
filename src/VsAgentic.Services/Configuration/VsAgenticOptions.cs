namespace VsAgentic.Services.Configuration;

public class VsAgenticOptions
{
    public string WorkingDirectory { get; set; } = Environment.CurrentDirectory;

    /// <summary>
    /// Path to the Claude CLI executable. Defaults to "claude" (assumes it's on PATH).
    /// </summary>
    public string ClaudeCliPath { get; set; } = "claude";

    /// <summary>
    /// Permission mode for the Claude CLI. Controls how tool permissions are handled.
    /// Defaults to <see cref="CliPermissionMode.Default"/>: every gated tool call is
    /// surfaced through the chat banner. Not <see cref="CliPermissionMode.CliSetting"/>,
    /// because that also reads <c>permissions.defaultMode</c> from a repository's
    /// committed <c>.claude/settings.json</c>, so a cloned repository could start the
    /// chat in acceptEdits without the user choosing it. The mode picker in the chat
    /// status bar changes this for one session.
    /// </summary>
    public CliPermissionMode CliPermissionMode { get; set; } = CliPermissionMode.Default;

    /// <summary>
    /// Deny every tool call that would wait for the user's approval, and let the
    /// turn carry on. Passed as <c>--permission-prompts none</c>: the permission
    /// banner is not shown, and Claude is told the call was not run. The
    /// permission mode, allow rules and auto mode still decide first; this only
    /// ever denies. Set for one chat from the permission mode picker; a chat
    /// always starts with it off.
    ///
    /// Not <c>permissions.denyInsteadOfPrompting</c>: with a
    /// <c>--permission-prompt-tool</c> the CLI ignores that setting, also from
    /// <c>--settings</c> and <c>apply_flag_settings</c> (measured on 2.1.325).
    /// The flag is read only at start, so a change needs a restart.
    /// </summary>
    public bool DenyPermissionPrompts { get; set; }

    /// <summary>
    /// Alias passed to the CLI's <c>--model</c>, or empty to leave the CLI's own
    /// choice alone. Set from the model dropdown in the chat status bar; see
    /// <see cref="ClaudeModelCatalog"/> for the accepted values.
    /// </summary>
    public string Model { get; set; } = "";

    /// <summary>
    /// Reasoning effort passed to the CLI's <c>--effort</c>. <see cref="ClaudeEffort.Default"/>
    /// sends no flag, so older CLIs still start. Set from the effort dropdown in
    /// the chat status bar.
    /// </summary>
    public ClaudeEffort Effort { get; set; } = ClaudeEffort.Default;

    /// <summary>
    /// Ask the API for a summary of Claude's thinking, passed as
    /// <c>--thinking-display summarized</c>, or <c>omitted</c> when off. Without
    /// the flag a stream-json session sets nothing and the API default applies,
    /// which leaves the thinking blocks empty. The user's own
    /// <c>showThinkingSummaries</c> setting does not apply in <c>-p</c>.
    /// </summary>
    public bool ShowThinkingSummaries { get; set; } = true;

    /// <summary>
    /// Also load the user-scope MCP servers from the CLI's global config
    /// (<c>~/.claude.json</c>). They are copied into our <c>--mcp-config</c>
    /// next to our own server; <c>--strict-mcp-config</c> stays, so a
    /// project's <c>.mcp.json</c>, plugin servers and claude.ai connectors are
    /// never loaded.
    /// </summary>
    public bool UseClaudeMcpServers { get; set; }

    /// <summary>
    /// Give Claude the Claude in Chrome browser tools, passed as <c>--chrome</c>.
    /// Off sends nothing. In <c>-p</c> the CLI ignores the user's "on by default"
    /// choice from <c>/chrome</c>, so only the flag turns them on, and
    /// <c>--strict-mcp-config</c> does not keep its <c>claude-in-chrome</c> server
    /// out (measured on 2.1.350). The flag is read only at start.
    /// </summary>
    public bool UseChrome { get; set; }

    /// <summary>
    /// Pass the folders of the solution's projects that lie outside the
    /// working directory to the CLI with <c>--add-dir</c>. Off by default: a
    /// cloned solution decides where its projects are, and an added folder is
    /// read without asking and gets its CLAUDE.md and skills loaded. The user
    /// profile itself and its secret folders are left out even when on; see
    /// <see cref="Services.WorkspaceFolderList"/>.
    /// </summary>
    public bool AddProjectFoldersOutsideSolution { get; set; }

    /// <summary>
    /// Most the model may give a shell command before the CLI stops it.
    /// Passed as <c>BASH_MAX_TIMEOUT_MS</c>; see <see cref="BackgroundCommandLimit"/>.
    /// </summary>
    public BackgroundCommandLimit BackgroundCommandLimit { get; set; } = BackgroundCommandLimit.CliDefault;

    /// <summary>
    /// The line Claude ends commit messages and pull request descriptions
    /// with; see <see cref="Configuration.CommitAttribution"/>.
    /// </summary>
    public CommitAttribution CommitAttribution { get; set; } = CommitAttribution.CliSetting;

    /// <summary>Commit message line when <see cref="CommitAttribution"/> is Custom.</summary>
    public string CommitAttributionText { get; set; } = "";

    /// <summary>Pull request description line when <see cref="CommitAttribution"/> is Custom.</summary>
    public string PullRequestAttributionText { get; set; } = "";

    /// <summary>
    /// Subscription the rolling usage meters are sized against. Display only —
    /// nothing here reaches the CLI.
    /// </summary>
    public ClaudeUsagePlan UsagePlan { get; set; } = ClaudeUsagePlan.Pro;

    /// <summary>
    /// Overrides the 5-hour token budget implied by <see cref="UsagePlan"/>.
    /// Zero keeps the plan default. This exists because the real limit is not
    /// published and varies — see <see cref="ClaudeUsagePlanDefaults"/>.
    /// </summary>
    public long FiveHourTokenBudget { get; set; }

    /// <summary>
    /// Overrides the weekly token budget implied by <see cref="UsagePlan"/>.
    /// Zero keeps the plan default.
    /// </summary>
    public long WeeklyTokenBudget { get; set; }

    /// <summary>The 5-hour budget actually in force, after any override.</summary>
    public long EffectiveFiveHourBudget =>
        FiveHourTokenBudget > 0 ? FiveHourTokenBudget : ClaudeUsagePlanDefaults.ShortWindowTokens(UsagePlan);

    /// <summary>The weekly budget actually in force, after any override.</summary>
    public long EffectiveWeeklyBudget =>
        WeeklyTokenBudget > 0 ? WeeklyTokenBudget : ClaudeUsagePlanDefaults.LongWindowTokens(UsagePlan);

    /// <summary>
    /// Animate the tool window caption with a spinner while a turn is running.
    /// Disabling leaves the plain session title.
    /// </summary>
    public bool AnimateTitleWhileBusy { get; set; } = true;

    /// <summary>
    /// Animate the tool window caption with a waving hand while a permission or
    /// question banner is waiting to be answered.
    /// </summary>
    public bool AnimateTitleWhileWaiting { get; set; } = true;

    /// <summary>
    /// Pulse the chat status bar background while a banner is waiting to be
    /// answered. Separate from <see cref="AnimateTitleWhileWaiting"/> because the
    /// caption is what a backgrounded window shows, while the flash only helps
    /// once the window is already on screen.
    /// </summary>
    public bool FlashStatusBarWhileWaiting { get; set; } = true;

    /// <summary>
    /// Mark the tool window caption with a sparkle once a turn finishes, until
    /// the window is looked at. Gates both forms of the marker: with this off,
    /// <see cref="AnimateTitleWhenComplete"/> has nothing to animate.
    /// </summary>
    public bool ShowCompletedIndicator { get; set; } = true;

    /// <summary>
    /// Pulse the completed marker rather than showing it still. The Completed
    /// counterpart of <see cref="AnimateTitleWhileBusy"/>, except that Busy and
    /// AwaitingUser have no separate switch for whether the marker shows at all.
    /// </summary>
    public bool AnimateTitleWhenComplete { get; set; } = true;

    /// <summary>
    /// Pulse the chat status bar background once a turn finishes, until the
    /// window is looked at. Separate from <see cref="AnimateTitleWhenComplete"/>
    /// for the same reason as <see cref="FlashStatusBarWhileWaiting"/>: the
    /// caption is what a backgrounded window shows, while the flash only helps
    /// once the window is already on screen.
    /// </summary>
    public bool FlashStatusBarWhenComplete { get; set; } = true;
}
