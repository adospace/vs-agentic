using System.Threading;
using System.Threading.Tasks;

namespace VsAgentic.Services.IdeContext.External;

/// <summary>An agent outside VsAgentic that connected to <see cref="ExternalToolServer"/>.</summary>
public sealed class ExternalAgent
{
    /// <summary>The name the agent gave itself, e.g. "claude-code". Shortened, without control characters.</summary>
    public string Name { get; }

    /// <summary>The folder the agent works in. Empty when it did not say.</summary>
    public string Folder { get; }

    public ExternalAgent(string name, string folder)
    {
        Name = name;
        Folder = folder;
    }
}

/// <summary>
/// Asks the user about an agent that did not start from a chat. Implemented by
/// the Visual Studio host. When the token is cancelled the question is no
/// longer needed, and the host removes it.
/// </summary>
public interface IExternalAgentApproval
{
    /// <summary>May this agent use the Visual Studio tools?</summary>
    Task<bool> AllowAgentAsync(ExternalAgent agent, CancellationToken cancellationToken);

    /// <summary>May this agent make this one call? Asked for a tool that is not read-only.</summary>
    Task<bool> AllowCallAsync(ExternalAgent agent, IdeTool tool, CancellationToken cancellationToken);
}
