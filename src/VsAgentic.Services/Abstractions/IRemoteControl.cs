namespace VsAgentic.Services.Abstractions;

/// <summary>
/// Continuing a chat from another device: the agent opens a session on its
/// service that the user's phone or browser joins. Messages sent there run in
/// this chat like messages typed in Visual Studio.
///
/// A chat service offers this only when its agent can do it; hosts test for
/// the interface instead of adding to <see cref="IChatService"/>.
/// </summary>
public interface IRemoteControl
{
    /// <summary>
    /// Turns remote control on or off for this chat. On starts the agent's
    /// process when it is not running yet, so the session can be joined
    /// before anything is typed. <paramref name="name"/> is the name the
    /// session shows on the other device; it is read only when turning on.
    /// Returns at once; <see cref="RemoteControlChanged"/> follows.
    /// </summary>
    void SetRemoteControl(bool on, string? name);

    /// <summary>The state of remote control as last reported.</summary>
    RemoteControlStatus RemoteControl { get; }

    /// <summary>
    /// Raised when <see cref="RemoteControl"/> changes. Raised on a background
    /// thread; hosts must marshal to the UI thread.
    /// </summary>
    event Action<RemoteControlStatus>? RemoteControlChanged;

    /// <summary>
    /// Raised when a message sent from the other device reaches the agent,
    /// before the agent answers it. The argument is the message text. A turn
    /// for the message follows through <see cref="IChatService.UnsolicitedTurnStarted"/>
    /// when nothing else runs; otherwise the message joins the running turn.
    /// Raised on a background thread.
    /// </summary>
    event Action<string>? RemoteMessageReceived;
}

/// <summary>Where remote control stands.</summary>
public enum RemoteControlState
{
    /// <summary>Not asked for.</summary>
    Off,

    /// <summary>Asked for; the session is being opened.</summary>
    Starting,

    /// <summary>The session is open; no device has joined it yet.</summary>
    Ready,

    /// <summary>The session is open and connected to the service.</summary>
    Connected,

    /// <summary>
    /// Asked for, but the agent's process has ended. The session is opened
    /// again with the next process.
    /// </summary>
    Paused,

    /// <summary>The agent could not open the session; see <see cref="RemoteControlStatus.Error"/>.</summary>
    Failed,
}

/// <summary>
/// Remote control as last reported.
/// </summary>
/// <param name="State">Where it stands.</param>
/// <param name="SessionUrl">The address that opens the session on another device; null until it is open.</param>
/// <param name="Error">Why it failed, for <see cref="RemoteControlState.Failed"/>.</param>
public sealed record RemoteControlStatus(
    RemoteControlState State,
    string? SessionUrl = null,
    string? Error = null)
{
    public static readonly RemoteControlStatus Off = new RemoteControlStatus(RemoteControlState.Off);

    /// <summary>Whether the user has asked for remote control.</summary>
    public bool Requested => State is not (RemoteControlState.Off or RemoteControlState.Failed);
}
