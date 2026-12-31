using System;

namespace VsAgentic.Services.Abstractions;

/// <summary>
/// The size of a running subagent's context. A chat service implements this
/// when its agent starts subagents and reports how large their context is.
/// The UI asks whether the service has it.
/// </summary>
public interface ISubagentContext
{
    /// <summary>
    /// Raised with the size of a running subagent's context in tokens, after
    /// each step it takes and only when it changed. Arguments: the id of the
    /// Agent step that started it and the context. The context falls when the
    /// subagent compacts. Raised on a background thread; hosts must marshal to
    /// the UI thread.
    /// </summary>
    event Action<string, long>? SubagentContextChanged;
}