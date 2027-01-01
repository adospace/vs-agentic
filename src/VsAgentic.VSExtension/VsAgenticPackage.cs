using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using VsAgentic.Services.Abstractions;
using VsAgentic.Services.DependencyInjection;
using VsAgentic.Services.Services;
using VsAgentic.UI;
using VsAgentic.UI.Controls;
using VsAgentic.UI.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.VisualStudio.ComponentModelHost;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Shell.TableManager;
using Serilog;
using VsAgentic.Services.Configuration;
using VsAgentic.Services.Diagnostics;
using VsAgentic.Services.IdeContext;
using VsAgentic.Services.LiveSessions;
using VsAgentic.VSExtension.Editor;
using VsAgentic.VSExtension.IdeContext;
using VsAgentic.VSExtension.LiveSessions;
using VsAgentic.VSExtension.Notifications;
using VsAgentic.VSExtension.Options;
using VsAgentic.VSExtension.ToolWindows;
using Task = System.Threading.Tasks.Task;

namespace VsAgentic.VSExtension;

[PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
[ProvideBindingPath]
[ProvideAutoLoad(UIContextGuids80.NoSolution, PackageAutoLoadFlags.BackgroundLoad)]
[ProvideAutoLoad(UIContextGuids80.SolutionExists, PackageAutoLoadFlags.BackgroundLoad)]
[ProvideOptionPage(typeof(VsAgenticOptionsPage), "VsAgentic", "General", 0, 0, true)]
[ProvideOptionPage(typeof(DictationOptionsPage), "VsAgentic", "Dictation", 0, 0, true)]
[ProvideToolWindow(typeof(SessionListToolWindow), Style = VsDockStyle.Tabbed, Window = EnvDTE.Constants.vsWindowKindSolutionExplorer)]
[ProvideToolWindow(typeof(ChatSessionToolWindow), Style = VsDockStyle.MDI, MultiInstances = true, Transient = true)]
[Guid("c3d4e5f6-a7b8-4c9d-0e1f-2a3b4c5d6e7f")]
public sealed class VsAgenticPackage : AsyncPackage, IVsSolutionEvents, IVsSolutionEvents7
{
    private static VsAgenticPackage? _instance;

    // Exposed so tool windows can bind when VS restores them
    internal static SessionListViewModel? SessionListVM => _instance?._sessionListViewModel;

    private SessionListViewModel? _sessionListViewModel;
    private ISessionStore? _sessionStore;
    private string? _solutionDirectory;
    private readonly Dictionary<string, int> _sessionWindowMap = new();
    private static readonly SemaphoreSlim _openSessionGate = new(1, 1);
    private int _nextWindowId;
    private uint _solutionEventsCookie;
    private Action<double>? _persistZoom;
    private DispatcherTimer? _zoomSaveTimer;
    private EditorContextTracker? _editorContext;
    private AttentionNotifier? _attention;
    private LiveSessionPublisher? _liveSessions;
    private OpenSessionServer? _openSessionServer;

    // Shared by every chat: each one's MCP server offers these providers' tools.
    private readonly List<IIdeContextProvider> _ideContextProviders = new();
    private DebuggerStateTracker? _debuggerState;
    private ErrorListReader? _errorList;
    private ReviewFindingsTable? _reviewFindings;
    private SolutionFolderTracker? _solutionFolders;

    // For "Add to VsAgentic Chat" and "Fix in VsAgentic Chat": the open chat
    // windows, the one the user was in last, and what waits for a window
    // still being opened.
    private readonly Dictionary<string, ChatSessionToolWindow> _chatWindows = new();
    private string? _lastActiveSessionId;
    private Action<ChatSessionControl>? _pendingDelivery;

    public static bool IsLoaded => _instance is not null;

    /// <summary>
    /// Runs the setup check for the button in Tools → Options, without a
    /// chat. Null when the package is not loaded.
    /// </summary>
    internal static System.Threading.Tasks.Task<SetupCheckReport>? RunSetupCheckFromOptionsAsync(CancellationToken ct)
    {
        var package = _instance;
        return package is null ? null : SetupCheckHost.RunAsync(package, package._solutionDirectory, null, null, ct);
    }

    /// <summary>
    /// Runs a fix from the setup check dialog in Tools → Options. Null when
    /// the package is not loaded.
    /// </summary>
    internal static System.Threading.Tasks.Task<string?>? ApplySetupFixFromOptionsAsync(
        VsAgentic.Services.Abstractions.SetupFix fix, CancellationToken ct)
    {
        var package = _instance;
        return package is null ? null : SetupFixHost.ApplyAsync(package, fix, ct);
    }

    // The options of every chat created in this Visual Studio, so a path to
    // claude.exe set by the setup check reaches chats already open. Weak: a
    // closed chat's options go with it. UI thread only.
    private readonly List<WeakReference<VsAgenticOptions>> _chatOptions = new();

    /// <summary>
    /// Gives open chats that use <paramref name="oldPath"/> the new path; their
    /// next CLI starts with it. UI thread only.
    /// </summary>
    internal void UpdateOpenChatsCliPath(string? oldPath, string newPath)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var old = string.IsNullOrWhiteSpace(oldPath) ? "claude" : oldPath!.Trim();
        _chatOptions.RemoveAll(r => !r.TryGetTarget(out _));
        foreach (var reference in _chatOptions)
        {
            if (!reference.TryGetTarget(out var options)) continue;
            var current = string.IsNullOrWhiteSpace(options.ClaudeCliPath) ? "claude" : options.ClaudeCliPath.Trim();
            if (string.Equals(current, old, StringComparison.OrdinalIgnoreCase))
                options.ClaudeCliPath = newPath;
        }
    }

    /// <summary>The options page. UI thread only.</summary>
    internal VsAgenticOptionsPage? OptionsPage
    {
        get
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return (VsAgenticOptionsPage?)GetDialogPage(typeof(VsAgenticOptionsPage));
        }
    }

    /// <summary>The dictation settings as they are now; read when the microphone is used, so a change applies at once.</summary>
    internal static VsAgentic.Services.Dictation.SpeechSettings GetSpeechSettings()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var page = (DictationOptionsPage?)_instance?.GetDialogPage(typeof(DictationOptionsPage));
        return page?.ToSettings() ?? new VsAgentic.Services.Dictation.SpeechSettings();
    }

    /// <summary>The shortcut text from the Dictation options page.</summary>
    internal static string GetDictationShortcutText()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var page = (DictationOptionsPage?)_instance?.GetDialogPage(typeof(DictationOptionsPage));
        return page?.Shortcut ?? VsAgentic.Services.Dictation.DictationShortcut.Default;
    }

    /// <summary>Opens the General options.</summary>
    internal static void ShowGeneralOptions()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        _instance?.ShowOptionPage(typeof(VsAgenticOptionsPage));
    }

    /// <summary>The General options, for a change outside Tools > Options. Null until the package has loaded.</summary>
    internal static VsAgenticOptionsPage? LoadedOptions
    {
        get
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return _instance?.OptionsPage;
        }
    }

    private static readonly NotificationMute _notificationMute = new();

    /// <summary>When the muted notifications come back, in local time, or null when they are not muted.</summary>
    internal static DateTime? NotificationsMutedUntil => _notificationMute.GetEnd(DateTime.UtcNow)?.ToLocalTime();

    /// <summary>Mutes the notifications for an hour, or ends the mute, in every open Visual Studio.</summary>
    internal static void MuteNotifications(bool mute)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        try
        {
            if (mute) _notificationMute.Start(DateTime.UtcNow);
            else _notificationMute.Stop();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not change the notification mute");
            _instance?.SetStatusBarText("VsAgentic: Could not change the mute. The log has the details");
        }
    }

    /// <summary>Saves a change made through <see cref="LoadedOptions"/>.</summary>
    internal static void SaveOptions()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        try
        {
            _instance?.OptionsPage?.SaveSettingsToStorage();
        }
        catch (Exception ex)
        {
            // Worst case the choice is forgotten at the next restart.
            Log.Warning(ex, "Could not save the options");
        }
    }

    internal static void ShowDictationOptions()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        _instance?.ShowOptionPage(typeof(DictationOptionsPage));
    }

    /// <summary>Raised on the UI thread after the package has fully initialized.</summary>
    internal static event Action? Initialized;

    protected override async Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
    {
        await base.InitializeAsync(cancellationToken, progress);
        _instance = this;
        InitializeLogging();

        await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

        _solutionDirectory = GetSolutionDirectory()
            ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        // Initialize session store
        _sessionStore = new JsonSessionStore();

        _sessionListViewModel = new SessionListViewModel();
        _sessionListViewModel.ConfirmDelete = ConfirmSessionDelete;
        _sessionListViewModel.GetOpenSessions = () => _chatWindows.Values
            .Select(w => (w.ChatControl.DataContext as ChatSessionViewModel)?.SessionInfo)
            .OfType<SessionInfo>()
            .ToList();

        // Initialize persistence and load saved sessions
        await InitializeSessionPersistenceAsync();

        _sessionListViewModel.SessionOpenRequested += session =>
        {
            _ = JoinableTaskFactory.RunAsync(async () =>
            {
                await OpenOrActivateSessionAsync(session);
            });
        };

        _sessionListViewModel.SessionRemoved += session =>
        {
            _ = JoinableTaskFactory.RunAsync(async () =>
            {
                await CloseSessionWindowAsync(session);
            });
        };

        // Listen for clicks and menu picks on file links in rendered markdown
        ChatWebView.FileLinkRequested += OnFileLinkRequested;
        ChatWebView.FileNameResolver = ResolveFileNamesAsync;
        ChatWebView.FileLinkInfoProvider = DescribeFileLinkAsync;

        // Emails dropped into a chat are exported to %TEMP%; remove those
        // older than a week now, not only at the next export.
        VsAgentic.Services.Mail.MailExport.CleanUpInBackground();

        InitializeZoom();
        InitializeAttentionNotifier();
        InitializeLiveSessions();

        if (await GetServiceAsync(typeof(SVsShellMonitorSelection)) is IVsMonitorSelection monitorSelection)
        {
            // Read on every call, so turning the option off in Tools → Options
            // takes effect in chats that are already open.
            var editorOptions = (VsAgenticOptionsPage?)GetDialogPage(typeof(VsAgenticOptionsPage));
            _editorContext = new EditorContextTracker(
                monitorSelection, () => editorOptions?.SuggestEditorContext ?? true);
            _ideContextProviders.Add(new EditorIdeContextProvider(_editorContext));
        }

        // Subscribed now rather than on Claude's first question: a source
        // hands over its entries when it is subscribed, and the first call
        // should not find the list still filling.
        try
        {
            if (await GetServiceAsync(typeof(SComponentModel)) is IComponentModel componentModel &&
                componentModel.GetService<ITableManagerProvider>() is { } tableManagerProvider)
            {
                _errorList = new ErrorListReader(tableManagerProvider.GetTableManager(StandardTables.ErrorsTable));
                _ideContextProviders.Add(new DiagnosticsIdeContextProvider(_errorList, _editorContext));
                ErrorListProblems.Attach(_errorList);
            }
        }
        catch (Exception ex)
        {
            // Claude then has no get_diagnostics; everything else works.
            System.Diagnostics.Debug.WriteLine($"VsAgentic: Could not read the Error List: {ex}");
        }

        // The tool is added per chat (CreateChatViewModel), so each chat
        // replaces and removes only its own findings.
        try
        {
            if (await GetServiceAsync(typeof(SComponentModel)) is IComponentModel componentModel &&
                componentModel.GetService<ITableManagerProvider>() is { } tableManagerProvider)
                _reviewFindings = new ReviewFindingsTable(tableManagerProvider.GetTableManager(StandardTables.ErrorsTable));
        }
        catch (Exception ex)
        {
            // Claude then has no report_review_findings and the chat no Review button.
            System.Diagnostics.Debug.WriteLine($"VsAgentic: Could not add the review findings to the Error List: {ex}");
        }

        try
        {
            if (await GetServiceAsync(typeof(SComponentModel)) is IComponentModel componentModel)
                AddRoslynProvider(componentModel);
        }
        catch (Exception ex)
        {
            // Visual Studio without the C# and Visual Basic language services:
            // Claude then has no symbol tools; everything else works.
            System.Diagnostics.Debug.WriteLine($"VsAgentic: Could not add the Roslyn tools: {ex}");
        }

        // Advised now rather than on Claude's first question: the exception
        // that stopped the program is reported once, when it happens.
        try
        {
            if (await GetServiceAsync(typeof(SVsShellDebugger)) is IVsDebugger debugger)
            {
                _debuggerState = new DebuggerStateTracker(debugger);
                _ideContextProviders.Add(new DebuggerIdeContextProvider(_debuggerState));
            }
        }
        catch (Exception ex)
        {
            // Claude then has no get_debug_context; everything else works.
            System.Diagnostics.Debug.WriteLine($"VsAgentic: Could not follow the debugger: {ex}");
        }

        // Listen for solution open/close/switch events
        if (await GetServiceAsync(typeof(SVsSolution)) is IVsSolution solutionService)
        {
            solutionService.AdviseSolutionEvents(this, out _solutionEventsCookie);

            // A solution opened before the package loaded raises no event.
            _solutionFolders = new SolutionFolderTracker(solutionService, JoinableTaskFactory);
            _solutionFolders.ScheduleRefresh();

            // A solution or folder that opened since the folder was read above
            // raised its event before anyone listened.
            if (GetSolutionDirectory() is { } openDirectory)
                await SwitchWorkspaceAsync(openDirectory);
        }

        Initialized?.Invoke();

        // Read on the main thread we are still on, so the update checks below can run
        // on a background thread without touching GetDialogPage from off it.
        var updateOptions = (VsAgenticOptionsPage?)GetDialogPage(typeof(VsAgenticOptionsPage));

        // Check the Marketplace for a newer published version and surface an InfoBar
        // if one is available. Fire-and-forget on a background task with a small delay
        // so we don't compete with VS startup work.
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(10), DisposalToken);
                await new UpdateChecker(this).CheckAsync(DisposalToken);

                // Then the CLI the extension drives. It is installed and updated
                // outside Visual Studio, so a stale one is otherwise invisible from
                // here — run second so the extension's own banner comes first.
                if (updateOptions is not null)
                    await new ClaudeCliUpdateChecker(this, updateOptions).CheckAsync(DisposalToken);
            }
            catch (OperationCanceledException) { }
        }, cancellationToken);
    }

    // A method of its own, so that a missing Roslyn assembly fails here, inside
    // the caller's try, and not when InitializeAsync is compiled.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private void AddRoslynProvider(IComponentModel componentModel)
        => _ideContextProviders.Add(new RoslynIdeContextProvider(componentModel, _editorContext));

    /// <summary>
    /// Seeds the shared chat zoom from the persisted setting and writes every
    /// later change straight back. Zoom is set from the chat window rather than
    /// from Tools → Options, so nothing else would ever save it.
    /// </summary>
    // The debugger setting as last applied, so OnOptionsApplied can tell
    // whether the user changed it or only another option.
    private DebuggerAccessLevel _appliedDebuggerAccess = DebuggerAccessLevel.Off;

    // The zoom percent last applied or saved, so OnOptionsApplied can tell
    // whether the user typed a new zoom or only changed another option.
    private int _appliedZoomPercent = 100;

    private void InitializeZoom()
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        var optionsPage = (VsAgenticOptionsPage?)GetDialogPage(typeof(VsAgenticOptionsPage));
        if (optionsPage is null) return;

        optionsPage.Applied += OnOptionsApplied;
        _appliedDebuggerAccess = optionsPage.DebuggerAccess;

        ChatZoom.Initialize(optionsPage.ZoomPercent / 100.0);
        _appliedZoomPercent = optionsPage.ZoomPercent;

        // Coalesced rather than written per step: SaveSettingsToStorage
        // reflects over the whole page and hits the settings store, and one
        // spin of the wheel is a dozen steps. Writing inline would stutter the
        // very gesture this feature exists for.
        _zoomSaveTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(500)
        };
        _zoomSaveTimer.Tick += (_, _) => SaveZoomSetting(optionsPage);

        _persistZoom = _ =>
        {
            _zoomSaveTimer.Stop();
            _zoomSaveTimer.Start();
        };
        ChatZoom.Changed += _persistZoom;

        // A value that is not a step (saved before snapping was written back)
        // is replaced by the step the chats use, so the page shows that.
        if (optionsPage.ZoomPercent != (int)Math.Round(ChatZoom.Level * 100))
            SaveZoomSetting(optionsPage);
    }

    /// <summary>
    /// Sets up the Windows notifications and taskbar flash that call the user
    /// back to a session while they work outside Visual Studio, for example in
    /// another Visual Studio on another virtual desktop.
    /// </summary>
    private void InitializeAttentionNotifier()
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        if (GetDialogPage(typeof(VsAgenticOptionsPage)) is not VsAgenticOptionsPage optionsPage) return;

        void LogFailure(string message, Exception? ex) =>
            Log.Warning(ex, "[Notifications] {Message}", message);

        WindowsToast? toast = null;
        if (GetToastAppId() is { } appId)
        {
            // One group per process: every Visual Studio of the same install
            // shows its toasts under the same ID.
            toast = new WindowsToast(appId, "vsagentic-" + System.Diagnostics.Process.GetCurrentProcess().Id, LogFailure);
            if (!toast.IsAvailable)
            {
                LogFailure("Windows notifications are not available on this system", null);
                toast = null;
            }
        }
        else
        {
            LogFailure("No AppUserModelID for Visual Studio; Windows notifications are off", null);
        }

        _attention = new AttentionNotifier(
            optionsPage,
            toast,
            new VsAgentic.Services.Speech.WindowsSpeaker(LogFailure),
            _notificationMute,
            GetSolutionName,
            session => OpenOrActivateSessionAsync(session),
            LogFailure);
    }

    /// <summary>
    /// Shares the open sessions with the other Visual Studio instances and
    /// shows theirs under the session list.
    /// </summary>
    private void InitializeLiveSessions()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_sessionListViewModel is null) return;

        try
        {
            _liveSessions = new LiveSessionPublisher(
                new LiveSessionRegistry(),
                _sessionListViewModel.OtherSolutions,
                GetSolutionName,
                // Without a solution the folder is the user profile, which is
                // no solution's path.
                () => GetSolutionName() is null ? null : _solutionDirectory,
                GetMainWindowHandle,
                GetRootSuffix(),
                (message, ex) => Log.Warning(ex, "[LiveSessions] {Message}", message));
            _liveSessions.Start();
        }
        catch (Exception ex)
        {
            // The section stays hidden; everything else works.
            Log.Warning(ex, "[LiveSessions] Could not start");
            _liveSessions?.Dispose();
            _liveSessions = null;
            return;
        }

        _sessionListViewModel.OtherSolutions.OpenRequested += OpenSessionElsewhere;

        try
        {
            _openSessionServer = new OpenSessionServer(
                System.Diagnostics.Process.GetCurrentProcess().Id,
                OpenSessionForOtherInstanceAsync,
                (message, ex) => Log.Warning(ex, "[LiveSessions] {Message}", message));
            _openSessionServer.Start();
        }
        catch (Exception ex)
        {
            // The other instances can still bring this window to the front.
            Log.Warning(ex, "[LiveSessions] Could not listen for requests to open a session");
            _openSessionServer?.Dispose();
            _openSessionServer = null;
        }
    }

    /// <summary>
    /// Shows a session of another Visual Studio there: brings its window to the
    /// front and asks it to open the session.
    /// </summary>
    private void OpenSessionElsewhere(LiveSessionRow row)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        // First, and from here: this process is in front because of the click,
        // so Windows lets it choose the next window. The other one could not.
        if (!InstanceWindow.BringToFront(row.WindowHandle, row.ProcessId))
        {
            Log.Warning("[LiveSessions] Could not bring the window of process {ProcessId} to the front", row.ProcessId);
            SetStatusBarText($"VsAgentic: Could not switch to the Visual Studio window of {row.SolutionName}");
        }

        JoinableTaskFactory.RunAsync(async () =>
        {
            try
            {
                var result = await Task.Run(() => OpenSessionRequest.SendAsync(
                    row.ProcessId, row.SessionId, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10)));
                if (result != OpenSessionResult.Failed) return;
                Log.Warning("[LiveSessions] Process {ProcessId} could not open the session", row.ProcessId);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[LiveSessions] Process {ProcessId} did not open the session", row.ProcessId);
            }

            await JoinableTaskFactory.SwitchToMainThreadAsync(DisposalToken);
            SetStatusBarText($"VsAgentic: Could not open the session in {row.SolutionName}");
        }).FileAndForget("VsAgentic/OpenSessionElsewhere");
    }

    /// <summary>
    /// Shows a session the user picked in another Visual Studio, which has
    /// brought this window to the front already.
    /// </summary>
    private async Task<OpenSessionResult> OpenSessionForOtherInstanceAsync(string sessionId)
    {
        await JoinableTaskFactory.SwitchToMainThreadAsync(DisposalToken);

        if (_liveSessions?.FindSession(sessionId) is not { } session)
        {
            // Closed since the other instance last read the list.
            SetStatusBarText("VsAgentic: That session is no longer open");
            return OpenSessionResult.NotOpen;
        }

        await OpenOrActivateSessionAsync(session);
        return OpenSessionResult.Opened;
    }

    private static long GetMainWindowHandle()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        return Application.Current?.MainWindow is { } window
            ? new System.Windows.Interop.WindowInteropHelper(window).Handle.ToInt64()
            : 0;
    }

    /// <summary>
    /// The root suffix this Visual Studio runs under, such as "Exp", or empty
    /// for the normal instance. It is what follows the install's instance id
    /// in the registry root, e.g. "18.0_1d546afbExp".
    /// </summary>
    private string GetRootSuffix()
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        if (GetService(typeof(SVsShell)) is IVsShell shell
            && Microsoft.VisualStudio.ErrorHandler.Succeeded(
                shell.GetProperty((int)__VSSPROPID.VSSPROPID_VirtualRegistryRoot, out var root))
            && root is string registryRoot
            && Regex.Match(registryRoot, @"_[0-9a-fA-F]{8}(.*)$") is { Success: true } match)
        {
            return match.Groups[1].Value;
        }

        return string.Empty;
    }

    /// <summary>
    /// The AppUserModelID of this Visual Studio's Start menu entry, which
    /// Windows needs to show a toast and uses to name it. Visual Studio's own
    /// when it set one, otherwise built from the install's instance id the same
    /// way the Start menu entry is ("VisualStudio.1d546afb").
    /// </summary>
    private string? GetToastAppId()
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        if (MainWindowAttention.GetProcessAppId() is { } processAppId)
            return processAppId;

        // "Software\Microsoft\VisualStudio\18.0_1d546afb" plus the root
        // suffix, e.g. "Exp".
        if (GetService(typeof(SVsShell)) is IVsShell shell
            && Microsoft.VisualStudio.ErrorHandler.Succeeded(
                shell.GetProperty((int)__VSSPROPID.VSSPROPID_VirtualRegistryRoot, out var root))
            && root is string registryRoot
            && Regex.Match(registryRoot, @"_([0-9a-fA-F]{8})") is { Success: true } match)
        {
            return "VisualStudio." + match.Groups[1].Value.ToLowerInvariant();
        }

        return null;
    }

    private string? GetSolutionName()
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        if (GetService(typeof(SVsSolution)) is IVsSolution solution)
        {
            solution.GetSolutionInfo(out _, out string solutionFile, out _);
            if (!string.IsNullOrEmpty(solutionFile))
            {
                // With Open Folder this is the folder itself, whose name can
                // have a dot in it.
                return Directory.Exists(solutionFile)
                    ? new DirectoryInfo(solutionFile).Name
                    : Path.GetFileNameWithoutExtension(solutionFile);
            }
        }
        return null;
    }

    private void SaveZoomSetting(VsAgenticOptionsPage optionsPage)
    {
        _zoomSaveTimer?.Stop();

        try
        {
            optionsPage.ZoomPercent = (int)Math.Round(ChatZoom.Level * 100);
            _appliedZoomPercent = optionsPage.ZoomPercent;
            optionsPage.SaveSettingsToStorage();
        }
        catch (Exception ex)
        {
            // Worst case the level is forgotten at the next restart.
            System.Diagnostics.Debug.WriteLine($"VsAgentic: Failed to persist zoom: {ex}");
        }
    }

    /// <summary>
    /// Pushes Appearance-tab changes into every chat session tool window that's
    /// already open. Each one was handed its own copy of the options when its
    /// window was created (see <see cref="CreateChatViewModel"/>), so without
    /// this a toggle would only apply the next time a session is opened.
    /// </summary>
    private void OnOptionsApplied(object? sender, EventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        if (sender is not VsAgenticOptionsPage optionsPage) return;

        // A changed debugger setting applies to open chats too, replacing what
        // their switch was set to: turning it off in Options must not leave a
        // chat that still reads. Applying other options leaves the switch alone.
        var debuggerAccessChanged = optionsPage.DebuggerAccess != _appliedDebuggerAccess;
        _appliedDebuggerAccess = optionsPage.DebuggerAccess;

        // A zoom typed here applies to the open chats now, not at the next
        // start. Only when the user typed one: applying another option leaves
        // the zoom alone. The snapped step is saved back at once, so the page
        // shows it (137 becomes 125), also when 137 snaps to the step already
        // in use and the level does not change. Saving does not raise
        // Applied, so this does not run again.
        if (optionsPage.ZoomPercent != _appliedZoomPercent)
        {
            ChatZoom.Set(optionsPage.ZoomPercent / 100.0);
            SaveZoomSetting(optionsPage);
        }

        foreach (var kvp in _sessionWindowMap)
        {
            var window = FindToolWindow(typeof(ChatSessionToolWindow), kvp.Value, false);
            if (window is ChatSessionToolWindow chatWindow
                && chatWindow.ChatControl.DataContext is ChatSessionViewModel vm)
            {
                vm.ApplyAppearanceOptions(
                    optionsPage.AnimateTitleWhileBusy,
                    optionsPage.AnimateTitleWhileWaiting,
                    optionsPage.FlashStatusBarWhileWaiting,
                    optionsPage.ShowCompletedIndicator,
                    optionsPage.AnimateTitleWhenComplete,
                    optionsPage.FlashStatusBarWhenComplete);
                if (debuggerAccessChanged)
                    vm.DebuggerAccess = optionsPage.DebuggerAccess;
            }
        }
    }

    private async Task InitializeSessionPersistenceAsync()
    {
        if (_sessionStore is null || _solutionDirectory is null || _sessionListViewModel is null) return;

        try
        {
            await _sessionStore.EnsureWorkspaceAsync(_solutionDirectory);
            await PurgeOldSessionsAsync();
            _sessionListViewModel.Initialize(_sessionStore, _solutionDirectory);
            await _sessionListViewModel.LoadSessionsAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"VsAgentic: Failed to initialize session persistence: {ex}");
        }
    }

    private async Task PurgeOldSessionsAsync()
    {
        if (_sessionStore is null || _solutionDirectory is null) return;

        try
        {
            var optionsPage = (VsAgenticOptionsPage?)GetDialogPage(typeof(VsAgenticOptionsPage));
            var keepDays = optionsPage?.KeepActivityDays ?? 30;
            await _sessionStore.PurgeOldSessionsAsync(_solutionDirectory, keepDays);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"VsAgentic: Failed to purge old sessions: {ex}");
        }
    }

    /// <summary>
    /// Asks before a session is deleted. The shell's message box is used rather
    /// than a WPF one so the dialog follows the Visual Studio theme and is modal
    /// to the IDE.
    /// </summary>
    private bool ConfirmSessionDelete(SessionInfo session)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        var answer = VsShellUtilities.ShowMessageBox(
            this,
            "Its messages, images and conversation history are deleted from disk and cannot be restored.",
            $"Delete the session \"{session.Name}\"?",
            OLEMSGICON.OLEMSGICON_WARNING,
            OLEMSGBUTTON.OLEMSGBUTTON_YESNO,
            // Cancelling is the safe answer, so it is the one Enter picks.
            OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_SECOND);

        return answer == (int)Microsoft.VisualStudio.VSConstants.MessageBoxResult.IDYES;
    }

    /// <summary>
    /// Creates the one file logger that the package and all chats share. Each
    /// chat used to create its own: the file of the previous chat stayed
    /// locked, so every chat wrote to a new <c>_NNN</c> file.
    /// </summary>
    private static void InitializeLogging()
    {
        var logPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "VsAgentic", "logs", "vsagentic-.log");

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .MinimumLevel.Override("Microsoft", Serilog.Events.LogEventLevel.Warning)
            .MinimumLevel.Override("System", Serilog.Events.LogEventLevel.Warning)
            .WriteTo.File(logPath, rollingInterval: Serilog.RollingInterval.Day,
                outputTemplate: "{Timestamp:HH:mm:ss.fff} [{Level:u3}] [{SourceContext}] {Message:lj}{NewLine}{Exception}")
            .CreateLogger();
    }

    private ChatSessionViewModel CreateChatViewModel()
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        var workingDir = _solutionDirectory
            ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        var services = new ServiceCollection();

        // The package owns the shared logger (see InitializeLogging). A chat
        // must not dispose it: closing one chat would silence every other chat
        // and the package for the rest of the Visual Studio session.
        services.AddLogging(builder => builder.AddSerilog(dispose: false));

        // Read persisted settings from Tools → Options → VsAgentic
        var optionsPage = (VsAgenticOptionsPage?)GetDialogPage(typeof(VsAgenticOptionsPage));

        var outputListener = new OutputListener();
        services.AddSingleton(outputListener);
        services.AddSingleton<IOutputListener>(outputListener);
        foreach (var ideContextProvider in _ideContextProviders)
            services.AddSingleton(ideContextProvider);
        // From a factory, so the chat's service provider disposes it when the
        // chat closes, and the chat's findings leave the Error List with it.
        if (_reviewFindings is { } reviewFindings)
            services.AddSingleton<IIdeContextProvider>(_ => new ReviewIdeContextProvider(reviewFindings, workingDir));
        if (_solutionFolders is not null)
            services.AddSingleton<IWorkspaceFolders>(_solutionFolders);
        services.AddVsAgenticServices(options =>
        {
            options.WorkingDirectory = workingDir;

            if (optionsPage is not null)
            {
                options.ClaudeCliPath = optionsPage.ClaudeCliPath;
                options.CliPermissionMode = optionsPage.CliPermissionMode;
                options.Model = optionsPage.Model;
                options.Effort = optionsPage.Effort;
                options.ShowThinkingSummaries = optionsPage.ShowThinkingSummaries;
                options.CommitAttribution = optionsPage.CommitAttribution;
                options.CommitAttributionText = optionsPage.CommitAttributionText;
                options.PullRequestAttributionText = optionsPage.PullRequestAttributionText;
                options.UseClaudeMcpServers = optionsPage.UseClaudeMcpServers;
                options.AddProjectFoldersOutsideSolution = optionsPage.AddProjectFoldersOutsideSolution;
                options.BackgroundCommandLimit = optionsPage.BackgroundCommandLimit;
                options.UsagePlan = optionsPage.UsagePlan;
                options.FiveHourTokenBudget = optionsPage.FiveHourTokenBudget;
                options.WeeklyTokenBudget = optionsPage.WeeklyTokenBudget;
                options.AnimateTitleWhileBusy = optionsPage.AnimateTitleWhileBusy;
                options.AnimateTitleWhileWaiting = optionsPage.AnimateTitleWhileWaiting;
                options.FlashStatusBarWhileWaiting = optionsPage.FlashStatusBarWhileWaiting;
                options.ShowCompletedIndicator = optionsPage.ShowCompletedIndicator;
                options.AnimateTitleWhenComplete = optionsPage.AnimateTitleWhenComplete;
                options.FlashStatusBarWhenComplete = optionsPage.FlashStatusBarWhenComplete;
            }
        });

        var provider = services.BuildServiceProvider();

        // ChatWebView is instantiated by XAML, so it gets its logger handed to
        // it rather than injected.
        var loggerFactory = provider.GetService<Microsoft.Extensions.Logging.ILoggerFactory>();
        if (loggerFactory is not null)
            VsAgentic.UI.Controls.ChatWebView.Logger = loggerFactory.CreateLogger("VsAgentic.UI.Controls.ChatWebView");

        var chatService = provider.GetRequiredService<IChatService>();
        var optionsAccessor = provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<VsAgentic.Services.Configuration.VsAgenticOptions>>();
        var permissionBroker = provider.GetRequiredService<VsAgentic.Services.ClaudeCli.Permissions.IPermissionBroker>();
        var questionBroker = provider.GetRequiredService<VsAgentic.Services.ClaudeCli.Questions.IUserQuestionBroker>();
        var vmLogger = provider.GetService<Microsoft.Extensions.Logging.ILogger<ChatSessionViewModel>>();

        var vm = new ChatSessionViewModel(chatService, outputListener, optionsAccessor, permissionBroker, questionBroker, vmLogger);
        vm.EditorContextProvider = _editorContext;
        vm.IdeContext = provider.GetService<IdeContextRegistry>();
        vm.DebuggerAccess = optionsPage?.DebuggerAccess ?? DebuggerAccessLevel.Off;
        vm.DebuggerModeSource = _debuggerState;
        vm.RunSetupCheck = session => SetupCheckHost.RunAsync(this, workingDir, session, vmLogger, DisposalToken);
        vm.ApplySetupFix = fix => SetupFixHost.ApplyAsync(this, fix, DisposalToken);
        _chatOptions.Add(new WeakReference<VsAgenticOptions>(optionsAccessor.Value));

        // The status bar pickers only change this session; persisting the choice so
        // the next one starts the same way is the host's side of the deal.
        if (optionsPage is not null)
        {
            vm.ModelEffortChanged += (alias, effort) =>
            {
                try
                {
                    optionsPage.Model = alias;
                    optionsPage.Effort = effort;
                    optionsPage.SaveSettingsToStorage();
                }
                catch (Exception ex)
                {
                    // Worst case the choice is forgotten at the next restart.
                    Log.Warning(ex, "Could not persist the model/effort choice");
                }
            };
        }

        vm.SetServiceScope(provider);
        return vm;
    }

    private string? GetSolutionDirectory()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (GetService(typeof(SVsSolution)) is IVsSolution solution)
        {
            solution.GetSolutionInfo(out string solutionDir, out _, out _);
            if (!string.IsNullOrEmpty(solutionDir))
                return solutionDir;
        }
        return null;
    }

    public static async Task ShowSessionListWindowAsync()
    {
        if (_instance is null) return;

        await _instance.JoinableTaskFactory.SwitchToMainThreadAsync();
        var window = await _instance.ShowToolWindowAsync(
            typeof(SessionListToolWindow), 0, true, _instance.DisposalToken);

        // Initialize in case the window was just created
        if (window is SessionListToolWindow slw)
        {
            slw.SessionListControl.BindIfNeeded();
        }
    }

    public static async Task ShowChatSessionWindowAsync()
    {
        if (_instance is null) return;

        await _instance.JoinableTaskFactory.SwitchToMainThreadAsync();

        await ShowSessionListWindowAsync();

        // Only create a new empty session when there are no existing sessions,
        // to avoid accumulating empty sessions on every reload/startup.
        var vm = _instance._sessionListViewModel;
        if (vm is not null && vm.Sessions.Count == 0)
        {
            vm.NewSessionCommand.Execute(null);
        }
    }

    /// <summary>
    /// Opens the monitor window, a program of its own that also outlives this
    /// Visual Studio. When it is already open, the new process only shows it.
    /// </summary>
    public static async Task ShowMonitorAsync()
    {
        if (_instance is not { } package) return;

        await package.JoinableTaskFactory.SwitchToMainThreadAsync();
        try
        {
            var rootSuffix = package.GetRootSuffix();
            await Task.Run(() =>
            {
                var path = VsAgentic.Services.EmbeddedProgram.Extract(
                    typeof(VsAgenticPackage).Assembly, "vsagentic-monitor.zip", "vsagentic-monitor.exe", logger: null);
                // Through the shell, so it does not inherit the open handles of
                // Visual Studio and keep them open after Visual Studio closes.
                using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = path,
                    Arguments = rootSuffix,
                    WorkingDirectory = Path.GetDirectoryName(path),
                    UseShellExecute = true
                });
            });
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[Monitor] Could not open the monitor window");
            await package.JoinableTaskFactory.SwitchToMainThreadAsync();
            package.SetStatusBarText("VsAgentic: Could not open the monitor window. The log has the details");
        }
    }

    /// <summary>
    /// Attaches the editor's selection, or the whole file, to the chat the
    /// user was last in, and brings that chat forward. With no chat open, a new
    /// session takes it.
    /// </summary>
    public static async Task AddEditorContextToChatAsync()
    {
        if (_instance is null) return;

        await _instance.JoinableTaskFactory.SwitchToMainThreadAsync();

        if (_instance._editorContext?.ReadActive() is not { } context)
            return;

        await DeliverToChatAsync(chat => chat.AttachFromEditor(context));
    }

    /// <summary>
    /// Puts "Fix this error" for the given problems in the input box of the
    /// chat the user was last in, with each place attached, and brings that
    /// chat forward. Nothing is sent.
    /// </summary>
    public static async Task FixInChatAsync(IEnumerable<Problem> problems)
    {
        if (_instance is null) return;

        await _instance.JoinableTaskFactory.SwitchToMainThreadAsync();

        var distinct = FixRequest.Distinct(problems);
        if (FixRequest.BuildPrompt(distinct) is not { } text)
        {
            _instance.SetStatusBarText("VsAgentic: Select an error or a warning to fix.");
            return;
        }

        var places = FixRequest.Locations(distinct);

        // Open documents are read from their buffers here, on the UI thread;
        // the others from disk on a background thread. A place known only
        // from the last build may have moved since, so it goes without code.
        var texts = places.Select(p => !p.LineIsCurrent ? null
                                       : _instance.ReadOpenLineText(p.FilePath, p.Line, out var open) ? new LineText(open)
                                       : new LineText(null, fromDisk: true))
                          .ToList();

        if (texts.Any(t => t is { FromDisk: true }))
        {
            await Task.Run(() =>
            {
                for (var i = 0; i < places.Count; i++)
                {
                    if (texts[i] is { FromDisk: true })
                        texts[i] = new LineText(ReadDiskLineText(places[i].FilePath, places[i].Line));
                }
            });
        }

        var locations = places
            .Select((p, i) => new EditorContext(p.FilePath, p.Line, p.Line, texts[i]?.Text, isLocation: true))
            .ToList();

        await DeliverToChatAsync(chat => chat.FillFromIde(text, locations));
    }

    private sealed class LineText
    {
        public LineText(string? text, bool fromDisk = false)
        {
            Text = text;
            FromDisk = fromDisk;
        }

        public string? Text { get; }
        public bool FromDisk { get; }
    }

    /// <summary>The same, without waiting: for callers that must return at once, like the light bulb.</summary>
    internal static void StartFixInChat(IEnumerable<Problem> problems) => Start(() => FixInChatAsync(problems));

    /// <summary>
    /// Runs work for an editor extension that must not wait for it, joined to
    /// the package so it ends with Visual Studio. Nothing runs before the
    /// package has loaded.
    /// </summary>
    internal static void Start(Func<Task> work)
    {
        if (_instance is null) return;

        _ = _instance.JoinableTaskFactory.RunAsync(work);
    }

    /// <summary>
    /// "Fix in VsAgentic Chat" from the editor's context menu: the errors and
    /// warnings on the selected lines, or on the caret's line without a
    /// selection.
    /// </summary>
    public static async Task FixAtEditorCaretAsync()
    {
        if (_instance is null) return;

        await _instance.JoinableTaskFactory.SwitchToMainThreadAsync();

        if (_instance._editorContext is not { } editor) return;

        string path;
        int first, last;
        if (editor.ReadActive() is { HasSelection: true } selection)
        {
            path = selection.FilePath;
            first = selection.StartLine!.Value - 1;
            last = selection.EndLine!.Value - 1;
        }
        else if (editor.ReadCaret() is { } caret)
        {
            path = caret.Path;
            first = last = caret.Line;
        }
        else
        {
            return;
        }

        var problems = ErrorListProblems.OnLines(path, first, last);
        if (problems.Count == 0)
        {
            _instance.SetStatusBarText("VsAgentic: No error or warning on this line.");
            return;
        }

        await FixInChatAsync(problems);
    }

    /// <summary>
    /// Hands something to the chat the user was last in, and brings it
    /// forward. With no chat open, a new session takes it once its window is up.
    /// </summary>
    private static async Task DeliverToChatAsync(Action<ChatSessionControl> delivery)
    {
        if (_instance is null) return;

        await _instance.JoinableTaskFactory.SwitchToMainThreadAsync();
        _instance._pendingDelivery = delivery;

        var sessions = _instance._sessionListViewModel;
        if (_instance._lastActiveSessionId is { } id &&
            _instance._chatWindows.ContainsKey(id) &&
            sessions?.Sessions.FirstOrDefault(s => s.Id == id) is { } session)
        {
            await OpenOrActivateSessionAsync(session);
        }
        else if (sessions is not null)
        {
            // Opens through SessionOpenRequested, which delivers the context
            // once the window is up.
            await sessions.NewSessionAsync();
        }
    }

    private void DeliverPendingEditorContext(string sessionId)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        if (_pendingDelivery is not { } delivery ||
            !_chatWindows.TryGetValue(sessionId, out var window))
        {
            return;
        }

        _pendingDelivery = null;
        delivery(window.ChatControl);
    }

    private const int MaxLineTextLength = 2000;

    /// <summary>
    /// The text of one line (1-based) as the editor holds it, saved or not.
    /// False when the file is not open in an editor; the caller then reads it
    /// from disk, off the UI thread. <paramref name="text"/> is null when the
    /// line is empty or too long to be worth sending.
    /// </summary>
    private bool ReadOpenLineText(string filePath, int line, out string? text)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        text = null;
        try
        {
            if (!VsShellUtilities.IsDocumentOpen(this, filePath, Guid.Empty, out _, out _, out var frame) ||
                frame is null ||
                VsShellUtilities.GetTextView(frame) is not { } view ||
                view.GetBuffer(out var lines) != Microsoft.VisualStudio.VSConstants.S_OK)
            {
                return false;
            }

            if (lines.GetLengthOfLine(line - 1, out var length) == Microsoft.VisualStudio.VSConstants.S_OK &&
                lines.GetLineText(line - 1, 0, line - 1, length, out var bufferText) == Microsoft.VisualStudio.VSConstants.S_OK)
            {
                text = Usable(bufferText);
            }
            return true;
        }
        catch (Exception ex)
        {
            // The place goes without its code; the agent can read the file.
            System.Diagnostics.Debug.WriteLine($"VsAgentic: Could not read line {line} of {filePath}: {ex.Message}");
            return true;
        }
    }

    /// <summary>One line (1-based) of a file on disk. Not on the UI thread.</summary>
    private static string? ReadDiskLineText(string filePath, int line)
    {
        try
        {
            return File.Exists(filePath) ? Usable(File.ReadLines(filePath).Skip(line - 1).FirstOrDefault()) : null;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"VsAgentic: Could not read line {line} of {filePath}: {ex.Message}");
            return null;
        }
    }

    private static string? Usable(string? text) =>
        string.IsNullOrWhiteSpace(text) || text!.Length > MaxLineTextLength ? null : text;

    private static async Task OpenOrActivateSessionAsync(SessionInfo session)
    {
        if (_instance is null) return;

        await _instance.JoinableTaskFactory.SwitchToMainThreadAsync();

        // Fast path: if the session already has a window, just focus it.
        // No gate required — this is cheap and non-destructive.
        if (_instance._sessionWindowMap.TryGetValue(session.Id, out int existingWindowId))
        {
            try
            {
                var existing = await _instance.ShowToolWindowAsync(
                    typeof(ChatSessionToolWindow), existingWindowId, true, _instance.DisposalToken);

                if (existing?.Frame is IVsWindowFrame existingFrame)
                {
                    existingFrame.Show();
                }

                _instance._lastActiveSessionId = session.Id;
                _instance.DeliverPendingEditorContext(session.Id);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"VsAgentic: Failed to activate session window: {ex}");
            }
            return;
        }

        // Slow path: create a new tool window + WebView2 + restore messages.
        // Serialize with a gate so we never create multiple windows concurrently
        // (concurrent WebView2 init deadlocks the UI thread).
        // Use WaitAsync(0) to drop rapid clicks rather than queue them up. A new
        // session waits: dropped, it would stay in the list without a window.
        if (session.IsActive)
            await _openSessionGate.WaitAsync(_instance.DisposalToken);
        else if (!await _openSessionGate.WaitAsync(0))
            return;

        try
        {
            // The chat this call waited for may have been this one.
            if (_instance._sessionWindowMap.ContainsKey(session.Id)) return;

            // The list moved on to another folder, so this session is no longer
            // in it, and a chat opened now would work in the wrong folder. A new
            // session goes along to the folder the list shows now.
            if (session.FolderPath is { } folder
                && !string.Equals(folder, _instance._solutionDirectory, StringComparison.OrdinalIgnoreCase)
                && !(session.IsActive
                    && _instance._sessionListViewModel is { } sessions
                    && await sessions.MoveNewSessionAsync(session)))
                return;

            var windowId = _instance._nextWindowId++;
            _instance._sessionWindowMap[session.Id] = windowId;

            var window = await _instance.ShowToolWindowAsync(
                typeof(ChatSessionToolWindow), windowId, true, _instance.DisposalToken);

            if (window is not null)
            {
                window.Caption = session.Name;

                if (window is ChatSessionToolWindow chatWindow)
                {
                    ChatSessionViewModel viewModel;
                    try
                    {
                        viewModel = _instance.CreateChatViewModel();
                    }
                    catch (Exception ex)
                    {
                        viewModel = new ChatSessionViewModel(
                            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
                        System.Diagnostics.Debug.WriteLine($"VsAgentic: Failed to create chat service: {ex}");
                        MessageBox.Show($"VsAgentic service init failed:\n\n{ex.Message}\n\n{ex.InnerException?.Message}", "VsAgentic Debug", MessageBoxButton.OK, MessageBoxImage.Warning);
                    }

                    // Wire up the UI event handlers BEFORE restoring messages,
                    // so the MessagesRestored event is received by the WebView.
                    chatWindow.ChatControl.Initialize(viewModel);

                    _instance._chatWindows[session.Id] = chatWindow;
                    _instance._lastActiveSessionId = session.Id;
                    chatWindow.ChatControl.IsKeyboardFocusWithinChanged += (_, e) =>
                    {
                        if (e.NewValue is true && _instance is not null)
                            _instance._lastActiveSessionId = session.Id;
                    };

                    // Enable persistence on the view model
                    if (session.PersistedId.HasValue && _instance._sessionStore is not null && session.FolderPath is not null)
                    {
                        viewModel.EnablePersistence(_instance._sessionStore, session.FolderPath, session.PersistedId.Value);

                        // Restore messages from a previously saved session
                        if (!session.IsActive)
                        {
                            await viewModel.RestoreFromStoreAsync();
                            session.IsActive = true;
                            if (!string.IsNullOrEmpty(viewModel.SessionTitle) && viewModel.SessionTitle != "New Session")
                            {
                                // Keep the persisted title
                            }
                            else
                            {
                                viewModel.SessionTitle = session.Name;
                            }
                        }
                    }

                    // Link the view model to its session entry so cost updates flow back to the list
                    viewModel.SessionInfo = session;
                    viewModel.HasCustomTitle = session.HasCustomTitle;
                    _instance._attention?.Track(viewModel, session);
                    _instance._liveSessions?.Track(viewModel, session);

                    // A rename in the session list flows into the open window:
                    // caption and generated-title suppression follow the new name.
                    System.ComponentModel.PropertyChangedEventHandler onSessionChanged = (_, e) =>
                    {
                        if (e.PropertyName != nameof(SessionInfo.Name)) return;
                        if (viewModel.SessionTitle == session.Name) return;

                        viewModel.HasCustomTitle = session.HasCustomTitle;
                        viewModel.SessionTitle = session.Name;
                    };
                    session.PropertyChanged += onSessionChanged;

                    // The session the user works in goes to the top of the list.
                    viewModel.TurnStarted += () => _instance._sessionListViewModel?.OnTurnStarted(session);

                    // Sync generated title back to session list (plain title)
                    // and window caption (animated DisplayTitle with activity
                    // indicator prefix).
                    viewModel.PropertyChanged += (_, e) =>
                    {
                        ThreadHelper.ThrowIfNotOnUIThread();

                        if (e.PropertyName == nameof(ChatSessionViewModel.SessionTitle))
                        {
                            session.Name = viewModel.SessionTitle;
                        }
                        else if (e.PropertyName == nameof(ChatSessionViewModel.DisplayTitle))
                        {
                            if (window.Frame is IVsWindowFrame f)
                            {
                                window.Caption = viewModel.DisplayTitle;
                            }
                        }
                    };

                    // Clean up when the user closes the window (e.g. via X button):
                    // dispose the view model (kills CLI process + pipe server) and
                    // remove from the session map so re-opening creates a fresh one.
                    chatWindow.Closed += () =>
                    {
                        _instance?._sessionWindowMap.Remove(session.Id);
                        _instance?._chatWindows.Remove(session.Id);
                        if (_instance?._lastActiveSessionId == session.Id)
                            _instance._lastActiveSessionId = null;
                        session.PropertyChanged -= onSessionChanged;
                        session.IsActive = false;
                        _instance?._attention?.Untrack(viewModel);
                        _instance?._liveSessions?.Untrack(viewModel);
                        viewModel.Dispose();
                    };
                }

                if (window.Frame is IVsWindowFrame frame)
                {
                    frame.Show();
                }

                _instance.DeliverPendingEditorContext(session.Id);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"VsAgentic error: {ex.Message}", "VsAgentic", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _openSessionGate.Release();
        }
    }

    private static async Task CloseSessionWindowAsync(SessionInfo session)
    {
        if (_instance is null) return;

        await _instance.JoinableTaskFactory.SwitchToMainThreadAsync();

        if (_instance._sessionWindowMap.TryGetValue(session.Id, out int windowId))
        {
            var window = _instance.FindToolWindow(typeof(ChatSessionToolWindow), windowId, false);
            if (window?.Frame is IVsWindowFrame frame)
            {
                frame.CloseFrame((uint)__FRAMECLOSE.FRAMECLOSE_NoSave);
            }
            _instance._sessionWindowMap.Remove(session.Id);
            session.IsActive = false;
        }
    }

    /// <summary>
    /// Switches the session list to a new workspace directory.
    /// Closes idle chat windows and keeps busy (waiting for AI) ones open.
    /// A new chat without messages moves to the solution that opens: the user
    /// started it while Visual Studio was still loading that solution.
    /// </summary>
    private async Task SwitchWorkspaceAsync(string newSolutionDirectory)
    {
        if (_sessionStore is null || _sessionListViewModel is null) return;

        await JoinableTaskFactory.SwitchToMainThreadAsync();

        var chatsToMove = new List<(SessionInfo Session, UnsentInput Input, bool HadFocus)>();

        // A chat window that is opening now is finished first. Its session belongs
        // to the current folder, and the window is then closed like the others.
        await _openSessionGate.WaitAsync(DisposalToken);
        try
        {
            if (string.Equals(_solutionDirectory, newSolutionDirectory, StringComparison.OrdinalIgnoreCase)) return;

            var noSolutionYet = string.Equals(
                _solutionDirectory,
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                StringComparison.OrdinalIgnoreCase);

            // Close idle chat windows, keep busy ones
            var sessionsToClose = new List<string>();
            // A copy: a window that closes removes itself from the map.
            foreach (var kvp in _sessionWindowMap.ToList())
            {
                var window = FindToolWindow(typeof(ChatSessionToolWindow), kvp.Value, false);
                if (window is ChatSessionToolWindow chatWindow
                    && chatWindow.ChatControl.DataContext is ChatSessionViewModel vm
                    && vm.IsBusy)
                {
                    // Session is busy (waiting for AI response) — keep it open
                    continue;
                }

                if (noSolutionYet
                    && window is ChatSessionToolWindow { ChatControl: { DataContext: ChatSessionViewModel idle } control }
                    && idle.SessionInfo is { HasCustomTitle: false, IsPinned: false, IsArchived: false } session
                    && idle.GetUnsentInputOfNewChat() is { } input)
                {
                    chatsToMove.Add((session, input, control.IsKeyboardFocusWithin));
                }

                // Idle session — close the window
                if (window?.Frame is IVsWindowFrame frame)
                {
                    frame.CloseFrame((uint)__FRAMECLOSE.FRAMECLOSE_NoSave);
                }
                sessionsToClose.Add(kvp.Key);
            }

            foreach (var id in sessionsToClose)
            {
                _sessionWindowMap.Remove(id);
            }

            // Switch to the new workspace
            _solutionDirectory = newSolutionDirectory;

            // Together with the directory, so a new session is created here from
            // now on, and a chat that waits for the gate finds both changed.
            _sessionListViewModel.Initialize(_sessionStore, _solutionDirectory);
        }
        finally
        {
            _openSessionGate.Release();
        }

        try
        {
            await _sessionStore.EnsureWorkspaceAsync(newSolutionDirectory);

            // Before the clean-up, so the sessions of the old folder do not stay
            // in the list while it runs.
            await _sessionListViewModel.LoadSessionsAsync();

            foreach (var (session, input, hadFocus) in chatsToMove)
            {
                if (!await _sessionListViewModel.MoveNewSessionAsync(session)) continue;

                await OpenOrActivateSessionAsync(session);
                if (_chatWindows.TryGetValue(session.Id, out var moved))
                    moved.ChatControl.SetUnsentInput(input, hadFocus);
            }

            // The clean-up at start-up only covered the folder known when the
            // package loaded. That is the user profile when the package loads
            // before the solution, which is the usual order.
            await PurgeOldSessionsAsync();

            await _sessionListViewModel.LoadSessionsAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"VsAgentic: Failed to switch workspace: {ex}");
        }
    }

    // --- IVsSolutionEvents implementation ---

    int IVsSolutionEvents.OnAfterOpenSolution(object pUnkReserved, int fNewSolution)
    {
        _solutionFolders?.ScheduleRefresh();
        _ = JoinableTaskFactory.RunAsync(async () =>
        {
            await JoinableTaskFactory.SwitchToMainThreadAsync();
            var newDir = GetSolutionDirectory()
                ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            await SwitchWorkspaceAsync(newDir);

            // Also when the folder stays: another solution in the same folder
            // has another name.
            await JoinableTaskFactory.SwitchToMainThreadAsync();
            _liveSessions?.OnSolutionChanged();
        });
        return Microsoft.VisualStudio.VSConstants.S_OK;
    }

    int IVsSolutionEvents.OnBeforeCloseSolution(object pUnkReserved) => Microsoft.VisualStudio.VSConstants.S_OK;
    int IVsSolutionEvents.OnAfterCloseSolution(object pUnkReserved)
    {
        _solutionFolders?.Clear();
        _ = JoinableTaskFactory.RunAsync(async () =>
        {
            var fallback = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            await SwitchWorkspaceAsync(fallback);

            await JoinableTaskFactory.SwitchToMainThreadAsync();
            _liveSessions?.OnSolutionChanged();
        });
        return Microsoft.VisualStudio.VSConstants.S_OK;
    }

    // Projects added, removed, loaded or unloaded change the folders a chat
    // starts with. The list is built again once VS is idle, after the change.
    int IVsSolutionEvents.OnAfterOpenProject(IVsHierarchy pHierarchy, int fAdded) => RefreshSolutionFolders();
    int IVsSolutionEvents.OnQueryCloseProject(IVsHierarchy pHierarchy, int fRemoving, ref int pfCancel) => Microsoft.VisualStudio.VSConstants.S_OK;
    int IVsSolutionEvents.OnBeforeCloseProject(IVsHierarchy pHierarchy, int fRemoved) => RefreshSolutionFolders();
    int IVsSolutionEvents.OnAfterLoadProject(IVsHierarchy pStubHierarchy, IVsHierarchy pRealHierarchy) => RefreshSolutionFolders();
    int IVsSolutionEvents.OnQueryUnloadProject(IVsHierarchy pRealHierarchy, ref int pfCancel) => Microsoft.VisualStudio.VSConstants.S_OK;
    int IVsSolutionEvents.OnBeforeUnloadProject(IVsHierarchy pRealHierarchy, IVsHierarchy pStubHierarchy) => RefreshSolutionFolders();

    private int RefreshSolutionFolders()
    {
        _solutionFolders?.ScheduleRefresh();
        return Microsoft.VisualStudio.VSConstants.S_OK;
    }
    int IVsSolutionEvents.OnQueryCloseSolution(object pUnkReserved, ref int pfCancel) => Microsoft.VisualStudio.VSConstants.S_OK;

    // --- IVsSolutionEvents7 implementation ---

    // A folder opened with Open Folder is the workspace, like the folder of a
    // solution. Visual Studio reports it here and not as an opened solution.
    void IVsSolutionEvents7.OnAfterOpenFolder(string folderPath)
    {
        _solutionFolders?.ScheduleRefresh();
        _ = JoinableTaskFactory.RunAsync(async () =>
        {
            await JoinableTaskFactory.SwitchToMainThreadAsync();
            // The solution service writes the folder with a trailing backslash.
            // Its form is preferred, so one folder does not get two session lists.
            var newDir = GetSolutionDirectory()
                ?? folderPath.TrimEnd('\\', '/') + "\\";
            await SwitchWorkspaceAsync(newDir);
        });
    }

    void IVsSolutionEvents7.OnBeforeCloseFolder(string folderPath) { }
    void IVsSolutionEvents7.OnQueryCloseFolder(string folderPath, ref int pfCancel) { }

    void IVsSolutionEvents7.OnAfterCloseFolder(string folderPath)
    {
        _solutionFolders?.Clear();
        _ = JoinableTaskFactory.RunAsync(async () =>
        {
            var fallback = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            await SwitchWorkspaceAsync(fallback);
        });
    }

    void IVsSolutionEvents7.OnAfterLoadAllDeferredProjects() { }

    private void OnFileLinkRequested(string rawPath, FileLinkAction action)
    {
        _ = JoinableTaskFactory.RunAsync(async () =>
        {
            await JoinableTaskFactory.SwitchToMainThreadAsync();

            var filePath = ParseLinkPath(rawPath, out var lineMatch);
            int line = 0;

            var resolved = ResolveLinkedPath(filePath);
            if (resolved is null)
            {
                // Say so where the user can see it. A click that does nothing
                // looks like a broken link rather than a missing file.
                SetStatusBarText($"VsAgentic: File not found: {filePath}");
                return;
            }

            // TryParse, because the regex only checks that the suffix is digits.
            // "foo.cs:99999999999" overflows, and the throw would land in the
            // outer fire-and-forget task where nobody sees it. Line 0 means
            // "open the file and leave the caret alone", which is the right
            // outcome for a number no editor could scroll to anyway.
            if (lineMatch.Success)
                int.TryParse(lineMatch.Groups[1].Value, out line);

            try
            {
                switch (action)
                {
                    case FileLinkAction.Open when Directory.Exists(resolved):
                        StartExplorer($"\"{resolved}\"");
                        break;

                    case FileLinkAction.Open:
                        OpenDocumentAtLine(resolved, line);
                        break;

                    case FileLinkAction.OpenWithDefaultApp:
                        OpenWithDefaultApp(resolved);
                        break;

                    case FileLinkAction.CopyPath:
                        Clipboard.SetText(resolved);
                        SetStatusBarText($"VsAgentic: Copied {resolved}");
                        break;

                    case FileLinkAction.ShowInExplorer:
                        StartExplorer($"/select,\"{resolved}\"");
                        break;

                    case FileLinkAction.CopyContents when WorkspaceRoot() is not { } root || !LinkedFileSafety.IsInside(root, resolved):
                        // The link comes from Claude's reply. Copying a key or
                        // a credentials file would put it in the clipboard
                        // history and the next paste.
                        SetStatusBarText($"VsAgentic: Not copying {Path.GetFileName(resolved)}: only files in the repository are copied");
                        break;

                    case FileLinkAction.CopyContents:
                        var text = File.Exists(resolved) ? FileOpening.ReadText(resolved) : null;
                        if (text is null)
                        {
                            var problem = File.Exists(resolved) ? FileOpening.TextProblem(resolved) ?? "cannot be read" : "folder";
                            SetStatusBarText($"VsAgentic: Not copying {Path.GetFileName(resolved)}: {problem}");
                            break;
                        }
                        if (text.Length == 0)
                        {
                            SetStatusBarText($"VsAgentic: {Path.GetFileName(resolved)} is empty");
                            break;
                        }
                        Clipboard.SetText(text);
                        SetStatusBarText($"VsAgentic: Copied the contents of {Path.GetFileName(resolved)}");
                        break;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"VsAgentic: File link action {action} failed for {resolved}: {ex.Message}");
                SetStatusBarText($"VsAgentic: {action} failed for {resolved}");
            }
        });
    }

    /// <summary>
    /// Opens Explorer and releases the handle. We never wait on it or read its
    /// exit code, so holding the <see cref="System.Diagnostics.Process"/> only
    /// keeps a native handle alive for the life of Visual Studio.
    /// </summary>
    private static void StartExplorer(string arguments)
    {
        using var process = System.Diagnostics.Process.Start("explorer.exe", arguments);
    }

    /// <summary>
    /// Finds the file or folder a link in the chat points at, or null if there
    /// is none. The CLI runs in the solution directory, but the model often
    /// writes a path relative to the repository root, which can sit above it
    /// (a solution kept in src\, say). So a relative path is also tried against
    /// each parent up to the repository root. Outside a repository only the
    /// solution directory counts: further up, a match would be a coincidence.
    /// </summary>
    private string? ResolveLinkedPath(string path)
    {
        try
        {
            // The link text comes from model output, so a UNC path can name any
            // host. The existence check below would connect to it over SMB, and
            // Open or Show in Explorer would then open Explorer on the share.
            // Device paths (\\?\, \\.\) are refused by the same test.
            if (path.StartsWith(@"\\", StringComparison.Ordinal)) return null;

            if (Path.IsPathRooted(path))
                return PathExists(path) ? Path.GetFullPath(path) : null;

            if (_solutionDirectory is null) return null;

            var start = new DirectoryInfo(_solutionDirectory);
            var stop = FindRepositoryRoot(start) ?? start;
            for (var dir = start; dir is not null; dir = dir.Parent)
            {
                var candidate = Path.GetFullPath(Path.Combine(dir.FullName, path));
                if (PathExists(candidate)) return candidate;
                if (SameDirectory(dir, stop)) break;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            // Not a valid path at all, e.g. a link the regex took for one
        }
        return null;
    }

    private static bool PathExists(string path) => File.Exists(path) || Directory.Exists(path);

    /// <summary>
    /// Opens a linked file in the program Windows uses for its type. The link
    /// comes from Claude's reply, so only files in the repository (or the
    /// solution folder) open, a plain document opens at once, anything else
    /// is confirmed with its full path and program first, and a program or a
    /// script never runs. The user can turn the question off for web pages.
    /// </summary>
    private void OpenWithDefaultApp(string resolved)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var name = Path.GetFileName(resolved.TrimEnd('\\'));

        if (WorkspaceRoot() is not { } root || !LinkedFileSafety.IsInside(root, resolved))
        {
            SetStatusBarText($"VsAgentic: Not opening {name}: only files in the repository open in their app");
            return;
        }

        if (Directory.Exists(resolved))
        {
            StartExplorer($"\"{resolved}\"");
            return;
        }

        var decision = LinkedFileSafety.Classify(resolved);
        if (decision == DefaultAppDecision.Refuse)
        {
            SetStatusBarText($"VsAgentic: Not opening {name}: it would run as a program");
            return;
        }

        var isWebPage = LinkedFileSafety.IsWebPage(resolved);
        var options = isWebPage ? GetDialogPage(typeof(VsAgenticOptionsPage)) as VsAgenticOptionsPage : null;
        if (decision == DefaultAppDecision.Confirm && options is not { OpenHtmlWithoutAsking: true })
        {
            if (FileOpening.DefaultApp(Path.GetExtension(resolved)) is not { } program)
            {
                SetStatusBarText($"VsAgentic: Not opening {name}: no program is set for this file type");
                return;
            }

            var question = $"Open {name} with {program.Name}?";
            var details = $"{resolved}\n\nProgram: {program.Name}" +
                (program.Executable is { } exe ? $"\n{exe}" : "");

            if (options is not null)
            {
                var dialog = new OpenWebPageDialog(question, details +
                    "\n\nThe link comes from Claude's reply. A web page can run scripts in the browser.");
                if (dialog.ShowModal() != true) return;
                if (dialog.DontAskAgain)
                {
                    options.OpenHtmlWithoutAsking = true;
                    try { options.SaveSettingsToStorage(); } catch { /* kept for this run even if saving fails */ }
                }
            }
            else
            {
                var answer = VsShellUtilities.ShowMessageBox(
                    this,
                    details +
                    "\n\nThe link comes from Claude's reply. This file type is not a plain document, " +
                    "and the program may do more than show it.",
                    question,
                    OLEMSGICON.OLEMSGICON_WARNING,
                    OLEMSGBUTTON.OLEMSGBUTTON_YESNO,
                    // Not opening is the safe answer, so it is the one Enter picks.
                    OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_SECOND);
                if (answer != (int)Microsoft.VisualStudio.VSConstants.MessageBoxResult.IDYES) return;
            }
        }

        using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(resolved) { UseShellExecute = true }))
        {
        }
    }

    /// <summary>
    /// The folder chat links may act on beyond opening in the editor: the
    /// repository the solution sits in, or the solution folder outside one.
    /// None while no solution is open (the chats then work in the user
    /// profile; a folder opened with Open Folder has no solution folder
    /// either), and none when the folder would be the profile, contain it or
    /// be a drive root (see <see cref="LinkedFileSafety.Boundary"/>).
    /// </summary>
    private string? WorkspaceRoot() =>
        LinkedFileSafety.Boundary(_solutionDirectory, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    /// <summary>
    /// Turns the path of a chat link into a Windows path: drops a ":line"
    /// suffix (returned in <paramref name="lineMatch"/>), reads a file URI or
    /// percent-encoding, and converts an MSYS path ("/c/foo") and forward
    /// slashes.
    /// </summary>
    private static string ParseLinkPath(string rawPath, out Match lineMatch)
    {
        // Optional :line suffix (e.g. "file.cs:42" or "file.cs:42-51")
        lineMatch = Regex.Match(rawPath, @":(\d+)(?:-\d+)?$");
        var filePath = lineMatch.Success ? rawPath.Substring(0, lineMatch.Index) : rawPath;

        // A markdown link can carry a file URI or percent-encoded characters
        if (filePath.StartsWith("file:", StringComparison.OrdinalIgnoreCase)
            && Uri.TryCreate(filePath, UriKind.Absolute, out var fileUri))
            filePath = fileUri.LocalPath;
        else
            filePath = Uri.UnescapeDataString(filePath);

        // Convert MSYS/Git-Bash style paths ("/c/foo/bar") to Windows form ("c:\foo\bar")
        var msysMatch = Regex.Match(filePath, @"^/([A-Za-z])/");
        if (msysMatch.Success)
            filePath = msysMatch.Groups[1].Value + ":/" + filePath.Substring(3);

        return filePath.Replace('/', '\\');
    }

    /// <summary>Program icons by executable, as PNG data URIs; "" when there is none.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> AppIcons =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// What the file link menu offers for a link: the program the file opens
    /// in, with its icon, and whether the file is text to copy. Runs off the
    /// UI thread; the menu is already open and fills this in when it comes.
    /// </summary>
    private Task<FileLinkInfo?> DescribeFileLinkAsync(string rawPath) => Task.Run<FileLinkInfo?>(() =>
    {
        var resolved = ResolveLinkedPath(ParseLinkPath(rawPath, out _));
        if (resolved is null) return new FileLinkInfo(false, null, null, false, "file not found");

        // Nothing is read from a file outside the repository: not its type's
        // program, not whether it is text.
        if (WorkspaceRoot() is not { } root || !LinkedFileSafety.IsInside(root, resolved))
            return new FileLinkInfo(true, null, null, false, null, OutsideWorkspace: true);

        if (Directory.Exists(resolved)) return new FileLinkInfo(true, "File Explorer", null, false, "folder");

        var isProgram = LinkedFileSafety.Classify(resolved) == DefaultAppDecision.Refuse;
        string? name = null, icon = null;
        if (!isProgram && FileOpening.DefaultApp(Path.GetExtension(resolved)) is { } app)
        {
            name = app.Name;
            if (app.Executable is { } exe)
                icon = AppIcons.GetOrAdd(exe, IconDataUri);
        }
        return new FileLinkInfo(true, name, string.IsNullOrEmpty(icon) ? null : icon, isProgram, FileOpening.TextProblem(resolved));
    });

    private static string IconDataUri(string executable)
    {
        try
        {
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(executable);
            if (icon is null) return "";
            using var bitmap = icon.ToBitmap();
            using var stream = new MemoryStream();
            bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
            return "data:image/png;base64," + Convert.ToBase64String(stream.ToArray());
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or System.Runtime.InteropServices.ExternalException)
        {
            return "";
        }
    }

    /// <summary>
    /// Looks up file names the model wrote without a folder. The search runs
    /// where <see cref="ResolveLinkedPath"/> looks for a relative path: the
    /// repository the solution sits in, or the solution folder outside one.
    /// It runs off the UI thread, since a large repository takes a while.
    /// </summary>
    private Task<IReadOnlyDictionary<string, string>> ResolveFileNamesAsync(IReadOnlyList<string> names)
    {
        if (WorkspaceRoot() is not { } root)
            return Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());

        return Task.Run(() => FileNameSearch.Find(names, root));
    }

    private static DirectoryInfo? FindRepositoryRoot(DirectoryInfo start)
    {
        for (var dir = start; dir is not null; dir = dir.Parent)
        {
            // .git is a file, not a folder, in a worktree or a submodule
            if (PathExists(Path.Combine(dir.FullName, ".git"))) return dir;
        }
        return null;
    }

    private static bool SameDirectory(DirectoryInfo a, DirectoryInfo b) =>
        string.Equals(
            a.FullName.TrimEnd(Path.DirectorySeparatorChar),
            b.FullName.TrimEnd(Path.DirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);

    private void OpenDocumentAtLine(string filePath, int line)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        VsShellUtilities.OpenDocument(this, filePath, Guid.Empty,
            out _, out _, out IVsWindowFrame? frame);
        frame?.Show();

        if (line > 0 && frame is not null)
        {
            // Navigate to the specific line
            if (VsShellUtilities.GetTextView(frame) is var textView && textView is not null)
            {
                textView.SetCaretPos(line - 1, 0);
                textView.CenterLines(line - 1, 1);
            }
        }
    }

    private void SetStatusBarText(string text)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (GetService(typeof(SVsStatusbar)) is IVsStatusbar statusBar)
            statusBar.SetText(text);
    }

    protected override void Dispose(bool disposing)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (disposing)
        {
            ChatWebView.FileLinkRequested -= OnFileLinkRequested;
            ChatWebView.FileNameResolver = null;
            ChatWebView.FileLinkInfoProvider = null;

            _editorContext?.Dispose();
            _editorContext = null;

            _attention?.Dispose();
            _attention = null;

            _openSessionServer?.Dispose();
            _openSessionServer = null;

            _liveSessions?.Dispose();
            _liveSessions = null;

            _debuggerState?.Dispose();
            _debuggerState = null;

            ErrorListProblems.Detach();
            _errorList?.Dispose();
            _errorList = null;

            if (_persistZoom is not null)
            {
                ChatZoom.Changed -= _persistZoom;
                _persistZoom = null;
            }

            if (GetDialogPage(typeof(VsAgenticOptionsPage)) is VsAgenticOptionsPage optionsPage)
            {
                optionsPage.Applied -= OnOptionsApplied;

                // A zoom step in the last half-second still has its write pending;
                // flush it rather than lose it on the way out.
                if (_zoomSaveTimer is { IsEnabled: true })
                {
                    SaveZoomSetting(optionsPage);
                }
            }
            _zoomSaveTimer?.Stop();

            if (_solutionEventsCookie != 0)
            {
                if (GetService(typeof(SVsSolution)) is IVsSolution solutionService)
                {
                    solutionService.UnadviseSolutionEvents(_solutionEventsCookie);
                }
                _solutionEventsCookie = 0;
            }

            Log.CloseAndFlush();
        }
        base.Dispose(disposing);
    }
}
