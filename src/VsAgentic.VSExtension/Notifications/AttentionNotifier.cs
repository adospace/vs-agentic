using System.ComponentModel;
using System.Windows;
using Microsoft.VisualStudio.Shell;
using VsAgentic.Services.Services;
using VsAgentic.Services.Speech;
using VsAgentic.UI.ViewModels;
using VsAgentic.UI.ViewModels.Banners;
using VsAgentic.VSExtension.Options;

namespace VsAgentic.VSExtension.Notifications;

/// <summary>
/// Calls the user back to a session from outside Visual Studio: a Windows
/// notification and a flashing taskbar button when a session starts waiting
/// for them or finishes a turn they did not see, while Visual Studio is not
/// the window they work in. Inside Visual Studio the tab title and the status
/// bar already say the same (see <see cref="ChatSessionViewModel.Activity"/>).
/// </summary>
/// <remarks>
/// Driven by the session's own state, not by anything the agent's CLI reports,
/// so it works the same for any agent behind the session. All members run on
/// the UI thread.
/// </remarks>
internal sealed class AttentionNotifier : IDisposable
{
    // Text naming the agent, in one place so another agent can be named instead.
    private const string AgentName = "Claude";

    private readonly VsAgenticOptionsPage _options;
    private readonly WindowsToast? _toast;
    private readonly WindowsSpeaker _speaker;
    private readonly NotificationMute _mute;
    private readonly Func<string?> _solutionName;
    private readonly Func<SessionInfo, Task> _openSession;
    private readonly Action<string, Exception?> _log;
    private readonly Dictionary<ChatSessionViewModel, Watch> _watches = new();
    private readonly TaskbarFlashState _flash = new();

    public AttentionNotifier(
        VsAgenticOptionsPage options,
        WindowsToast? toast,
        WindowsSpeaker speaker,
        NotificationMute mute,
        Func<string?> solutionName,
        Func<SessionInfo, Task> openSession,
        Action<string, Exception?> log)
    {
        _options = options;
        _toast = toast;
        _speaker = speaker;
        _mute = mute;
        _solutionName = solutionName;
        _openSession = openSession;
        _log = log;

        // A question that came up while the user was in Visual Studio, but not
        // in the session, is announced when they leave without answering it.
        if (Application.Current is { } app)
        {
            app.Deactivated += OnApplicationDeactivated;
            app.Activated += OnApplicationActivated;
        }
    }

    public void Track(ChatSessionViewModel viewModel, SessionInfo session)
    {
        if (_watches.ContainsKey(viewModel)) return;

        var watch = new Watch(viewModel, session, "vsagentic-" + session.Id);
        watch.Handler = (_, e) =>
        {
            if (e.PropertyName == nameof(ChatSessionViewModel.Activity))
                OnActivityChanged(watch);
        };
        watch.SeenHandler = (_, _) =>
        {
            Apply(watch, watch.State.Seen());
            UpdateFlash();
        };
        viewModel.PropertyChanged += watch.Handler;
        viewModel.SessionSeen += watch.SeenHandler;
        _watches[viewModel] = watch;
        OnActivityChanged(watch);
    }

    public void Untrack(ChatSessionViewModel viewModel)
    {
        if (!_watches.TryGetValue(viewModel, out var watch)) return;

        viewModel.PropertyChanged -= watch.Handler;
        viewModel.SessionSeen -= watch.SeenHandler;
        _watches.Remove(viewModel);
        _toast?.Remove(watch.Tag);
        UpdateFlash();
    }

    private void OnActivityChanged(Watch watch)
    {
        var action = watch.State.Change(ToAttention(watch.ViewModel), MainWindowAttention.IsInForeground());
        Apply(watch, action);
        UpdateFlash();
    }

    // A turn that ends while tasks it started still run is announced too: a
    // dev server or a watcher may never end, and then no later turn comes.
    // When a task does end, the CLI starts a turn of its own to report it; if
    // the user has not looked yet, SessionAttention does not announce that
    // turn again.
    private static AttentionActivity ToAttention(ChatSessionViewModel viewModel) => viewModel.Activity switch
    {
        SessionActivity.Busy => AttentionActivity.Busy,
        SessionActivity.AwaitingUser => AttentionActivity.AwaitingUser,
        SessionActivity.Completed => AttentionActivity.Completed,
        _ => AttentionActivity.Idle,
    };

    private void Apply(Watch watch, AttentionAction action)
    {
        switch (action)
        {
            case AttentionAction.Remove:
                // Whatever the toast said is out of date now: the question is
                // answered, the turn is seen, or the session moved on.
                _toast?.Remove(watch.Tag);
                break;
            case AttentionAction.Announce:
                _toast?.Remove(watch.Tag);
                Announce(watch);
                break;
        }
    }

    // Windows raises Deactivated inside WM_ACTIVATEAPP, an input-synchronous
    // call in which COM calls fail with RPC_E_CANTCALLOUT_ININPUTSYNCCALL, and
    // building a toast is one. The announcement waits until that call returns.
    private void OnApplicationDeactivated(object? sender, EventArgs e) =>
        Application.Current?.Dispatcher.BeginInvoke(new Action(AnnounceWaiting));

    private void AnnounceWaiting()
    {
        var inForeground = MainWindowAttention.IsInForeground();
        foreach (var watch in _watches.Values)
            Apply(watch, watch.State.Leave(inForeground));
        UpdateFlash();
    }

    // Windows stops the flash when the main window comes to the front, but not
    // when the user comes back through a floating tool window.
    private void OnApplicationActivated(object? sender, EventArgs e)
    {
        if (_flash.Activated()) MainWindowAttention.Flash(false);
    }

    /// <summary>Says the session's state aloud and shows its toast, each if that is on.</summary>
    private void Announce(Watch watch)
    {
        // Skipped, not postponed: the tab title and the taskbar button still
        // show that the session calls the user back.
        if (_mute.GetEnd(DateTime.UtcNow) is not null) return;

        Speak(watch);

        var enabled = watch.State.Activity == AttentionActivity.AwaitingUser
            ? _options.NotifyWhenWaiting
            : _options.NotifyWhenComplete;
        if (!enabled || _toast is null) return;

        var solution = _solutionName();
        var attribution = string.IsNullOrEmpty(solution) ? "VsAgentic" : $"VsAgentic · {solution}";
        var session = watch.Session;

        _toast.Show(watch.Tag, session.Name, Describe(watch), attribution, () =>
            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                MainWindowAttention.BringToFront();
                await _openSession(session);
            }).FileAndForget("VsAgentic/NotificationClick"));
    }

    /// <summary>Says the session's state aloud, if that is on. Does not depend on the toast.</summary>
    private void Speak(Watch watch)
    {
        var enabled = watch.State.Activity == AttentionActivity.AwaitingUser
            ? _options.SpeakWhenWaiting
            : _options.SpeakWhenComplete;
        if (!enabled) return;

        // One chat needs no name. The text is English, so the voice is too.
        var text = Describe(watch);
        if (_watches.Count > 1) text += ": " + watch.Session.Name;
        _speaker.Say(text, "en", _options.SpeechOutput);
    }

    private static string Describe(Watch watch) => watch.State.Activity switch
    {
        AttentionActivity.AwaitingUser => watch.ViewModel.ActiveBanner switch
        {
            // The plan banner is a permission banner, so it goes first.
            PlanBannerViewModel => $"{AgentName} has a plan for you to review",
            PermissionBannerViewModel => $"{AgentName} asks for permission",
            QuestionCardViewModel => $"{AgentName} has a question for you",
            LoginBannerViewModel => $"{AgentName} needs you to sign in",
            _ => $"{AgentName} is waiting for you",
        },
        // Still read later in the notification centre, after the tasks may
        // have ended.
        _ when watch.ViewModel.HasBackgroundTasks => $"{AgentName} has finished; it had background tasks running",
        _ => $"{AgentName} has finished",
    };

    /// <summary>
    /// Flashes while any session waits for the user or has an unseen turn, and
    /// stops once none does. Starting a flash that already runs is skipped, so
    /// a second session does not restart the count.
    /// </summary>
    private void UpdateFlash()
    {
        var wanted = _options.FlashTaskbarButton
            && !MainWindowAttention.IsInForeground()
            && _watches.Values.Any(w => w.State.IsCallingBack);

        if (_flash.Update(wanted) is { } flash)
            MainWindowAttention.Flash(flash);
    }

    public void Dispose()
    {
        _speaker.Dispose();

        if (Application.Current is { } app)
        {
            app.Deactivated -= OnApplicationDeactivated;
            app.Activated -= OnApplicationActivated;
        }

        foreach (var watch in _watches.Values)
        {
            watch.ViewModel.PropertyChanged -= watch.Handler;
            watch.ViewModel.SessionSeen -= watch.SeenHandler;
        }
        _watches.Clear();

        // A toast left behind would bring back a Visual Studio that is gone.
        try { _toast?.RemoveAll(); }
        catch (Exception ex) { _log("Could not clear the Windows notifications", ex); }
    }

    private sealed class Watch
    {
        public Watch(ChatSessionViewModel viewModel, SessionInfo session, string tag)
        {
            ViewModel = viewModel;
            Session = session;
            Tag = tag;
        }

        public ChatSessionViewModel ViewModel { get; }
        public SessionInfo Session { get; }

        /// <summary>Tag of the session's toast; a new toast replaces the old one.</summary>
        public string Tag { get; }

        public PropertyChangedEventHandler Handler { get; set; } = delegate { };

        public EventHandler SeenHandler { get; set; } = delegate { };

        /// <summary>When the session calls the user back; see <see cref="SessionAttention"/>.</summary>
        public SessionAttention State { get; } = new();
    }
}
