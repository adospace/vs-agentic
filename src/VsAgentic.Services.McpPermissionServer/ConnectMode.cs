using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace VsAgentic.Services.McpPermissionServer;

/// <summary>
/// The helper as an MCP server for an agent that VsAgentic did not start
/// (<c>--connect</c>). It finds the Visual Studio that has the solution of the
/// agent's folder open, and forwards the tool calls to it. The other end is
/// <c>ExternalToolServer</c>, which describes the wire format.
///
/// Visual Studio may open and close while the agent runs. So the server starts
/// without one, looks for it at each call, and answers with a message when
/// there is none.
/// </summary>
internal static class ConnectMode
{
    private const int ConnectTimeoutMs = 2_000;
    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(5);

    // Visual Studio waits up to 50 seconds for the user and 30 for the tool,
    // and then answers itself.
    private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(90);

    private static readonly SemaphoreSlim _connectLock = new(1, 1);
    private static readonly SemaphoreSlim _stdoutLock = new(1, 1);

    // JSON-RPC id of an open call (raw JSON text) -> cancels it.
    private static readonly ConcurrentDictionary<string, CancellationTokenSource> _openCalls = new();

    private static string _folder = "";
    private static string _client = "";
    private static VsConnection? _connection;
    private static StreamWriter _stdout = null!;

    // For the tests: the folder that replaces %LOCALAPPDATA%\VsAgentic\instances.
    private static string InstancesDirectory =>
        Environment.GetEnvironmentVariable("VSAGENTIC_INSTANCES_DIR") is { Length: > 0 } folder
            ? folder
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "VsAgentic", "instances");

    public static async Task<int> RunAsync(string[] args)
    {
        Program.StartLog(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VsAgentic", "logs"),
            "vsagentic-mcp-connect");

        _folder = Environment.CurrentDirectory;
        var option = Array.IndexOf(args, "--folder");
        // An agent that does not know a variable such as ${workspaceFolder}
        // passes it on as it is.
        if (option >= 0 && option + 1 < args.Length && args[option + 1].Length > 0 && !args[option + 1].StartsWith("${"))
            _folder = args[option + 1];
        Program.Log($"--- connect mode, pid={Process.GetCurrentProcess().Id}, folder={_folder} ---");

        var stdin = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        _stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false))
        {
            AutoFlush = true,
            NewLine = "\n",
        };

        string? line;
        while ((line = await stdin.ReadLineAsync().ConfigureAwait(false)) != null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                await HandleAsync(line).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Program.Log($"handler error: {ex}");
            }
        }

        Program.Log("stdin closed, exiting");
        return 0;
    }

    private static async Task HandleAsync(string line)
    {
        using var doc = JsonDocument.Parse(line);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("method", out var methodEl)) return;

        var method = methodEl.GetString();
        var id = root.TryGetProperty("id", out var idEl) && idEl.ValueKind != JsonValueKind.Null
            ? idEl.GetRawText() : null;
        var parameters = root.TryGetProperty("params", out var p) && p.ValueKind == JsonValueKind.Object
            ? p.Clone() : default;

        if (method == "notifications/cancelled")
        {
            if (parameters.ValueKind == JsonValueKind.Object &&
                parameters.TryGetProperty("requestId", out var cancelled) &&
                _openCalls.TryRemove(cancelled.GetRawText(), out var call))
            {
                call.Cancel();
            }
            return;
        }

        if (id is null) return; // Another notification: nothing to answer.

        switch (method)
        {
            case "initialize":
                if (parameters.ValueKind == JsonValueKind.Object &&
                    parameters.TryGetProperty("clientInfo", out var client) &&
                    client.ValueKind == JsonValueKind.Object)
                {
                    _client = ReadString(client, "name");
                }
                Program.Log($"initialize from '{_client}'");
                await RespondAsync(id,
                    "{\"protocolVersion\":\"" + Program.ProtocolVersion + "\"" +
                    ",\"capabilities\":{\"tools\":{}}" +
                    ",\"serverInfo\":{\"name\":\"vsagentic\",\"version\":\"1.0.0\"}" +
                    ",\"instructions\":" + Program.JsonEscape(
                        "These tools read the state of the Visual Studio the user has open: the Error List, " +
                        "the editor, the debugger, symbols, references and implementations. The user may have " +
                        "to allow the first call in Visual Studio.") +
                    "}").ConfigureAwait(false);
                break;

            case "ping":
                await RespondAsync(id, "{}").ConfigureAwait(false);
                break;

            case "tools/list":
                await RespondAsync(id, "{\"tools\":" + ReadTools() + "}").ConfigureAwait(false);
                break;

            case "tools/call":
                // Not awaited: the next line may be another call, or cancel
                // this one. Registered before that line is read.
                var cancel = new CancellationTokenSource();
                _openCalls[id] = cancel;
                _ = Task.Run(() => CallAsync(id, parameters, cancel.Token));
                break;

            default:
                await WriteAsync("{\"jsonrpc\":\"2.0\",\"id\":" + id +
                                 ",\"error\":{\"code\":-32601,\"message\":\"Method not found\"}}").ConfigureAwait(false);
                break;
        }
    }

    // The extension writes the list next to the helper when it installs it.
    private static string ReadTools()
    {
        try
        {
            var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tools.json");
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.ValueKind == JsonValueKind.Array) return doc.RootElement.GetRawText();
        }
        catch (Exception ex)
        {
            Program.Log($"could not read the tools: {ex.Message}");
        }
        return "[]";
    }

    private static async Task CallAsync(string id, JsonElement parameters, CancellationToken cancelled)
    {
        string result;
        var name = parameters.ValueKind == JsonValueKind.Object ? ReadString(parameters, "name") : "";
        var watch = Stopwatch.StartNew();
        try
        {
            if (name.Length == 0)
            {
                result = Program.BuildIdeToolResult("missing tool name", isError: true);
            }
            else
            {
                var arguments = parameters.TryGetProperty("arguments", out var a) && a.ValueKind == JsonValueKind.Object
                    ? a.GetRawText() : "{}";
                var connection = await ConnectAsync().ConfigureAwait(false);
                result = await connection.CallAsync(name, arguments, CallTimeout, cancelled).ConfigureAwait(false);
            }
        }
        catch (ConnectException ex)
        {
            result = Program.BuildIdeToolResult(ex.Message, isError: true);
        }
        catch (OperationCanceledException)
        {
            result = "";
        }
        catch (TimeoutException)
        {
            result = Program.BuildIdeToolResult("Visual Studio did not answer in time.", isError: true);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            Program.Log($"{name}: {ex.Message}");
            result = Program.BuildIdeToolResult(
                "Visual Studio closed the connection. It may have been closed, or the user turned off the access " +
                "of other agents.", isError: true);
        }
        catch (Exception ex)
        {
            Program.Log($"{name}: {ex}");
            result = Program.BuildIdeToolResult("Internal error in the VsAgentic MCP helper.", isError: true);
        }

        // Without the content: it may hold values from the debugger.
        Program.Log($"{name}: {(cancelled.IsCancellationRequested ? "cancelled" : "answered")} after {watch.ElapsedMilliseconds} ms");

        // A cancelled call gets no answer.
        if (_openCalls.TryRemove(id, out _))
            await RespondAsync(id, result).ConfigureAwait(false);
    }

    /// <summary>
    /// The connection to the Visual Studio of the agent's folder. Chosen again
    /// at each call: the user may have opened the solution elsewhere since.
    /// </summary>
    private static async Task<VsConnection> ConnectAsync()
    {
        await _connectLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_connection is { IsBroken: true })
            {
                _connection.Dispose();
                _connection = null;
            }

            var instance = InstanceSelector.Select(ReadInstances(), _folder, _connection?.Instance.Pid, out var problem);
            if (instance is null)
            {
                Program.Log(problem);
                throw new ConnectException(problem);
            }
            // The pipe name is new each time Visual Studio opens its server.
            if (_connection is not null && _connection.Instance.Pipe == instance.Pipe) return _connection;

            // The old connection is not closed here: a call may still wait on it.
            _connection = null;
            Program.Log($"connecting to pid {instance.Pid}, folder {instance.Folder}");
            _connection = await VsConnection.OpenAsync(
                instance, _client, _folder, ConnectTimeoutMs, HandshakeTimeout).ConfigureAwait(false);
            return _connection;
        }
        catch (UnauthorizedAccessException ex)
        {
            Program.Log($"connect: {ex.Message}");
            throw new ConnectException(
                "Windows does not allow the connection to Visual Studio. Visual Studio probably runs as " +
                "administrator. The agent must then run as administrator too.");
        }
        catch (Exception ex) when (ex is IOException or TimeoutException)
        {
            Program.Log($"connect: {ex.Message}");
            throw new ConnectException("Visual Studio is running but did not accept the connection. Try again later.");
        }
        finally
        {
            _connectLock.Release();
        }
    }

    private static List<VsInstance> ReadInstances()
    {
        var instances = new List<VsInstance>();
        if (!Directory.Exists(InstancesDirectory)) return instances;

        foreach (var file in Directory.GetFiles(InstancesDirectory, "*.json"))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                var root = doc.RootElement;
                var instance = new VsInstance
                {
                    Pid = root.GetProperty("pid").GetInt32(),
                    Started = root.GetProperty("started").GetInt64(),
                    Pipe = ReadString(root, "pipe"),
                    Secret = ReadString(root, "secret"),
                    Folder = ReadString(root, "folder"),
                };
                if (IsRunning(instance)) instances.Add(instance);
            }
            catch (Exception ex)
            {
                // Being written or removed right now, or left over.
                Program.Log($"skipped {Path.GetFileName(file)}: {ex.Message}");
            }
        }
        return instances;
    }

    // A Visual Studio that crashed leaves its file, and Windows may give its
    // process id to another program.
    private static bool IsRunning(VsInstance instance)
    {
        try
        {
            using var process = Process.GetProcessById(instance.Pid);
            return process.StartTime.ToUniversalTime().Ticks == instance.Started;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (Exception)
        {
            return true; // Runs as administrator: its start time cannot be read.
        }
    }

    internal static string ReadString(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? "" : "";

    private static Task RespondAsync(string id, string resultJson)
        => WriteAsync("{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"result\":" + resultJson + "}");

    private static async Task WriteAsync(string line)
    {
        await _stdoutLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await _stdout.WriteLineAsync(line).ConfigureAwait(false);
        }
        finally
        {
            _stdoutLock.Release();
        }
    }

    /// <summary>There is no Visual Studio to use. The message is for the agent.</summary>
    private sealed class ConnectException : Exception
    {
        public ConnectException(string message) : base(message) { }
    }
}

/// <summary>A connection to one Visual Studio. Calls on it may overlap.</summary>
internal sealed class VsConnection : IDisposable
{
    private readonly NamedPipeClientStream _pipe;
    private readonly StreamReader _reader;
    private readonly StreamWriter _writer;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<string>> _pending = new();
    private volatile bool _broken;

    public VsInstance Instance { get; }
    public bool IsBroken => _broken;

    private VsConnection(VsInstance instance, NamedPipeClientStream pipe)
    {
        Instance = instance;
        _pipe = pipe;
        _reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
        _writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true)
        {
            AutoFlush = true,
            NewLine = "\n",
        };
    }

    public static async Task<VsConnection> OpenAsync(
        VsInstance instance, string client, string folder, int connectTimeoutMs, TimeSpan handshakeTimeout)
    {
        var pipe = new NamedPipeClientStream(".", instance.Pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            await Task.Run(() => pipe.Connect(connectTimeoutMs)).ConfigureAwait(false);
            var connection = new VsConnection(instance, pipe);
            await connection._writer.WriteLineAsync(
                "{\"secret\":" + Program.JsonEscape(instance.Secret) +
                ",\"client\":" + Program.JsonEscape(client) +
                ",\"folder\":" + Program.JsonEscape(folder) + "}").ConfigureAwait(false);

            var hello = connection._reader.ReadLineAsync();
            if (await Task.WhenAny(hello, Task.Delay(handshakeTimeout)).ConfigureAwait(false) != hello)
            {
                _ = hello.ContinueWith(t => t.Exception, TaskScheduler.Default);
                throw new TimeoutException("no answer to the handshake");
            }
            if (await hello.ConfigureAwait(false) is null)
                throw new IOException("handshake refused");

            _ = Task.Run(connection.ReadLoopAsync);
            return connection;
        }
        catch
        {
            pipe.Dispose();
            throw;
        }
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            string? line;
            while ((line = await _reader.ReadLineAsync().ConfigureAwait(false)) != null)
            {
                using var doc = JsonDocument.Parse(line);
                if (_pending.TryRemove(ConnectMode.ReadString(doc.RootElement, "id"), out var waiter))
                    waiter.TrySetResult(line);
            }
        }
        catch (Exception ex)
        {
            Program.Log($"pipe reader: {ex.Message}");
        }

        _broken = true;
        foreach (var id in _pending.Keys)
        {
            if (_pending.TryRemove(id, out var waiter))
                waiter.TrySetException(new IOException("pipe closed"));
        }
    }

    /// <summary>Calls a tool and returns the MCP result.</summary>
    public async Task<string> CallAsync(string name, string argumentsJson, TimeSpan timeout, CancellationToken cancelled)
    {
        var id = Guid.NewGuid().ToString("N");
        var waiter = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = waiter;
        try
        {
            // Checked after the call is in the list: a reader that ended before
            // that did not see it.
            if (_broken) throw new IOException("pipe closed");
            await SendAsync(
                "{\"id\":\"" + id + "\",\"type\":\"tools/call\",\"name\":" + Program.JsonEscape(name) +
                ",\"arguments\":" + argumentsJson + "}").ConfigureAwait(false);

            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancelled);
            var limit = Task.Delay(timeout, stop.Token);
            if (await Task.WhenAny(waiter.Task, limit).ConfigureAwait(false) != waiter.Task)
            {
                // Visual Studio then removes its question to the user.
                await SendAsync("{\"id\":\"" + id + "\",\"cancel\":true}").ConfigureAwait(false);
                cancelled.ThrowIfCancellationRequested();
                throw new TimeoutException();
            }
            stop.Cancel();

            using var doc = JsonDocument.Parse(await waiter.Task.ConfigureAwait(false));
            var root = doc.RootElement;
            return Program.BuildIdeToolResult(
                ConnectMode.ReadString(root, "text"),
                root.TryGetProperty("isError", out var e) && e.ValueKind == JsonValueKind.True);
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    private async Task SendAsync(string line)
    {
        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await _writer.WriteLineAsync(line).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public void Dispose() => _pipe.Dispose();
}
