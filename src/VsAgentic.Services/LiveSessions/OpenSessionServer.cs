using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;

namespace VsAgentic.Services.LiveSessions;

/// <summary>
/// Listens for requests of other instances to show a session of this one. Only
/// the same Windows user on this computer can connect.
/// </summary>
public sealed class OpenSessionServer : IDisposable
{
    // A client sends its request at once. One that does not is dropped.
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);

    private readonly string _pipeName;
    private readonly Func<string, Task<OpenSessionResult>> _open;
    private readonly Action<string, Exception?> _log;
    private readonly object _gate = new();
    private readonly HashSet<NamedPipeServerStream> _pipes = new();
    private bool _disposed;

    /// <param name="processId">The process ID of this instance.</param>
    /// <param name="open">Shows the session with the given ID. Runs on a thread-pool thread.</param>
    /// <param name="log">Takes failures. Runs on a thread-pool thread.</param>
    public OpenSessionServer(int processId, Func<string, Task<OpenSessionResult>> open, Action<string, Exception?> log)
        : this(OpenSessionRequest.PipeName(processId), open, log)
    {
    }

    internal OpenSessionServer(string pipeName, Func<string, Task<OpenSessionResult>> open, Action<string, Exception?> log)
    {
        _pipeName = pipeName;
        _open = open;
        _log = log;
    }

    /// <summary>Starts listening. Throws when the pipe cannot be created.</summary>
    public void Start()
    {
        var first = CreatePipe() ?? throw new ObjectDisposedException(nameof(OpenSessionServer));
        _ = Task.Run(() => AcceptAsync(first));
    }

    private async Task AcceptAsync(NamedPipeServerStream? pipe)
    {
        try
        {
            while (pipe is not null)
            {
                try
                {
                    await pipe.WaitForConnectionAsync().ConfigureAwait(false);
                }
                catch (IOException)
                {
                    // The client left before the connection was complete.
                    Close(pipe);
                    pipe = CreatePipe();
                    continue;
                }

                // Served on the side: a busy UI thread must not keep the next
                // client from connecting.
                var connected = pipe;
                _ = Task.Run(() => ServeAsync(connected));
                pipe = CreatePipe();
            }
        }
        catch (Exception ex)
        {
            if (pipe is not null) Close(pipe);
            if (!IsDisposed) _log("Stopped listening for requests to open a session", ex);
        }
    }

    private async Task ServeAsync(NamedPipeServerStream pipe)
    {
        try
        {
            var reading = OpenSessionRequest.ReadLineAsync(pipe);
            if (await Task.WhenAny(reading, Task.Delay(RequestTimeout)).ConfigureAwait(false) != reading)
            {
                // Closing the pipe below ends the read with an error nobody waits for.
                _ = reading.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                return;
            }

            var request = await reading.ConfigureAwait(false);
            var result = OpenSessionResult.Failed;
            if (request is { Command: "open", SessionId: { Length: > 0 } sessionId })
            {
                try
                {
                    result = await _open(sessionId).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _log("Could not open the session another instance asked for", ex);
                }
            }

            await OpenSessionRequest.WriteLineAsync(
                pipe, new OpenSessionRequest.Message { Result = result.ToString() }).ConfigureAwait(false);

            // Closing right after the write could drop the answer before the
            // client reads it. The client closes its end once it has it.
            await Task.WhenAny(OpenSessionRequest.ReadLineAsync(pipe), Task.Delay(RequestTimeout)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // The client gave up, or this instance closes.
        }
        finally
        {
            Close(pipe);
        }
    }

    private bool IsDisposed
    {
        get { lock (_gate) return _disposed; }
    }

    // Null once this instance closes.
    private NamedPipeServerStream? CreatePipe()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(
            identity.User!, PipeAccessRights.FullControl, AccessControlType.Allow));

        lock (_gate)
        {
            if (_disposed) return null;
            var pipe = new NamedPipeServerStream(
                _pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
            _pipes.Add(pipe);
            return pipe;
        }
    }

    private void Close(NamedPipeServerStream pipe)
    {
        lock (_gate) _pipes.Remove(pipe);
        pipe.Dispose();
    }

    public void Dispose()
    {
        NamedPipeServerStream[] pipes;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            pipes = _pipes.ToArray();
            _pipes.Clear();
        }

        // Closing a pipe is what ends a wait on it.
        foreach (var pipe in pipes) pipe.Dispose();
    }
}