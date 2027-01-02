using System;
using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VsAgentic.Services.InterruptedWork;

namespace VsAgentic.UI.ViewModels.Banners;

/// <summary>
/// Lists the work that stopped when the chat was last open, and offers to
/// continue it. Not a prompt: the chat goes on while it is shown.
/// </summary>
public partial class StoppedWorkBannerViewModel : ObservableObject
{
    private readonly Func<bool> _canResume;
    private readonly Action _onResume;
    private readonly Action _onDismiss;

    public StoppedWorkBannerViewModel(
        InterruptedWorkRecord work, string agentName, Func<bool> canResume, Action onResume, Action onDismiss)
    {
        _canResume = canResume;
        _onResume = onResume;
        _onDismiss = onDismiss;
        Title = work.ClosedByUser
            ? "Work stopped when the chat closed"
            : "Work stopped when Visual Studio closed";
        Stopped = InterruptedChatViewModel.DescribeStopped(work);
        SubText = $"Resume asks {agentName} to check the current state and continue. If you send your own message instead, {agentName} is told what stopped.";
    }

    public string Title { get; }

    /// <summary>What stopped, one line each.</summary>
    public IReadOnlyList<string> Stopped { get; }

    public string SubText { get; }

    private bool CanResume() => _canResume();

    [RelayCommand(CanExecute = nameof(CanResume))]
    private void Resume() => _onResume();

    [RelayCommand]
    private void Dismiss() => _onDismiss();
}
