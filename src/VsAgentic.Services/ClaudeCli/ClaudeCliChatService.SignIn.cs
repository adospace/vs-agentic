using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using VsAgentic.Services.Abstractions;

namespace VsAgentic.Services.ClaudeCli;

/// <summary>The warning before the stored sign-in ends.</summary>
public sealed partial class ClaudeCliChatService
{
    private readonly SignInExpiryStore _signIn = SignInExpiryStore.Shared;

    public event Action? SignInExpiryChanged;

    public DateTimeOffset? SignInWarning => _signIn.DueWarning(DateTimeOffset.UtcNow);

    public void DismissSignInWarning() => _signIn.Dismiss(DateTimeOffset.UtcNow);

    public async Task RenewSignInAsync(CancellationToken ct = default)
    {
        var code = await ClaudeSetupFixer.SignInAsync(_options.ClaudeCliPath, ct,
            "Close this window and go on in the chat.").ConfigureAwait(false);
        _logger.LogInformation("[ClaudeCli] Sign-in window closed with exit code {Code}", code);
        _signIn.SignInEnded(succeeded: code == 0);
    }

    private void RaiseSignInExpiryChanged()
    {
        try { SignInExpiryChanged?.Invoke(); }
        catch (Exception ex) { _logger.LogError(ex, "[ClaudeCli] SignInExpiryChanged handler threw"); }
    }

    // The running CLI started with the old sign-in. A process that is not
    // running reads the new one when it starts.
    private void OnSignInRan()
    {
        if (_host.IsRunning) _restartBeforeNextMessage = true;
    }
}
