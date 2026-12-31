using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using VsAgentic.Services.IdeContext;

namespace VsAgentic.Services.ClaudeCli.Permissions;

/// <summary>
/// Hosts a named pipe inside the parent extension process. The MCP helper exe
/// (spawned by the Claude CLI as a stdio MCP server) connects back to this
/// pipe to run the IDE tools in Visual Studio. Permission requests no longer
/// come this way; see <see cref="CliPermissionRequests"/>.
///
/// Wire format: newline-delimited JSON. Every request carries an id, and its
/// response carries the same id, so requests can overlap: a slow IDE tool
/// does not hold up the next one.
///   tools/list   client → server  {"id":"<guid>","type":"tools/list"}
///                server → client  {"id":"<guid>","tools":[...]}
///   tools/call   client → server  {"id":"<guid>","type":"tools/call","name":"get_diagnostics","arguments":{...}}
///                server → client  {"id":"<guid>","text":"...","isError":false}
///   withdraw     client → server  {"id":"<guid>","cancel":true}   (the CLI cancelled the call; no reply is read)
///
/// One pipe instance per CLI process. Started by <c>ClaudeCliProcessHost</c>
/// before launching the CLI; the pipe name + shared secret are passed to the
/// MCP helper via env vars in the --mcp-config block.
/// </summary>
internal sealed class PermissionPipeServer : IDisposable
{
    private readonly IdeContextRegistry? _ideContext;
    private readonly ILogger _logger;
    private readonly string _pipeName;
    private readonly string _secret;
    private readonly CancellationTokenSource _cts = new CancellationTokenSource();
    private Task? _acceptLoop;

    public string PipeName => _pipeName;
    public string Secret => _secret;

    // The folder the CLI of this pipe runs in; one pipe serves one CLI process.
    private readonly string? _workingDirectory;

    public PermissionPipeServer(IdeContextRegistry? ideContext, ILogger logger, string? workingDirectory = null)
    {
        _ideContext = ideContext;
        _workingDirectory = workingDirectory;
        _logger = logger;
        _pipeName = $"vsagentic-perm-{Guid.NewGuid():N}";
        _secret = Guid.NewGuid().ToString("N");
    }

    public void Start()
    {
        _logger.LogInformation("[PermissionPipeServer] listening on pipe '{Name}'", _pipeName);
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                await Task.Factory.FromAsync(
                    server.BeginWaitForConnection,
                    server.EndWaitForConnection,
                    state: null).ConfigureAwait(false);

                _logger.LogInformation("[PermissionPipeServer] client connected on '{Name}'", _pipeName);

                // Hand off to a per-connection handler so we can accept the next.
                var handlerStream = server;
                server = null;
                _ = Task.Run(() => HandleConnectionAsync(handlerStream, ct));
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[PermissionPipeServer] accept loop error on pipe '{Name}'", _pipeName);
                server?.Dispose();
                await Task.Delay(200, ct).ConfigureAwait(false);
            }
        }
    }

    private async Task HandleConnectionAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        try
        {
            using (pipe)
            using (var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true))
            using (var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true, NewLine = "\n" })
            {
                // Handshake: first line must be the secret.
                var hello = await reader.ReadLineAsync().ConfigureAwait(false);
                if (hello != _secret)
                {
                    _logger.LogWarning("[PermissionPipeServer] handshake failed (got '{Hello}')", hello);
                    return;
                }
                _logger.LogInformation("[PermissionPipeServer] handshake ok");

                // Requests are answered as they finish, not in order, so the
                // writes need a lock of their own.
                var writeLock = new SemaphoreSlim(1, 1);

                while (!ct.IsCancellationRequested)
                {
                    var line = await reader.ReadLineAsync().ConfigureAwait(false);
                    if (line == null) return;
                    if (string.IsNullOrWhiteSpace(line)) continue;

                    var (id, kind) = PeekRequest(line);
                    if (kind == "cancel")
                    {
                        // The CLI cancelled the call. Its answer is no longer
                        // read; an IDE tool that is still running finishes
                        // on its own.
                        _logger.LogInformation("[PermissionPipeServer] request {Id} withdrawn by the CLI", id);
                        continue;
                    }

                    // IDE tools may do real work, so each starts on a task of its own.
                    var responseTask = Task.Run(() => HandleRequestAsync(line, ct));

                    _ = Task.Run(async () =>
                    {
                        // Every request whose id can be read gets an answer:
                        // the helper waits for one with no time limit, and so
                        // does the CLI's tool call behind it.
                        string? response;
                        try
                        {
                            response = await responseTask.ConfigureAwait(false);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError(ex, "[PermissionPipeServer] request failed: {Line}", line);
                            response = TryReadHeader(line, out var failedId, out var failedType)
                                ? ErrorResponse(failedId, failedType, "Internal error in Visual Studio")
                                : null;
                        }
                        if (response is null) return;

                        try
                        {
                            await writeLock.WaitAsync(ct).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            return; // The connection is closing; the helper fails its pending calls.
                        }
                        try
                        {
                            await writer.WriteLineAsync(response).ConfigureAwait(false);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex, "[PermissionPipeServer] could not write the response");
                        }
                        finally
                        {
                            writeLock.Release();
                        }
                    });
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[PermissionPipeServer] connection handler crashed");
        }
    }

    /// <summary>The request's id and kind: "cancel" or its type.</summary>
    private static (string Id, string Kind) PeekRequest(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            var id = root.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
            if (root.TryGetProperty("cancel", out var cancel) && cancel.ValueKind == JsonValueKind.True)
                return (id, "cancel");
            return (id, root.TryGetProperty("type", out var tp) ? tp.GetString() ?? "" : "");
        }
        catch (JsonException)
        {
            // HandleRequestAsync logs the malformed line.
            return ("", "");
        }
    }

    /// <summary>The response line for one request, or null when not even its id can be read.</summary>
    private async Task<string?> HandleRequestAsync(string line, CancellationToken ct)
    {
        if (!TryReadHeader(line, out var id, out var type))
        {
            _logger.LogWarning("[PermissionPipeServer] request without a readable id: {Line}", line);
            return null;
        }

        switch (type)
        {
            case "tools/list":
                return "{\"id\":" + JsonSerializer.Serialize(id) + ",\"tools\":" + (_ideContext?.BuildToolsJson() ?? "[]") + "}";

            case "tools/call":
                string toolName;
                JsonElement input = default;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    toolName = root.TryGetProperty("name", out var nm) ? nm.GetString() ?? "" : "";
                    // Cloned so it outlives the document.
                    if (root.TryGetProperty("arguments", out var args))
                        input = args.Clone();
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "[PermissionPipeServer] malformed request: {Line}", line);
                    return ErrorResponse(id, type, "Malformed request");
                }
                return await HandleIdeToolCallAsync(id, toolName, input, ct).ConfigureAwait(false);

            default:
                _logger.LogWarning("[PermissionPipeServer] unknown request type '{Type}'", type);
                return ErrorResponse(id, type, $"Unknown request type '{type}'");
        }
    }

    /// <summary>The id and type of a request, as far as the line can be read.</summary>
    private static bool TryReadHeader(string line, out string id, out string type)
    {
        id = "";
        type = "";
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.String)
                return false;
            id = idEl.GetString() ?? "";
            if (root.TryGetProperty("type", out var tp) && tp.ValueKind == JsonValueKind.String)
                type = tp.GetString() ?? "";
            return id.Length > 0;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>An answer that ends the request with an error, in the shape
    /// the helper expects for its type.</summary>
    private static string ErrorResponse(string id, string type, string message) => type switch
    {
        "tools/list" => "{\"id\":" + JsonSerializer.Serialize(id) + ",\"tools\":[]}",
        _ => "{\"id\":" + JsonSerializer.Serialize(id) +
             ",\"text\":" + JsonSerializer.Serialize(message) + ",\"isError\":true}",
    };

    private async Task<string> HandleIdeToolCallAsync(string id, string toolName, JsonElement arguments, CancellationToken ct)
    {
        var result = _ideContext is null
            ? IdeToolResult.Error("No IDE tools are available.")
            : await _ideContext.InvokeAsync(toolName, arguments, ct, _workingDirectory).ConfigureAwait(false);

        _logger.LogInformation(
            "[PermissionPipeServer] IDE tool {Tool} -> {Length} chars{Error}",
            toolName, result.Text.Length, result.IsError ? " (error)" : "");

        return "{\"id\":" + JsonSerializer.Serialize(id) +
               ",\"text\":" + JsonSerializer.Serialize(result.Text) +
               ",\"isError\":" + (result.IsError ? "true" : "false") + "}";
    }

    public void Dispose()
    {
        try { _cts.Cancel(); } catch { }
        try { _cts.Dispose(); } catch { }
    }
}
