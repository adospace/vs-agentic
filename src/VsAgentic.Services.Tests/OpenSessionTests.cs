using System;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using VsAgentic.Services.LiveSessions;
using Xunit;

namespace VsAgentic.Services.Tests;

public class OpenSessionTests
{
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(10);

    private readonly string _pipe = "VsAgentic.Test." + Guid.NewGuid().ToString("N");
    private readonly ConcurrentQueue<string> _log = new();

    private OpenSessionServer Listen(Func<string, Task<OpenSessionResult>> open)
    {
        var server = new OpenSessionServer(_pipe, open, (message, _) => _log.Enqueue(message));
        server.Start();
        return server;
    }

    private Task<OpenSessionResult> Send(string sessionId) =>
        OpenSessionRequest.SendAsync(_pipe, sessionId, Long, Long);

    [Theory]
    [InlineData(OpenSessionResult.Opened)]
    [InlineData(OpenSessionResult.NotOpen)]
    public async Task The_session_id_arrives_and_the_answer_comes_back(OpenSessionResult answer)
    {
        string? asked = null;
        using var server = Listen(id => { asked = id; return Task.FromResult(answer); });

        Assert.Equal(answer, await Send("seja-š\"1\""));
        Assert.Equal("seja-š\"1\"", asked);
    }

    [Fact]
    public async Task A_failure_to_open_is_an_answer_and_the_server_keeps_listening()
    {
        using var server = Listen(id => id == "bad"
            ? throw new InvalidOperationException("no window")
            : Task.FromResult(OpenSessionResult.Opened));

        Assert.Equal(OpenSessionResult.Failed, await Send("bad"));
        Assert.Equal(OpenSessionResult.Opened, await Send("good"));
        Assert.Single(_log);
    }

    [Fact]
    public async Task A_request_that_waits_does_not_block_the_next_one()
    {
        var release = new TaskCompletionSource<OpenSessionResult>();
        using var server = Listen(id => id == "slow" ? release.Task : Task.FromResult(OpenSessionResult.Opened));

        var slow = Send("slow");
        Assert.Equal(OpenSessionResult.Opened, await Send("fast"));
        Assert.False(slow.IsCompleted);

        release.SetResult(OpenSessionResult.NotOpen);
        Assert.Equal(OpenSessionResult.NotOpen, await slow);
    }

    [Fact]
    public async Task Many_requests_at_once_are_all_answered()
    {
        using var server = Listen(_ => Task.FromResult(OpenSessionResult.Opened));

        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => Send("s" + i)));

        Assert.All(results, r => Assert.Equal(OpenSessionResult.Opened, r));
    }

    [Theory]
    [InlineData("not json\n")]
    [InlineData("null\n")]
    [InlineData("{\"Command\":\"delete\",\"SessionId\":\"s1\"}\n")]
    [InlineData("{\"Command\":\"open\"}\n")]
    public async Task Anything_but_an_open_request_opens_nothing(string line)
    {
        var opened = false;
        using var server = Listen(_ => { opened = true; return Task.FromResult(OpenSessionResult.Opened); });

        using (var client = new NamedPipeClientStream(".", _pipe, PipeDirection.InOut, PipeOptions.Asynchronous))
        {
            await client.ConnectAsync(5000);
            var bytes = Encoding.UTF8.GetBytes(line);
            await client.WriteAsync(bytes, 0, bytes.Length);
            var answer = await new StreamReader(client).ReadLineAsync();
            Assert.Contains("Failed", answer);
        }

        Assert.False(opened);
        Assert.Equal(OpenSessionResult.Opened, await Send("s1"));
    }

    [Fact]
    public async Task An_instance_that_does_not_listen_or_answer_times_out()
    {
        await Assert.ThrowsAsync<TimeoutException>(
            () => OpenSessionRequest.SendAsync(_pipe, "s1", Short, Long));

        var never = new TaskCompletionSource<OpenSessionResult>();
        using var server = Listen(_ => never.Task);
        await Assert.ThrowsAsync<TimeoutException>(
            () => OpenSessionRequest.SendAsync(_pipe, "s1", Long, Short));
    }

    [Fact]
    public async Task Nobody_listens_after_dispose_and_nothing_is_logged()
    {
        var server = Listen(_ => Task.FromResult(OpenSessionResult.Opened));
        Assert.Equal(OpenSessionResult.Opened, await Send("s1"));
        server.Dispose();

        await Assert.ThrowsAsync<TimeoutException>(
            () => OpenSessionRequest.SendAsync(_pipe, "s1", Short, Long));
        Assert.Empty(_log);
    }
}