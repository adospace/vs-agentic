using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VsAgentic.Services.Abstractions;
using VsAgentic.Services.ClaudeCli;
using VsAgentic.Services.ClaudeCli.Permissions;
using VsAgentic.Services.ClaudeCli.Questions;
using VsAgentic.Services.Configuration;
using VsAgentic.Services.Models;
using VsAgentic.Services.Services;
using VsAgentic.UI.ViewModels.Banners;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace VsAgentic.UI.ViewModels;

public partial class ChatSessionViewModel : ObservableObject, IDisposable
{
    private readonly IChatService? _chatService;
    private readonly VsAgenticOptions _options;
    private IDisposable? _serviceScope;
    private readonly ConcurrentDictionary<string, ChatItemViewModel> _activeItems = new();
    private int _userMsgCounter;

    // Prompts that arrived while another one was on screen, oldest first.
    // Subagents running in parallel ask at the same time. UI thread only.
    private readonly List<IBannerViewModel> _waitingPrompts = new();

    // Runs from the last answer to a prompt. The CLI often asks the next
    // question only after the answered tool has run, so a new prompt can come
    // up under the pointer a few milliseconds after the click. UI thread only.
    private System.Diagnostics.Stopwatch? _sinceLastAnswer;

    // Which Agent step each subagent step ran under, and the Agent steps'
    // titles, so a permission prompt can say which subagent asks. Kept after
    // the steps finish: a background subagent asks long after its Agent step
    // has closed. UI thread only.
    private readonly Dictionary<string, string> _stepParents = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _agentTitles = new(StringComparer.Ordinal);

    public ObservableCollection<ChatItemViewModel> Items { get; } = new();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    private string _inputText = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    [NotifyCanExecuteChangedFor(nameof(StopCommand))]
    [NotifyCanExecuteChangedFor(nameof(ReviewChangesCommand))]
    private bool _isBusy;

    private CancellationTokenSource? _sendCts;

    /// <summary>
    /// The CLI's guess at the next prompt, shown in grey in the empty input
    /// box until a turn starts. Tab copies it into the box. Null when the CLI
    /// made none.
    /// </summary>
    [ObservableProperty]
    private string? _promptSuggestion;

    [ObservableProperty]
    private string _sessionTitle = "New Session";

    /// <summary>
    /// True when <see cref="SessionTitle"/> was typed by the user in the
    /// session list. The title generated from the first message is then
    /// skipped so the manual name survives.
    /// </summary>
    public bool HasCustomTitle { get; set; }

    // Realtime activity indicator: the tool window caption carries an animated
    // prefix describing what the session is doing. Host bindings (e.g. the VS
    // tool window caption) should use DisplayTitle; SessionTitle stays plain
    // for the session list entry so the sidebar doesn't flicker.
    //
    // One animation runs at a time — whichever TitleAnimations maps the current
    // Activity to — so the tick counter only ever serves that one and is reset
    // on every transition. Animations therefore never have to be kept in phase
    // with each other, and adding one is an entry in the table below.

    /// <summary>
    /// One caption animation. Frames must be equal width and carry their own
    /// trailing space: the caption is a plain string with no way to hide a
    /// glyph, so a narrower frame shifts the title text every time it shows.
    /// </summary>
    /// <param name="Frames">Glyphs to cycle through, in order.</param>
    /// <param name="TicksPerFrame">Timer ticks each frame is held for.</param>
    /// <param name="DurationTicks">
    /// Ticks before the animation stops on its own, for states that are
    /// transient rather than held. Null loops until the state changes.
    /// </param>
    private sealed record TitleAnimation(string[] Frames, int TicksPerFrame, int? DurationTicks = null)
    {
        /// <summary>Ticks for one full pass through <see cref="Frames"/>.</summary>
        public int CycleTicks => Frames.Length * TicksPerFrame;

        public string FrameAt(int tick) => Frames[(tick / TicksPerFrame) % Frames.Length];

        public bool HasExpired(int tick) => DurationTicks is int d && tick >= d;
    }

    private static readonly string[] SpinnerFrames =
        { "⠋ ", "⠙ ", "⠹ ", "⠸ ", "⠼ ", "⠴ ", "⠦ ", "⠧ ", "⠇ ", "⠏ " };

    // Two hand glyphs rather than a hand alternating with blank, for the
    // equal-width reason above. The trailing U+FE0F on the raised hand forces
    // emoji presentation — its text-presentation fallback is narrower.
    private static readonly string[] AwaitingFrames = { "👋 ", "✋️ " };

    // Shown in place of the hand when AnimateTitleWhileWaiting is off. Unlike
    // Busy, AwaitingUser exists to make a backgrounded window visibly blocked
    // on the user — turning the animation off should stop the motion, not
    // remove the signal, so this keeps the pre-animation "? " prefix as a
    // static fallback rather than falling through to no prefix at all.
    private const string AwaitingStaticPrefix = "? ";

    // Sparkle pulse for a turn that just finished. It and the status bar flash
    // clear together the moment the window is looked at (see NotifySessionSeen),
    // the same way the waiting hand clears when the banner it represents gets
    // resolved.
    private static readonly string[] CompletedFrames = { "✨ ", "⭐ " };

    // The Completed cue when ShowCompletedIndicator is on but the animation is
    // off — the same arrangement as AwaitingStaticPrefix, except the switch
    // that silences it entirely is its own rather than the animation's. Its own
    // glyph rather than a frozen CompletedFrames entry, for the same reason the
    // waiting fallback is a "?" and not a frozen hand: standing still, a mark
    // that means "finished" reads better than one that only meant motion.
    private const string CompletedStaticPrefix = "✔ ";

    // The timer ticks at spinner speed, so anything slower asks for a larger
    // TicksPerFrame rather than its own timer. The hand at 4 lands near 0.5s,
    // which reads as a wave instead of a strobe.
    private static readonly IReadOnlyDictionary<SessionActivity, TitleAnimation> TitleAnimations =
        new Dictionary<SessionActivity, TitleAnimation>
        {
            [SessionActivity.Busy] = new(SpinnerFrames, TicksPerFrame: 1),
            [SessionActivity.AwaitingUser] = new(AwaitingFrames, TicksPerFrame: 4),
            [SessionActivity.Completed] = new(CompletedFrames, TicksPerFrame: 4),
        };

    private int _tick;
    private SessionActivity _lastActivity = SessionActivity.Idle;

    /// <summary>
    /// Title of a session whose first message is an image with no text, until
    /// a message with text gives the title model something to summarize.
    /// </summary>
    private const string PastedImageTitle = "Pasted image";

    private System.Windows.Threading.DispatcherTimer? _activityTimer;

    // Set when a turn ends unwatched, and cleared the instant the window is
    // looked at. A separate flag rather than folding into Activity's other
    // inputs because, unlike Busy/IsAwaitingUser, nothing about the
    // chat service's state says "seen" — only the UI knows that.
    private bool _turnUnseen;

    /// <summary>
    /// Whether the user is looking at this session right now. Maintained by
    /// the host, which is the only thing that can see focus; a turn that ends
    /// while this is true never arms the Completed indicator, because there is
    /// nobody to call back to a window they are already in. For the same
    /// reason neither the status bar nor the caption moves for a question while
    /// this is true.
    /// </summary>
    public bool IsSessionFocused
    {
        get => _isSessionFocused;
        set
        {
            if (_isSessionFocused == value) return;
            _isSessionFocused = value;
            // Refreshes the flash, the caption and the timer behind it.
            UpdateActivityIndicator();
            if (value) OnFocusedForConflicts();
        }
    }

    private bool _isSessionFocused;

    [ObservableProperty]
    private string _displayTitle = "New Session";

    /// <summary>
    /// What the AI is doing right now, shown in the bar under the chat: the
    /// step in flight. A long task reports itself here rather than by filling
    /// the transcript. How long the turn has been running is in
    /// <see cref="BusyElapsed"/>, so the bar can show it as its own element.
    /// </summary>
    [ObservableProperty]
    private string _busyStatus = "Thinking...";

    /// <summary>Time since the turn started ("45s", "2m 5s"); empty outside a turn.</summary>
    [ObservableProperty]
    private string _busyElapsed = "";

    /// <summary>
    /// When the current turn started. The bar counts from here, not from the
    /// start of the step, so the number answers "how long have I been waiting".
    /// </summary>
    private DateTime? _turnStartedUtc;

    /// <summary>
    /// Title of the step in flight, or null between steps. Held with the id
    /// that set it so a step completing out of order cannot blank the label
    /// belonging to its successor.
    /// </summary>
    private string? _currentStep;
    private string? _currentStepId;

    /// <summary>
    /// The user is being waited on exactly while a banner is on screen. Read
    /// from the banner rather than counted: a counter has to be decremented on
    /// every path that takes a banner down — answered, cancelled by Stop, the
    /// handler throwing, one banner replacing another — and a single missed
    /// decrement leaves the session claiming it waits for an answer the user
    /// has already given.
    /// </summary>
    private bool IsAwaitingUser => ActiveBanner is not null;

    public SessionActivity Activity =>
        IsAwaitingUser ? SessionActivity.AwaitingUser :
        IsBusy ? SessionActivity.Busy :
        _turnUnseen ? SessionActivity.Completed :
        SessionActivity.Idle;

    /// <summary>
    /// Called by the host when the user gives the chat window their attention —
    /// focus landing inside it, or a click anywhere in it. Clears a pending
    /// Completed indicator: the caption prefix and the flash both key off
    /// <see cref="Activity"/>, so this is the one place that needs to know
    /// what "seen" means. Idempotent, since the host raises it far more often
    /// than there is an indicator to clear.
    /// </summary>
    public void NotifySessionSeen()
    {
        if (!_turnUnseen) return;
        _turnUnseen = false;
        UpdateActivityIndicator();
        SessionSeen?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// The user looked at a turn that ended unseen. Raised also while the next
    /// turn runs, when <see cref="Activity"/> stays Busy and does not change.
    /// </summary>
    public event EventHandler? SessionSeen;

    /// <summary>
    /// The animation for the current state, or null when the state has none or
    /// the user has switched it off.
    /// </summary>
    private TitleAnimation? CurrentAnimation =>
        TitleAnimations.TryGetValue(Activity, out var animation) && IsAnimationEnabled(Activity)
            ? animation
            : null;

    private bool IsAnimationEnabled(SessionActivity activity) => activity switch
    {
        SessionActivity.Busy => _options.AnimateTitleWhileBusy,
        SessionActivity.AwaitingUser => IsWaitingAnimated,
        // The marker switch gates both forms, so turning it off stops the timer
        // rather than leaving it running against a prefix nothing will show.
        SessionActivity.Completed => IsDoneShown && _options.ShowCompletedIndicator && _options.AnimateTitleWhenComplete,
        _ => false
    };

    /// <summary>
    /// Whether an unseen turn is shown as done: the Completed marker in the
    /// caption and the flash of the status bar. Not while tasks the turn
    /// started still run. When the last one ends, the CLI starts a turn of its
    /// own to report it, and that turn's end shows it. The end of the task list
    /// does not refresh the caption, because that turn begins only seconds
    /// after it.
    /// </summary>
    private bool IsDoneShown => Activity == SessionActivity.Completed && !HasBackgroundTasks;

    /// <summary>
    /// The prefix for a state whose animation is switched off but which still
    /// has something to say. Everything the caption can show for a state is
    /// either here or in <see cref="TitleAnimations"/>.
    /// </summary>
    private string StaticPrefix => Activity switch
    {
        SessionActivity.AwaitingUser when !IsWaitingAnimated => AwaitingStaticPrefix,
        SessionActivity.Completed when IsDoneShown && _options.ShowCompletedIndicator => CompletedStaticPrefix,
        _ => ""
    };

    /// <summary>
    /// The waiting hand moves only while the user is elsewhere. While they are
    /// answering in the session, the motion only distracts; the caption keeps
    /// the static "? " so the tab still reads as waiting.
    /// </summary>
    private bool IsWaitingAnimated => _options.AnimateTitleWhileWaiting && !IsSessionFocused;

    /// <summary>
    /// Pushes Tools → Options → Appearance changes into an already-open session.
    /// <see cref="_options"/> is a private copy captured when the session's tool
    /// window was created, so without this a toggle only takes effect on the
    /// next session opened rather than the one currently on screen.
    /// </summary>
    public void ApplyAppearanceOptions(
        bool animateTitleWhileBusy,
        bool animateTitleWhileWaiting,
        bool flashStatusBarWhileWaiting,
        bool showCompletedIndicator,
        bool animateTitleWhenComplete,
        bool flashStatusBarWhenComplete)
    {
        _options.AnimateTitleWhileBusy = animateTitleWhileBusy;
        _options.AnimateTitleWhileWaiting = animateTitleWhileWaiting;
        _options.FlashStatusBarWhileWaiting = flashStatusBarWhileWaiting;
        _options.ShowCompletedIndicator = showCompletedIndicator;
        _options.AnimateTitleWhenComplete = animateTitleWhenComplete;
        _options.FlashStatusBarWhenComplete = flashStatusBarWhenComplete;
        UpdateActivityIndicator();
    }

    /// <summary>Text for the indicator strip under the chat input; empty hides it.</summary>
    // While a turn runs, BusyStatus already covers both Busy and a banner being
    // up (step or "Waiting for you"); the elapsed time is in StatusElapsed.
    // After the turn, tasks it started can still run; the CLI starts a new turn
    // when they finish, so the session is not done yet.
    public string StatusText => Activity switch
    {
        _ when IsBusy => BusyStatus,
        SessionActivity.AwaitingUser => "Waiting for input…",
        _ when HasBackgroundTasks => "Running in background",
        SessionActivity.Completed => "Done",
        _ => ""
    };

    /// <summary>
    /// The elapsed time shown after <see cref="StatusText"/>, apart from it, so
    /// the step can end in an ellipsis while the time stays. Empty outside a turn.
    /// </summary>
    public string StatusElapsed => IsBusy ? BusyElapsed : "";

    /// <summary>
    /// Whether Claude works without waiting for the user: a turn in flight, or
    /// background tasks after it. ChatSessionControl moves the dots before
    /// <see cref="StatusText"/> while this is true.
    /// </summary>
    public bool IsWorking => Activity switch
    {
        SessionActivity.Busy => true,
        SessionActivity.AwaitingUser => false,
        _ => HasBackgroundTasks
    };

    /// <summary>
    /// Whether the status bar should be pulsing. Bound by ChatSessionControl.xaml.
    /// The flash calls the user back to the session; while they are typing an
    /// answer in it, the flash only distracts. It comes back when focus leaves
    /// with the question still open.
    /// </summary>
    public bool IsFlashing =>
        (Activity == SessionActivity.AwaitingUser && _options.FlashStatusBarWhileWaiting && !IsSessionFocused)
        || (IsDoneShown && _options.FlashStatusBarWhenComplete);

    partial void OnBusyStatusChanged(string value)
    {
        OnPropertyChanged(nameof(StatusText));
        UpdateSessionInfoActivity();
    }

    partial void OnBusyElapsedChanged(string value)
    {
        OnPropertyChanged(nameof(StatusElapsed));
        UpdateSessionInfoActivity();
    }

    partial void OnIsBusyChanged(bool value)
    {
        // Every turn end counts, not just clean ones and not just turns the
        // user sent — Stop, an error and a turn the CLI starts on its own all
        // still leave the window worth glancing back at. Unless the user is
        // already in it, in which case they have just watched the turn end and
        // there is nothing left to announce.
        if (!value) _turnUnseen = !IsSessionFocused;

        // Both the elapsed count and the step label belong to one turn.
        _turnStartedUtc = value ? DateTime.UtcNow : null;
        _currentStep = null;
        _currentStepId = null;
        UpdateActivityIndicator();

        // A suggestion answers the turn before; the next turn makes it stale.
        if (value) PromptSuggestion = null;

        OnBusyChangedForConflicts(value);
    }

    partial void OnActiveBannerChanged(IBannerViewModel? value) => UpdateActivityIndicator();

    partial void OnSessionTitleChanged(string value) => UpdateDisplayTitle();

    private void UpdateActivityIndicator()
    {
        // Activity and everything derived from it are computed, so they have to
        // be notified by hand for ChatSessionControl.xaml to see the change.
        OnPropertyChanged(nameof(Activity));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusElapsed));
        OnPropertyChanged(nameof(IsFlashing));
        OnPropertyChanged(nameof(IsWorking));

        // Only on a real transition: this runs on every permission request and
        // every resolve, and restarting the tick each time would visibly reset
        // the spinner mid-turn.
        if (Activity != _lastActivity)
        {
            _lastActivity = Activity;
            _tick = 0;
        }

        // IsBusy as well as the animation: the elapsed clock has to keep running
        // while a permission or question banner is up, and when the user has
        // switched the busy spinner off.
        if (IsBusy || CurrentAnimation is not null)
        {
            EnsureActivityTimer();
            if (!_activityTimer!.IsEnabled) _activityTimer.Start();
        }
        else
        {
            _activityTimer?.Stop();
        }
        UpdateDisplayTitle();
        UpdateBusyStatus();
        UpdateSessionInfoActivity();
    }

    partial void OnHasBackgroundTasksChanged(bool value) => UpdateSessionInfoActivity();

    /// <summary>
    /// Copies the state to the session list row, so a session in a hidden
    /// window still shows whether it works or waits. The row's name stays
    /// plain; only its second line follows the bar under the chat.
    /// </summary>
    private void UpdateSessionInfoActivity()
    {
        if (SessionInfo is null) return;

        SessionInfo.Activity = Activity;
        SessionInfo.HasBackgroundTasks = HasBackgroundTasks;
        SessionInfo.ActivityStatus = Activity switch
        {
            // Completed is a finished turn the user has not looked at yet; the
            // row has nothing of its own to say about it.
            SessionActivity.Idle or SessionActivity.Completed
                => HasBackgroundTasks ? "Running in background" : string.Empty,
            // A login banner can come up outside a turn, where BusyStatus
            // would still read "Thinking...".
            SessionActivity.AwaitingUser when !IsBusy => "Waiting for you",
            _ => BusyStatus
        };
        // The time goes with the step: only while the row shows BusyStatus.
        SessionInfo.ActivityElapsed = IsBusy ? BusyElapsed : string.Empty;
    }

    private void EnsureActivityTimer()
    {
        if (_activityTimer != null) return;
        var dispatcher = Application.Current?.Dispatcher
            ?? System.Windows.Threading.Dispatcher.CurrentDispatcher;
        _activityTimer = new System.Windows.Threading.DispatcherTimer(
            System.Windows.Threading.DispatcherPriority.Normal, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(120)
        };
        _activityTimer.Tick += (_, _) =>
        {
            var animation = CurrentAnimation;
            if (animation is not null)
            {
                // A held animation wraps so the counter stays bounded; a transient
                // one must keep counting up or it can never reach its duration.
                _tick = animation.DurationTicks is null
                    ? (_tick + 1) % animation.CycleTicks
                    : _tick + 1;
            }

            // Kept running while busy so the elapsed clock under the chat ticks on.
            if (!IsBusy && (animation is null || animation.HasExpired(_tick)))
                _activityTimer!.Stop();

            UpdateDisplayTitle();
            UpdateBusyStatus();
        };
    }

    /// <summary>
    /// Rebuilds the line under the chat. Called on every spinner tick; the
    /// text only changes once a second, and the generated setter drops a write
    /// that would not change anything, so the binding is not woken for nothing.
    /// </summary>
    private void UpdateBusyStatus()
    {
        if (!IsBusy)
        {
            BusyStatus = "Thinking...";
            BusyElapsed = "";
            return;
        }

        BusyStatus = IsAwaitingUser
            ? "Waiting for you"
            : _currentStep ?? "Thinking...";

        BusyElapsed = _turnStartedUtc is null
            ? ""
            : FormatElapsed(DateTime.UtcNow - _turnStartedUtc.Value);
    }

    /// <summary>
    /// Seconds up to a minute, then minutes and seconds — a bare "384s" stops
    /// meaning anything once a task has been running for a while.
    /// </summary>
    private static string FormatElapsed(TimeSpan elapsed)
    {
        var total = (int)elapsed.TotalSeconds;
        if (total < 0) total = 0;
        return total < 60 ? $"{total}s" : $"{total / 60}m {total % 60}s";
    }

    private void UpdateDisplayTitle()
    {
        var animation = CurrentAnimation;
        var prefix = animation is not null && !animation.HasExpired(_tick)
            ? animation.FrameAt(_tick)
            : StaticPrefix;
        DisplayTitle = prefix + SessionTitle;
    }

    public string WorkingDirectory { get; }

    /// <summary>
    /// The <see cref="SessionInfo"/> entry in the session list that owns this view model.
    /// When set, cost is updated on the entry after each completed message exchange,
    /// and the entry follows <see cref="Activity"/>.
    /// </summary>
    public SessionInfo? SessionInfo
    {
        get => _sessionInfo;
        set
        {
            _sessionInfo = value;
            UpdateSessionInfoActivity();
        }
    }

    private SessionInfo? _sessionInfo;

    public event Action? ScrollRequested;

    // Events for single-WebView rendering
    public event Action<string, ChatItemType, ChatMessageData>? MessageAdded;
    public event Action<string, string>? MessageContentUpdated;
    public event Action<string, OutputItemStatus, string>? MessageStatusUpdated;
    public event Action<string, string, OutputBodyMode>? MessageBodySet;

    /// <summary>The images a completed tool step returned, as data URIs.</summary>
    public event Action<string, List<string>>? MessageImagesSet;
    public event Action<string, BackgroundStepState, string?>? MessageBackgroundStateSet;
    public event Action<string>? MessageCompleted;
    public event Action? AllCleared;

    /// <summary>
    /// Raised once the turn is over, so the view can stop presenting the last
    /// run of steps as still in flight.
    /// </summary>
    public event Action? TurnEnded;

    /// <summary>
    /// Raised when the user sends a message and the session was not busy yet.
    /// A message queued behind a running turn does not raise it again. Turns
    /// the CLI starts on its own (a scheduled check, a background task) do not
    /// raise it either.
    /// </summary>
    public event Action? TurnStarted;
    public event Action<IEnumerable<ChatMessageData>>? MessagesRestored;

    /// <summary>
    /// The banner currently shown above the input box (permission prompt,
    /// AskUserQuestion card, or login prompt). The host's ContentControl
    /// binds to this; concrete type is selected by DataTemplate. Null when
    /// no banner is active.
    /// </summary>
    [ObservableProperty]
    private IBannerViewModel? _activeBanner;

    /// <summary>
    /// The notice that the solution's AGENTS.md is not loaded. Shown beside
    /// <see cref="ActiveBanner"/>, not in its place: it does not wait for an
    /// answer. Null when not shown.
    /// </summary>
    [ObservableProperty]
    private SharedInstructionsBannerViewModel? _instructionsBanner;

    private readonly IPermissionBroker? _permissionBroker;
    private readonly IUserQuestionBroker? _questionBroker;
    private readonly ILogger _logger;

    /// <summary>
    /// Standalone constructor for use without a chat service (e.g. before service is wired up).
    /// </summary>
    public ChatSessionViewModel(string workingDirectory = "")
    {
        _options = new VsAgenticOptions { WorkingDirectory = workingDirectory };
        WorkingDirectory = workingDirectory;
        _logger = NullLogger.Instance;
    }

    public ChatSessionViewModel(IChatService chatService, OutputListener outputListener, IOptions<VsAgenticOptions> options)
        : this(chatService, outputListener, options, permissionBroker: null, questionBroker: null, logger: null)
    {
    }

    public ChatSessionViewModel(
        IChatService chatService,
        OutputListener outputListener,
        IOptions<VsAgenticOptions> options,
        IPermissionBroker? permissionBroker,
        IUserQuestionBroker? questionBroker,
        ILogger<ChatSessionViewModel>? logger = null)
    {
        _chatService = chatService;
        _options = options.Value;
        WorkingDirectory = _options.WorkingDirectory;
        _logger = (ILogger?)logger ?? NullLogger.Instance;

        outputListener.StepStarted += OnStepStarted;
        outputListener.StepUpdated += OnStepUpdated;
        outputListener.StepCompleted += OnStepCompleted;

        _permissionBroker = permissionBroker;
        _questionBroker = questionBroker;

        if (_permissionBroker is not null)
        {
            _permissionBroker.PermissionRequested += OnPermissionBrokerRequested;
            _permissionBroker.PendingCancelled += OnPermissionCancelled;
            _permissionBroker.PendingWithdrawn += OnPermissionWithdrawn;
        }
        if (_questionBroker is not null)
        {
            _questionBroker.QuestionRequested += OnQuestionBrokerRequested;
            _questionBroker.PendingCancelled += OnQuestionCancelled;
            _questionBroker.PendingWithdrawn += OnQuestionWithdrawn;
        }

        chatService.LoginRequired += OnChatServiceLoginRequired;
        chatService.UnsolicitedTurnStarted += OnUnsolicitedTurnStarted;
        chatService.UnsolicitedTurnCompleted += OnUnsolicitedTurnCompleted;
        chatService.BackgroundTasksChanged += OnChatServiceBackgroundTasksChanged;
        chatService.MessageStarted += OnChatServiceMessageStarted;
        chatService.StepBackgroundStateChanged += OnChatServiceStepBackgroundStateChanged;
        chatService.StepCanMoveToBackground += OnChatServiceStepCanMoveToBackground;
        chatService.StepFileChanged += OnChatServiceStepFileChanged;
        chatService.PromptSuggested += OnChatServicePromptSuggested;
        chatService.TaskProgressSummary += OnChatServiceTaskProgressSummary;
        if (chatService is ISharedInstructions sharedInstructions)
            sharedInstructions.SharedInstructionsNotLoaded += OnSharedInstructionsNotLoaded;

        InitializeUsage(chatService, options.Value);
        InitializeSlashCommands();
        InitializePermissionMode(chatService);
        InitializeConflicts();
    }

    // The CLI sends the suggestion a few seconds after the turn ends. A user
    // who sent the next message in the meantime has started a new turn, and
    // the suggestion no longer fits it.
    private void OnChatServicePromptSuggested(string suggestion) =>
        Dispatch(() =>
        {
            if (!IsBusy) PromptSuggestion = suggestion;
        });

    /// <summary>
    /// Hides the suggested prompt. The CLI sends a new one after the next
    /// turn. Returns false when there was none to hide.
    /// </summary>
    public bool DismissPromptSuggestion()
    {
        if (PromptSuggestion is null) return false;
        PromptSuggestion = null;
        return true;
    }

    // True while a turn the CLI started on its own is running. It holds the
    // session busy like a sent message does, so Send stays off and Stop works.
    // A line from a running Monitor does not: one turn per line would set the
    // session working and done again for each, while the Monitor's task, with
    // its own Stop, already shows the session working. A message sent then
    // waits in the strip like one sent while busy.
    //
    // Such a turn can start while SendAsync is still closing the turn before
    // it (the service already has that turn's result). Whichever of the two
    // ends last clears IsBusy and ends the turn in the view.
    private bool _inUnsolicitedTurn;

    private void OnUnsolicitedTurnStarted(UnsolicitedTurn turn)
    {
        Dispatch(() =>
        {
            _inUnsolicitedTurn = true;
            var quiet = turn.TaskRuns && _chatService?.CanQueueMessages == true;
            if (!quiet) IsBusy = true;

            // The previous turn's held-back card is saved before this turn's
            // mark, or a reopened session shows it under this turn.
            FlushTurnMarker();

            switch (turn.Source)
            {
                case UnsolicitedTurnSource.ScheduledCheck:
                    AddUnsolicitedTurnMark(ScheduledCheckTool, "Scheduled check");
                    break;
                case UnsolicitedTurnSource.BackgroundTask:
                    AddUnsolicitedTurnMark(BackgroundUpdateTool, BackgroundUpdateLabel(turn), turn.EndedStepId);
                    break;
            }
        });
    }

    /// <summary>Tool name of the notice that opens a scheduled check.</summary>
    public const string ScheduledCheckTool = "ScheduledCheck";

    /// <summary>
    /// Tool name of the notice that opens a turn a background task started:
    /// a line from a Monitor, or the end of a task.
    /// </summary>
    public const string BackgroundUpdateTool = "BackgroundUpdate";

    private const int MaxTaskLabelLength = 80;

    private static string BackgroundUpdateLabel(UnsolicitedTurn turn)
    {
        var kind = turn.IsMonitor ? "Monitor" : "Background task";
        var description = turn.TaskDescription?.Trim();
        if (string.IsNullOrEmpty(description)) return kind;
        if (description!.Length > MaxTaskLabelLength)
            description = description.Substring(0, MaxTaskLabelLength - 1).TrimEnd() + "…";
        return kind + " · " + description;
    }

    // Opens a turn the CLI started on its own for a check the model scheduled
    // (CronCreate, /loop) or for a background task. The web view folds
    // consecutive turns with the same label into one block, with this notice
    // as the boundary between them; it is saved, so a reopened session folds
    // them the same way. The title is the time of the turn.
    //
    // For a turn the end of a task started, the mark names the task's step,
    // as the line for the end of the task does; the web view then shows the
    // two as one line.
    private void AddUnsolicitedTurnMark(string toolName, string text, string? endedStepId = null)
    {
        var id = $"check-{Guid.NewGuid():N}";
        var time = DateTime.Now.ToString("HH:mm");
        Items.Add(new ChatItemViewModel
        {
            Type = ChatItemType.Notice,
            ToolName = toolName,
            Title = time,
            Content = text,
            Status = OutputItemStatus.Info,
            IsStreaming = false
        });
        MessageAdded?.Invoke(id, ChatItemType.Notice, new ChatMessageData
        {
            Id = id,
            Type = ChatItemType.Notice.ToString(),
            ToolName = toolName,
            Title = time,
            Content = text,
            Status = OutputItemStatus.Info.ToString(),
            TaskStepId = endedStepId
        });
        RequestScroll();

        PersistMessageFireAndForget(new PersistedMessage
        {
            ItemType = ChatItemType.Notice.ToString(),
            ToolName = toolName,
            Title = time,
            Content = text,
            StatusText = OutputItemStatus.Info.ToString(),
            TaskStepId = endedStepId,
            CreatedUtc = DateTime.UtcNow
        });
    }

    private void OnUnsolicitedTurnCompleted()
    {
        Dispatch(() =>
        {
            if (!_inUnsolicitedTurn) return;
            _inUnsolicitedTurn = false;
            OnExchangeCompleted();

            // A sent message still holds the session; SendAsync ends the turn.
            if (_sendCts is not null) return;

            IsBusy = false;
            AddTurnChangesCard();
            PinQuestionOfLastAnswer();
            TurnEnded?.Invoke();
            RequestScroll();
        });
    }

    private void OnExchangeCompleted()
    {
        // Persist conversation history after each completed exchange
        PersistConversationHistoryFireAndForget();

        // Refresh cost and last activity in the session list
        if (_chatService is not null && SessionInfo is not null)
        {
            SessionInfo.SessionCost = _chatService.GetSessionCost();
            SessionInfo.LastActivity = DateTime.Now;
        }
    }

    // The step id is the id the transcript already knows the step by, so the
    // mark goes straight to the web view. It is not saved: a reopened session
    // shows the step without it.
    //
    // When the work ends, a notice line with the outcome is added as well. The
    // step may sit folded away, or far up the transcript; the notice lands
    // where the user is reading, just above the answer the CLI wakes up to
    // give. Unlike the mark it is saved with the session.
    //
    // A shell command's notice also carries the file the CLI wrote its output
    // to, so the user can open the whole of it.
    private void OnChatServiceStepBackgroundStateChanged(string stepId, BackgroundStepState state, string? summary, string? outputFile)
    {
        Dispatch(() =>
        {
            MessageBackgroundStateSet?.Invoke(stepId, state, summary);
            if (state != BackgroundStepState.Running)
                AddNotice(state, string.IsNullOrWhiteSpace(summary) ? $"Background command {state.ToString().ToLowerInvariant()}." : summary!, outputFile, stepId);
        });
    }

    /// <summary>
    /// Raised when a running step can be moved to the background. The view
    /// offers it on the step; the argument is the step id.
    /// </summary>
    public event Action<string>? MessageCanMoveToBackground;

    private void OnChatServiceStepCanMoveToBackground(string stepId) =>
        Dispatch(() => MessageCanMoveToBackground?.Invoke(stepId));

    /// <summary>
    /// Raised with what a running subagent is doing now, for its Agent step.
    /// Arguments: the step id and the summary. Not saved: the line is only
    /// true while the subagent runs.
    /// </summary>
    public event Action<string, string>? MessageProgressSummarySet;

    // The same line goes on the Agent step and, for a subagent in the
    // background, on its row of the background tasks strip.
    private void OnChatServiceTaskProgressSummary(string taskId, string stepId, string summary)
    {
        Dispatch(() =>
        {
            MessageProgressSummarySet?.Invoke(stepId, summary);
            foreach (var row in BackgroundTaskItems)
                if (row.Id == taskId) row.Summary = summary;
        });
    }

    /// <summary>
    /// Moves a running step's command or subagent to the background. Called
    /// from the step's button in the transcript.
    /// </summary>
    public async Task MoveStepToBackgroundAsync(string stepId)
    {
        if (_chatService is null) return;
        try { await _chatService.MoveStepToBackgroundAsync(stepId); }
        catch (Exception ex) { _logger.LogWarning(ex, "[VM] Could not move step {Id} to the background", stepId); }
    }

    // ── File changes ──────────────────────────────────────────────────────
    // What Claude's Edit, MultiEdit and Write calls did to files, by step id,
    // for the step's Diff button. Restored steps are keyed by their restore id.
    // Touched on the UI thread only.
    private readonly Dictionary<string, FileChange> _fileChanges = new(StringComparer.Ordinal);

    // Steps whose change still holds the whole file before and after, oldest
    // first, and the characters they hold together. Past the limit the oldest
    // drop the whole file and show the changed parts only, so a long session
    // does not keep every version of every file it edited.
    private readonly Queue<string> _fullTextSteps = new();
    private long _fullTextChars;
    private const long MaxFullTextChars = 16L * 1024 * 1024;

    /// <summary>
    /// Raised when a step gets a file change. The arguments are the step id
    /// and, when there is no diff to show, a short summary to show instead.
    /// </summary>
    public event Action<string, string?>? MessageFileChangeSet;

    /// <summary>
    /// Raised when the user asks to see a diff, from a step or from the
    /// permission banner. The host opens it in its diff viewer.
    /// </summary>
    public event Action<FileDiffContent>? FileDiffRequested;

    private void OnChatServiceStepFileChanged(string stepId, FileChange change)
    {
        Dispatch(() =>
        {
            _fileChanges[stepId] = change;
            if (!_turnFileSteps.Contains(stepId)) _turnFileSteps.Add(stepId);
            KeepFullText(stepId, change);
            MessageFileChangeSet?.Invoke(stepId, FileChanges.Summary(change));

            // A step still open saves the change when it completes. One that
            // is closed was saved without it: when Claude makes several calls
            // in one message and the first waits for permission, the CLI
            // starts them all, and each closes the step before it.
            if (!_activeItems.ContainsKey(stepId))
                PersistStepFileChangeFireAndForget(stepId, change);
        });
    }

    /// <summary>
    /// Opens the diff of a step's file change. Called from the step's button
    /// in the transcript.
    /// </summary>
    public void OpenStepDiff(string stepId)
    {
        if (!_fileChanges.TryGetValue(stepId, out var change)) return;
        if (FileChanges.ForStep(change) is { } diff)
            FileDiffRequested?.Invoke(diff);
    }

    // ── Card of the turn's file changes ───────────────────────────────────
    // Steps of the running turn that changed a file, oldest first, including
    // a subagent's. When the turn ends they become one card below the answer.
    private readonly List<string> _turnFileSteps = new();

    // The files on each card, by card id, for the card's Diff buttons.
    private readonly Dictionary<string, List<TurnFileEntry>> _turnCards = new(StringComparer.Ordinal);

    /// <summary>
    /// Tool name of the notice that holds the card of the files a turn
    /// changed. Saved with the ids of the steps it covers only: a reopened
    /// session builds the card again from their saved file changes.
    /// </summary>
    public const string TurnChangesTool = "TurnChanges";

    // Called just before TurnEnded, on the UI thread.
    private void AddTurnChangesCard()
    {
        if (_turnFileSteps.Count == 0) return;
        var changes = new List<KeyValuePair<string, FileChange>>(_turnFileSteps.Count);
        foreach (var stepId in _turnFileSteps)
        {
            if (_fileChanges.TryGetValue(stepId, out var change))
                changes.Add(new KeyValuePair<string, FileChange>(stepId, change));
        }
        _turnFileSteps.Clear();

        var id = $"turnchanges-{Guid.NewGuid():N}";
        var card = BuildTurnCard(id, changes);
        if (card is null) return;
        var heading = TurnFileChanges.Heading(_turnCards[id].Count);

        Items.Add(new ChatItemViewModel
        {
            Type = ChatItemType.Notice,
            ToolName = TurnChangesTool,
            Content = heading,
            Status = OutputItemStatus.Info,
            IsStreaming = false
        });
        MessageAdded?.Invoke(id, ChatItemType.Notice, new ChatMessageData
        {
            Id = id,
            Type = ChatItemType.Notice.ToString(),
            ToolName = TurnChangesTool,
            Content = heading,
            Body = card,
            Status = OutputItemStatus.Info.ToString()
        });

        // The heading is what an older build shows in place of the card.
        var marker = new PersistedMessage
        {
            ItemType = ChatItemType.Notice.ToString(),
            ToolName = TurnChangesTool,
            Content = heading,
            StatusText = OutputItemStatus.Info.ToString(),
            TurnStepIds = changes.Select(c => c.Key).ToList(),
        };

        // The answer's text is saved when its item completes, and that can
        // come after the turn has ended: the service reports it from its own
        // thread. Saved before it, the card would come back above the answer
        // in a reopened session.
        // Its own steps too: a turn cut short (the chat closed, Stop) ends
        // with a step still open, which is saved when it completes.
        var cardSteps = new HashSet<string>(changes.Select(c => c.Key), StringComparer.Ordinal);
        TurnMarker.Hold(marker, _activeItems
            .Where(active => active.Value.Type == ChatItemType.Assistant || cardSteps.Contains(active.Key))
            .Select(active => active.Key)
            .ToList());
    }

    // The card's marker, until the answer items it waits for are saved.
    private HeldMessage? _turnMarker;
    private HeldMessage TurnMarker => _turnMarker ??= new HeldMessage(PersistMessageFireAndForget);

    private void FlushTurnMarker() => _turnMarker?.Flush();

    // Called after a completed item is saved.
    private void OnItemSaved(string id) => _turnMarker?.ItemSaved(id);

    /// <summary>
    /// Groups the changes by file, keeps the files for the card's buttons and
    /// returns what the web view draws, as JSON. Null when no change names a
    /// file.
    /// </summary>
    private string? BuildTurnCard(string cardId, List<KeyValuePair<string, FileChange>> changes)
    {
        var entries = TurnFileChanges.Group(changes);
        if (entries.Count == 0) return null;
        _turnCards[cardId] = entries;

        var files = new List<object>(entries.Count);
        foreach (var entry in entries)
        {
            files.Add(new
            {
                path = entry.FilePath,
                name = SafeFileName(entry.FilePath),
                added = entry.AddedLines,
                removed = entry.RemovedLines,
                created = entry.IsNewFile,
                edits = entry.StepIds.Count,
                canDiff = TurnFileChanges.CanDiff(ChangesOf(entry)),
            });
        }
        return System.Text.Json.JsonSerializer.Serialize(new { files });
    }

    private List<FileChange> ChangesOf(TurnFileEntry entry)
    {
        var list = new List<FileChange>(entry.StepIds.Count);
        foreach (var stepId in entry.StepIds)
        {
            if (_fileChanges.TryGetValue(stepId, out var change)) list.Add(change);
        }
        return list;
    }

    private static string SafeFileName(string path)
    {
        try { return System.IO.Path.GetFileName(path) is { Length: > 0 } name ? name : path; }
        catch (ArgumentException) { return path; }
    }

    /// <summary>
    /// Opens the diff of one file on a turn's card, over all the turn's
    /// changes to it. Called from the card's button in the transcript.
    /// </summary>
    public void OpenTurnFileDiff(string cardId, int index)
    {
        if (!_turnCards.TryGetValue(cardId, out var entries)) return;
        if (index < 0 || index >= entries.Count) return;
        if (TurnFileChanges.Diff(ChangesOf(entries[index])) is { } diff)
            FileDiffRequested?.Invoke(diff);
    }

    private void KeepFullText(string stepId, FileChange change)
    {
        if (change.FullTextLength == 0) return;
        _fullTextSteps.Enqueue(stepId);
        _fullTextChars += change.FullTextLength;

        // The newest change keeps its text even when it alone is over the
        // limit: it is the one the user is most likely to open.
        while (_fullTextChars > MaxFullTextChars && _fullTextSteps.Count > 1)
        {
            var oldestId = _fullTextSteps.Dequeue();
            if (!_fileChanges.TryGetValue(oldestId, out var oldest)) continue;
            _fullTextChars -= oldest.FullTextLength;
            oldest.Before = null;
            oldest.After = null;
            // Its hunks may have been too large to keep as well.
            if (FileChanges.Summary(oldest) is { } summary)
                MessageFileChangeSet?.Invoke(oldestId, summary);
            DropTurnDiffsOf(oldestId);
        }
    }

    /// <summary>
    /// Raised when a file on a turn's card can no longer be shown as a diff:
    /// the text it needs was dropped to keep memory in bounds. The arguments
    /// are the card id and the file's index on the card.
    /// </summary>
    public event Action<string, int>? TurnFileDiffGone;

    // The card was drawn with a Diff button for each file that could be
    // compared then. A step whose text is gone takes it from its file.
    private void DropTurnDiffsOf(string stepId)
    {
        foreach (var card in _turnCards)
        {
            for (var i = 0; i < card.Value.Count; i++)
            {
                if (card.Value[i].StepIds.Contains(stepId) && !TurnFileChanges.CanDiff(ChangesOf(card.Value[i])))
                    TurnFileDiffGone?.Invoke(card.Key, i);
            }
        }
    }

    private void AddNotice(BackgroundStepState state, string text, string? outputFile = null, string? taskStepId = null)
    {
        // The status picks the icon and color in the web view.
        var status = state switch
        {
            BackgroundStepState.Completed => OutputItemStatus.Success,
            BackgroundStepState.Failed => OutputItemStatus.Error,
            _ => OutputItemStatus.Info,
        };
        var id = $"notice-{Guid.NewGuid():N}";
        // When the task ended. The web view folds the line into the row of
        // the prompt, among steps that can span an hour; the time places it.
        var time = DateTime.Now.ToString("HH:mm");
        Items.Add(new ChatItemViewModel
        {
            Type = ChatItemType.Notice,
            Title = time,
            Content = text,
            // A notice has no body of its own; the web view shows this as a
            // link to the output.
            Body = outputFile,
            Status = status,
            IsStreaming = false
        });
        MessageAdded?.Invoke(id, ChatItemType.Notice, new ChatMessageData
        {
            Id = id,
            Type = ChatItemType.Notice.ToString(),
            Title = time,
            Content = text,
            Body = outputFile,
            Status = status.ToString(),
            TaskStepId = taskStepId
        });
        RequestScroll();

        PersistMessageFireAndForget(new PersistedMessage
        {
            ItemType = ChatItemType.Notice.ToString(),
            Title = time,
            Content = text,
            Body = outputFile,
            StatusText = status.ToString(),
            TaskStepId = taskStepId,
            CreatedUtc = DateTime.UtcNow
        });
    }

    // ── Background tasks ──────────────────────────────────────────────────
    // Commands and subagents the CLI runs in the background. They outlive the
    // turn that started them, so the strip above the input box is the only
    // place that shows they are still running, and where each can be stopped.

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(IsWorking))]
    private bool _hasBackgroundTasks;

    /// <summary>One row per running background task, in the CLI's order.</summary>
    public ObservableCollection<BackgroundTaskItemViewModel> BackgroundTaskItems { get; } = new();

    private void OnChatServiceBackgroundTasksChanged(IReadOnlyList<BackgroundTask> tasks)
    {
        Dispatch(() =>
        {
            // The CLI sends the whole list each time. Rows of tasks that are
            // still running are kept, so a Stop already pressed stays pressed.
            var kept = BackgroundTaskItems.ToDictionary(i => i.Id, StringComparer.Ordinal);
            BackgroundTaskItems.Clear();
            foreach (var task in tasks)
            {
                BackgroundTaskItems.Add(kept.TryGetValue(task.Id, out var row)
                    ? row
                    : new BackgroundTaskItemViewModel(task, _chatService!, _logger));
            }
            HasBackgroundTasks = tasks.Count > 0;
        });
    }

    private void OnChatServiceLoginRequired(string? errorMessage)
    {
        Dispatch(() =>
        {
            ActiveBanner = new LoginBannerViewModel(errorMessage, () =>
            {
                ActiveBanner = null;
                _chatService?.LaunchLogin();
            });
        });
    }

    private void OnSharedInstructionsNotLoaded(SharedInstructionsNotLoaded notice)
    {
        if (_chatService is not ISharedInstructions shared) return;
        var path = notice.Path;

        Dispatch(() =>
        {
            SharedInstructionsBannerViewModel? banner = null;
            banner = new SharedInstructionsBannerViewModel(
                AgentName,
                notice.CannotLoad,
                onImport: () => _ = ImportSharedInstructionsAsync(shared, path, banner!),
                onDismiss: () =>
                {
                    if (ReferenceEquals(InstructionsBanner, banner)) InstructionsBanner = null;
                });
            InstructionsBanner = banner;
        });
    }

    private async Task ImportSharedInstructionsAsync(ISharedInstructions shared, string path, SharedInstructionsBannerViewModel banner)
    {
        string notice;
        try
        {
            var changed = await shared.LoadSharedInstructionsAsync(path);
            notice = $"_`{changed}` now imports `{System.IO.Path.GetFileName(path)}`. {AgentName} reads it from your next message._";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Importing {File} failed", path);
            notice = $"_Could not import `{System.IO.Path.GetFileName(path)}`: {ex.Message}_";
        }

        Dispatch(() =>
        {
            if (ReferenceEquals(InstructionsBanner, banner)) InstructionsBanner = null;
            AddNotice(notice, "instructions");
        });
    }

    /// <summary>The agent's name in text the user reads.</summary>
    private const string AgentName = "Claude";

    private void OnPermissionBrokerRequested(PermissionRequest request)
    {
        // Only the tool input is looked at here. The file is read when the
        // user asks for the diff, so the diff matches the file at that moment
        // and nothing slows down the banner.
        var canViewDiff = FileChanges.EditedFilePath(request.ToolName, request.Input) is not null;

        Dispatch(() =>
        {
            PermissionBannerViewModel? banner = null;
            try
            {
                _logger.LogInformation(
                    "[VM] Permission prompt requested (id={Id}, tool={Tool}, toolUseId={ToolUseId})",
                    request.Id, request.ToolName, request.ToolUseId);
                void OnResolved(PermissionDecision decision)
                {
                    Dispatch(() => ShowNextPromptAfter(banner));
                    _permissionBroker?.Resolve(request.Id, decision);
                }

                // A plan gets its own answers; the plan itself is the card in
                // the transcript. A plan edits no file, so it has no diff.
                banner = request.ToolName == Services.ClaudeCli.ClaudeCliChatService.PlanToolName
                    ? new PlanBannerViewModel(request, OnResolved)
                    : new PermissionBannerViewModel(request, OnResolved,
                        canViewDiff ? () => OpenProposedDiffAsync(request, () => banner?.IsAnswered != true) : null,
                        WorkingDirectory);
                banner.AskedBy = FindAskingSubagent(request.ToolUseId);
                ShowPrompt(banner);
            }
            catch (Exception ex)
            {
                // Without this guard the throw escapes Dispatcher.BeginInvoke,
                // tears down the dispatcher loop, and leaves the chat hung.
                _logger.LogError(ex, "[VM] Permission prompt handler crashed (id={Id})", request.Id);
                RemoveFailedPrompt(banner);
                try { _permissionBroker?.Resolve(request.Id, PermissionDecision.Deny("Banner failed to display")); }
                catch (Exception ex2) { _logger.LogError(ex2, "[VM] PermissionBroker.Resolve also failed"); }
            }
        });
    }

    /// <summary>
    /// Largest file, and largest proposed content, shown as a diff before
    /// Allow. Reading and comparing more would keep the user waiting.
    /// </summary>
    private const int MaxProposedDiffBytes = 2 * 1024 * 1024;

    private static readonly string TooLargeForDiff =
        $"The file is larger than {MaxProposedDiffBytes / (1024 * 1024)} MB, so no diff is shown.";

    /// <summary>
    /// Opens the change a file edit waiting for permission would make, read
    /// against the file as it is now. Returns what to tell the user when there
    /// is no diff to open, or null when the viewer opened or the request was
    /// answered while the file was read.
    /// </summary>
    /// <param name="stillWaiting">False once the request is answered. The
    /// viewer then stays closed: the edit has run or been refused.</param>
    private async Task<string?> OpenProposedDiffAsync(PermissionRequest request, Func<bool> stillWaiting)
    {
        var path = FileChanges.EditedFilePath(request.ToolName, request.Input);
        if (path is null) return null;

        if (request.ToolName == "Write"
            && request.Input.TryGetProperty("content", out var content)
            && content.ValueKind == System.Text.Json.JsonValueKind.String
            && content.GetString()!.Length > MaxProposedDiffBytes)
        {
            return TooLargeForDiff;
        }

        FileDiffContent? diff;
        try
        {
            // Off the UI thread: reading and applying the edit takes a while
            // for a large file.
            diff = await Task.Run(() =>
            {
                var current = ReadForDiff(path);
                return FileChanges.ForPermission(request.ToolName, request.Input, _ => current);
            });
        }
        catch (FileTooLargeForDiffException)
        {
            return TooLargeForDiff;
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException
                                       or ArgumentException or NotSupportedException
                                       or System.Security.SecurityException)
        {
            _logger.LogWarning(ex, "[VM] Could not read {Path} for the diff", path);
            return $"Could not read the file: {ex.Message}";
        }

        if (!stillWaiting()) return null;

        // The edit was applied to the file as it is now. When an earlier edit
        // changed the text this one replaces, the CLI refuses it as well.
        if (diff is null)
            return "This edit no longer matches the file: the text it replaces is missing, or occurs more than once.";

        FileDiffRequested?.Invoke(diff);
        return null;
    }

    /// <summary>The file's text, or null when it does not exist.</summary>
    private static string? ReadForDiff(string path)
    {
        var info = new System.IO.FileInfo(path);
        if (!info.Exists) return null;
        if (info.Length > MaxProposedDiffBytes) throw new FileTooLargeForDiffException();
        return System.IO.File.ReadAllText(path);
    }

    private sealed class FileTooLargeForDiffException : Exception { }

    private void OnQuestionBrokerRequested(UserQuestionRequest request)
    {
        Dispatch(() =>
        {
            QuestionCardViewModel? card = null;
            try
            {
                _logger.LogInformation(
                    "[VM] User question requested (toolUseId={Id}, questions={Count})",
                    request.ToolUseId, request.Questions.Count);
                card = new QuestionCardViewModel(request, answers =>
                {
                    Dispatch(() => ShowNextPromptAfter(card));
                    _questionBroker?.Resolve(request.ToolUseId, answers);
                });
                ShowPrompt(card);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[VM] User question handler crashed (toolUseId={Id})", request.ToolUseId);
                RemoveFailedPrompt(card);
                try { _questionBroker?.Resolve(request.ToolUseId, new Dictionary<string, string>()); }
                catch (Exception ex2) { _logger.LogError(ex2, "[VM] QuestionBroker.Resolve also failed"); }
            }
        });
    }

    /// <summary>
    /// Stop answers every prompt in flight on the user's behalf, so the banner's
    /// own callback never runs and the banner would otherwise stay on screen
    /// long after its answer was sent. Take it down here, and say in the chat
    /// why it went away.
    /// </summary>
    private void OnPermissionCancelled(string requestId)
    {
        Dispatch(() =>
        {
            if (DropWaitingPrompt(b => b is PermissionBannerViewModel p && p.RequestId == requestId)
                || ActiveBanner is not PermissionBannerViewModel banner || banner.RequestId != requestId)
                return;

            _logger.LogInformation("[VM] Permission prompt cancelled (id={Id})", requestId);
            DismissActiveBanner(banner is PlanBannerViewModel
                ? "_Stopped. The plan was neither approved nor sent back._"
                : $"_Stopped. The request to use **{banner.ToolName}** was denied._");
        });
    }

    private void OnQuestionCancelled(string toolUseId)
    {
        Dispatch(() =>
        {
            if (DropWaitingPrompt(b => b is QuestionCardViewModel q && q.ToolUseId == toolUseId)
                || ActiveBanner is not QuestionCardViewModel card || card.ToolUseId != toolUseId)
                return;

            _logger.LogInformation("[VM] User question cancelled (toolUseId={Id})", toolUseId);
            DismissActiveBanner("_Stopped. The question was dismissed._");
        });
    }

    /// <summary>
    /// The CLI took the request back on its own: the turn was interrupted from
    /// elsewhere, the subagent that asked stopped, or the CLI stopped waiting.
    /// An answer would go nowhere, so the banner goes, with a line saying why.
    /// </summary>
    private void OnPermissionWithdrawn(string requestId)
    {
        Dispatch(() =>
        {
            if (DropWaitingPrompt(b => b is PermissionBannerViewModel p && p.RequestId == requestId)
                || ActiveBanner is not PermissionBannerViewModel banner || banner.RequestId != requestId)
                return;

            _logger.LogInformation("[VM] Permission prompt withdrawn by the CLI (id={Id})", requestId);
            DismissActiveBanner(banner is PlanBannerViewModel
                ? "_Claude no longer needs an answer to the plan. The plan was withdrawn._"
                : $"_Claude no longer needs to use **{banner.ToolName}**. The request was withdrawn._");
        });
    }

    private void OnQuestionWithdrawn(string toolUseId)
    {
        Dispatch(() =>
        {
            if (DropWaitingPrompt(b => b is QuestionCardViewModel q && q.ToolUseId == toolUseId)
                || ActiveBanner is not QuestionCardViewModel card || card.ToolUseId != toolUseId)
                return;

            _logger.LogInformation("[VM] User question withdrawn by the CLI (toolUseId={Id})", toolUseId);
            DismissActiveBanner("_Claude no longer needs an answer. The question was withdrawn._");
        });
    }

    /// <summary>
    /// Puts a prompt on screen, or behind the one already there. Replacing
    /// it would leave the first request unanswerable. Must run on the UI thread.
    /// </summary>
    private void ShowPrompt(IBannerViewModel prompt)
    {
        if (ActiveBanner is PermissionBannerViewModel or QuestionCardViewModel)
        {
            _waitingPrompts.Add(prompt);
            return;
        }
        // A prompt that arrives just after an answer comes up where the user
        // just clicked, the same as one from the queue.
        if (prompt is IQueuedPrompt fresh && _sinceLastAnswer?.Elapsed < PromptHold)
            fresh.HoldInput(PromptHold);
        ActiveBanner = prompt;
    }

    /// <summary>Takes the answered or dismissed prompt down and shows the next
    /// waiting one, if any. Must run on the UI thread.</summary>
    private void ShowNextPrompt()
    {
        ActiveBanner = null;
        if (_waitingPrompts.Count == 0) return;

        var next = _waitingPrompts[0];
        _waitingPrompts.RemoveAt(0);
        // It comes up where the user just clicked or pressed Enter.
        if (next is IQueuedPrompt queued) queued.HoldInput(PromptHold);
        ActiveBanner = next;
    }

    // Long enough for the second click of a double-click or a held Enter,
    // short enough not to be noticed. Also how soon after an answer a new
    // prompt counts as coming up under the same click.
    private static readonly TimeSpan PromptHold = TimeSpan.FromMilliseconds(400);

    /// <summary>After a prompt is answered: the next one comes up only if the
    /// answered one is still on screen. A Stop or a withdrawal may have taken
    /// it down already. Must run on the UI thread.</summary>
    private void ShowNextPromptAfter(IBannerViewModel? answered)
    {
        _sinceLastAnswer = System.Diagnostics.Stopwatch.StartNew();
        if (answered is not null && ReferenceEquals(ActiveBanner, answered))
            ShowNextPrompt();
    }

    /// <summary>A prompt that failed to come up. Only it goes: another prompt
    /// on screen stays there, still waiting for its answer. Must run on the UI
    /// thread.</summary>
    private void RemoveFailedPrompt(IBannerViewModel? failed)
    {
        if (failed is null) return;
        if (ReferenceEquals(ActiveBanner, failed))
            ShowNextPrompt();
        else
            _waitingPrompts.Remove(failed);
    }

    /// <summary>Removes a prompt that was never shown. It needs no line in the
    /// chat: the user did not see it go.</summary>
    private bool DropWaitingPrompt(Predicate<IBannerViewModel> match) =>
        _waitingPrompts.RemoveAll(match) > 0;

    /// <summary>
    /// The title of the subagent whose tool call this is, or null when the
    /// main conversation asks. Must run on the UI thread.
    /// </summary>
    private string? FindAskingSubagent(string? toolUseId)
    {
        if (toolUseId is null || !_stepParents.TryGetValue(toolUseId, out var agentId))
            return null;
        return _agentTitles.TryGetValue(agentId, out var title) ? title : null;
    }

    /// <summary>Clears the banner and leaves a row in the chat saying so. Must
    /// run on the UI thread.</summary>
    private void DismissActiveBanner(string notice)
    {
        ShowNextPrompt();
        UpdateActivityIndicator();
        AddNotice(notice, "dismissed");
    }

    /// <summary>Leaves a row in the chat that is not part of the conversation.
    /// Must run on the UI thread.</summary>
    private (string Id, ChatItemViewModel Item) AddNotice(string notice, string idPrefix = "notice", string? label = null)
    {
        var noticeId = $"{idPrefix}-{++_userMsgCounter}";
        var item = new ChatItemViewModel
        {
            Type = ChatItemType.Assistant,
            Content = notice,
            IsStreaming = false
        };
        Items.Add(item);
        MessageAdded?.Invoke(noticeId, ChatItemType.Assistant, new ChatMessageData
        {
            Id = noticeId,
            Type = "Assistant",
            Content = notice,
            Label = label
        });
        RequestScroll();
        return (noticeId, item);
    }

    /// <summary>
    /// Enables persistence for this chat session.
    /// </summary>
    public void EnablePersistence(ISessionStore sessionStore, string folderPath, int sessionId)
    {
        // Use reflection-free approach: store in mutable fields
        SetPersistence(sessionStore, folderPath, sessionId);
    }

    private ISessionStore? _sessionStore;
    private string? _folderPath;
    private int? _sessionId;

    private void SetPersistence(ISessionStore store, string folder, int id)
    {
        _sessionStore = store;
        _folderPath = folder;
        _sessionId = id;
    }

    private ISessionStore? ActiveStore => _sessionStore;
    private string? ActiveFolder => _folderPath;
    private int? ActiveSessionId => _sessionId;

    /// <summary>
    /// Restores previously saved messages into the Items collection and AI history.
    /// </summary>
    public async Task RestoreFromStoreAsync()
    {
        var store = ActiveStore;
        var folder = ActiveFolder;
        var sessionId = ActiveSessionId;

        if (store is null || folder is null || !sessionId.HasValue) return;

        try
        {
            var messages = await store.GetMessagesAsync(folder, sessionId.Value);
            var restoreData = new List<ChatMessageData>();
            var msgIndex = 0;

            // Restored messages get ids of their own, so a subagent's step has
            // to find its Agent step's new id. The Agent step is saved after
            // its steps, hence the lookup over all messages first.
            var restoredIds = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var i = 0; i < messages.Count; i++)
            {
                if (messages[i].StepId is { } stepId)
                    restoredIds[stepId] = $"restore-{i}";
            }

            foreach (var msg in messages)
            {
                var type = ParseEnum<ChatItemType>(msg.ItemType);
                Items.Add(new ChatItemViewModel
                {
                    Type = type,
                    Content = msg.Content,
                    ToolName = msg.ToolName,
                    Title = msg.Title ?? "",
                    Body = msg.Body,
                    BodyMode = ParseEnum<OutputBodyMode>(msg.BodyMode ?? "Markdown"),
                    ExpanderTitle = msg.ExpanderTitle ?? "",
                    Status = ParseEnum<OutputItemStatus>(msg.StatusText),
                    IsStreaming = false
                });
                List<string>? imageDataUris = null;
                if (msg.ImageFileNames is { Count: > 0 })
                {
                    imageDataUris = new List<string>(msg.ImageFileNames.Count);
                    foreach (var fileName in msg.ImageFileNames)
                    {
                        // A missing file just means one thumbnail short; the rest
                        // of the conversation still restores. The same has to hold
                        // for a file that is present but cannot be read — locked
                        // by a virus scanner or OneDrive, denied, or a null entry
                        // in the list. Without a catch here the outer one takes
                        // over: no message is shown at all, and RestoreHistory is
                        // skipped, so the next message starts a new CLI session
                        // instead of continuing this one.
                        try
                        {
                            var stored = await store.GetImageAsync(folder, sessionId.Value, fileName);
                            if (stored is not null)
                                imageDataUris.Add(stored.ToDataUri());
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex, "[VM] Could not restore an attached image ({FileName})", fileName);
                        }
                    }
                }

                var restoreId = $"restore-{msgIndex++}";
                if (msg.FileChange is { } fileChange)
                    _fileChanges[restoreId] = fileChange;

                // The card names its steps by their ids from the live session.
                // Those steps were saved before it, so their changes are in.
                var body = msg.Body;
                if (type == ChatItemType.Notice && msg.ToolName == TurnChangesTool)
                {
                    var turnChanges = new List<KeyValuePair<string, FileChange>>();
                    foreach (var stepId in msg.TurnStepIds ?? new List<string>())
                    {
                        if (restoredIds.TryGetValue(stepId, out var restoredStep)
                            && _fileChanges.TryGetValue(restoredStep, out var stepChange))
                            turnChanges.Add(new KeyValuePair<string, FileChange>(restoredStep, stepChange));
                    }
                    body = BuildTurnCard(restoreId, turnChanges);
                }

                restoreData.Add(new ChatMessageData
                {
                    Id = restoreId,
                    HasFileChange = msg.FileChange is not null,
                    FileChangeSummary = msg.FileChange is { } saved ? FileChanges.Summary(saved) : null,
                    Type = type.ToString(),
                    Content = msg.Content,
                    ToolName = msg.ToolName,
                    Title = msg.Title ?? "",
                    Body = body,
                    BodyMode = msg.BodyMode ?? "Markdown",
                    ExpanderTitle = msg.ExpanderTitle ?? "",
                    Status = msg.StatusText,
                    IsStreaming = false,
                    Images = imageDataUris is { Count: > 0 } ? imageDataUris : null,
                    // The step the task ran in, by its restored id: the web
                    // view marks that step with the task's outcome. The line
                    // for the end and the mark of the turn it started map to
                    // the same id, so they still pair up.
                    TaskStepId = msg.TaskStepId is { } taskStep && restoredIds.TryGetValue(taskStep, out var restoredTask)
                        ? restoredTask
                        : msg.TaskStepId,
                    ParentId = msg.ParentId is { } parent && restoredIds.TryGetValue(parent, out var restoredParent)
                        ? restoredParent
                        : null
                });
            }
            if (restoreData.Count > 0)
            {
                MessagesRestored?.Invoke(restoreData);
                PinQuestionOfRestored(restoreData);
            }

            var historyJson = await store.GetConversationHistoryAsync(folder, sessionId.Value);
            if (historyJson is not null && _chatService is not null)
            {
                _chatService.RestoreHistory(historyJson);

                // The CLI session id is only known now, so a model preview taken
                // at construction may have answered for a new session.
                RefreshModelPreview();
            }
        }
        catch
        {
            // Best effort — session works even if restore fails
        }
    }

    // An attachment on its own is a perfectly good prompt — "what is wrong
    // here?" is often implicit — so text is only required when nothing is
    // attached.
    //
    // While a turn runs, a message can go out only to a CLI that queues it
    // and reports when a turn reads it. Not while Stop waits for the turn to
    // end: the message would join the calls Stop has cancelled.
    private bool CanSend() =>
        (!IsBusy || (_chatService?.CanQueueMessages == true && !IsStopPending))
        && (!string.IsNullOrWhiteSpace(InputText) || PendingAttachments.Count > 0);

    private bool IsStopPending => _sendCts?.IsCancellationRequested == true;

    /// <summary>
    /// Images and files pasted into the input box, waiting to go out with the
    /// next message. One list rather than two so the strip above the input keeps
    /// them in the order they were pasted.
    /// </summary>
    public ObservableCollection<IChatAttachment> PendingAttachments { get; } = new();

    /// <summary>
    /// Tells the user in the chat why something they dropped or pasted was
    /// not attached. Must run on the UI thread.
    /// </summary>
    public void ShowAttachmentNotice(string notice) => AddNotice(notice, "attachment");

    /// <summary>
    /// Attaches an image or a file to the next message. Called by the host when
    /// the user pastes into the input box. Pasting the same path twice is a slip
    /// rather than an intent, so those are dropped; a screenshot has no path to
    /// compare and two identical ones are plausible enough to keep.
    /// </summary>
    public void Attach(IChatAttachment attachment)
    {
        if (attachment.SourcePath is { } path &&
            PendingAttachments.Any(
                a => string.Equals(a.SourcePath, path, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        PendingAttachments.Add(attachment);
        SendCommand.NotifyCanExecuteChanged();

        // The file may be the one the editor suggests; it is attached now.
        RefreshEditorContext();
    }

    public void RemoveAttachment(IChatAttachment attachment)
    {
        PendingAttachments.Remove(attachment);
        SendCommand.NotifyCanExecuteChanged();

        // A removed editor context goes back to being a suggestion.
        if (attachment is EditorContext)
            RefreshEditorContext();
    }

    /// <summary>Removes every attachment. False when there was none.</summary>
    public bool RemoveAllAttachments()
    {
        if (PendingAttachments.Count == 0) return false;

        var hadEditorContext = PendingAttachments.OfType<EditorContext>().Any();
        PendingAttachments.Clear();
        SendCommand.NotifyCanExecuteChanged();

        if (hadEditorContext)
            RefreshEditorContext();
        return true;
    }

    /// <summary>
    /// Puts the attached paths above the user's text, so the model knows what it
    /// has been handed before it reads the question about it. Images that came
    /// from a file are named here too, even though their bytes travel inline:
    /// without that, a paste of several photos arrives as thumbnails the model
    /// cannot tell apart, next to a list of the ones that did not fit inline.
    /// </summary>
    private static string WithFileReferences(string text, IReadOnlyList<IChatAttachment> attachments)
    {
        // Backticks stop Markdown from eating the backslashes when the message is
        // rendered back into the chat, and mark the path as literal for the CLI.
        var list = string.Join("\n", attachments.Select(a => $"- `{a.SourcePath}`"));
        var header = attachments.Count == 1 ? "Attached file:" : "Attached files:";

        return string.IsNullOrEmpty(text)
            ? $"{header}\n{list}"
            : $"{header}\n{list}\n\n{text}";
    }

    /// <summary>
    /// Puts one line per attached commit, branch or pull request above the
    /// text. Each line says how to read the changes, so the agent decides
    /// whether it needs the whole diff.
    /// </summary>
    private static string WithGitReferences(string text, IReadOnlyList<ChatGitAttachment> references)
    {
        var lines = string.Join("\n", references.Select(r => r.PromptLine));
        return string.IsNullOrEmpty(text) ? lines : $"{lines}\n\n{text}";
    }

    // Concurrent: a message sent while a turn runs is a second SendAsync
    // alongside the first. Without it the command reports itself disabled
    // until the running call returns, whatever CanSend says.
    [RelayCommand(CanExecute = nameof(CanSend), AllowConcurrentExecutions = true)]
    private async Task SendAsync()
    {
        var typed = InputText.Trim();

        // "/btw …" asks on the side; it never goes out as a message.
        // Attachments stay for the next message: a side question has none.
        if (TryAskSideQuestion(typed)) return;

        // "/doctor" is VsAgentic's setup check, which does not go to the CLI.
        // "/model", "/effort" and "/fast" change the panel, not go to the CLI.
        if (PendingAttachments.Count == 0 && (TryStartSetupCheck(typed) || TryRunPanelCommand(typed)))
        {
            InputText = "";
            return;
        }

        // "/fork" opens a new chat in the session list, which the CLI knows
        // nothing about.
        if (PendingAttachments.Count == 0 && TryRunForkCommand(typed) is { } forked)
        {
            if (forked) InputText = "";
            return;
        }

        InputText = "";

        // "/clear" goes to the CLI, which starts a new conversation in this
        // window. What Visual Studio shows of the old one goes with it.
        if (IsClearCommand(typed))
            IdeContext?.ConversationCleared();

        var attachments = PendingAttachments.ToList();
        var images = attachments.OfType<ChatImageAttachment>().ToList();
        // In the order they were pasted, so the names line up with the
        // thumbnails the message carries.
        var named = attachments
            .Where(a => a.SourcePath is not null && a is not EditorContext && a is not ChatGitAttachment)
            .ToList();
        var editorContexts = attachments.OfType<EditorContext>().ToList();
        var gitReferences = attachments.OfType<ChatGitAttachment>().ToList();
        var sentImages = images.Count > 0 ? images : null;
        PendingAttachments.Clear();
        SendCommand.NotifyCanExecuteChanged();
        RefreshEditorContext();

        // Attached files are named in the prompt rather than uploaded: the CLI
        // reads them off disk with the same tools it uses for the rest of the
        // project. Listing them in the message itself also leaves a record in
        // the transcript of what went out.
        var message = named.Count > 0 ? WithFileReferences(typed, named) : typed;

        // Commits, branches and pull requests go the same way: named, with the
        // command that shows them, for the agent to run when it needs them.
        if (gitReferences.Count > 0)
            message = WithGitReferences(message, gitReferences);

        // Editor contexts go first, then the same way as files, except that the
        // CLI also gets the selected text. The chat shows message; the CLI
        // gets sentMessage.
        WithEditorContexts(editorContexts, ref message, out var sentMessage);

        // Sent while a turn runs: the message waits in the CLI, which reads it
        // into the running turn at the next step. It stays in the strip above
        // the input box until then, and enters the chat at the point where
        // Claude read it (OnChatServiceMessageStarted). So does one sent while
        // a Monitor's line runs a turn that leaves the session idle.
        if ((IsBusy || _inUnsolicitedTurn) && _chatService is not null)
        {
            var queued = new QueuedMessageViewModel(typed, message, sentImages, attachments);
            QueuedMessages.Add(queued);
            await RunTurnAsync(sentMessage, sentImages, queued);
            return;
        }

        await ShowUserMessageAsync(message, sentImages);

        if (_chatService is null)
        {
            var errId = $"user-err-{_userMsgCounter}";
            var errContent = "_AI service not connected yet. This will be wired up in a future update._";
            Items.Add(new ChatItemViewModel
            {
                Type = ChatItemType.Assistant,
                Content = errContent,
                IsStreaming = false
            });
            MessageAdded?.Invoke(errId, ChatItemType.Assistant, new ChatMessageData
            {
                Id = errId,
                Type = "Assistant",
                Content = errContent
            });
            RequestScroll();
            return;
        }

        await RunTurnAsync(sentMessage, sentImages, queued: null);
    }

    /// <summary>
    /// Adds the user's message to the chat, stores it with the session, and
    /// names the session after its first message.
    /// </summary>
    private async Task ShowUserMessageAsync(string message, List<ChatImageAttachment>? sentImages)
    {
        // Shown before the images are stored: a queued message enters the
        // chat while the turn runs on, and its next step must come after it.
        var userMsgId = $"user-{++_userMsgCounter}";
        UnpinQuestion();
        Items.Add(new ChatItemViewModel
        {
            Type = ChatItemType.User,
            Content = message,
            Title = "You"
        });
        MessageAdded?.Invoke(userMsgId, ChatItemType.User, new ChatMessageData
        {
            Id = userMsgId,
            Type = "User",
            Content = message,
            Title = "You",
            Images = sentImages?.Select(i => i.ToDataUri()).ToList()
        });
        RequestScroll();

        if (_chatService is not null)
            NameSessionAfter(message);

        // Written next to the session so reopening it shows the images again.
        var storedImageNames = sentImages is null
            ? null
            : await PersistImagesAsync(sentImages);

        // The last turn's card, if its answer never completed, goes first.
        FlushTurnMarker();
        PersistMessageFireAndForget(new PersistedMessage
        {
            ItemType = ChatItemType.User.ToString(),
            Content = message,
            Title = "You",
            ImageFileNames = storedImageNames,
            CreatedUtc = DateTime.UtcNow
        });
    }

    private void NameSessionAfter(string message)
    {
        // Generate a title from the first user message that has text (fire-and-forget,
        // non-blocking). Skipped when the user already named the session by hand.
        // The title model only sees text: handed an image-only prompt it names the
        // session after the empty message ("Empty message, no request given"), so
        // such a session gets a placeholder until text arrives.
        var userMessages = Items.Where(i => i.Type == ChatItemType.User).ToList();
        var titleSource = WithoutEditorContextLines(message);
        var hasText = !string.IsNullOrWhiteSpace(titleSource);
        var isFirstMessage = userMessages.Count == 1;
        var isFirstText = hasText && userMessages.Count(i => !string.IsNullOrWhiteSpace(i.Content)) == 1;

        if (isFirstMessage && !hasText && !HasCustomTitle)
        {
            SessionTitle = PastedImageTitle;
            PersistTitleUpdateFireAndForget(PastedImageTitle);
        }
        else if (isFirstText && !HasCustomTitle)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    var title = await _chatService!.GenerateTitleAsync(titleSource);
                    Dispatch(() =>
                    {
                        // The user may have renamed the session while the
                        // title was being generated.
                        if (HasCustomTitle) return;

                        SessionTitle = title;
                        PersistTitleUpdateFireAndForget(title);
                    });
                }
                catch { /* best effort */ }
            });
        }
    }

    /// <summary>
    /// Sends one message and waits for the turn that answers it. Calls for
    /// queued messages run alongside the one for the running turn; the session
    /// is busy until the last of them returns, and Stop cancels them all.
    /// </summary>
    private async Task RunTurnAsync(string message, List<ChatImageAttachment>? sentImages, QueuedMessageViewModel? queued)
    {
        if (_sendsInFlight++ == 0)
        {
            _sendCts = new CancellationTokenSource();
            _stopNoticeShown = false;
            IsBusy = true;
            TurnStarted?.Invoke();
        }
        var token = _sendCts!.Token;

        try
        {
            try
            {
                await foreach (var _ in _chatService!.SendMessageAsync(message, sentImages, queued?.Id, token))
                {
                    // Output is handled by listener callbacks
                }
            }
            finally
            {
                // The turn can end before the UI thread has shown its last
                // text. All that follows reads what those callbacks set.
                await DispatcherOrder.PostedEventsAsync(UiDispatcher);
            }

            // Cancelled with ×, or the CLI stopped before a turn read it.
            if (queued is { Started: false })
            {
                ReturnToInput(queued);
                return;
            }

            OnExchangeCompleted();
        }
        catch (OperationCanceledException)
        {
            if (queued is { Started: false })
            {
                ReturnToInput(queued);
                return;
            }

            // The stopped turn's output is saved already; the history must
            // match it, or a fork made now ends a turn early.
            PersistConversationHistoryFireAndForget();

            // Once per Stop, however many messages the stopped turn had read.
            if (_stopNoticeShown) return;
            _stopNoticeShown = true;

            var cancelId = $"cancel-{++_userMsgCounter}";
            var cancelContent = "_Processing stopped._";
            Items.Add(new ChatItemViewModel
            {
                Type = ChatItemType.Assistant,
                Content = cancelContent,
                IsStreaming = false
            });
            MessageAdded?.Invoke(cancelId, ChatItemType.Assistant, new ChatMessageData
            {
                Id = cancelId,
                Type = "Assistant",
                Content = cancelContent
            });
        }
        catch (Exception ex)
        {
            if (queued is { Started: false })
                ReturnToInput(queued);

            // As after Stop: what the turn did before it failed is saved.
            PersistConversationHistoryFireAndForget();

            var catchErrId = $"err-{++_userMsgCounter}";
            var catchErrContent = $"**Error:** {ex.Message}";
            Items.Add(new ChatItemViewModel
            {
                Type = ChatItemType.Assistant,
                Content = catchErrContent,
                IsStreaming = false
            });
            MessageAdded?.Invoke(catchErrId, ChatItemType.Assistant, new ChatMessageData
            {
                Id = catchErrId,
                Type = "Assistant",
                Content = catchErrContent
            });
        }
        finally
        {
            if (queued is not null)
                QueuedMessages.Remove(queued);

            if (--_sendsInFlight == 0)
            {
                _sendCts?.Dispose();
                _sendCts = null;
                // A Stop that kept Send off is over.
                SendCommand.NotifyCanExecuteChanged();

                // A turn the CLI started on its own may already be running; it
                // keeps the session busy and ends the turn when it completes.
                if (!_inUnsolicitedTurn)
                {
                    IsBusy = false;
                    AddTurnChangesCard();
                    PinQuestionOfLastAnswer();
                    TurnEnded?.Invoke();
                }
            }
            RequestScroll();
        }
    }

    private int _sendsInFlight;
    private bool _stopNoticeShown;

    /// <summary>
    /// Messages sent while a turn runs, in the order sent, until a turn reads
    /// them. Shown in the strip above the input box.
    /// </summary>
    public ObservableCollection<QueuedMessageViewModel> QueuedMessages { get; } = new();

    /// <summary>
    /// A turn has read a message. A queued one leaves the strip and enters the
    /// chat here, after the steps the turn took before it read the message.
    /// </summary>
    private void OnChatServiceMessageStarted(string messageId)
    {
        Dispatch(() =>
        {
            var queued = QueuedMessages.FirstOrDefault(q => q.Id == messageId);
            if (queued is null || queued.Started) return;

            queued.Started = true;
            QueuedMessages.Remove(queued);
            _ = ShowUserMessageAsync(queued.Message, queued.Images);
        });
    }

    /// <summary>
    /// Takes a queued message back. The CLI drops it from its queue, and the
    /// message returns to the input box (RunTurnAsync). If a turn has read it
    /// first, it stays sent and moves into the chat.
    /// </summary>
    [RelayCommand]
    private async Task CancelQueuedAsync(QueuedMessageViewModel? queued)
    {
        if (queued is null || queued.IsCancelling || queued.Started || _chatService is null) return;

        queued.IsCancelling = true;
        if (!await _chatService.CancelQueuedMessageAsync(queued.Id))
            queued.IsCancelling = false;
    }

    /// <summary>
    /// Puts a message no turn has read back into the input box, so nothing the
    /// user wrote is lost. Text already in the box stays first.
    /// </summary>
    private void ReturnToInput(QueuedMessageViewModel queued)
    {
        QueuedMessages.Remove(queued);

        if (queued.Text.Length > 0)
        {
            InputText = string.IsNullOrWhiteSpace(InputText)
                ? queued.Text
                : InputText.TrimEnd() + "\n\n" + queued.Text;
        }
        foreach (var attachment in queued.Attachments)
            Attach(attachment);
    }

    private bool CanStop() => IsBusy;

    [RelayCommand(CanExecute = nameof(CanStop))]
    private void Stop()
    {
        try { _sendCts?.Cancel(); }
        catch { /* best effort — token may already be disposed */ }
        // Off until the cancelled calls have returned (RunTurnAsync).
        SendCommand.NotifyCanExecuteChanged();

        // Also with a sent message pending: its call interrupts the CLI only
        // while it still waits for its own result.
        if (_inUnsolicitedTurn)
        {
            try { _chatService?.StopUnsolicitedTurn(); }
            catch (Exception ex) { _logger.LogError(ex, "[VM] Stop: StopUnsolicitedTurn failed"); }
        }

        // The dispatcher loop blocks on the broker's TCS while a permission /
        // question banner is open. SendAsync's cancellation token doesn't reach
        // those TCSs (they're created with CancellationToken.None), so without
        // explicitly resolving them here a stuck banner leaves the chat hung
        // even after the user clicks Stop.
        //
        // Both calls raise PendingCancelled, which is what takes the banner off
        // the screen — see OnPermissionCancelled / OnQuestionCancelled.
        try { _questionBroker?.CancelAllPending(); }
        catch (Exception ex) { _logger.LogError(ex, "[VM] Stop: questionBroker.CancelAllPending failed"); }
        try { _permissionBroker?.CancelAllPending(); }
        catch (Exception ex) { _logger.LogError(ex, "[VM] Stop: permissionBroker.CancelAllPending failed"); }
    }

    [RelayCommand]
    private void Clear()
    {
        _chatService?.ClearHistory();
        Items.Clear();
        _activeItems.Clear();
        _stepParents.Clear();
        _agentTitles.Clear();
        _fileChanges.Clear();
        _fullTextSteps.Clear();
        _fullTextChars = 0;
        _turnFileSteps.Clear();
        _turnCards.Clear();
        _turnMarker?.Discard();
        _lastAnswerId = null;
        _lastAnswer = null;
        UnpinQuestion();
        PromptSuggestion = null;
        IdeContext?.ConversationCleared();
        // The new conversation checks the instruction files again with its
        // first process, and brings the notice back if it is still due.
        InstructionsBanner = null;
        AllCleared?.Invoke();
    }

    private void OnStepStarted(OutputItem item)
    {
        Dispatch(() =>
        {
            var isAi = item.ToolName == "AI";
            var isThinking = item.ToolName == "Thinking";
            var isAgent = item.ToolName == "Agent";

            var type = isAi ? ChatItemType.Assistant
                     : isThinking ? ChatItemType.Thinking
                     : ChatItemType.ToolStep;

            var streaming = isAi || isAgent || isThinking;
            var expanderTitle = isThinking ? "Thinking..." : item.Title;
            var vm = new ChatItemViewModel
            {
                Type = type,
                ToolName = item.ToolName,
                Title = item.Title,
                Status = item.Status,
                IsStreaming = streaming,
                ExpanderTitle = expanderTitle
            };
            _activeItems[item.Id] = vm;
            Items.Add(vm);
            NoteSubagentStep(item);
            if (isAi) NoteAnswerStarted(item.Id, item.ParentId, vm);
            MessageAdded?.Invoke(item.Id, type, new ChatMessageData
            {
                Id = item.Id,
                Type = type.ToString(),
                Content = "",
                ToolName = item.ToolName,
                Title = item.Title,
                Status = item.Status.ToString(),
                ExpanderTitle = expanderTitle,
                IsStreaming = streaming,
                // For a tool step this is the formatted input — the path being
                // read, the command being run. The folded row takes its first
                // line, which is what turns "Using Read" into something worth
                // reading while the task is still going.
                Body = type == ChatItemType.ToolStep ? item.Body : null,
                ParentId = item.ParentId
            });

            _currentStep = expanderTitle;
            _currentStepId = item.Id;
            UpdateBusyStatus();
            RequestScroll();
        });
    }

    /// <summary>
    /// Remembers which subagent a step belongs to. The CLI sends the tool call
    /// and asks for permission to run it at nearly the same moment, so the
    /// prompt can be on screen before its step: name the subagent then.
    /// </summary>
    private void NoteSubagentStep(OutputItem item)
    {
        if (item.ToolName == "Agent")
            _agentTitles[item.Id] = item.Title;
        if (item.ParentId is null)
            return;

        _stepParents[item.Id] = item.ParentId;
        var asking = _waitingPrompts.Prepend(ActiveBanner)
            .OfType<PermissionBannerViewModel>()
            .FirstOrDefault(p => p.ToolUseId == item.Id && p.AskedBy is null);
        if (asking is not null)
            asking.AskedBy = FindAskingSubagent(item.Id);
    }

    private void OnStepUpdated(OutputItem item)
    {
        // A subagent's step adds its model to the header once the subagent
        // answers; it streams no text of its own.
        if (SessionLineSteps.Contains(item.ToolName)
            || item.ToolName == "Agent" && string.IsNullOrEmpty(item.Delta))
        {
            Dispatch(() => RetitleNotice(item));
            return;
        }

        // A tool step streams no text. Its title can still move on while it
        // waits: "auto mode is checking", then back.
        if (string.IsNullOrEmpty(item.Delta))
        {
            if (item.ToolName is not ("AI" or "Thinking"))
                Dispatch(() => RetitleNotice(item));
            return;
        }

        Dispatch(() =>
        {
            if (_activeItems.TryGetValue(item.Id, out var vm))
            {
                vm.Content += item.Delta;

                if (item.ToolName == "Thinking")
                {
                    vm.ExpanderTitle = item.Title;
                    MessageStatusUpdated?.Invoke(item.Id, vm.Status, item.Title);
                }

                MessageContentUpdated?.Invoke(item.Id, vm.Content);

                var index = Items.IndexOf(vm);
                if (index >= 0 && index < Items.Count - 1)
                {
                    Items.Move(index, Items.Count - 1);
                }
            }
        });
    }

    /// <summary>
    /// A notice line says what it is in its title, and the title moves on
    /// while the line is open: the retry count, a compaction that finished.
    /// A subagent's step does the same with its model and, at the end, its
    /// tokens and time, and a tool step's title while auto mode checks the
    /// call. The bar under the chat follows it.
    /// </summary>
    private void RetitleNotice(OutputItem item)
    {
        if (!_activeItems.TryGetValue(item.Id, out var vm)) return;

        vm.Title = item.Title;
        vm.ExpanderTitle = item.Title;
        MessageStatusUpdated?.Invoke(item.Id, vm.Status, item.Title);

        if (_currentStepId == item.Id)
        {
            _currentStep = item.Title;
            UpdateBusyStatus();
        }
    }

    private void OnStepCompleted(OutputItem item)
    {
        Dispatch(() =>
        {
            if (_activeItems.TryGetValue(item.Id, out var vm))
            {
                if (SessionLineSteps.Contains(item.ToolName) || item.ToolName == "Agent")
                    RetitleNotice(item);

                vm.Status = item.Status;
                vm.IsStreaming = false;

                MessageStatusUpdated?.Invoke(item.Id, item.Status,
                    item.ToolName == "Thinking" ? item.Title : vm.ExpanderTitle);

                if (item.ToolName == "Thinking")
                {
                    vm.ExpanderTitle = item.Title;
                }
                else if (!string.IsNullOrEmpty(item.Body) && item.ToolName != "AI")
                {
                    vm.Body = item.Body;
                    vm.BodyMode = item.BodyMode;
                    MessageBodySet?.Invoke(item.Id, item.Body!, item.BodyMode);
                }

                var images = item.Images is { Count: > 0 } ? item.Images : null;
                if (images is not null)
                    MessageImagesSet?.Invoke(item.Id, images.Select(i => i.ToDataUri()).ToList());

                MessageCompleted?.Invoke(item.Id);

                // Back to the plain "Thinking..." until the next step names
                // itself — but only if this is the step the bar is showing.
                if (_currentStepId == item.Id)
                {
                    _currentStep = null;
                    _currentStepId = null;
                    UpdateBusyStatus();
                }

                _activeItems.TryRemove(item.Id, out _);
                RequestScroll();

                // Persist completed step
                var persisted = new PersistedMessage
                {
                    ItemType = vm.Type.ToString(),
                    Content = vm.Content,
                    ToolName = vm.ToolName,
                    Title = vm.Title,
                    Body = vm.Body,
                    BodyMode = vm.BodyMode.ToString(),
                    ExpanderTitle = vm.ExpanderTitle,
                    StatusText = vm.Status.ToString(),
                    StepId = item.Id,
                    ParentId = item.ParentId,
                    FileChange = _fileChanges.TryGetValue(item.Id, out var fileChange) ? fileChange : null,
                    CreatedUtc = DateTime.UtcNow
                };
                if (images is null)
                    PersistMessageFireAndForget(persisted);
                else
                    PersistStepWithImages(persisted, images);
                OnItemSaved(item.Id);
            }
        });
    }

    /// <summary>
    /// Stores a step's images in the session folder, then the step that names
    /// them, as for the images of a user message. Copies rather than the paths
    /// the CLI gives: the CLI's tool-results folder is removed with its
    /// transcript, and the file Read opened can change after the step.
    /// Both run as one write in the message queue, which takes its place now:
    /// a step or a reply that completes while the images are written is
    /// saved after this step, as it is shown.
    /// </summary>
    private void PersistStepWithImages(PersistedMessage message, IReadOnlyList<ChatImageAttachment> images)
    {
        var store = ActiveStore;
        var folder = ActiveFolder;
        var sessionId = ActiveSessionId;
        if (store is null || folder is null || !sessionId.HasValue) return;

        // Copies, so the step's own list keeps no store-assigned file names.
        var copies = images.Select(i => new ChatImageAttachment(i.Data, i.MediaType)).ToList();
        EnqueueMessageWrite(async () =>
        {
            message.ImageFileNames = await SaveImagesAsync(store, folder, sessionId.Value, copies);
            await store.AppendMessageAsync(folder, sessionId.Value, message);
        });
    }

    // --- Persistence helpers (fire-and-forget) ---

    /// <summary>
    /// Writes attachments into the session folder before the message that
    /// references them is appended, so a reopened session never points at files
    /// that are not there yet. Awaited rather than fire-and-forget for that
    /// reason. Returns null when persistence is off or every write failed.
    /// </summary>
    private async Task<List<string>?> PersistImagesAsync(IReadOnlyList<ChatImageAttachment> images)
    {
        var store = ActiveStore;
        var folder = ActiveFolder;
        var sessionId = ActiveSessionId;
        if (store is null || folder is null || !sessionId.HasValue) return null;
        return await SaveImagesAsync(store, folder, sessionId.Value, images);
    }

    private async Task<List<string>?> SaveImagesAsync(
        ISessionStore store, string folder, int sessionId, IReadOnlyList<ChatImageAttachment> images)
    {
        var names = new List<string>(images.Count);
        foreach (var image in images)
        {
            try
            {
                names.Add(await store.SaveImageAsync(folder, sessionId, image));
            }
            catch (Exception ex)
            {
                // The message still goes out with the image inline; only the
                // stored copy is lost, so this must not abort the send.
                _logger.LogWarning(ex, "[VM] Could not store attached image");
            }
        }

        return names.Count > 0 ? names : null;
    }

    private void PersistMessageFireAndForget(PersistedMessage message)
    {
        var store = ActiveStore;
        var folder = ActiveFolder;
        var sessionId = ActiveSessionId;
        if (store is null || folder is null || !sessionId.HasValue) return;

        EnqueueMessageWrite(() => store.AppendMessageAsync(folder, sessionId.Value, message));
    }

    private void PersistStepFileChangeFireAndForget(string stepId, FileChange change)
    {
        var store = ActiveStore;
        var folder = ActiveFolder;
        var sessionId = ActiveSessionId;
        if (store is null || folder is null || !sessionId.HasValue) return;

        EnqueueMessageWrite(() => store.SetStepFileChangeAsync(folder, sessionId.Value, stepId, change));
    }

    // Writes to messages.json run one after another, in the order they were
    // asked for: a file change for a closed step has to find the step saved.
    private readonly object _messageWriteLock = new();
    private Task _messageWriteTail = Task.CompletedTask;

    private void EnqueueMessageWrite(Func<Task> write)
    {
        lock (_messageWriteLock)
        {
            _messageWriteTail = _messageWriteTail.ContinueWith(async _ =>
            {
                try { await write(); }
                catch { /* best effort */ }
            }, TaskScheduler.Default).Unwrap();
        }
    }

    private void PersistConversationHistoryFireAndForget()
    {
        var store = ActiveStore;
        var folder = ActiveFolder;
        var sessionId = ActiveSessionId;
        if (store is null || folder is null || !sessionId.HasValue || _chatService is null) return;

        var historyJson = _chatService.SerializeHistory();
        var write = Task.Run(async () =>
        {
            try
            {
                await store.SaveConversationHistoryAsync(folder, sessionId.Value, historyJson);

                var index = await store.GetSessionIndexAsync(folder);
                var entry = index.FirstOrDefault(e => e.Id == sessionId.Value);
                if (entry is not null)
                {
                    entry.LastActivityUtc = DateTime.UtcNow;
                    await store.UpdateSessionAsync(folder, entry);
                }
            }
            catch { /* best effort */ }
        });
        lock (_messageWriteLock) { _historyWrites = Task.WhenAll(_historyWrites, write); }
    }

    // The history writes still running; FlushPersistenceAsync waits for them.
    private Task _historyWrites = Task.CompletedTask;

    /// <summary>
    /// Completes when every write of this chat's messages and history asked
    /// for so far is on disk, and the history is saved once more as it is
    /// now. A fork reads both right after a turn, when the last writes may
    /// still run, and after Stop the CLI can still stream a message that
    /// moves the history's last message on.
    /// </summary>
    public async Task FlushPersistenceAsync()
    {
        Task pending;
        lock (_messageWriteLock) pending = Task.WhenAll(_messageWriteTail, _historyWrites);
        await pending;

        // After the earlier writes, so none of them can overwrite this one.
        PersistConversationHistoryFireAndForget();
        lock (_messageWriteLock) pending = _historyWrites;
        await pending;
    }

    private void PersistTitleUpdateFireAndForget(string title)
    {
        var store = ActiveStore;
        var folder = ActiveFolder;
        var sessionId = ActiveSessionId;
        if (store is null || folder is null || !sessionId.HasValue) return;

        _ = Task.Run(async () =>
        {
            try
            {
                var index = await store.GetSessionIndexAsync(folder);
                var entry = index.FirstOrDefault(e => e.Id == sessionId.Value);
                if (entry is not null)
                {
                    entry.Title = title;
                    entry.LastActivityUtc = DateTime.UtcNow;
                    await store.UpdateSessionAsync(folder, entry);
                }
            }
            catch { /* best effort */ }
        });
    }

    private void RequestScroll() => ScrollRequested?.Invoke();

    private static T ParseEnum<T>(string value) where T : struct
        => Enum.TryParse<T>(value, ignoreCase: true, out var result) ? result : default;

    private static System.Windows.Threading.Dispatcher UiDispatcher
        => Application.Current?.Dispatcher ?? System.Windows.Threading.Dispatcher.CurrentDispatcher;

    private static void Dispatch(Action action)
    {
        var dispatcher = UiDispatcher;
        if (dispatcher.CheckAccess())
            action();
        else
            dispatcher.BeginInvoke(action);
    }

    /// <summary>
    /// Sets a disposable scope (typically the DI <c>ServiceProvider</c>) that
    /// will be disposed when this view model is disposed, cascading disposal to
    /// the <c>ClaudeCliChatService</c> → <c>ClaudeCliProcessHost</c> (kills the
    /// child process and tears down the permission pipe).
    /// </summary>
    public void SetServiceScope(IDisposable scope) => _serviceScope = scope;

    public void Dispose()
    {
        // A card held back for its answer is saved now: closing the chat
        // would otherwise lose it for good. First, while the session is known.
        try { FlushTurnMarker(); } catch { }

        try { _activityTimer?.Stop(); } catch { }
        try { EditorContextProvider = null; } catch { }
        try { DebuggerModeSource = null; } catch { }
        DisposeConflicts();

        // Closing the window kills the CLI, so the row must not go on claiming
        // the session works or waits.
        if (SessionInfo is not null)
        {
            SessionInfo.Activity = SessionActivity.Idle;
            SessionInfo.ActivityStatus = string.Empty;
            SessionInfo.ActivityElapsed = string.Empty;
            SessionInfo.HasBackgroundTasks = false;
            // A dispatched update still in the queue must not bring it back.
            _sessionInfo = null;
        }

        try
        {
            if (_chatService is not null)
            {
                _chatService.UsageChanged -= OnChatServiceUsageChanged;
                _chatService.ModelChanged -= OnChatServiceModelChanged;
                _chatService.UnsolicitedTurnStarted -= OnUnsolicitedTurnStarted;
                _chatService.UnsolicitedTurnCompleted -= OnUnsolicitedTurnCompleted;
                _chatService.AppliedEffortChanged -= OnChatServiceAppliedEffortChanged;
                _chatService.FastModeChanged -= OnChatServiceFastModeChanged;
                _chatService.AdvisorChanged -= OnChatServiceAdvisorChanged;
                _chatService.BackgroundTasksChanged -= OnChatServiceBackgroundTasksChanged;
                _chatService.MessageStarted -= OnChatServiceMessageStarted;
                _chatService.PermissionModeChanged -= OnChatServicePermissionModeChanged;
                _chatService.PermissionModeRejected -= OnChatServicePermissionModeRejected;
                _chatService.StepBackgroundStateChanged -= OnChatServiceStepBackgroundStateChanged;
                _chatService.StepCanMoveToBackground -= OnChatServiceStepCanMoveToBackground;
                _chatService.StepFileChanged -= OnChatServiceStepFileChanged;
                _chatService.PromptSuggested -= OnChatServicePromptSuggested;
                _chatService.TaskProgressSummary -= OnChatServiceTaskProgressSummary;
                if (_chatService is ISharedInstructions sharedInstructions)
                    sharedInstructions.SharedInstructionsNotLoaded -= OnSharedInstructionsNotLoaded;
            }
            // Static: without this, a closed session stays reachable from the catalog.
            ClaudeModelCatalog.ReportedChanged -= OnReportedModelsChanged;
            ClaudeCommandCatalog.ReportedChanged -= OnReportedCommandsChanged;
        }
        catch { }
        DisposeSideQuestions();
        try { (_chatService as IDisposable)?.Dispose(); } catch { }
        try { _serviceScope?.Dispose(); } catch { }
    }
}

public enum SessionActivity
{
    Idle,
    Busy,
    AwaitingUser,
    Completed
}
