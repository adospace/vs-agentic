using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace VsAgentic.Services.LiveSessions;

/// <summary>What became of a request to open a session in another instance.</summary>
public enum OpenSessionResult
{
    /// <summary>The other instance could not open the session, or did not understand the request.</summary>
    Failed,

    /// <summary>The session shows in the other instance.</summary>
    Opened,

    /// <summary>The other instance runs, but the session is not open there anymore.</summary>
    NotOpen
}

/// <summary>
/// Asks another Visual Studio instance to show one of its sessions. The request
/// and the answer are one line of JSON each, over the named pipe of that instance.
/// </summary>
public static class OpenSessionRequest
{
    // A session ID is short. A longer line is not a request.
    private const int MaxLineBytes = 4096;

    /// <summary>The pipe an instance listens on.</summary>
    public static string PipeName(int processId) => $"VsAgentic.Instance.{processId}";

    /// <summary>
    /// Sends the request and waits for the answer.
    /// </summary>
    /// <exception cref="TimeoutException">The instance does not listen, or did not answer in time.</exception>
    /// <exception cref="IOException">The instance closed the pipe without an answer.</exception>
    /// <exception cref="UnauthorizedAccessException">The instance runs with other rights, for example as administrator.</exception>
    public static Task<OpenSessionResult> SendAsync(
        int processId, string sessionId, TimeSpan connectTimeout, TimeSpan answerTimeout)
        => SendAsync(PipeName(processId), sessionId, connectTimeout, answerTimeout);

    internal static async Task<OpenSessionResult> SendAsync(
        string pipeName, string sessionId, TimeSpan connectTimeout, TimeSpan answerTimeout)
    {
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync((int)connectTimeout.TotalMilliseconds).ConfigureAwait(false);

        var exchange = ExchangeAsync(pipe, sessionId);
        if (await Task.WhenAny(exchange, Task.Delay(answerTimeout)).ConfigureAwait(false) != exchange)
        {
            // Leaving disposes the pipe, which ends the exchange with an error
            // nobody waits for.
            _ = exchange.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            throw new TimeoutException("The other instance did not answer in time.");
        }

        return await exchange.ConfigureAwait(false);
    }

    private static async Task<OpenSessionResult> ExchangeAsync(Stream pipe, string sessionId)
    {
        await WriteLineAsync(pipe, new Message { Command = "open", SessionId = sessionId }).ConfigureAwait(false);
        var answer = await ReadLineAsync(pipe).ConfigureAwait(false)
            ?? throw new IOException("The other instance closed the pipe without an answer.");
        return Enum.TryParse<OpenSessionResult>(answer.Result, out var result) ? result : OpenSessionResult.Failed;
    }

    internal static async Task WriteLineAsync(Stream pipe, Message message)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(message) + "\n");
        await pipe.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
        await pipe.FlushAsync().ConfigureAwait(false);
    }

    /// <summary>One message, or null when the other side closed the pipe or sent something else.</summary>
    internal static async Task<Message?> ReadLineAsync(Stream pipe)
    {
        var buffer = new byte[MaxLineBytes];
        var length = 0;
        while (length < buffer.Length)
        {
            var read = await pipe.ReadAsync(buffer, length, buffer.Length - length).ConfigureAwait(false);
            if (read == 0) return null;

            var end = Array.IndexOf(buffer, (byte)'\n', length, read);
            length += read;
            if (end < 0) continue;

            try
            {
                return JsonSerializer.Deserialize<Message>(Encoding.UTF8.GetString(buffer, 0, end));
            }
            catch (JsonException)
            {
                return null;
            }
        }
        return null;
    }

    internal sealed class Message
    {
        public string? Command { get; set; }
        public string? SessionId { get; set; }
        public string? Result { get; set; }
    }
}