using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VsAgentic.Services.InterruptedWork;

namespace VsAgentic.UI.ViewModels;

/// <summary>
/// The chats whose work stopped when Visual Studio closed, above the session
/// list. The user picks some and resumes or skips them; until then nothing is
/// sent.
/// </summary>
public partial class InterruptedWorkViewModel : ObservableObject
{
    private InterruptedWorkStore? _store;
    private string? _folderPath;

    public ObservableCollection<InterruptedChatViewModel> Chats { get; } = new();

    public bool HasChats => Chats.Count > 0;

    /// <summary>
    /// Opens the chat and sends the message that continues the work. The host
    /// supplies it; the chats are resumed one after another.
    /// </summary>
    public Func<InterruptedChatViewModel, Task>? Resume { get; set; }

    public InterruptedWorkViewModel()
    {
        Chats.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasChats));
            NotifyCommands();
        };
    }

    /// <summary>Shows the interrupted chats of a folder in place of the current ones.</summary>
    public async Task LoadAsync(InterruptedWorkStore store, string folderPath, IEnumerable<SessionInfo> sessions)
    {
        _store = store;
        _folderPath = folderPath;
        Chats.Clear();

        var byId = sessions
            .Where(s => s.PersistedId.HasValue && !s.IsArchived)
            .ToDictionary(s => s.PersistedId!.Value);

        var found = await Task.Run(() => store.List(folderPath));

        // The user switched to another solution in the meantime.
        if (_folderPath != folderPath) return;

        Chats.Clear();
        foreach (var work in found)
        {
            // Without a session there is nothing to continue: it was deleted,
            // or archived, which puts it away as well.
            if (byId.TryGetValue(work.SessionId, out var session))
            {
                // Closed by the user, who was asked first. The chat itself
                // shows what stopped when it is opened again.
                if (work.ClosedByUser) continue;
                Chats.Add(new InterruptedChatViewModel(session, work, folderPath, NotifyCommands));
            }
            else
            {
                store.Forget(folderPath, work.SessionId);
            }
        }
    }

    /// <summary>
    /// Drops a chat for good: the user removed it, or works in it again.
    /// </summary>
    public void Drop(string folderPath, int sessionId)
    {
        if (_store is not { } store) return;

        _ = Task.Run(() => store.Forget(folderPath, sessionId));

        if (!string.Equals(_folderPath, folderPath, StringComparison.OrdinalIgnoreCase)) return;
        foreach (var chat in Chats.Where(c => c.Work.SessionId == sessionId).ToList())
            Chats.Remove(chat);
    }

    private bool HasSelection() => Chats.Any(c => c.IsSelected);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task ResumeSelectedAsync()
    {
        if (Resume is not { } resume) return;

        var selected = Chats.Where(c => c.IsSelected).ToList();
        foreach (var chat in selected)
            Chats.Remove(chat);
        foreach (var chat in selected)
            await resume(chat);
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void SkipSelected()
    {
        foreach (var chat in Chats.Where(c => c.IsSelected).ToList())
            Drop(chat.FolderPath, chat.Work.SessionId);
    }

    private void NotifyCommands()
    {
        ResumeSelectedCommand.NotifyCanExecuteChanged();
        SkipSelectedCommand.NotifyCanExecuteChanged();
    }
}

/// <summary>One chat in the list of interrupted work.</summary>
public partial class InterruptedChatViewModel : ObservableObject
{
    private readonly Action _selectionChanged;

    public InterruptedChatViewModel(SessionInfo session, InterruptedWorkRecord work, string folderPath, Action selectionChanged)
    {
        Session = session;
        Work = work;
        FolderPath = folderPath;
        _selectionChanged = selectionChanged;

        Stopped = DescribeStopped(work);
    }

    internal static IReadOnlyList<string> DescribeStopped(InterruptedWorkRecord work)
    {
        var lines = ResumeMessage.Describe(work).ToList();
        if (work.IsAnswering || lines.Count == 0)
            lines.Insert(0, work.IsAnswering ? "Answer not finished" : "Background work");
        return lines;
    }

    public SessionInfo Session { get; }

    public InterruptedWorkRecord Work { get; }

    public string FolderPath { get; }

    /// <summary>What stopped, one line each.</summary>
    public IReadOnlyList<string> Stopped { get; }

    [ObservableProperty]
    private bool _isSelected = true;

    partial void OnIsSelectedChanged(bool value) => _selectionChanged();
}
