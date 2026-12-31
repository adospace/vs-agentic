using System;
using CommunityToolkit.Mvvm.Input;

namespace VsAgentic.UI.ViewModels.Banners;

/// <summary>
/// Says that the chat's context is large and each step now costs more, and
/// offers to compact it or to continue in a new chat (D127). Not a prompt: the
/// chat goes on while it is shown, so it has its own place above the input box
/// and does not take <c>ActiveBanner</c>.
/// </summary>
public partial class LargeContextBannerViewModel
{
    private readonly Action _onCompact;
    private readonly Action _onContinueInNewChat;
    private readonly Action _onNotNow;
    private readonly Action _onNeverInChat;
    private readonly Action _onNever;

    public LargeContextBannerViewModel(
        string message, Action onCompact, Action onNotNow, Action onNeverInChat, Action onNever,
        Action? onContinueInNewChat = null)
    {
        Message = message;
        _onCompact = onCompact;
        _onNotNow = onNotNow;
        _onNeverInChat = onNeverInChat;
        _onNever = onNever;
        _onContinueInNewChat = onContinueInNewChat ?? (() => { });
        CanContinueInNewChat = onContinueInNewChat is not null;
    }

    public string Message { get; }

    /// <summary>False when the host cannot open a new chat, or the agent cannot write the note; the button is then hidden.</summary>
    public bool CanContinueInNewChat { get; }

    [RelayCommand]
    private void Compact() => _onCompact();

    [RelayCommand]
    private void ContinueInNewChat() => _onContinueInNewChat();

    [RelayCommand]
    private void NotNow() => _onNotNow();

    [RelayCommand]
    private void NeverInChat() => _onNeverInChat();

    [RelayCommand]
    private void Never() => _onNever();
}
