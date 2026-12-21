using VsAgentic.Services.Models;

namespace VsAgentic.Services.Abstractions;

public interface ISessionStore
{
    // Workspace
    Task<bool> WorkspaceExistsAsync(string folderPath);
    Task EnsureWorkspaceAsync(string folderPath);
    string GetWorkspaceId(string folderPath);

    // Session index
    Task<IReadOnlyList<SessionEntry>> GetSessionIndexAsync(string folderPath);
    Task<SessionEntry> CreateSessionAsync(string folderPath, string title);
    Task UpdateSessionAsync(string folderPath, SessionEntry entry);
    Task DeleteSessionAsync(string folderPath, int sessionId);

    /// <summary>
    /// Marks a session as archived, or clears that mark when
    /// <paramref name="archived"/> is false. Nothing on disk moves. Clearing
    /// the mark also sets the last activity to now, so the startup clean-up
    /// does not archive the session again.
    /// </summary>
    Task SetSessionArchivedAsync(string folderPath, int sessionId, bool archived);

    /// <summary>
    /// The startup clean-up, in two stages, both measured against
    /// <paramref name="days"/>: a session that has been idle for that long is
    /// archived, and a session that has been archived for that long is
    /// deleted. A session therefore survives idle for twice
    /// <paramref name="days"/> before anything is lost, and the user has the
    /// whole second stretch to restore it.
    /// </summary>
    Task PurgeOldSessionsAsync(string folderPath, int days);

    // Messages
    Task<IReadOnlyList<PersistedMessage>> GetMessagesAsync(string folderPath, int sessionId);
    Task SaveMessagesAsync(string folderPath, int sessionId, IReadOnlyList<PersistedMessage> messages);
    Task AppendMessageAsync(string folderPath, int sessionId, PersistedMessage message);

    /// <summary>
    /// Adds the file change to the saved step with <paramref name="stepId"/>,
    /// for a step that was saved before its tool result arrived. Does nothing
    /// when no such step is saved.
    /// </summary>
    Task SetStepFileChangeAsync(string folderPath, int sessionId, string stepId, FileChange change);

    /// <summary>
    /// Finds the sessions whose prompts or replies contain <paramref name="query"/>,
    /// ignoring case. Returns at most one hit per session: the first occurrence.
    /// Tool steps and thinking are not searched.
    /// </summary>
    Task<IReadOnlyList<SessionSearchHit>> SearchMessagesAsync(
        string folderPath, string query, CancellationToken cancellationToken = default);

    // AI conversation history
    /// <summary>
    /// Writes an image into the session's <c>images</c> folder and returns the
    /// generated file name, which the caller stores on the message.
    /// </summary>
    Task<string> SaveImageAsync(string folderPath, int sessionId, ChatImageAttachment image);

    /// <summary>
    /// Loads a previously stored image. Returns null when the file is missing,
    /// so a deleted or half-copied session still opens.
    /// </summary>
    Task<ChatImageAttachment?> GetImageAsync(string folderPath, int sessionId, string fileName);

    Task<string?> GetConversationHistoryAsync(string folderPath, int sessionId);
    Task SaveConversationHistoryAsync(string folderPath, int sessionId, string historyJson);

    /// <summary>
    /// The text left unsent in the session's input box, or null when there is
    /// none.
    /// </summary>
    Task<string?> GetDraftAsync(string folderPath, int sessionId);

    /// <summary>
    /// Saves the text left unsent in the input box. Null or blank text removes
    /// the saved draft. Does nothing when the session folder is gone, so a
    /// late write does not bring back a deleted session.
    /// </summary>
    Task SaveDraftAsync(string folderPath, int sessionId, string? text);
}
