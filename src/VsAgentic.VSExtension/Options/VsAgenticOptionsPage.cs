using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.VisualStudio.Shell;
using VsAgentic.Services.Configuration;
using VsAgentic.Services.IdeContext;
using VsAgentic.UI.ViewModels;

namespace VsAgentic.VSExtension.Options;

/// <summary>
/// Options page shown under Tools → Options → VsAgentic → General.
/// Settings are automatically persisted to the VS registry by DialogPage.
/// </summary>
[ComVisible(true)]
[Guid("a1b2c3d4-e5f6-4a7b-8c9d-0e1f2a3b4c5d")]
public class VsAgenticOptionsPage : DialogPage
{
    /// <summary>
    /// Raised after the user clicks OK/Apply. Already-open chat sessions hold
    /// their own copy of the options captured when their tool window was
    /// created, so the package needs this to push changes (e.g. the Appearance
    /// toggles) into them live instead of waiting for the next session.
    /// </summary>
    public event EventHandler? Applied;

    protected override void OnApply(PageApplyEventArgs e)
    {
        base.OnApply(e);
        if (e.ApplyBehavior == ApplyKind.Apply)
        {
            _open = false;
            Applied?.Invoke(this, EventArgs.Empty);
        }
    }

    // The grid writes a typed value straight onto this object. The zoom typed
    // before Cancel would otherwise stay here and be applied at the next OK of
    // any other option. Only the zoom is put back: other values on this page
    // are kept in memory on purpose and must survive a Cancel.
    private bool _open;
    private int _zoomWhenOpened;

    protected override void OnActivate(CancelEventArgs e)
    {
        base.OnActivate(e);
        if (_open) return;
        _open = true;
        _zoomWhenOpened = ZoomPercent;
    }

    private PropertyGrid? _grid;

    /// <summary>Makes a new grid at each call, so the one that is shown has to be remembered here.</summary>
    protected override IWin32Window Window
    {
        get
        {
            var window = base.Window;
            _grid = window as PropertyGrid;
            return window;
        }
    }

    /// <summary>
    /// Selects a property when the page shows, so that a link to it need not be
    /// searched for. Call it before opening the page.
    /// </summary>
    /// <remarks>
    /// Waits until the page is on the screen and the selection holds: the grid
    /// selects an item of its own while it is laid out.
    /// </remarks>
    internal void SelectOnOpen(string property)
    {
        var ticks = 0;
        var held = 0;
        var timer = new System.Windows.Forms.Timer { Interval = 100 };
        timer.Tick += (_, _) =>
        {
            if (_grid is { IsHandleCreated: true } grid && IsWindowVisible(grid.Handle))
            {
                if (grid.SelectedGridItem?.PropertyDescriptor?.Name == property) held++;
                else
                {
                    held = 0;
                    Select(grid, property);
                }
            }
            if (held < 3 && ++ticks < 100) return;
            timer.Dispose();
        };
        timer.Start();
    }

    private static void Select(PropertyGrid grid, string property)
    {
        var root = grid.SelectedGridItem;
        while (root?.Parent is { } parent) root = parent;
        if (root is null || Find(root, property) is not { } item) return;
        if (item.Parent is { Expandable: true } group) group.Expanded = true;
        item.Select();
        grid.Focus();
    }

    // Control.Visible does not see that the Options window around the page is hidden.
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr window);

    private static GridItem? Find(GridItem parent, string property)
    {
        foreach (GridItem item in parent.GridItems)
        {
            if (item.PropertyDescriptor?.Name == property) return item;
            // Only the groups: the values of a property are not searched.
            if (item.GridItemType != GridItemType.Property && Find(item, property) is { } found) return found;
        }
        return null;
    }

    protected override void OnClosed(EventArgs e)
    {
        // Still open here means the dialog closed without OK.
        if (_open)
        {
            ZoomPercent = _zoomWhenOpened;
            _open = false;
        }
        base.OnClosed(e);
    }

    [Category("Claude CLI")]
    [DisplayName("Claude CLI Path")]
    [Description("Path to the Claude Code CLI executable. Defaults to 'claude' (assumes it's on PATH).")]
    [DefaultValue("claude")]
    public string ClaudeCliPath { get; set; } = "claude";

    [Category("Model and permissions")]
    [DisplayName("CLI Permission Mode")]
    // The short texts of the menu under the chat input, which calls Default
    // "Manual". One short paragraph: the description pane shows about two
    // lines and cuts off the rest with an ellipsis. That the dropdown changes
    // one chat only is in its tooltip, the repository settings warning in the
    // tooltip of the CLI setting row.
    [Description("For new chats. "
        + "Default (Manual): " + PermissionModeOption.ManualSummary + ". "
        + "AcceptEdits: " + PermissionModeOption.AcceptEditsSummary + ". "
        + "Plan: " + PermissionModeOption.PlanSummary + ". "
        + "Auto: " + PermissionModeOption.AutoSummary + ". "
        + "BypassPermissions " + PermissionModeOption.NotRecommended + ": " + PermissionModeOption.BypassSummary + ". "
        + "CliSetting: " + PermissionModeOption.CliSettingSummary + ".")]
    [DefaultValue(CliPermissionMode.Default)]
    public CliPermissionMode CliPermissionMode { get; set; } = CliPermissionMode.Default;

    [Category("Model and permissions")]
    [DisplayName("Model")]
    [Description("Model alias passed to the CLI (opus, sonnet, haiku, fable), or empty to leave the CLI's own choice alone. Normally set from the dropdown under the chat input; this is where that choice is remembered between restarts.")]
    [DefaultValue("")]
    public string Model { get; set; } = "";

    [Category("Model and permissions")]
    [DisplayName("Reasoning effort")]
    [Description("Effort level passed to the CLI. Default sends no --effort flag, so the CLI uses its own setting and an older CLI without that flag still starts. The CLI does not report the effort it runs with, so the dropdown then shows Default rather than a level. Choosing a level overrides an effort configured in your own CLI settings. Normally set from the dropdown under the chat input.")]
    [DefaultValue(ClaudeEffort.Default)]
    public ClaudeEffort Effort { get; set; } = ClaudeEffort.Default;

    [Category("Model and permissions")]
    [DisplayName("Show thinking summaries")]
    [Description("True (default): the chat shows a Thinking step with a short summary of what Claude thought before it answered. Anthropic writes the summary; it is not the full thinking. False: the step does not appear. Claude thinks the same either way, and the setting does not change what you pay. The showThinkingSummaries setting in your Claude Code settings applies only in a terminal, not here. Applies to sessions started after the change.")]
    [DefaultValue(true)]
    public bool ShowThinkingSummaries { get; set; } = true;

    [Category("Access and connections")]
    [DisplayName("Use my user MCP servers")]
    [Description("False (default): the CLI loads only VsAgentic's own MCP server, which asks you before gated tools run. True: the CLI also loads the MCP servers you added with the user scope (claude mcp add --scope user), which Claude Code keeps in ~/.claude.json. Servers in a project's .mcp.json, servers added with the local scope, plugin servers and claude.ai connectors are not loaded, so opening a repository never starts a server it defines. Servers that do not connect are listed in the chat. Applies to sessions started after the change.")]
    [DefaultValue(false)]
    public bool UseClaudeMcpServers { get; set; }

    [Category("Access and connections")]
    [DisplayName("Give Claude the project folders outside the solution")]
    [Description("False (default): Claude works in the solution folder. A project the solution includes from another folder, such as ..\\Shared, is outside it: reading there asks first, Accept edits does not cover it, and its CLAUDE.md and skills are not loaded. True: each such project folder is passed to the CLI with --add-dir, so Claude reads there without asking and loads its CLAUDE.md and skills. Turn this on only for solutions you trust: a solution decides where its projects are. Drive roots, network paths, your user profile folder itself and the secret folders in it (.ssh, .aws, .azure, .gnupg and the like) are never added. Applies to sessions started after the change.")]
    [DefaultValue(false)]
    public bool AddProjectFoldersOutsideSolution { get; set; }

    [Category("Context and limits")]
    [DisplayName("Background command limit")]
    [Description("Most time Claude may give a shell command before the CLI stops it. The CLI treats this extension as an unattended session: it stops a background command (a dev server, a watcher) after 30 minutes unless Claude asks for longer, and allows at most 2 hours. The other values raise that maximum through BASH_MAX_TIMEOUT_MS. The CLI applies the variable to every Bash command, so the maximum for a foreground command rises as well. The default timeouts stay. CliDefault leaves the variable alone. A value already set in the environment Visual Studio started with is kept. Applies to sessions started after the change.")]
    [DefaultValue(BackgroundCommandLimit.CliDefault)]
    public BackgroundCommandLimit BackgroundCommandLimit { get; set; } = BackgroundCommandLimit.CliDefault;

    [Category("Commits and pull requests")]
    [DisplayName("Attribution")]
    [Description("The line Claude adds at the end of a commit message (Co-Authored-By: Claude …) and of a pull request description (Generated with Claude Code). CliSetting (default): VsAgentic sends nothing, so the attribution setting from your Claude Code settings applies, and Claude Code's own lines without one. Off: no line in either. Custom: the two texts below; an empty text leaves that line out. Off and Custom also override an attribution setting in a repository's .claude/settings.json. Applies to sessions started after the change.")]
    [DefaultValue(CommitAttribution.CliSetting)]
    public CommitAttribution CommitAttribution { get; set; } = CommitAttribution.CliSetting;

    [Category("Commits and pull requests")]
    [DisplayName("Attribution - commit text")]
    [Description("Used only when Attribution is Custom. The last line of every commit message Claude writes, for example 'Co-Authored-By: Claude <noreply@anthropic.com>'. Type \\n between lines to add more than one. Empty: no line.")]
    [DefaultValue("")]
    public string CommitAttributionText { get; set; } = "";

    [Category("Commits and pull requests")]
    [DisplayName("Attribution - pull request text")]
    [Description("Used only when Attribution is Custom. The last line of every pull request description Claude writes. Type \\n between lines to add more than one. Empty: no line.")]
    [DefaultValue("")]
    public string PullRequestAttributionText { get; set; } = "";

    [Category("Claude CLI")]
    [DisplayName("Check for CLI updates")]
    [Description("On startup, compare the Claude Code CLI against the latest release published on the npm registry and show a banner when a newer one exists. The banner offers to run 'claude update' in a console window. Nothing is installed without a click.")]
    [DefaultValue(true)]
    public bool CheckForCliUpdates { get; set; } = true;

    // A button, not a setting: the "…" on the row runs the check. Hidden from
    // DialogPage's storage, so nothing is written for it.
    [Category("Claude CLI")]
    [DisplayName("Check setup")]
    [Description("Click the … button to check that VsAgentic can work: the Claude Code CLI and its version, sign-in, VsAgentic's server for the Visual Studio tools, the chat view and your Claude Code settings files. Nothing is changed and nothing is sent to Claude. Typing /doctor in a chat runs the same check and also shows that chat's MCP servers.")]
    [Editor(typeof(SetupCheckEditor), typeof(System.Drawing.Design.UITypeEditor))]
    [TypeConverter(typeof(SetupCheckConverter))]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    // Without a default the grid shows the text in bold, as a changed setting.
    [DefaultValue(SetupCheckPrompt)]
    public string SetupCheck
    {
        get => SetupCheckPrompt;
        set { }
    }

    private const string SetupCheckPrompt = "Click … to run";

    [Category("Usage meters")]
    [DisplayName("Plan")]
    [Description("Subscription the 5-hour and weekly estimates under the chat input are sized against. Once Claude Code reports your plan's real limits, after the first reply, those replace the estimates. Display only — nothing here is sent to the CLI. Choose Unlimited to hide those readings.")]
    [DefaultValue(ClaudeUsagePlan.Pro)]
    public ClaudeUsagePlan UsagePlan { get; set; } = ClaudeUsagePlan.Pro;

    [Category("Usage meters")]
    [DisplayName("5-hour token budget")]
    [Description("Overrides the 5-hour budget implied by the plan. 0 keeps the plan default. Anthropic does not publish the real limit, so the built-in numbers are estimates — set this if you have measured your own.")]
    [DefaultValue(0L)]
    public long FiveHourTokenBudget { get; set; }

    [Category("Usage meters")]
    [DisplayName("Weekly token budget")]
    [Description("Overrides the weekly budget implied by the plan. 0 keeps the plan default.")]
    [DefaultValue(0L)]
    public long WeeklyTokenBudget { get; set; }

    [Category("Appearance")]
    [DisplayName("Zoom (%)")]
    [Description("Size of the chat text and the controls around it, as a percentage. Normally set with Ctrl+mouse wheel or Ctrl+Plus/Minus in the chat window (Ctrl+0 restores 100%); this is where that choice is remembered between restarts. A value changed here applies to the open chats when you click OK. Values are snapped to the nearest zoom step, between 50 and 300.")]
    [DefaultValue(100)]
    public int ZoomPercent { get; set; } = 100;

    [Category("Appearance")]
    [DisplayName("Working - animate tab title")]
    [Description("Show a spinner on chat window's tab title while a turn is running. Turn off if you prefer a static title.")]
    [DefaultValue(true)]
    public bool AnimateTitleWhileBusy { get; set; } = true;

    [Category("Appearance")]
    [DisplayName("Waiting for input - animate tab title")]
    [Description("Make the waiting for input more visible by showing a waving hand on chat window's tab title. Applies to input from you, such as permission or question banner. Also shows when window is backgrounded.")]
    [DefaultValue(true)]
    public bool AnimateTitleWhileWaiting { get; set; } = true;

    [Category("Appearance")]
    [DisplayName("Waiting for input - flash status bar")]
    [Description("Pulse the background of the bar under the chat input while a permission or question banner needs an answer.")]
    [DefaultValue(true)]
    public bool FlashStatusBarWhileWaiting { get; set; } = true;

    // Property name kept from when this switched a tab icon rather than a title
    // marker: DialogPage persists by property name, so renaming it would quietly
    // reset anyone who had turned it off.
    [Category("Appearance")]
    [DisplayName("Completed - show title marker")]
    [Description("Show a sparkle on the chat window's tab title once a turn finishes, until you switch to that tab. Also shows when the window is backgrounded. Turn off to leave the title alone when a turn ends.")]
    [DefaultValue(true)]
    public bool ShowCompletedIndicator { get; set; } = true;

    [Category("Appearance")]
    [DisplayName("Completed - animate tab title")]
    [Description("Pulse the completed marker rather than showing it still. Has no effect unless 'Completed - show title marker' is on.")]
    [DefaultValue(true)]
    public bool AnimateTitleWhenComplete { get; set; } = true;

    [Category("Appearance")]
    [DisplayName("Completed - flash status bar")]
    [Description("Pulse the background of the bar under the chat input once a turn finishes, until you switch to that tab.")]
    [DefaultValue(true)]
    public bool FlashStatusBarWhenComplete { get; set; } = true;

    [Category("Notifications")]
    [DisplayName("Waiting for input - Windows notification")]
    [Description("Show a Windows notification when a session asks for permission, asks a question, shows a plan or needs you to sign in, and Visual Studio is not the active window. The notification shows on every virtual desktop. Click it to go back to the session.")]
    [DefaultValue(true)]
    public bool NotifyWhenWaiting { get; set; } = true;

    [Category("Notifications")]
    [DisplayName("Completed - Windows notification")]
    [Description("Show a Windows notification when a turn finishes and Visual Studio is not the active window. Click it to go back to the session.")]
    [DefaultValue(true)]
    public bool NotifyWhenComplete { get; set; } = true;

    [Category("Notifications")]
    [DisplayName("Waiting for input - say it aloud")]
    [Description("Say aloud that a session waits for you, for example \"Claude asks for permission\", when Visual Studio is not the active window. With more than one chat open, the name of the chat is said too. Uses an English voice installed in Windows; nothing is sent anywhere.")]
    [DefaultValue(false)]
    public bool SpeakWhenWaiting { get; set; }

    [Category("Notifications")]
    [DisplayName("Completed - say it aloud")]
    [Description("Say aloud \"Claude has finished\" when a turn finishes and Visual Studio is not the active window. With more than one chat open, the name of the chat is said too. Uses an English voice installed in Windows; nothing is sent anywhere.")]
    [DefaultValue(false)]
    public bool SpeakWhenComplete { get; set; }

    [Category("Notifications")]
    [DisplayName("Flash the taskbar button")]
    [Description("Flash the Visual Studio button on the taskbar while a session waits for you or has a finished turn you have not seen, and Visual Studio is not the active window. To see the button from another virtual desktop, set Windows to show taskbar windows on all desktops.")]
    [DefaultValue(true)]
    public bool FlashTaskbarButton { get; set; } = true;

    [Category("Speech")]
    [DisplayName("Speaker")]
    [Description("The speaker for what VsAgentic says aloud, for example the one in your monitor while music plays on another. Empty: the default speaker of Windows, which is also used while the chosen one is not connected.")]
    [DefaultValue("")]
    [TypeConverter(typeof(SpeechOutputConverter))]
    public string SpeechOutput { get; set; } = "";

    [Category("Speech")]
    [DisplayName("Reading voice")]
    [Description("The Windows voice that reads a reply when you press its speaker button. Choose one for the language Claude answers in. Empty: a voice for the display language of Windows. Add voices in the Windows settings, on the Speech page. The speech is made on this computer; nothing is sent.")]
    [DefaultValue("")]
    [TypeConverter(typeof(InstalledVoiceConverter))]
    public string ReadingVoice { get; set; } = "";

    [Category("Speech")]
    [DisplayName("Reading speed")]
    [Description("How fast a reply is read, from -10 (slowest) to 10 (fastest). 0 is the normal speed of the voice. Applies from the next reply.")]
    [DefaultValue(0)]
    public int ReadingSpeed { get; set; }

    [Category("Editor context")]
    [DisplayName("Suggest the active file and selection")]
    [Description("Offer the file open in the editor, and the lines selected in it, as a faded chip above the chat input. Nothing is sent until you click the chip; it then goes out with the next message like an attached file. Selected text is sent as well, so unsaved changes reach Claude too.")]
    [DefaultValue(true)]
    public bool SuggestEditorContext { get; set; } = true;

    [Category("Chat links")]
    [DisplayName("Open HTML files without asking")]
    [Description("False (default): 'Open with default app' on a link to an .html or .htm file asks first, because a page can run scripts in the browser. True: it opens at once. 'Don't ask again' in that question sets this to True. Only files in the repository open either way.")]
    [DefaultValue(false)]
    public bool OpenHtmlWithoutAsking { get; set; }

    [Category("Debugger")]
    [DisplayName("Let Claude read the debugger")]
    // Short enough for the three lines the Options pane shows. The Debugger
    // button's menu explains the levels with examples.
    [Description("Off (default): nothing. WhereItStopped: line, call stack, exception type, never your data; for real data. WhereItStoppedAndValues: also variables, after you click Allow; for test data.")]
    [DefaultValue(DebuggerAccessLevel.Off)]
    public DebuggerAccessLevel DebuggerAccess { get; set; } = DebuggerAccessLevel.Off;

    [Category("Sessions")]
    [DisplayName("Keep days of activity")]
    [Description("When the extension starts, a session whose last activity is older than this many days is archived, and a session that has been in the archive for this long is deleted. A session is therefore kept for twice this many days before anything is lost. Restoring a session counts as activity. The Claude CLI removes its own copy of a conversation after its cleanupPeriodDays setting (default 30). When it no longer has a session's conversation, the next message in that session starts a new one, and Claude does not see the earlier messages. Default: 30. Set to 0 to disable cleanup.")]
    [DefaultValue(30)]
    public int KeepActivityDays { get; set; } = 30;
}
