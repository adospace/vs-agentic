using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VsAgentic.Services.Abstractions;
using VsAgentic.Services.Models;

namespace VsAgentic.UI.ViewModels;

public partial class SessionInfo : ObservableObject
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");

    /// <summary>
    /// The persisted session ID from the store. Null for sessions not yet saved.
    /// </summary>
    public int? PersistedId { get; set; }

    [ObservableProperty]
    private string _name = "New Session";

    [ObservableProperty]
    private DateTime _lastActivity = DateTime.Now;

    /// <summary>
    /// Friendly relative representation of <see cref="LastActivity"/>
    /// (e.g. "today at 12:45", "yesterday", "3 days ago", "2 months ago").
    /// </summary>
    public string LastActivityDisplay => FormatLastActivity(LastActivity);

    private static string FormatLastActivity(DateTime when)
    {
        var now = DateTime.Now;
        var days = (now.Date - when.Date).Days;

        if (days <= 0)
            return $"today at {when.ToString("t", System.Globalization.CultureInfo.CurrentCulture)}";
        if (days == 1)
            return "yesterday";
        if (days < 7)
            return $"{days} days ago";
        if (days < 14)
            return "1 week ago";
        if (days < 30)
            return $"{days / 7} weeks ago";
        if (days < 60)
            return "1 month ago";
        if (days < 365)
            return $"{days / 30} months ago";
        if (days < 730)
            return "1 year ago";
        return $"{days / 365} years ago";
    }

    partial void OnLastActivityChanged(DateTime value)
        => OnPropertyChanged(nameof(LastActivityDisplay));

    [ObservableProperty]
    private bool _isActive;

    /// <summary>
    /// Pinned sessions stay at the top of the list.
    /// </summary>
    [ObservableProperty]
    private bool _isPinned;

    /// <summary>
    /// True while the session sits in the archive, which is a separate view of
    /// the same list. Mirrors <see cref="SessionEntry.ArchivedUtc"/>.
    /// </summary>
    [ObservableProperty]
    private bool _isArchived;

    /// <summary>
    /// True on the first unpinned row when pinned rows sit above it in the
    /// visible list. The row draws a separator there, so the two groups read
    /// apart. Set by <see cref="SessionListViewModel"/>.
    /// </summary>
    [ObservableProperty]
    private bool _startsUnpinnedGroup;

    /// <summary>
    /// True while the row shows its inline rename box. Only one session at a
    /// time is in this state.
    /// </summary>
    [ObservableProperty]
    private bool _isRenaming;

    /// <summary>
    /// Scratch buffer for the rename box, so cancelling leaves
    /// <see cref="Name"/> untouched.
    /// </summary>
    [ObservableProperty]
    private string _editingName = string.Empty;

    /// <summary>
    /// True once the user renamed this session by hand; mirrors
    /// <see cref="SessionEntry.TitleIsCustom"/>.
    /// </summary>
    public bool HasCustomTitle { get; set; }

    /// <summary>
    /// Cumulative USD cost for this session. Null until the first message is sent.
    /// </summary>
    [ObservableProperty]
    private decimal? _sessionCost;

    /// <summary>
    /// Formatted cost string shown in the session list (e.g. "$0.0042").
    /// Empty string when cost is not yet available.
    /// </summary>
    public string SessionCostDisplay => SessionCost.HasValue
        ? $"${SessionCost.Value:F2}"
        : string.Empty;

    partial void OnSessionCostChanged(decimal? value)
        => OnPropertyChanged(nameof(SessionCostDisplay));

    /// <summary>
    /// What the open session is doing right now. Copied from its
    /// <see cref="ChatSessionViewModel"/>; Idle for a session with no window.
    /// </summary>
    [ObservableProperty]
    private SessionActivity _activity;

    /// <summary>
    /// The line the row shows instead of "Last activity" while the session
    /// works, waits or runs background tasks. While a turn runs it is the same
    /// step as the bar under the chat; the time is in <see cref="ActivityElapsed"/>.
    /// </summary>
    [ObservableProperty]
    private string _activityStatus = string.Empty;

    /// <summary>
    /// The time since the turn started, shown after <see cref="ActivityStatus"/>
    /// as its own element, as in the bar under the chat. Empty outside a turn.
    /// </summary>
    [ObservableProperty]
    private string _activityElapsed = string.Empty;

    /// <summary>
    /// Commands started with run_in_background still run after the turn.
    /// </summary>
    [ObservableProperty]
    private bool _hasBackgroundTasks;

    /// <summary>
    /// Where the current search term occurs in the conversation. Null when
    /// there is no search, or the term occurs only in the name or nowhere.
    /// </summary>
    [ObservableProperty]
    private SessionSearchHit? _searchHit;
}

public partial class SessionListViewModel : ObservableObject
{
    private ISessionStore? _sessionStore;
    private string? _folderPath;

    public ObservableCollection<SessionInfo> Sessions { get; } = new();

    public ICollectionView FilteredSessions { get; }

    [ObservableProperty]
    private SessionInfo? _selectedSession;

    [ObservableProperty]
    private string _searchText = string.Empty;

    /// <summary>
    /// Switches the list between the normal sessions and the archive. The two
    /// never show together, so "Restore" and "Delete permanently" can only be
    /// reached where they make sense.
    /// </summary>
    [ObservableProperty]
    private bool _showArchived;

    public event Action<SessionInfo>? SessionOpenRequested;
    public event Action<SessionInfo>? SessionRemoved;

    /// <summary>
    /// Asked before a session is deleted; returns true to go ahead. The host
    /// supplies it, because deleting a session is not reversible and the shell
    /// owns the dialog. Left null the delete proceeds unasked, which keeps the
    /// view model usable outside Visual Studio.
    /// </summary>
    public Func<SessionInfo, bool>? ConfirmDelete { get; set; }

    /// <summary>
    /// Shortest term that is also looked up in the conversations. A single
    /// character matches nearly every session and says nothing.
    /// </summary>
    private const int MinContentSearchLength = 2;

    /// <summary>
    /// Pause in typing before the conversations are searched. Every search
    /// reads all sessions of the workspace, so one per keystroke is wasted work.
    /// </summary>
    private static readonly TimeSpan ContentSearchDelay = TimeSpan.FromMilliseconds(250);

    private CancellationTokenSource? _contentSearchCts;

    public SessionListViewModel()
    {
        FilteredSessions = CollectionViewSource.GetDefaultView(Sessions);
        FilteredSessions.Filter = obj =>
            obj is SessionInfo s
            && s.IsArchived == ShowArchived
            && (string.IsNullOrWhiteSpace(SearchText)
                || s.Name.IndexOf(SearchText, StringComparison.OrdinalIgnoreCase) >= 0
                || s.SearchHit is not null);

        Sessions.CollectionChanged += (_, _) => OnPropertyChanged(nameof(ArchiveButtonText));

        // Fires on every add, remove, move and filter refresh.
        FilteredSessions.CollectionChanged += (_, _) =>
        {
            UpdatePinnedBoundary();
            OnPropertyChanged(nameof(FilterSummary));
        };
    }

    /// <summary>
    /// True while a search term hides part of the list. The view marks the
    /// list as filtered, so a term typed earlier is not forgotten.
    /// </summary>
    public bool IsFiltered => !string.IsNullOrWhiteSpace(SearchText);

    /// <summary>
    /// How many sessions of the current view the search term leaves visible,
    /// e.g. "9 of 104 sessions shown".
    /// </summary>
    public string FilterSummary
    {
        get
        {
            var shown = FilteredSessions.Cast<object>().Count();
            var total = Sessions.Count(s => s.IsArchived == ShowArchived);
            var noun = ShowArchived ? "archived sessions" : "sessions";
            return $"{shown} of {total} {noun} shown";
        }
    }

    /// <summary>
    /// Empties the search box, which shows the whole list again.
    /// </summary>
    [RelayCommand]
    private void ClearSearch() => SearchText = string.Empty;

    /// <summary>
    /// Marks the row where the pinned group ends. Works on the visible list,
    /// so a search that hides every pinned row also hides the separator.
    /// </summary>
    private void UpdatePinnedBoundary()
    {
        var pinnedAbove = false;
        var marked = false;

        foreach (SessionInfo session in FilteredSessions)
        {
            var starts = !marked && pinnedAbove && !session.IsPinned;
            session.StartsUnpinnedGroup = starts;
            marked |= starts;
            pinnedAbove |= session.IsPinned;
        }
    }

    partial void OnSearchTextChanged(string value)
    {
        // The name filter applies at once. Hits from the previous term stay
        // until the new search returns: while the user types on, the old term
        // is part of the new one, and clearing them would make rows blink out
        // and back.
        FilteredSessions.Refresh();
        OnPropertyChanged(nameof(IsFiltered));
        _ = SearchContentAsync(value);
    }

    /// <summary>
    /// Looks the term up in the saved conversations and marks the sessions
    /// that contain it. A newer call cancels an older one, so only the hits
    /// for the latest term are applied.
    /// </summary>
    private async Task SearchContentAsync(string text)
    {
        _contentSearchCts?.Cancel();
        var cts = new CancellationTokenSource();
        _contentSearchCts = cts;

        var query = text.Trim();
        if (query.Length < MinContentSearchLength || _sessionStore is null || _folderPath is null)
        {
            ApplySearchHits(Array.Empty<SessionSearchHit>());
            return;
        }

        try
        {
            await Task.Delay(ContentSearchDelay, cts.Token);
            var hits = await _sessionStore.SearchMessagesAsync(_folderPath, query, cts.Token);
            if (!cts.IsCancellationRequested)
                ApplySearchHits(hits);
        }
        catch (OperationCanceledException)
        {
            // A newer term took over.
        }
        catch
        {
            // Best effort — the name filter still works without it.
        }
    }

    private void ApplySearchHits(IReadOnlyList<SessionSearchHit> hits)
    {
        var byId = hits.ToDictionary(h => h.SessionId);
        foreach (var session in Sessions)
        {
            session.SearchHit = session.PersistedId is int id && byId.TryGetValue(id, out var hit)
                ? hit
                : null;
        }

        FilteredSessions.Refresh();
    }

    partial void OnShowArchivedChanged(bool value)
    {
        FilteredSessions.Refresh();
        OnPropertyChanged(nameof(ArchiveButtonText));

        // The previous selection belongs to the view being left, so it is no
        // longer in the list the user can see.
        SelectedSession = null;
    }

    /// <summary>
    /// Label of the button that switches views, carrying the archive count so
    /// the user can see there is something in there without opening it.
    /// </summary>
    public string ArchiveButtonText => ShowArchived
        ? "Back to sessions"
        : $"Archive ({Sessions.Count(s => s.IsArchived)})";

    /// <summary>
    /// Initializes the view model with a session store and folder path for persistence.
    /// </summary>
    public void Initialize(ISessionStore sessionStore, string folderPath)
    {
        _sessionStore = sessionStore;
        _folderPath = folderPath;
    }

    /// <summary>
    /// Loads previously saved sessions from the store into the Sessions collection.
    /// </summary>
    public async Task LoadSessionsAsync()
    {
        if (_sessionStore is null || _folderPath is null) return;

        var entries = await _sessionStore.GetSessionIndexAsync(_folderPath);
        Sessions.Clear();

        foreach (var entry in entries
                     .OrderByDescending(e => e.IsPinned)
                     .ThenByDescending(e => e.LastActivityUtc))
        {
            var info = new SessionInfo
            {
                PersistedId = entry.Id,
                Name = entry.Title,
                HasCustomTitle = entry.TitleIsCustom,
                IsPinned = entry.IsPinned,
                IsArchived = entry.ArchivedUtc.HasValue,
                LastActivity = entry.LastActivityUtc.ToLocalTime(),
                IsActive = false
            };

            Sessions.Add(info);
        }

        // A new workspace brings new sessions, which the term in the box has
        // not been looked up in yet.
        if (!string.IsNullOrWhiteSpace(SearchText))
            _ = SearchContentAsync(SearchText);
    }

    [RelayCommand]
    public async Task NewSessionAsync()
    {
        // A new session is never archived, so it would be created into a list
        // that cannot show it.
        ShowArchived = false;

        var session = new SessionInfo
        {
            Name = $"Chat {Sessions.Count + 1}",
            IsActive = true
        };

        if (_sessionStore is not null && _folderPath is not null)
        {
            try
            {
                var entry = await _sessionStore.CreateSessionAsync(_folderPath, session.Name);
                session.PersistedId = entry.Id;
            }
            catch { /* best effort — session works in-memory even if persistence fails */ }
        }

        // Newest first, but below whatever the user pinned.
        Sessions.Insert(Sessions.TakeWhile(s => s.IsPinned).Count(), session);
        SelectedSession = session;
        SessionOpenRequested?.Invoke(session);
    }

    /// <summary>
    /// Called when the user starts a turn in an open session. The row moves to
    /// the top of its group. The store saves the activity when the turn ends,
    /// so the next load keeps the row there.
    /// </summary>
    public void OnTurnStarted(SessionInfo session)
    {
        if (session.IsArchived || !Sessions.Contains(session)) return;
        MoveToTopOfGroup(session);
    }

    /// <summary>
    /// Marks the session as active now and moves it to the top: of the list
    /// when it is pinned, otherwise just below the pinned rows.
    /// </summary>
    private void MoveToTopOfGroup(SessionInfo session)
    {
        session.LastActivity = DateTime.Now;

        var target = session.IsPinned ? 0 : Sessions.TakeWhile(s => s.IsPinned).Count();
        var current = Sessions.IndexOf(session);
        if (current != target)
            Sessions.Move(current, target);
    }

    /// <summary>
    /// Turns a chat's saved state into that of a fork. Set by the host; left
    /// null, Fork does nothing.
    /// </summary>
    public IConversationForker? Forker { get; set; }

    /// <summary>
    /// Tells the user why a chat could not be forked. Set by the host, which
    /// owns the dialog.
    /// </summary>
    public Action<string>? ReportForkProblem { get; set; }

    /// <summary>
    /// Waits until an open chat has written what it asked to write. Set by
    /// the host, which knows the open chats; left null, a fork reads what is
    /// on disk.
    /// </summary>
    public Func<SessionInfo, Task>? FlushSessionWrites { get; set; }

    /// <summary>Added to the name of a fork, as the session list shows it.</summary>
    public const string ForkSuffix = " (fork)";

    /// <summary>
    /// Opens a new chat that continues this one's conversation from its last
    /// answer. The transcript is copied, so the new chat shows what led up to
    /// it; the agent copies its own side on the fork's first message. The
    /// original stays as it is, and what either chat says afterwards stays out
    /// of the other.
    /// </summary>
    /// <remarks>
    /// The parameter is <c>object?</c> for the reason given on
    /// <see cref="ArchiveSessionAsync"/>.
    /// </remarks>
    /// <summary>
    /// Why <paramref name="source"/> cannot be forked now, in words for the
    /// user; null when it can. The checks that need no disk.
    /// </summary>
    public string? WhyCannotFork(SessionInfo source)
    {
        if (source.IsArchived) return "An archived chat cannot be forked. Restore it first.";
        if (_sessionStore is null || _folderPath is null || Forker is null || !source.PersistedId.HasValue)
            return "This chat is not saved, so it cannot be forked.";

        // A running turn has saved only part of what it did, and the copy
        // would end in the middle of it.
        if (source.Activity is SessionActivity.Busy or SessionActivity.AwaitingUser)
            return "Wait until the chat has finished its answer, then fork it.";
        return null;
    }

    [RelayCommand]
    private async Task ForkSessionAsync(object? parameter)
    {
        if (parameter is not SessionInfo source) return;
        if (WhyCannotFork(source) is { } reason)
        {
            ReportForkProblem?.Invoke(reason);
            return;
        }
        if (_sessionStore is null || _folderPath is null || Forker is null || !source.PersistedId.HasValue) return;

        var store = _sessionStore;
        var folder = _folderPath;
        var sourceId = source.PersistedId.Value;

        string? forkHistory;
        IReadOnlyList<PersistedMessage> messages;
        try
        {
            // The chat writes its last answer and its history in the
            // background after a turn; a fork right after it would otherwise
            // read the turn before.
            if (FlushSessionWrites is { } flush)
                await flush(source);

            forkHistory = Forker.CreateForkHistory(await store.GetConversationHistoryAsync(folder, sourceId));
            messages = forkHistory is null
                ? Array.Empty<PersistedMessage>()
                : await store.GetMessagesAsync(folder, sourceId);
        }
        catch (Exception ex)
        {
            ReportForkProblem?.Invoke("The chat could not be read: " + ex.Message);
            return;
        }

        if (forkHistory is null)
        {
            ReportForkProblem?.Invoke("This chat has no answer to continue from yet.");
            return;
        }

        var name = source.Name + ForkSuffix;
        SessionEntry entry;
        try
        {
            entry = await store.CreateSessionAsync(folder, name);
            if (source.HasCustomTitle)
            {
                entry.TitleIsCustom = true;
                await store.UpdateSessionAsync(folder, entry);
            }

            var copy = await CopyImagesAsync(store, folder, sourceId, entry.Id, messages);
            if (Forker.CopiesToTheEnd(forkHistory))
                copy = WithLateForkNotice(copy);
            await store.SaveMessagesAsync(folder, entry.Id, copy);
            await store.SaveConversationHistoryAsync(folder, entry.Id, forkHistory);
        }
        catch (Exception ex)
        {
            ReportForkProblem?.Invoke("The fork could not be saved: " + ex.Message);
            return;
        }

        ShowArchived = false;

        // Not active yet: the host restores the copied transcript when it
        // opens a session that is not.
        var fork = new SessionInfo
        {
            PersistedId = entry.Id,
            Name = name,
            HasCustomTitle = entry.TitleIsCustom,
            LastActivity = DateTime.Now,
        };

        Sessions.Insert(Sessions.TakeWhile(s => s.IsPinned).Count(), fork);
        SelectedSession = fork;
        SessionOpenRequested?.Invoke(fork);
    }

    /// <summary>
    /// The copy with a notice at its end: the original was saved by a version
    /// that did not keep its last message, so Claude's copy is taken at the
    /// fork's first message and holds whatever the original says until then.
    /// </summary>
    private static IReadOnlyList<PersistedMessage> WithLateForkNotice(IReadOnlyList<PersistedMessage> copy)
    {
        var withNotice = new List<PersistedMessage>(copy);
        withNotice.Add(new PersistedMessage
        {
            Ordinal = copy.Count == 0 ? 0 : copy.Max(m => m.Ordinal) + 1,
            ItemType = nameof(ChatItemType.Notice),
            Content = "The original chat was saved by an earlier version, so Claude's copy of it is taken when you "
                    + "send the first message here. Anything the original chat says before then is in that copy too.",
            StatusText = nameof(OutputItemStatus.Info),
            CreatedUtc = DateTime.UtcNow
        });
        return withNotice;
    }

    /// <summary>
    /// Gives the copy its own image files, so deleting either chat leaves the
    /// other's thumbnails. An image that cannot be copied is left out of the
    /// copy, as a missing file is left out when a chat is restored.
    /// </summary>
    private static async Task<IReadOnlyList<PersistedMessage>> CopyImagesAsync(
        ISessionStore store, string folder, int sourceId, int targetId, IReadOnlyList<PersistedMessage> messages)
    {
        var copies = new List<PersistedMessage>(messages.Count);
        foreach (var message in messages)
        {
            List<string>? names = null;
            if (message.ImageFileNames is { Count: > 0 })
            {
                names = new List<string>(message.ImageFileNames.Count);
                foreach (var fileName in message.ImageFileNames)
                {
                    try
                    {
                        if (await store.GetImageAsync(folder, sourceId, fileName) is { } image)
                            names.Add(await store.SaveImageAsync(folder, targetId, image));
                    }
                    catch
                    {
                        // One thumbnail short; the conversation still copies.
                    }
                }
            }

            copies.Add(new PersistedMessage
            {
                Ordinal = message.Ordinal,
                ItemType = message.ItemType,
                Content = message.Content,
                ToolName = message.ToolName,
                Title = message.Title,
                Body = message.Body,
                BodyMode = message.BodyMode,
                ExpanderTitle = message.ExpanderTitle,
                StatusText = message.StatusText,
                StepId = message.StepId,
                ParentId = message.ParentId,
                ImageFileNames = names is { Count: > 0 } ? names : null,
                FileChange = message.FileChange,
                CreatedUtc = message.CreatedUtc,
            });
        }
        return copies;
    }

    /// <summary>
    /// Pins or unpins a session and moves it to its place in the list.
    /// </summary>
    [RelayCommand]
    private async Task TogglePinAsync(SessionInfo? session)
    {
        if (session is null) return;

        session.IsPinned = !session.IsPinned;
        ApplyPinnedOrder();

        // A row already in place does not move, so the list raises no change.
        UpdatePinnedBoundary();

        if (session.PersistedId.HasValue && _sessionStore is not null && _folderPath is not null)
        {
            try
            {
                var index = await _sessionStore.GetSessionIndexAsync(_folderPath);
                var entry = index.FirstOrDefault(e => e.Id == session.PersistedId.Value);
                if (entry is not null)
                {
                    entry.IsPinned = session.IsPinned;
                    await _sessionStore.UpdateSessionAsync(_folderPath, entry);
                }
            }
            catch { /* best effort — the order still holds for this session */ }
        }
    }

    /// <summary>
    /// Moves pinned sessions to the top. OrderBy is stable, so the relative
    /// order inside each group survives — pinning and unpinning only ever
    /// moves the one row across the boundary.
    /// </summary>
    private void ApplyPinnedOrder()
    {
        var ordered = Sessions.OrderByDescending(s => s.IsPinned).ToList();

        for (var target = 0; target < ordered.Count; target++)
        {
            var current = Sessions.IndexOf(ordered[target]);
            if (current != target)
                Sessions.Move(current, target);
        }
    }

    [RelayCommand]
    private void OpenSession(SessionInfo? session)
    {
        if (session is null) return;

        SelectedSession = session;

        // An archived session does not open. Restoring it first is one click,
        // and it keeps a session the user is working in out of the archive,
        // where the startup clean-up would eventually delete it.
        if (session.IsArchived) return;

        SessionOpenRequested?.Invoke(session);
    }

    /// <summary>
    /// Puts a row into inline rename mode. Any other row being renamed is
    /// closed first, so only one rename box is ever open.
    /// </summary>
    [RelayCommand]
    private void BeginRename(object? parameter)
    {
        if (parameter is not SessionInfo session) return;

        foreach (var other in Sessions)
        {
            if (!ReferenceEquals(other, session))
                other.IsRenaming = false;
        }

        session.EditingName = session.Name;
        session.IsRenaming = true;
    }

    [RelayCommand]
    private void CancelRename(SessionInfo? session)
    {
        if (session is null) return;
        session.IsRenaming = false;
        session.EditingName = session.Name;
    }

    /// <summary>
    /// Applies the typed name and persists it. A blank or unchanged name is
    /// treated as a cancel.
    /// </summary>
    [RelayCommand]
    private async Task CommitRenameAsync(SessionInfo? session)
    {
        if (session is null || !session.IsRenaming) return;

        session.IsRenaming = false;

        var newName = session.EditingName?.Trim() ?? string.Empty;
        if (newName.Length == 0 || newName == session.Name)
        {
            session.EditingName = session.Name;
            return;
        }

        session.Name = newName;
        session.HasCustomTitle = true;

        // The name is part of the filter predicate, so a rename can move the
        // row in or out of the current search results.
        FilteredSessions.Refresh();

        if (session.PersistedId.HasValue && _sessionStore is not null && _folderPath is not null)
        {
            try
            {
                var index = await _sessionStore.GetSessionIndexAsync(_folderPath);
                var entry = index.FirstOrDefault(e => e.Id == session.PersistedId.Value);
                if (entry is not null)
                {
                    // Leave LastActivityUtc alone — renaming is not activity and
                    // must not reorder the list.
                    entry.Title = newName;
                    entry.TitleIsCustom = true;
                    await _sessionStore.UpdateSessionAsync(_folderPath, entry);
                }
            }
            catch { /* best effort — the new name still shows in this session */ }
        }
    }

    [RelayCommand]
    private async Task RemoveSessionAsync(object? parameter)
    {
        if (parameter is not SessionInfo session) return;
        if (ConfirmDelete is not null && !ConfirmDelete(session)) return;

        session.IsActive = false;
        Sessions.Remove(session);
        SessionRemoved?.Invoke(session);

        if (session.PersistedId.HasValue && _sessionStore is not null && _folderPath is not null)
        {
            try
            {
                await _sessionStore.DeleteSessionAsync(_folderPath, session.PersistedId.Value);
            }
            catch { /* best effort */ }
        }

        if (SelectedSession == session)
            SelectedSession = Sessions.FirstOrDefault();
    }

    /// <summary>
    /// Moves a session into the archive. This is what the row's main action
    /// does now, so the plain gesture is the reversible one. No confirmation:
    /// the point of the archive is that the step can be taken back.
    /// </summary>
    /// <remarks>
    /// The parameter is typed <c>object?</c> on purpose. The menu reads it from
    /// the row's DataContext, and once the row leaves the list WPF swaps that
    /// for its DisconnectedItem placeholder. A typed command would throw from
    /// CanExecute and take Visual Studio down with it.
    /// </remarks>
    [RelayCommand]
    private Task ArchiveSessionAsync(object? parameter) => SetArchivedAsync(parameter as SessionInfo, archived: true);

    /// <summary>
    /// Takes a session back out of the archive, into the normal list.
    /// </summary>
    [RelayCommand]
    private Task RestoreSessionAsync(object? parameter) => SetArchivedAsync(parameter as SessionInfo, archived: false);

    private async Task SetArchivedAsync(SessionInfo? session, bool archived)
    {
        if (session is null || session.IsArchived == archived) return;

        session.IsArchived = archived;

        // The store counts a restore as activity, so the row shows it and
        // takes the place the next load gives it: newest in its group.
        if (!archived)
            MoveToTopOfGroup(session);

        // The row belongs to the other view now, so it leaves the one on
        // screen. Its window goes with it when it is archived; restoring does
        // not reopen a window the user did not ask for.
        FilteredSessions.Refresh();
        OnPropertyChanged(nameof(ArchiveButtonText));

        if (archived)
        {
            session.IsActive = false;
            SessionRemoved?.Invoke(session);
        }

        if (SelectedSession == session)
            SelectedSession = null;

        if (session.PersistedId.HasValue && _sessionStore is not null && _folderPath is not null)
        {
            try
            {
                await _sessionStore.SetSessionArchivedAsync(_folderPath, session.PersistedId.Value, archived);
            }
            catch { /* best effort — the list still reflects the choice for this run */ }
        }
    }

    /// <summary>
    /// Switches between the normal list and the archive.
    /// </summary>
    [RelayCommand]
    private void ToggleArchiveView() => ShowArchived = !ShowArchived;
}
