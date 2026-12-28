using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;
using VsAgentic.Services.LiveSessions;
using VsAgentic.UI.ViewModels;
using VsAgentic.VSExtension.ToolWindows;
using Task = System.Threading.Tasks.Task;

namespace VsAgentic.VSExtension.LiveSessions;

/// <summary>
/// Shares the sessions of this Visual Studio with the other instances and
/// shows theirs: writes this instance's file in the live folder when a session
/// changes, and reads the other files when one of them changes.
/// </summary>
/// <remarks>
/// All members run on the UI thread. File reads and writes run on thread-pool
/// threads; the result of a read comes back to the UI thread.
/// </remarks>
internal sealed class LiveSessionPublisher : IDisposable
{
    // A turn changes its step often. Writes wait this long and take every
    // change made in the meantime.
    private static readonly TimeSpan WriteDelay = TimeSpan.FromMilliseconds(400);

    // Several files can change at once, for example when two instances finish
    // a turn together. Reads wait this long and cover all of them.
    private static readonly TimeSpan ReadDelay = TimeSpan.FromMilliseconds(300);

    // Reads again without a change, so the times in the rows move on and the
    // file of an instance that crashed goes away.
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(20);

    private readonly LiveSessionRegistry _registry;
    private readonly OtherSolutionsViewModel _view;
    private readonly Func<string?> _solutionName;
    private readonly Func<string?> _solutionPath;
    private readonly Func<long> _windowHandle;
    private readonly string _rootSuffix;
    private readonly Action<string, Exception?> _log;
    private readonly int _processId;
    private readonly DateTime _processStartUtc;
    private readonly Dictionary<ChatSessionViewModel, Tracked> _tracked = new();
    private readonly DispatcherTimer _writeTimer;
    private readonly DispatcherTimer _readTimer;
    private readonly DispatcherTimer _refreshTimer;
    private FileSystemWatcher? _watcher;
    private DateTime? _activatedUtc;
    private LiveInstanceColors? _colors;
    private bool _reading;
    private bool _readAgain;
    private bool _disposed;

    // The writer: the newest state not yet written, whether a writer runs,
    // and whether writing has stopped for good. Guarded by _writerGate.
    private readonly object _writerGate = new();
    private LiveInstanceState? _pendingWrite;
    private bool _writerRunning;
    private bool _writerStopped;

    public LiveSessionPublisher(
        LiveSessionRegistry registry,
        OtherSolutionsViewModel view,
        Func<string?> solutionName,
        Func<string?> solutionPath,
        Func<long> windowHandle,
        string rootSuffix,
        Action<string, Exception?> log)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        _registry = registry;
        _view = view;
        _solutionName = solutionName;
        _solutionPath = solutionPath;
        _windowHandle = windowHandle;
        _rootSuffix = rootSuffix;
        _log = log;

        using (var process = System.Diagnostics.Process.GetCurrentProcess())
        {
            _processId = process.Id;
            _processStartUtc = process.StartTime.ToUniversalTime();
        }

        _writeTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = WriteDelay };
        _writeTimer.Tick += (_, _) => { _writeTimer.Stop(); WriteNow(); };

        _readTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = ReadDelay };
        _readTimer.Tick += (_, _) => { _readTimer.Stop(); ReadNow(); };

        _refreshTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = RefreshInterval };
        // The own file is written again too, with a new time. A reader that
        // took it for the file of a crashed process with the same ID could
        // otherwise delete it, and it would stay gone until the next change.
        _refreshTimer.Tick += (_, _) => { WriteNow(); ReadNow(); };
    }

    /// <summary>
    /// Writes this instance's file, starts watching the folder and reads the
    /// other instances. The file is written even with no session open, so the
    /// other instances count this one.
    /// </summary>
    public void Start()
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        if (Application.Current is { } app)
        {
            if (app.MainWindow?.IsActive == true) _activatedUtc = DateTime.UtcNow;
            app.Activated += OnActivated;
        }
        VSColorTheme.ThemeChanged += OnThemeChanged;
        ReadColors();
        WriteNow();

        try
        {
            Directory.CreateDirectory(_registry.Folder);
            _watcher = new FileSystemWatcher(_registry.Folder, "*.json")
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size
            };
            _watcher.Created += OnFolderChanged;
            _watcher.Changed += OnFolderChanged;
            _watcher.Deleted += OnFolderChanged;
            _watcher.Renamed += OnFolderChanged;
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex)
        {
            // The section is then updated only by the periodic read.
            _log("Could not watch the live sessions folder", ex);
        }

        _refreshTimer.Start();
        ReadNow();
    }

    public void Track(ChatSessionViewModel viewModel, SessionInfo session)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_disposed || _tracked.ContainsKey(viewModel)) return;

        var tracked = new Tracked(viewModel, session)
        {
            Activity = ToLiveActivity(session),
            SinceUtc = DateTime.UtcNow,
            HasDraft = viewModel.HasDraft
        };

        tracked.SessionHandler = (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(SessionInfo.Activity):
                case nameof(SessionInfo.HasBackgroundTasks):
                case nameof(SessionInfo.ActivityStatus):
                case nameof(SessionInfo.Name):
                    OnChanged(tracked);
                    break;
            }
        };
        tracked.ViewModelHandler = (_, e) =>
        {
            if (e.PropertyName == nameof(ChatSessionViewModel.ContextFraction))
                OnChanged(tracked);
            else if (e.PropertyName == nameof(ChatSessionViewModel.InputText))
                OnDraftChanged(tracked);
        };
        tracked.AttachmentsHandler = (_, _) => OnDraftChanged(tracked);

        session.PropertyChanged += tracked.SessionHandler;
        viewModel.PropertyChanged += tracked.ViewModelHandler;
        viewModel.PendingAttachments.CollectionChanged += tracked.AttachmentsHandler;
        _tracked[viewModel] = tracked;
        ScheduleWrite();
    }

    public void Untrack(ChatSessionViewModel viewModel)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (!_tracked.TryGetValue(viewModel, out var tracked)) return;

        tracked.Session.PropertyChanged -= tracked.SessionHandler;
        viewModel.PropertyChanged -= tracked.ViewModelHandler;
        viewModel.PendingAttachments.CollectionChanged -= tracked.AttachmentsHandler;
        _tracked.Remove(viewModel);
        ScheduleWrite();
    }

    /// <summary>The open session other instances see under this ID, if it is still open.</summary>
    public SessionInfo? FindSession(string id)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        return _tracked.Values.FirstOrDefault(t => t.Session.Id == id)?.Session;
    }

    /// <summary>Call when the solution opens, closes or changes.</summary>
    public void OnSolutionChanged()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        ScheduleWrite();
    }

    private void OnActivated(object? sender, EventArgs e)
    {
        _activatedUtc = DateTime.UtcNow;
        ScheduleWrite();
    }

    // Later, when the resources of the new theme are in place.
    private void OnThemeChanged(ThemeChangedEventArgs e) =>
        _ = _writeTimer.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_disposed) return;
            ReadColors();
            ScheduleWrite();
        }));

    /// <summary>Takes the colors the chat window uses for the same parts.</summary>
    private void ReadColors()
    {
        try
        {
            var background = Themed(EnvironmentColors.ToolWindowBackgroundColorKey);

            // Some colors of the shell palette are partly transparent. They
            // are laid over the background, because the file has none of that.
            string Get(string shellColor, ThemeResourceKey fallback)
            {
                var color = ShellPalette.TryGetColor(shellColor) ?? Themed(fallback);
                var share = color.A / 255.0;
                byte Mix(byte top, byte bottom) => (byte)Math.Round(top * share + bottom * (1 - share));
                return ToHex(Color.FromRgb(
                    Mix(color.R, background.R), Mix(color.G, background.G), Mix(color.B, background.B)));
            }

            _colors = new LiveInstanceColors
            {
                Background = ToHex(background),
                Text = Get("TextFillPrimary", EnvironmentColors.ToolWindowTextColorKey),
                MutedText = Get("TextFillSecondary", EnvironmentColors.CommandBarTextInactiveColorKey),
                Edge = Get("ControlStrokeDefault", EnvironmentColors.ToolWindowBorderColorKey)
            };
        }
        catch (Exception ex)
        {
            // The monitor window then uses other colors; the sessions matter more.
            _log("Could not read the colors of the theme", ex);
        }

        static Color Themed(ThemeResourceKey key)
        {
            var color = VSColorTheme.GetThemedColor(key);
            return Color.FromRgb(color.R, color.G, color.B);
        }

        static string ToHex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";
    }

    private void OnChanged(Tracked tracked) => ScheduleWrite();

    // Runs on every key; only the first and the last one change the state.
    private void OnDraftChanged(Tracked tracked)
    {
        var hasDraft = tracked.ViewModel.HasDraft;
        if (hasDraft == tracked.HasDraft) return;
        tracked.HasDraft = hasDraft;
        ScheduleWrite();
    }

    private void ScheduleWrite()
    {
        if (_disposed || _writeTimer.IsEnabled) return;
        _writeTimer.Start();
    }

    /// <summary>
    /// Takes the state on the UI thread and hands it to the writer, which
    /// writes it on a thread-pool thread. Only the newest state is written;
    /// one that is replaced before its turn is dropped.
    /// </summary>
    private void WriteNow()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_disposed) return;

        var state = new LiveInstanceState
        {
            ProcessId = _processId,
            ProcessStartUtc = _processStartUtc,
            WindowHandle = _windowHandle(),
            RootSuffix = _rootSuffix,
            SolutionName = _solutionName() ?? string.Empty,
            SolutionPath = _solutionPath() ?? string.Empty,
            UpdatedUtc = DateTime.UtcNow,
            ActivatedUtc = _activatedUtc,
            Colors = _colors,
            Sessions = _tracked.Values.Select(ToState).ToList()
        };

        lock (_writerGate)
        {
            _pendingWrite = state;
            if (_writerRunning) return;
            _writerRunning = true;
        }

        _ = Task.Run(WriteLoop);
    }

    // Runs on a thread-pool thread, one at a time.
    private void WriteLoop()
    {
        while (true)
        {
            LiveInstanceState state;
            lock (_writerGate)
            {
                if (_writerStopped || _pendingWrite is null)
                {
                    _writerRunning = false;
                    return;
                }
                state = _pendingWrite;
                _pendingWrite = null;
            }

            try
            {
                _registry.Write(state);
            }
            catch (Exception ex)
            {
                // The next change or the next refresh writes again.
                _log("Could not write the live sessions file", ex);
            }
        }
    }

    /// <summary>
    /// The state for the file. The time in the state is taken here, from the
    /// state as it is written: properties of a session change one by one, and
    /// a combination seen in between would restart the clock for nothing. A
    /// new step in the same turn does not restart it either.
    /// </summary>
    private static LiveSessionState ToState(Tracked tracked)
    {
        var activity = ToLiveActivity(tracked.Session);
        if (activity != tracked.Activity)
        {
            tracked.Activity = activity;
            tracked.SinceUtc = DateTime.UtcNow;
        }

        var fraction = tracked.ViewModel.ContextFraction;
        return new LiveSessionState
        {
            Id = tracked.Session.Id,
            PersistedId = tracked.Session.PersistedId,
            Title = tracked.Session.Name,
            Activity = tracked.Activity,
            ActivitySinceUtc = tracked.SinceUtc,
            Status = tracked.Session.ActivityStatus,
            ContextFraction = fraction > 0 ? fraction : null,
            HasDraft = tracked.ViewModel.HasDraft
        };
    }

    /// <summary>
    /// The state other instances see. A turn in flight and a question outrank
    /// background tasks, as in the bar under the chat.
    /// </summary>
    internal static LiveActivity ToLiveActivity(SessionInfo session) => session.Activity switch
    {
        SessionActivity.Busy => LiveActivity.Working,
        SessionActivity.AwaitingUser => LiveActivity.Waiting,
        _ when session.HasBackgroundTasks => LiveActivity.Background,
        SessionActivity.Completed => LiveActivity.Done,
        _ => LiveActivity.Idle
    };

    // Raised on a thread-pool thread.
    private void OnFolderChanged(object sender, FileSystemEventArgs e)
    {
        // This instance's own writes need no read.
        if (string.Equals(e.FullPath, _registry.GetPath(_processId), StringComparison.OrdinalIgnoreCase))
            return;

        ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            if (_disposed) return;
            _readTimer.Stop();
            _readTimer.Start();
        }).FileAndForget("VsAgentic/LiveSessionsChanged");
    }

    private void ReadNow()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_disposed) return;

        // One read at a time; a change during a read brings one more.
        if (_reading)
        {
            _readAgain = true;
            return;
        }
        _reading = true;

        ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
        {
            try
            {
                var others = await Task.Run(() => _registry.ReadOthers(_processId, _rootSuffix));
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                if (!_disposed) _view.Update(others, DateTime.UtcNow);
            }
            catch (Exception ex)
            {
                _log("Could not read the live sessions of other instances", ex);
            }
            finally
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                _reading = false;
                if (_readAgain)
                {
                    _readAgain = false;
                    ReadNow();
                }
            }
        }).FileAndForget("VsAgentic/LiveSessionsRead");
    }

    public void Dispose()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_disposed) return;
        _disposed = true;

        VSColorTheme.ThemeChanged -= OnThemeChanged;
        if (Application.Current is { } app) app.Activated -= OnActivated;

        _writeTimer.Stop();
        _readTimer.Stop();
        _refreshTimer.Stop();

        if (_watcher is not null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Dispose();
            _watcher = null;
        }

        foreach (var tracked in _tracked.Values)
        {
            tracked.Session.PropertyChanged -= tracked.SessionHandler;
            tracked.ViewModel.PropertyChanged -= tracked.ViewModelHandler;
            tracked.ViewModel.PendingAttachments.CollectionChanged -= tracked.AttachmentsHandler;
        }
        _tracked.Clear();

        // No write may follow the delete. The registry runs one write or
        // delete at a time, so a write in progress ends before the delete.
        lock (_writerGate)
        {
            _writerStopped = true;
            _pendingWrite = null;
        }

        // The other instances drop this one at their next read.
        _registry.Delete(_processId);
    }

    private sealed class Tracked
    {
        public Tracked(ChatSessionViewModel viewModel, SessionInfo session)
        {
            ViewModel = viewModel;
            Session = session;
        }

        public ChatSessionViewModel ViewModel { get; }
        public SessionInfo Session { get; }
        public LiveActivity Activity { get; set; }
        public DateTime SinceUtc { get; set; }
        public bool HasDraft { get; set; }
        public PropertyChangedEventHandler? SessionHandler { get; set; }
        public PropertyChangedEventHandler? ViewModelHandler { get; set; }
        public NotifyCollectionChangedEventHandler? AttachmentsHandler { get; set; }
    }
}
