using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.VisualStudio.Shell;
using Serilog.Extensions.Logging;
using VsAgentic.Services.Configuration;
using VsAgentic.Services.IdeContext;
using VsAgentic.Services.IdeContext.External;
using VsAgentic.VSExtension.Notifications;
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
        AskAsync(
            $"{Describe(agent)} asks to use the Visual Studio tools: errors, symbols, references and the open file. " +
            "Allow is valid until you close Visual Studio.",
            cancellationToken);

    public Task<bool> AllowCallAsync(ExternalAgent agent, IdeTool tool, CancellationToken cancellationToken) =>
        AskAsync(
            tool.Group == IdeToolGroups.DebuggerValues
                ? $"{Describe(agent)} asks to read the values of variables from the debugger. Allow is valid for this one call."
                : $"{Describe(agent)} asks to use \"{tool.Title}\". Allow is valid for this one call.",
            cancellationToken);

    private static string Describe(ExternalAgent agent) =>
        agent.Folder.Length == 0 ? $"The agent \"{agent.Name}\"" : $"The agent \"{agent.Name}\" in {agent.Folder}";

    private async Task<bool> AskAsync(string text, CancellationToken cancellationToken)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        // The user is probably in the agent's window. Windows ends the flash
        // when Visual Studio comes to the front.
        if (_options.FlashTaskbarButton && !MainWindowAttention.IsInForeground())
            MainWindowAttention.Flash(true);
        return await ExternalAgentQuestion.AskAsync(text, cancellationToken);
    }

    public void Dispose()
    {
        _server?.Dispose();
        _server = null;
        _loggers.Dispose();
    }
}
