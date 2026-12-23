using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.VisualStudio.Shell;
using Serilog.Extensions.Logging;
using VsAgentic.Services.Configuration;
using VsAgentic.Services.IdeContext;
using VsAgentic.Services.IdeContext.External;
using VsAgentic.VSExtension.Options;

namespace VsAgentic.VSExtension.ExternalAgents;

/// <summary>
/// Turns <see cref="ExternalToolServer"/> on and off with the option, and asks
/// the user about each agent that connects. Create, change and dispose it on
/// the UI thread.
/// </summary>
internal sealed class ExternalAgentHost : IExternalAgentApproval, IDisposable
{
    private readonly VsAgenticOptionsPage _options;
    private readonly SerilogLoggerFactory _loggers;
    private readonly Microsoft.Extensions.Logging.ILogger _logger;
    private readonly IdeContextRegistry _registry;
    private ExternalToolServer? _server;
    private volatile string? _folder;

    public ExternalAgentHost(VsAgenticOptionsPage options, IEnumerable<IIdeContextProvider> providers)
    {
        _options = options;
        // The package owns the shared logger; this only writes to it.
        _loggers = new SerilogLoggerFactory(Serilog.Log.Logger, dispose: false);
        _logger = _loggers.CreateLogger<ExternalAgentHost>();
        _registry = new IdeContextRegistry(providers, _loggers.CreateLogger<IdeContextRegistry>());
    }

    /// <summary>Applies the options: at startup and each time the user changes them.</summary>
    public void Apply()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        _registry.SetDebuggerAccess(_options.DebuggerAccess);

        if (!_options.AllowOtherAgents)
        {
            _server?.Dispose();
            _server = null;
            return;
        }
        if (_server is not null) return;

        var server = _server = new ExternalToolServer(_registry, this, _loggers.CreateLogger<ExternalToolServer>());
        _ = Task.Run(() =>
        {
            try
            {
                // Also after an update of VsAgentic: the agents keep the path.
                ExternalAgentSetup.Install(_registry, _logger);
            }
            catch (Exception ex)
            {
                // An older helper may still be there, and it can connect.
                _logger.LogError(ex, "[ExternalTools] Could not install the MCP helper");
            }

            try
            {
                server.Start(_folder);
                // The solution may have changed while the server started.
                server.SetFolder(_folder);
            }
            catch (ObjectDisposedException)
            {
                // Turned off again in the meantime.
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[ExternalTools] Other agents cannot connect");
            }
        });
    }

    /// <summary>The folder of the open solution, or null when none is open.</summary>
    public void SetFolder(string? folder)
    {
        _folder = folder;
        var server = _server;
        // Writes a file, so not on the UI thread.
        if (server is not null) _ = Task.Run(() => server.SetFolder(_folder));
    }

    /// <summary>Installs the helper for the dialog that shows the commands. Returns its path.</summary>
    public Task<string> InstallHelperAsync() =>
        Task.Run(() => ExternalAgentSetup.Install(_registry, _logger));

    public Task<bool> AllowAgentAsync(ExternalAgent agent, CancellationToken cancellationToken) =>
        ExternalAgentQuestion.AskAsync(
            $"Allow \"{agent.Name}\" to use the Visual Studio tools?",
            "The agent can then read errors, symbols, references and the open file." + Describe(agent) +
            "Allow is valid until you close Visual Studio.",
            cancellationToken);

    public Task<bool> AllowCallAsync(ExternalAgent agent, IdeTool tool, CancellationToken cancellationToken) =>
        ExternalAgentQuestion.AskAsync(
            tool.Group == IdeToolGroups.DebuggerValues
                ? $"Allow \"{agent.Name}\" to read the values of variables from the debugger?"
                : $"Allow \"{agent.Name}\" to use \"{tool.Title}\"?",
            Describe(agent).TrimStart() + "Allow is valid for this one call.",
            cancellationToken);

    // The question is not attached to a Visual Studio window, so it says which
    // one it belongs to.
    private string Describe(ExternalAgent agent) =>
        "\n\n" +
        (agent.Folder.Length == 0 ? "" : $"Agent folder: {agent.Folder}\n") +
        (string.IsNullOrEmpty(_folder) ? "" : $"Open in Visual Studio: {_folder}\n") +
        "\n";

    public void Dispose()
    {
        _server?.Dispose();
        _server = null;
        _loggers.Dispose();
    }
}
