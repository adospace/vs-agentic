using System;

namespace VsAgentic.Services.Abstractions;

/// <summary>
/// Tells when the agent gives the conversation a new id. The id is part of
/// <see cref="IChatService.SerializeHistory"/>, and without it a chat that
/// stops during its first answer could not be continued.
/// </summary>
public interface IConversationIdentity
{
    /// <summary>Raised on a background thread.</summary>
    event Action? ConversationIdChanged;
}
