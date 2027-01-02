using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using VsAgentic.Services.InterruptedWork;
using VsAgentic.UI.ViewModels.Banners;

namespace VsAgentic.UI.ViewModels;

// Work that stopped when the chat was last open. The user sees a notice, and
// the agent reads about it in the next message: its own history says that the
// work still runs.
public partial class ChatSessionViewModel
{
    // Kept when the notice is dismissed, until the agent has been told.
    private InterruptedWorkRecord? _stoppedWork;

    /// <summary>The notice above the input box. Null when not shown.</summary>
    [ObservableProperty]
    private StoppedWorkBannerViewModel? _stoppedWorkBanner;

    /// <summary>Must run on the UI thread.</summary>
    public void ShowStoppedWork(InterruptedWorkRecord work)
    {
        // The user was faster and already works on.
        if (IsBusy) return;

        _stoppedWork = work;
        StoppedWorkBanner = new StoppedWorkBannerViewModel(
            work,
            AgentName,
            canResume: CanResumeStoppedWork,
            onResume: () => _ = ResumeStoppedWorkAsync(),
            onDismiss: () => StoppedWorkBanner = null);
    }

    /// <summary>Forgets the stopped work: the agent knows, or need not.</summary>
    public void ClearStoppedWork()
    {
        _stoppedWork = null;
        StoppedWorkBanner = null;
    }

    private bool CanResumeStoppedWork() => !IsBusy && _chatService is not null;

    private async Task ResumeStoppedWorkAsync()
    {
        // SendPreparedMessageAsync sends nothing in these cases, and the notice
        // has to stay then.
        if (_stoppedWork is not { } work || !CanResumeStoppedWork() || _inUnsolicitedTurn) return;

        ClearStoppedWork();
        await SendPreparedMessageAsync(ResumeMessage.Build(work));
    }

    /// <summary>
    /// Puts the note about the stopped work above a message, once. The chat
    /// shows the message without it. A command has to start with its slash, so
    /// the note waits for the next message then.
    /// </summary>
    private string WithStoppedWorkNote(string typed, string message)
    {
        if (_stoppedWork is not { } work || typed.StartsWith("/", System.StringComparison.Ordinal))
            return message;

        ClearStoppedWork();
        return $"{ResumeMessage.BuildNote(work)}\n\n{message}";
    }
}
