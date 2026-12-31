using System;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace VsAgentic.UI.ViewModels.Banners;

/// <summary>
/// Says that the sign-in ends soon and offers to sign in again. Not a prompt:
/// the chat goes on while it is shown, so it has its own place above the input
/// box and does not take <c>ActiveBanner</c>.
/// </summary>
public partial class SignInExpiryBannerViewModel : ObservableObject
{
    private readonly Action _onSignIn;
    private readonly Action _onDismiss;

    public SignInExpiryBannerViewModel(
        string agentName, DateTimeOffset expiresAt, DateTimeOffset now, Action onSignIn, Action onDismiss)
    {
        _onSignIn = onSignIn;
        _onDismiss = onDismiss;

        var end = expiresAt.ToLocalTime().Date;
        var days = (end - now.ToLocalTime().Date).Days;
        var ended = expiresAt <= now;
        Title = ended ? $"Your {agentName} sign-in may have ended"
            : days == 0 ? $"Your {agentName} sign-in ends today"
            : days == 1 ? $"Your {agentName} sign-in ends tomorrow"
            : $"Your {agentName} sign-in ends in {days} days";

        var date = end.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
        DetailMessage = ended
            ? $"The expected end was {date}. When it has ended, messages fail until you sign in again."
            : days <= 3
            ? $"The expected end is {date}, but it can come at any time now. After that, messages fail until you sign in again."
            : $"The expected end is {date}. It can come up to 3 days earlier. After that, messages fail until you sign in again.";
    }

    public string Title { get; }
    public string DetailMessage { get; }
    public string SubText =>
        "Sign in opens a terminal window and your browser. The conversation goes on with the new sign-in from your next message.";

    /// <summary>True while the sign-in window is open, also from another chat.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SignInCommand))]
    private bool _isWorking;

    private bool CanSignIn => !IsWorking;

    [RelayCommand(CanExecute = nameof(CanSignIn))]
    private void SignIn() => _onSignIn();

    [RelayCommand]
    private void Dismiss() => _onDismiss();
}
