namespace VsAgentic.Services.LiveSessions;

/// <summary>
/// What a session does right now, as other Visual Studio instances see it.
/// Kept apart from the view model's own state type, so the file format does
/// not change when the chat's states do, and so it means the same for any
/// agent behind the session.
/// </summary>
public enum LiveActivity
{
    /// <summary>Open, nothing running.</summary>
    Idle,

    /// <summary>A turn is running.</summary>
    Working,

    /// <summary>The turn ended, but tasks it started still run.</summary>
    Background,

    /// <summary>The session waits for the user: a question, a permission, a sign-in.</summary>
    Waiting,

    /// <summary>A turn ended that the user has not looked at yet.</summary>
    Done
}

/// <summary>
/// One Visual Studio instance and its open sessions, as written to
/// <c>%APPDATA%\VsAgentic\live\&lt;pid&gt;.json</c>.
/// </summary>
public sealed class LiveInstanceState
{
    public int ProcessId { get; set; }

    /// <summary>
    /// When the process started. A reader compares it with the running
    /// process of the same ID, so a file left by a crash is not taken for a
    /// new process that got the same ID.
    /// </summary>
    public DateTime ProcessStartUtc { get; set; }

    /// <summary>Handle of the Visual Studio main window.</summary>
    public long WindowHandle { get; set; }

    /// <summary>
    /// The root suffix Visual Studio runs under, such as "Exp", or empty.
    /// Instances only see the instances with the same suffix.
    /// </summary>
    public string RootSuffix { get; set; } = string.Empty;

    /// <summary>The solution name, or empty when no solution is open.</summary>
    public string SolutionName { get; set; } = string.Empty;

    /// <summary>The folder the sessions belong to.</summary>
    public string SolutionPath { get; set; } = string.Empty;

    public DateTime UpdatedUtc { get; set; }

    /// <summary>When the user last switched to this instance; null when they have not.</summary>
    public DateTime? ActivatedUtc { get; set; }

    /// <summary>The colors of its theme; null from a version that does not write them.</summary>
    public LiveInstanceColors? Colors { get; set; }

    public List<LiveSessionState> Sessions { get; set; } = new();
}

/// <summary>
/// Colors of the theme of a Visual Studio instance, as "#RRGGBB", for a window
/// outside it that wants to look the same.
/// </summary>
public sealed class LiveInstanceColors
{
    public string Background { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
    public string MutedText { get; set; } = string.Empty;
    public string Edge { get; set; } = string.Empty;
}

/// <summary>One open session of a Visual Studio instance.</summary>
public sealed class LiveSessionState
{
    /// <summary>The session's ID in its instance.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>The ID in the session store, when the session is saved.</summary>
    public int? PersistedId { get; set; }

    public string Title { get; set; } = string.Empty;

    public LiveActivity Activity { get; set; }

    /// <summary>When the session entered <see cref="Activity"/>.</summary>
    public DateTime ActivitySinceUtc { get; set; }

    /// <summary>
    /// The short line the session list shows for the session, such as the
    /// current step or "Waiting for you". Empty when it has nothing to say.
    /// </summary>
    public string Status { get; set; } = string.Empty;

    /// <summary>Share of the context window in use, 0 to 1; null before the first turn.</summary>
    public double? ContextFraction { get; set; }

    /// <summary>
    /// Whether the message box holds text or attachments that are not sent.
    /// The text itself stays in its instance.
    /// </summary>
    public bool HasDraft { get; set; }
}
