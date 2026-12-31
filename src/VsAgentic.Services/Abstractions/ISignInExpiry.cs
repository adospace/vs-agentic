using System;
using System.Threading;
using System.Threading.Tasks;

namespace VsAgentic.Services.Abstractions;

/// <summary>
/// A sign-in that ends on a known date. A chat service implements this when its
/// agent reports that date and can sign in again. The UI asks whether the
/// service has it.
/// </summary>
public interface ISignInExpiry
{
    /// <summary>
    /// When the sign-in ends, while the user should be warned about it. Null
    /// when the date is unknown or far away, or the user dismissed the warning.
    /// </summary>
    DateTimeOffset? SignInWarning { get; }

    /// <summary>
    /// Raised when <see cref="SignInWarning"/> can have changed, on any thread.
    /// The sign-in belongs to the account, so another chat can be the cause.
    /// </summary>
    event Action? SignInExpiryChanged;

    /// <summary>
    /// True while a sign-in started by any chat is open. A change raises
    /// <see cref="SignInExpiryChanged"/>.
    /// </summary>
    bool IsSigningIn { get; }

    /// <summary>Hides the warning; it comes back once when the end is close.</summary>
    void DismissSignInWarning();

    /// <summary>
    /// Lets the user sign in again and returns when that is over, whether or
    /// not it succeeded. Open conversations go on with the new sign-in. Does
    /// nothing while another chat has the sign-in open.
    /// </summary>
    Task RenewSignInAsync(CancellationToken ct = default);
}
