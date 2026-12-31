using System;
using CommunityToolkit.Mvvm.Input;

namespace VsAgentic.UI.ViewModels.Banners;

/// <summary>
/// Says that the chat's context is large and each step now costs more, and
/// offers to compact it. Not a prompt: the chat goes on while it is shown, so
/// it has its own place above the input box and does not take
/// <c>ActiveBanner</c>. A "Continue in new chat" button (D127) would be one more
/// action here.
/// </summary>
public partial class LargeContextBannerViewModel
{
    private readonly Action _onCompact;
    private readonly Action _onNotNow;
    private readonly Action _onNeverInChat;
    private readonly Action _onNever;

    public LargeContextBannerViewModel(string message, Action onCompact, Action onNotNow, Action onNeverInChat, Action onNever)
    {
        Message = message;
        _onCompact = onCompact;
        _onNotNow = onNotNow;
        _onNeverInChat = onNeverInChat;
        _onNever = onNever;
    }

    public string Message { get; }

    [RelayCommand]
    private void Compact() => _onCompact();

    [RelayCommand]
    private void NotNow() => _onNotNow();

    [RelayCommand]
    private void NeverInChat() => _onNeverInChat();

    [RelayCommand]
    private void Never() => _onNever();
}
