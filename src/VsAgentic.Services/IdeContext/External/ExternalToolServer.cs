using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace VsAgentic.Services.IdeContext.External;

/// <summary>
/// Gives the IDE tools to agents that VsAgentic did not start: Claude Code in
/// a terminal, Codex, an agent in VS Code. The agent starts the MCP helper with
/// <c>--connect</c>; the helper finds this Visual Studio through a file in the
/// instances folder and connects to the pipe named there.
///
/// Wire format, one JSON object per line:
/// <code>
/// helper: {"secret":"...","client":"claude-code","folder":"C:\\repo"}
/// server: {"ok":true}
/// helper: {"id":"1","type":"tools/call","name":"...","arguments":{...}}
/// server: {"id":"1","text":"...","isError":false}
/// helper: {"id":"1","cancel":true}
/// </code>
///
/// The pipe is open to the current Windows user only, and the instances folder
/// is readable by that user only. The user still has to allow each agent.
/// </summary>
public sealed class ExternalToolServer : IDisposable
{
    // Codex gives a tool call 60 seconds by default. The agent must get an
    // answer before that, also when the user has not decided yet.
    private static readonly TimeSpan DefaultApprovalTimeout = TimeSpan.FromSeconds(50);
    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(10);
    private const int MaxNameLength = 60;

    internal const string TurnedOffNote =
        "The user has not allowed this. What an agent may read from the debugger is set in " +
        "Visual Studio, in Tools > Options > VsAgentic. Do not retry; if you need it, ask the " +
        "user to allow it there.";

    internal const string AgentDeniedNote =
        "The user did not allow this agent to use the Visual Studio tools. Do not retry in this session.";

    internal const string CallDeniedNote = "The user denied this call.";

    internal const string NotDecidedNote =
        "Visual Studio is asking the user for permission, and there is no answer yet. Ask the user " +
        "to click Allow in Visual Studio, then call the tool again.";

    internal const string CallNotDecidedNote =
        "Visual Studio asked the user to allow this call, and there was no answer in time. Tell the " +
        "user that Visual Studio asks each time, and call the tool again when they are ready.";

    private readonly IdeContextRegistry _registry;
    private readonly IExternalAgentApproval _approval;
    private readonly ILogger _logger;
    private readonly string _instancesDirectory;
    private readonly TimeSpan _approvalTimeout;
    private readonly string _pipeName = "vsagentic-tools-" + Guid.NewGuid().ToString("N");
    private readonly string _secret = NewSecret();
    private readonly CancellationTokenSource _stopped = new();
    private readonly object _lock = new();

    // The names of agents the user allowed, until Visual Studio closes or the
    // option is turned off.
    private readonly HashSet<string> _allowedAgents = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<NamedPipeServerStream> _pipes = new();
    private string _folder = "";
    private bool _started;
    private bool _disposed;

    public ExternalToolServer(
        IdeContextRegistry registry, IExternalAgentApproval approval, ILogger<ExternalToolServer> logger)
        : this(registry, approval, logger, ExternalAgentPaths.InstancesDirectory, DefaultApprovalTimeout)
    {
    }

    internal ExternalToolServer(
        IdeContextRegistry registry, IExternalAgentApproval approval, ILogger logger,
        string instancesDirectory, TimeSpan approvalTimeout)
    {
        _registry = registry;
        _approval = approval;
        _logger = logger;
        _instancesDirectory = instancesDirectory;
        _approvalTimeout = approvalTimeout;
    }

    private string InstanceFile => Path.Combine(
        _instancesDirectory, Process.GetCurrentProcess().Id + ".json");

    /// <summary>
    /// Opens the pipe and writes the instance file. Throws when either fails;
    /// then other agents cannot connect.
    /// </summary>
    /// <param name="folder">The folder of the open solution, or null when none is open.</param>
    public void Start(string? folder)
    {
        lock (_lock)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ExternalToolServer));
            if (_started) return;

            _folder = folder ?? "";
            PrepareInstancesDirectory();
            RemoveStaleInstances();

            // Created here, so that the pipe exists when the file names it.
            var first = CreatePipe();
            _started = true;
            _ = Task.Run(() => AcceptLoopAsync(first));
            WriteInstanceFile();
        }
        _logger.LogInformation("[ExternalTools] Listening for other agents, folder '{Folder}'", folder);
    }

    /// <summary>The user opened or closed a solution. Null when none is open.</summary>
    public void SetFolder(string? folder)
    {
        lock (_lock)
        {
            if (!_started || _disposed || _folder == (folder ?? "")) return;
            _folder = folder ?? "";
            try
            {
                WriteInstanceFile();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "[ExternalTools] Could not update the instance file");
            }
        }
    }

    /// <summary>Closes the pipe and every connection, and removes the instance file.</summary>
    public void Dispose()
    {
        NamedPipeServerStream[] pipes;
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            pipes = new NamedPipeServerStream[_pipes.Count];
            _pipes.CopyTo(pipes);
            _pipes.Clear();
            if (_started)
            {
                try
                {
                    File.Delete(InstanceFile);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.LogWarning(ex, "[ExternalTools] Could not delete the instance file");
                }
            }
        }

        // Closing the pipe is what ends a wait for a connection or a line; the
        // pipe API of .NET Framework does not follow a token.
        _stopped.Cancel();
        foreach (var pipe in pipes)
            pipe.Dispose();
    }

    private static string NewSecret()
    {
        var bytes = new byte[32];
        using (var random = RandomNumberGenerator.Create())
            random.GetBytes(bytes);
        return Convert.ToBase64String(bytes);
    }

    // ---- The instances folder -------------------------------------------

    private void PrepareInstancesDirectory()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(
            identity.User!,
            FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));

        // The folder may exist with wider rights, so they are set each time.
        Directory.CreateDirectory(_instancesDirectory);
        new DirectoryInfo(_instancesDirectory).SetAccessControl(security);
    }

    // A Visual Studio that crashed leaves its file behind.
    private void RemoveStaleInstances()
    {
        foreach (var file in Directory.GetFiles(_instancesDirectory))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (int.TryParse(name, out var pid) && IsRunning(pid)) continue;
            try
            {
                File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogDebug(ex, "[ExternalTools] Could not delete {File}", file);
            }
        }
    }

    private static bool IsRunning(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private void WriteInstanceFile()
    {
        using var process = Process.GetCurrentProcess();
        var json = JsonSerializer.Serialize(new
        {
            pid = process.Id,
            started = process.StartTime.ToUniversalTime().Ticks,
            pipe = _pipeName,
            secret = _secret,
            folder = _folder,
        });

        // Replaced in one step: the helper may read it at any time.
        var temp = Path.Combine(_instancesDirectory, process.Id + ".tmp");
        File.WriteAllText(temp, json, new UTF8Encoding(false));
        if (File.Exists(InstanceFile)) File.Replace(temp, InstanceFile, null);
        else File.Move(temp, InstanceFile);
    }

    // ---- The pipe -------------------------------------------------------

    private NamedPipeServerStream CreatePipe()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(
            identity.User!, PipeAccessRights.FullControl, AccessControlType.Allow));

        var pipe = new NamedPipeServerStream(
            _pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
        lock (_lock)
        {
            if (!_disposed)
            {
                _pipes.Add(pipe);
                return pipe;
            }
        }
        pipe.Dispose();
        throw new ObjectDisposedException(nameof(ExternalToolServer));
    }

    private void ClosePipe(NamedPipeServerStream pipe)
    {
        lock (_lock)
            _pipes.Remove(pipe);
        pipe.Dispose();
    }

    private async Task AcceptLoopAsync(NamedPipeServerStream? next)
    {
        while (!_stopped.IsCancellationRequested)
        {
            var pipe = next;
            next = null;
            try
            {
                pipe ??= CreatePipe();
                await Task.Factory.FromAsync(
                    pipe.BeginWaitForConnection, pipe.EndWaitForConnection, state: null).ConfigureAwait(false);
                var connected = pipe;
                _ = Task.Run(() => HandleConnectionAsync(connected));
            }
            catch (Exception ex)
            {
                if (pipe is not null) ClosePipe(pipe);
                if (_stopped.IsCancellationRequested) return;
                _logger.LogError(ex, "[ExternalTools] Could not accept a connection");
                await Task.Delay(500).ConfigureAwait(false);
            }
        }
    }

    private sealed class Connection
    {
        public Connection(ExternalAgent agent, StreamWriter writer, CancellationToken closed)
        {
            Agent = agent;
            Writer = writer;
            Closed = closed;
        }

        public ExternalAgent Agent { get; }
        public StreamWriter Writer { get; }
        public CancellationToken Closed { get; }
        public SemaphoreSlim WriteLock { get; } = new(1, 1);
        public ConcurrentDictionary<string, CancellationTokenSource> Calls { get; } = new();

        /// <summary>The question to the user about this agent, once it was asked.</summary>
        public Task<bool>? Decision { get; set; }
    }

    private async Task HandleConnectionAsync(NamedPipeServerStream pipe)
    {
        // Cancelled when the agent goes away, so its questions are removed.
        using var closed = CancellationTokenSource.CreateLinkedTokenSource(_stopped.Token);
        try
        {
            var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
            var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true)
            {
                AutoFlush = true,
                NewLine = "\n",
            };

            var helloLine = reader.ReadLineAsync();
            if (await Task.WhenAny(helloLine, Task.Delay(HandshakeTimeout, closed.Token)).ConfigureAwait(false) != helloLine)
            {
                _logger.LogWarning("[ExternalTools] A client sent no handshake");
                _ = helloLine.ContinueWith(t => t.Exception, TaskScheduler.Default);
                return;
            }
            if (ReadHandshake(await helloLine.ConfigureAwait(false)) is not { } agent)
            {
                _logger.LogWarning("[ExternalTools] Handshake refused");
                return;
            }

            await writer.WriteLineAsync("{\"ok\":true}").ConfigureAwait(false);
            _logger.LogInformation("[ExternalTools] '{Agent}' connected, folder '{Folder}'", agent.Name, agent.Folder);

            var connection = new Connection(agent, writer, closed.Token);
            string? line;
            while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) != null)
                HandleLine(connection, line);
            _logger.LogInformation("[ExternalTools] '{Agent}' disconnected", agent.Name);
        }
        catch (Exception ex)
        {
            if (!_stopped.IsCancellationRequested)
                _logger.LogWarning(ex, "[ExternalTools] A connection failed");
        }
        finally
        {
            closed.Cancel();
            ClosePipe(pipe);
        }
    }

    private ExternalAgent? ReadHandshake(string? line)
    {
        if (line is null) return null;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || ReadString(root, "secret") != _secret) return null;

            var name = CleanText(ReadString(root, "client"), MaxNameLength);
            return new ExternalAgent(
                name.Length == 0 ? "Unknown agent" : name,
                CleanText(ReadString(root, "folder"), 260));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string ReadString(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? "" : "";

    /// <summary>
    /// Text from the agent that the user sees in the question. Control and
    /// format characters could make it read as something else.
    /// </summary>
    internal static string CleanText(string text, int maxLength)
    {
        var sb = new StringBuilder();
        foreach (var c in text)
        {
            if (sb.Length == maxLength) return sb.Append('…').ToString();
            var category = char.GetUnicodeCategory(c);
            if (category is System.Globalization.UnicodeCategory.Control
                or System.Globalization.UnicodeCategory.Format
                or System.Globalization.UnicodeCategory.LineSeparator
                or System.Globalization.UnicodeCategory.ParagraphSeparator)
                continue;
            sb.Append(c);
        }
        return sb.ToString().Trim();
    }

    private void HandleLine(Connection connection, string line)
    {
        string id, name;
        JsonElement arguments;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            id = ReadString(root, "id");
            if (id.Length == 0) return;

            if (root.TryGetProperty("cancel", out var cancel) && cancel.ValueKind == JsonValueKind.True)
            {
                if (connection.Calls.TryGetValue(id, out var open)) open.Cancel();
                return;
            }

            name = ReadString(root, "name");
            arguments = root.TryGetProperty("arguments", out var args) ? args.Clone() : default;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            _logger.LogWarning("[ExternalTools] '{Agent}' sent a line that is not a request", connection.Agent.Name);
            return;
        }

        // Registered before the next line is read, so a cancel that follows
        // right away finds the call. Not disposed: a late cancel may hold it.
        var call = CancellationTokenSource.CreateLinkedTokenSource(connection.Closed);
        connection.Calls[id] = call;
        _ = Task.Run(async () =>
        {
            IdeToolResult result;
            try
            {
                result = await CallAsync(connection, name, arguments, call.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                result = IdeToolResult.Error("The call was cancelled.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[ExternalTools] Call to '{Tool}' failed", name);
                result = IdeToolResult.Error("Internal error in Visual Studio.");
            }
            connection.Calls.TryRemove(id, out _);
            await AnswerAsync(connection, id, result).ConfigureAwait(false);
        });
    }

    private async Task AnswerAsync(Connection connection, string id, IdeToolResult result)
    {
        var json = JsonSerializer.Serialize(new { id, text = result.Text, isError = result.IsError });
        await connection.WriteLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await connection.Writer.WriteLineAsync(json).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // The agent went away; nobody reads the answer.
        }
        finally
        {
            connection.WriteLock.Release();
        }
    }

    // ---- Calls and permissions ------------------------------------------

    private async Task<IdeToolResult> CallAsync(
        Connection connection, string name, JsonElement arguments, CancellationToken cancellationToken)
    {
        var tool = _registry.Find(name);
        if (tool is null)
            return IdeToolResult.Error($"Unknown tool: {CleanText(name, MaxNameLength)}");

        // A tool that is off needs no question: it only answers that it is off.
        if (_registry.IsDisabled(tool.Name))
            return IdeToolResult.Success(JsonSerializer.Serialize(new { disabled = true, note = TurnedOffNote }));

        // One limit for both questions, so the agent gets its answer in time.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_approvalTimeout);

        // The question about the agent stays open when the limit passes. The
        // user can answer it later, and the next call then goes through.
        var agentAllowed = await WaitAsync(DecideAgent(connection), limit.Token).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (agentAllowed is null) return IdeToolResult.Error(NotDecidedNote);
        if (agentAllowed is false) return IdeToolResult.Error(AgentDeniedNote);

        if (!tool.IsReadOnly)
        {
            var callAllowed = await WaitAsync(
                AskAsync(() => _approval.AllowCallAsync(connection.Agent, tool, limit.Token)),
                limit.Token).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (limit.IsCancellationRequested && callAllowed is not true) return IdeToolResult.Error(CallNotDecidedNote);
            if (callAllowed is not true) return IdeToolResult.Error(CallDeniedNote);
        }

        _logger.LogInformation("[ExternalTools] '{Agent}' calls {Tool}", connection.Agent.Name, tool.Name);
        return await _registry.InvokeAsync(tool.Name, arguments, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The user's answer about the agent. Calls that run at the same time wait
    /// for the same question. Deny holds for the connection, Allow for every
    /// later connection with the same name.
    /// </summary>
    private Task<bool> DecideAgent(Connection connection)
    {
        lock (_lock)
        {
            if (_allowedAgents.Contains(connection.Agent.Name)) return Task.FromResult(true);
            return connection.Decision ??= Task.Run(async () =>
            {
                var allowed = await AskAsync(
                    () => _approval.AllowAgentAsync(connection.Agent, connection.Closed)).ConfigureAwait(false);
                _logger.LogInformation("[ExternalTools] '{Agent}' allowed: {Allowed}", connection.Agent.Name, allowed);
                if (allowed)
                {
                    lock (_lock)
                        _allowedAgents.Add(connection.Agent.Name);
                }
                return allowed;
            });
        }
    }

    // A question that could not be shown counts as no.
    private async Task<bool> AskAsync(Func<Task<bool>> ask)
    {
        try
        {
            return await ask().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[ExternalTools] Could not ask the user");
            return false;
        }
    }

    /// <summary>The answer, or null when the token was cancelled first.</summary>
    private static async Task<bool?> WaitAsync(Task<bool> answer, CancellationToken cancellationToken)
    {
        var cancelled = Task.Delay(Timeout.Infinite, cancellationToken);
        return await Task.WhenAny(answer, cancelled).ConfigureAwait(false) == answer
            ? await answer.ConfigureAwait(false)
            : null;
    }
}
