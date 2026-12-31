using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using VsAgentic.Services.Abstractions;
using VsAgentic.UI.ViewModels.Banners;

namespace VsAgentic.UI.ViewModels;

/// <summary>The notice that the sign-in ends soon.</summary>
public partial class ChatSessionViewModel
{
    /// <summary>
    /// Shown beside <see cref="ActiveBanner"/>, not in its place: it does not
    /// wait for an answer. Null when not shown.
    /// </summary>
    [ObservableProperty]
    private SignInExpiryBannerViewModel? _signInBanner;

    private void InitializeSignInExpiry(IChatService chatService)
    {
        if (chatService is not ISignInExpiry signIn) return;
        signIn.SignInExpiryChanged += OnSignInExpiryChanged;
        // Another chat may already know the date.
        OnSignInExpiryChanged();
    }

    private void DetachSignInExpiry()
    {
        if (_chatService is ISignInExpiry signIn) signIn.SignInExpiryChanged -= OnSignInExpiryChanged;
    }

    private void OnSignInExpiryChanged() => Dispatch(RefreshSignInBanner);

    private void RefreshSignInBanner()
    {
        // The banner for a sign-in that has ended says the same and more.
        if (_chatService is not ISignInExpiry signIn
            || ActiveBanner is LoginBannerViewModel
            || signIn.SignInWarning is not { } expiresAt)
        {
            SignInBanner = null;
            return;
        }

        var banner = new SignInExpiryBannerViewModel(
            AgentName, expiresAt, DateTimeOffset.UtcNow,
            onSignIn: () => _ = RenewSignInAsync(signIn),
            onDismiss: signIn.DismissSignInWarning);

        // Every reply reports the date. The same notice stays as it is, so it
        // does not flicker, lose the focus or forget that the window is open.
        if (SignInBanner?.Title == banner.Title && SignInBanner.DetailMessage == banner.DetailMessage) return;
        banner.IsWorking = SignInBanner?.IsWorking == true;
        SignInBanner = banner;
    }

    private async Task RenewSignInAsync(ISignInExpiry signIn)
    {
        try
        {
            await signIn.RenewSignInAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Opening the sign-in window failed");
            Dispatch(() => AddNotice($"_Could not open the sign-in window: {ex.Message}_", "sign-in"));
        }

        Dispatch(() =>
        {
            if (SignInBanner is { } banner) banner.IsWorking = false;
        });
    }
}
