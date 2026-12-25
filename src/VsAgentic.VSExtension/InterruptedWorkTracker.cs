using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using Microsoft.Win32;
using VsAgentic.Services.InterruptedWork;
using VsAgentic.UI.ViewModels;

namespace VsAgentic.VSExtension;

/// <summary>
/// Saves what the open chats are working on, while they work, so the next
/// Visual Studio can offer to resume it. Used on the UI thread.
/// </summary>
internal sealed class InterruptedWorkTracker : IDisposable
{
    private readonly InterruptedWorkStore _store;
    private readonly Dispatcher _dispatcher;
    private readonly Action<string, Exception?> _logFailure;
    private readonly Dictionary<ChatSessionViewModel, TrackedChat> _chats = new();

    // Writes run one after another, in the order they were asked for.
    private Task _writes = Task.CompletedTask;

    // Windows is shutting down and may end the agents before Visual Studio.
    // Their work then looks finished, but it was interrupted.
    private bool _windowsIsEnding;

    public InterruptedWorkTracker(InterruptedWorkStore store, Dispatcher dispatcher, Action<string, Exception?> logFailure)
    {
        _store = store;
        _dispatcher = dispatcher;
        _logFailure = logFailure;
        SystemEvents.SessionEnding += OnSessionEnding;
    }

    /// <summary>Raised when a chat starts a turn: its folder and session id.</summary>
    public event Action<string, int>? TurnStarted;

    public void Track(ChatSessionViewModel chat, string folderPath, int sessionId)
    {
        if (_chats.ContainsKey(chat)) return;

        var tracked = new TrackedChat(chat, folderPath, sessionId);
        tracked.OnPropertyChanged = (_, e) =>
        {
            if (e.PropertyName is nameof(ChatSessionViewModel.IsBusy)) ScheduleSave(tracked);
        };
        tracked.OnTasksChanged = (_, _) => ScheduleSave(tracked);
        tracked.OnTurnStarted = () =>
        {
            // A turn after all: the user cancelled the shutdown and works on.
            _windowsIsEnding = false;
            TurnStarted?.Invoke(folderPath, sessionId);
        };

        chat.PropertyChanged += tracked.OnPropertyChanged;
        chat.BackgroundTaskItems.CollectionChanged += tracked.OnTasksChanged;
        chat.TurnStarted += tracked.OnTurnStarted;
        _chats[chat] = tracked;

        // Saved while idle too: it tells the other Visual Studio processes
        // that the chat is open here.
        Save(tracked, tracked.TakeSnapshot());
    }

    /// <param name="interrupted">
    /// True when the chat closes because Visual Studio or the solution does.
    /// False when the user closed the chat, which also ends its work, but by
    /// choice.
    /// </param>
    public void Untrack(ChatSessionViewModel chat, bool interrupted)
    {
        if (!_chats.TryGetValue(chat, out var tracked)) return;

        _chats.Remove(chat);
        chat.PropertyChanged -= tracked.OnPropertyChanged;
        chat.BackgroundTaskItems.CollectionChanged -= tracked.OnTasksChanged;
        chat.TurnStarted -= tracked.OnTurnStarted;

        // The last state saved counts once Windows is ending.
        var state = _windowsIsEnding ? tracked.Saved : tracked.TakeSnapshot();
        if (interrupted && state is not null && state.HasWork())
            Enqueue(() => _store.Save(tracked.FolderPath, tracked.Key, state, released: true));
        else
            Enqueue(() => _store.Delete(tracked.FolderPath, tracked.SessionId, tracked.Key));
    }

    public void Dispose()
    {
        SystemEvents.SessionEnding -= OnSessionEnding;
        foreach (var chat in _chats.Keys.ToList())
            Untrack(chat, interrupted: true);
        Flush();
    }

    /// <summary>Waits until everything is on disk, for a short while at most.</summary>
    public void Flush()
    {
#pragma warning disable VSTHRD002 // The writes never need the UI thread, and there is no later moment to finish them.
        try { _writes.Wait(TimeSpan.FromSeconds(2)); }
        catch (AggregateException) { }
#pragma warning restore VSTHRD002
    }

    private void OnSessionEnding(object sender, SessionEndingEventArgs e)
    {
        if (!_dispatcher.CheckAccess())
        {
            _ = _dispatcher.BeginInvoke(new Action(() => OnSessionEnding(sender, e)));
            return;
        }

        foreach (var tracked in _chats.Values)
            SaveIfChanged(tracked);
        _windowsIsEnding = true;
        Flush();
    }

    // The list of background tasks is emptied and filled again on each update,
    // so its state is read once the update is through.
    private void ScheduleSave(TrackedChat tracked)
    {
        if (tracked.SaveScheduled) return;
        tracked.SaveScheduled = true;
        _ = _dispatcher.BeginInvoke(new Action(() =>
        {
            tracked.SaveScheduled = false;
            if (_chats.ContainsKey(tracked.Chat) && !_windowsIsEnding)
                SaveIfChanged(tracked);
        }));
    }

    private void SaveIfChanged(TrackedChat tracked)
    {
        var state = tracked.TakeSnapshot();
        if (tracked.Saved is { } saved
            && saved.IsAnswering == state.IsAnswering
            && saved.BackgroundWork.SequenceEqual(state.BackgroundWork))
            return;

        Save(tracked, state);
    }

    private void Save(TrackedChat tracked, InterruptedWorkRecord state)
    {
        tracked.Saved = state;
        Enqueue(() => _store.Save(tracked.FolderPath, tracked.Key, state));
    }

    private void Enqueue(Action write)
    {
        _writes = _writes.ContinueWith(_ =>
        {
            try { write(); }
            catch (Exception ex) { _logFailure("Could not save the work in progress of a chat", ex); }
        }, TaskScheduler.Default);
    }

    private sealed class TrackedChat
    {
        public TrackedChat(ChatSessionViewModel chat, string folderPath, int sessionId)
        {
            Chat = chat;
            FolderPath = folderPath;
            SessionId = sessionId;
        }

        public ChatSessionViewModel Chat { get; }
        public string FolderPath { get; }
        public int SessionId { get; }
        public string Key { get; } = Guid.NewGuid().ToString("N");

        public InterruptedWorkRecord? Saved { get; set; }
        public bool SaveScheduled { get; set; }

        public PropertyChangedEventHandler? OnPropertyChanged { get; set; }
        public NotifyCollectionChangedEventHandler? OnTasksChanged { get; set; }
        public Action? OnTurnStarted { get; set; }

        /// <summary>The work in progress, without what the user is stopping.</summary>
        public InterruptedWorkRecord TakeSnapshot() => new()
        {
            SessionId = SessionId,
            IsAnswering = Chat.IsAnswering,
            BackgroundWork = Chat.BackgroundTaskItems
                .Where(t => !t.IsStopping)
                .Select(t => t.Description)
                .ToList(),
        };
    }
}
