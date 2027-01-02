using System;
using System.Collections.Generic;

namespace VsAgentic.Services.InterruptedWork;

/// <summary>
/// What an open chat is working on, saved while it works. When Visual Studio
/// ends, the agent ends with it, and this is what remains of the work.
/// </summary>
public sealed class InterruptedWorkRecord
{
    /// <summary>The id of the chat in the session store.</summary>
    public int SessionId { get; set; }

    /// <summary>Whether the agent is answering a message.</summary>
    public bool IsAnswering { get; set; }

    /// <summary>Descriptions of the work that runs in the background.</summary>
    public List<string> BackgroundWork { get; set; } = new();

    /// <summary>
    /// The Visual Studio that has the chat open; 0 once it closed the chat.
    /// </summary>
    public int OwnerProcessId { get; set; }

    /// <summary>
    /// When that process started. Windows reuses process ids, so the id alone
    /// can name a different process after a crash.
    /// </summary>
    public DateTime OwnerStartedUtc { get; set; }

    public DateTime SavedUtc { get; set; }

    /// <summary>
    /// True when the user closed the chat, false when Visual Studio closed or
    /// crashed with it.
    /// </summary>
    public bool ClosedByUser { get; set; }

    public bool HasWork() => IsAnswering || BackgroundWork.Count > 0;
}
