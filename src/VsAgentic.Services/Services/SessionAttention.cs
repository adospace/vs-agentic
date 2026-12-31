namespace VsAgentic.Services.Services;

/// <summary>What a session is doing, as far as calling the user back goes.</summary>
public enum AttentionActivity
{
    Idle,
    Busy,
    AwaitingUser,
    Completed,
}

/// <summary>What the host does after a session's activity changes.</summary>
public enum AttentionAction
{
    /// <summary>Leave the session's notification as it is.</summary>
    None,

    /// <summary>Remove the session's notification: it is out of date.</summary>
    Remove,

    /// <summary>Replace the session's notification with one for the new state.</summary>
    Announce,
}

/// <summary>
/// Decides when one session calls the user back with a Windows notification
/// and a flashing taskbar button. The host passes every activity change and
/// whether Visual Studio is the window the user works in, and then does what
/// the returned <see cref="AttentionAction"/> says.
/// </summary>
/// <remarks>
/// An unseen finished turn is announced once. Turns that Claude Code starts
/// on its own (<c>/loop</c>, a scheduled task, a finished background command)
/// go Completed → Busy → Completed while the user is away. Each of those
/// turns does not get its own notification. The first notification stays
/// until the user looks at the session (activity Idle) or the session waits
/// for them.
/// </remarks>
public sealed class SessionAttention
{
    // A finished turn was announced and the user has not seen the session since.
    private bool _completionAnnounced;

    public AttentionActivity Activity { get; private set; } = AttentionActivity.Idle;

    /// <summary>
    /// Whether the current state was announced, or deliberately not because
    /// its notification is off. False while the user was in Visual Studio
    /// when the state began, so leaving it still announces a question.
    /// </summary>
    public bool Announced { get; private set; }

    /// <summary>Whether this session keeps the taskbar button flashing.</summary>
    public bool IsCallingBack => Announced && (IsCallingBackState(Activity) || _completionAnnounced);

    /// <param name="activity">The session's new activity.</param>
    /// <param name="inForeground">Whether Visual Studio is the foreground window.</param>
    public AttentionAction Change(AttentionActivity activity, bool inForeground)
    {
        if (activity == Activity) return AttentionAction.None;
        Activity = activity;

        switch (activity)
        {
            case AttentionActivity.Idle:
                // The user looked at the session.
                _completionAnnounced = false;
                Announced = false;
                return AttentionAction.Remove;

            case AttentionActivity.Busy:
                // The earlier result is still unseen, so its notification and
                // the flash stay.
                Announced = _completionAnnounced;
                return _completionAnnounced ? AttentionAction.None : AttentionAction.Remove;

            case AttentionActivity.Completed when _completionAnnounced:
                // Another turn ended before the user came back. They were told already.
                Announced = true;
                return AttentionAction.None;

            case AttentionActivity.AwaitingUser:
                // A question replaces the notification about a finished turn.
                _completionAnnounced = false;
                Announced = false;
                return inForeground ? AttentionAction.Remove : Announce();

            default:
                Announced = false;
                return inForeground ? AttentionAction.Remove : Announce();
        }
    }

    /// <summary>
    /// The user looked at the session: clicked in it, or focus landed in it.
    /// While a turn runs, the activity stays Busy, so <see cref="Change"/>
    /// does not see it; without this, a later turn that ends while the user
    /// is away again would count as already announced. A question stays
    /// announced: looking at the chat does not answer it.
    /// </summary>
    public AttentionAction Seen()
    {
        if (!_completionAnnounced) return AttentionAction.None;
        _completionAnnounced = false;
        if (Activity == AttentionActivity.AwaitingUser) return AttentionAction.None;
        Announced = false;
        return AttentionAction.Remove;
    }

    /// <summary>
    /// The user left Visual Studio. A question that came up while they were in
    /// it, but not in this session, is announced now.
    /// </summary>
    public AttentionAction Leave(bool inForeground) =>
        Activity == AttentionActivity.AwaitingUser && !Announced && !inForeground
            ? Announce()
            : AttentionAction.None;

    private AttentionAction Announce()
    {
        Announced = true;
        if (Activity == AttentionActivity.Completed) _completionAnnounced = true;
        return AttentionAction.Announce;
    }

    private static bool IsCallingBackState(AttentionActivity activity) =>
        activity is AttentionActivity.AwaitingUser or AttentionActivity.Completed;
}

/// <summary>
/// Keeps the taskbar flash in step with the sessions that call the user back.
/// </summary>
public sealed class TaskbarFlashState
{
    public bool Flashing { get; private set; }

    /// <summary>
    /// The flash to set, or null when it already is in that state. Starting a
    /// flash that already runs is skipped, so a second session does not
    /// restart the count.
    /// </summary>
    public bool? Update(bool wanted)
    {
        if (wanted == Flashing) return null;
        Flashing = wanted;
        return wanted;
    }

    /// <summary>
    /// Visual Studio became the active application. Returns true when a flash
    /// runs and the host must stop it. Windows stops the flash itself only when
    /// the main window comes to the front, not when the user returns through a
    /// floating tool window.
    /// </summary>
    public bool Activated()
    {
        if (!Flashing) return false;
        Flashing = false;
        return true;
    }
}
