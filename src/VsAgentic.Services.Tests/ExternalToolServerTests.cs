using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using VsAgentic.Services.ClaudeCli;
using VsAgentic.Services.IdeContext;
using VsAgentic.Services.IdeContext.External;
using Xunit;

namespace VsAgentic.Services.Tests;

/// <summary>
/// The Visual Studio tools for agents outside VsAgentic, with the real helper
/// program between the test and the server.
/// </summary>
public sealed class ExternalToolServerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vsagentic-external-" + Guid.NewGuid().ToString("N"));
    private readonly string _instances;
    private readonly string _solution;
    private readonly FakeApproval _approval = new();
    private readonly IdeContextRegistry _registry;
    private readonly List<IDisposable> _open = new();

    public ExternalToolServerTests()
    {
        _instances = Path.Combine(_root, "instances");
        _solution = Path.Combine(_root, "rešitev");
        Directory.CreateDirectory(_solution);
        _registry = new IdeContextRegistry(new[] { new FakeProvider() }, NullLogger<IdeContextRegistry>.Instance);
        _registry.SetDebuggerAccess(DebuggerAccessLevel.WhereItStoppedAndValues);
    }

    public void Dispose()
    {
        foreach (var item in Enumerable.Reverse(_open)) item.Dispose();
        for (var i = 0; ; i++)
        {
            try
            {
                Directory.Delete(_root, recursive: true);
                return;
            }
            catch (Exception ex) when (i < 20 && (ex is IOException or UnauthorizedAccessException))
            {
                Thread.Sleep(100); // The helper is still closing.
            }
        }
    }

    private ExternalToolServer StartServer(string? folder, TimeSpan? approvalTimeout = null)
    {
        var server = new ExternalToolServer(
            _registry, _approval, NullLogger.Instance, _instances, approvalTimeout ?? TimeSpan.FromSeconds(20));
        _open.Add(server);
        server.Start(folder);
        return server;
    }

    private string InstallHelper() => ExternalAgentSetup.Install(
        Path.GetDirectoryName(ClaudeCliProcessHost.ResolveHelperExePath(null))!,
        Path.Combine(_root, "mcp"), _registry.BuildToolsJson(), NullLogger.Instance);

    private Agent StartAgent(string? folder = null, string arguments = "--connect")
    {
        var agent = new Agent(InstallHelper(), arguments, folder ?? _solution, _instances);
        _open.Add(agent);
        return agent;
    }

    [Fact]
    public async Task Allowed_agent_gets_the_answer_and_is_asked_once()
    {
        StartServer(_solution);
        var agent = StartAgent();
        await agent.InitializeAsync("claude-code");

        Assert.Equal("echo: šumnik \"x\"", Text(await agent.CallAsync("echo", "{\"text\":\"šumnik \\\"x\\\"\"}")));
        await agent.CallAsync("echo", "{}");
        Assert.Equal(new[] { "agent claude-code " + _solution }, _approval.Asked);

        // Another session of the same agent is known.
        var second = StartAgent();
        await second.InitializeAsync("claude-code");
        await second.CallAsync("echo", "{}");
        Assert.Single(_approval.Asked);
    }

    [Fact]
    public async Task Denied_agent_gets_no_answer_from_the_tool()
    {
        _approval.Agent = _ => Task.FromResult(false);
        StartServer(_solution);
        var agent = StartAgent();
        await agent.InitializeAsync("codex");

        var result = await agent.CallAsync("echo", "{}");
        Assert.True(IsError(result));
        Assert.Equal(ExternalToolServer.AgentDeniedNote, Text(result));
        await agent.CallAsync("echo", "{}");
        Assert.Single(_approval.Asked);
    }

    [Fact]
    public async Task Tool_that_is_not_read_only_asks_each_time()
    {
        StartServer(_solution);
        var agent = StartAgent();
        await agent.InitializeAsync("codex");
        await agent.CallAsync("values", "{}");
        _approval.Call = _ => Task.FromResult(false);
        Assert.Equal(ExternalToolServer.CallDeniedNote, Text(await agent.CallAsync("values", "{}")));
        Assert.Equal(3, _approval.Asked.Count);
    }

    [Fact]
    public async Task Tool_that_is_off_answers_without_a_question()
    {
        _registry.SetDebuggerAccess(DebuggerAccessLevel.Off);
        StartServer(_solution);
        var agent = StartAgent();
        await agent.InitializeAsync("codex");
        Assert.Contains("disabled", Text(await agent.CallAsync("values", "{}")));
        Assert.Empty(_approval.Asked);
    }

    [Fact]
    public async Task No_decision_in_time_and_allow_later()
    {
        var decision = new TaskCompletionSource<bool>();
        _approval.Agent = _ => decision.Task;
        StartServer(_solution, TimeSpan.FromMilliseconds(300));
        var agent = StartAgent();
        await agent.InitializeAsync("codex");

        Assert.Equal(ExternalToolServer.NotDecidedNote, Text(await agent.CallAsync("echo", "{}")));
        decision.SetResult(true);
        Assert.Equal("echo: ", Text(await agent.CallAsync("echo", "{}")));
        Assert.Single(_approval.Asked);
    }

    [Fact]
    public async Task Question_goes_away_with_the_agent()
    {
        var removed = new TaskCompletionSource<bool>();
        _approval.Agent = token =>
        {
            token.Register(() => removed.TrySetResult(true));
            return new TaskCompletionSource<bool>().Task;
        };
        StartServer(_solution);
        var agent = StartAgent();
        await agent.InitializeAsync("codex");
        _ = agent.CallAsync("echo", "{}");
        await WaitUntil(() => _approval.Asked.Count == 1);
        agent.Dispose();
        await Limit(removed.Task);
    }

    [Fact]
    public async Task Cancelled_call_removes_its_question_and_gets_no_answer()
    {
        var removed = new TaskCompletionSource<bool>();
        _approval.Call = token =>
        {
            token.Register(() => removed.TrySetResult(true));
            return new TaskCompletionSource<bool>().Task;
        };
        StartServer(_solution);
        var agent = StartAgent();
        await agent.InitializeAsync("codex");
        var call = agent.CallAsync("values", "{}");
        await WaitUntil(() => _approval.Asked.Count == 2);
        agent.Send("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/cancelled\",\"params\":{\"requestId\":" + agent.LastId + "}}");
        await Limit(removed.Task);
        Assert.Equal("echo: ", Text(await agent.CallAsync("echo", "{}")));
        Assert.False(call.IsCompleted);
    }

    [Fact]
    public async Task Tools_are_listed_and_the_call_explains_when_visual_studio_is_closed()
    {
        var agent = StartAgent();
        await agent.InitializeAsync("codex");
        var tools = await agent.RequestAsync("tools/list", "{}");
        Assert.Equal(new[] { "echo", "values" },
            tools.GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()));

        var result = await agent.CallAsync("echo", "{}");
        Assert.True(IsError(result));
        Assert.Contains("not running", Text(result));

        // Opened, closed and opened again while the agent runs.
        var server = StartServer(_solution);
        Assert.Equal("echo: ", Text(await agent.CallAsync("echo", "{}")));
        server.Dispose();
        Assert.Contains("not running", Text(await agent.CallAsync("echo", "{}")));
        StartServer(_solution);
        Assert.Equal("echo: ", Text(await agent.CallAsync("echo", "{}")));
    }

    [Fact]
    public async Task Solution_of_another_folder_is_not_used()
    {
        var server = StartServer(null);
        var agent = StartAgent();
        await agent.InitializeAsync("codex");
        Assert.Contains("(no solution open)", Text(await agent.CallAsync("echo", "{}")));

        server.SetFolder(_solution);
        Assert.Equal("echo: ", Text(await agent.CallAsync("echo", "{}")));
    }

    [Fact]
    public async Task Folder_argument_replaces_the_working_folder()
    {
        StartServer(_solution);
        var agent = StartAgent(Path.GetTempPath().TrimEnd('\\') + @"\..", $"--connect --folder \"{_solution}\"");
        await agent.InitializeAsync("codex");
        Assert.Equal("echo: ", Text(await agent.CallAsync("echo", "{}")));

        // VS Code without a workspace passes the variable on as it is.
        var fallback = StartAgent(_solution, "--connect --folder ${workspaceFolder}");
        await fallback.InitializeAsync("codex");
        Assert.Equal("echo: ", Text(await fallback.CallAsync("echo", "{}")));
    }

    [Fact]
    public async Task Wrong_secret_is_refused()
    {
        StartServer(_solution);
        var file = Assert.Single(Directory.GetFiles(_instances, "*.json"));
        using var instance = JsonDocument.Parse(File.ReadAllText(file));
        using var pipe = new NamedPipeClientStream(
            ".", instance.RootElement.GetProperty("pipe").GetString()!, PipeDirection.InOut, PipeOptions.Asynchronous);
        pipe.Connect(2000);
        // Not disposed: the server closes the pipe, and Dispose would flush to it.
        var writer = new StreamWriter(pipe) { AutoFlush = true };
        await writer.WriteLineAsync("{\"secret\":\"x\",\"client\":\"y\"}");
        Assert.Null(await Limit(new StreamReader(pipe).ReadLineAsync()));
        Assert.Empty(_approval.Asked);
    }

    [Fact]
    public void Only_the_user_can_read_the_secret_and_the_file_goes_away()
    {
        var server = StartServer(_solution);
        var file = Assert.Single(Directory.GetFiles(_instances, "*.json"));
        var rule = Assert.Single(File.GetAccessControl(file)
            .GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>());
        Assert.Equal(WindowsIdentity.GetCurrent().User, rule.IdentityReference);
        server.Dispose();
        Assert.Empty(Directory.GetFiles(_instances));
    }

    [Fact]
    public async Task Helper_is_replaced_while_an_agent_runs_it()
    {
        StartServer(_solution);
        var agent = StartAgent();
        await agent.InitializeAsync("codex");
        await agent.CallAsync("echo", "{}");

        // Another version: the same files from a folder with another name.
        var source = Path.Combine(_root, "newversion");
        Directory.CreateDirectory(source);
        foreach (var file in Directory.GetFiles(Path.GetDirectoryName(ClaudeCliProcessHost.ResolveHelperExePath(null))!))
            File.Copy(file, Path.Combine(source, Path.GetFileName(file)));
        var target = Path.Combine(_root, "mcp");
        ExternalAgentSetup.Install(source, target, _registry.BuildToolsJson(), NullLogger.Instance);
        Assert.Equal("newversion", File.ReadAllText(Path.Combine(target, ".installed")));

        Assert.Equal("echo: ", Text(await agent.CallAsync("echo", "{}")));
        var second = new Agent(Path.Combine(target, "vsagentic-mcp.exe"), "--connect", _solution, _instances);
        _open.Add(second);
        await second.InitializeAsync("codex");
        Assert.Equal("echo: ", Text(await second.CallAsync("echo", "{}")));
    }

    [Fact]
    public void Name_from_the_agent_is_cleaned()
    {
        Assert.Equal("ab", ExternalToolServer.CleanText(" a\r\n\u202Eb ", 10));
        Assert.Equal("abc…", ExternalToolServer.CleanText("abcdef", 3));
    }

    [Fact]
    public void Vs_code_configuration_is_valid_json()
    {
        var command = ExternalAgentSetup.BuildCommands(@"C:\Users\Žan\mcp.exe").Single(c => c.Agent == "VS Code");
        using var doc = JsonDocument.Parse(command.Text);
        Assert.Equal(@"C:\Users\Žan\mcp.exe",
            doc.RootElement.GetProperty("servers").GetProperty("vsagentic").GetProperty("command").GetString());
        Assert.Contains("Žan", command.Text);
    }

    // ---- Helpers --------------------------------------------------------

    private static string Text(JsonElement result)
        => result.GetProperty("content")[0].GetProperty("text").GetString()!;

    private static bool IsError(JsonElement result)
        => result.TryGetProperty("isError", out var e) && e.GetBoolean();

    private static async Task<T> Limit<T>(Task<T> task)
    {
        if (await Task.WhenAny(task, Task.Delay(15_000)) != task) throw new TimeoutException();
        return await task;
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; !condition(); i++)
        {
            if (i > 150) throw new TimeoutException();
            await Task.Delay(100);
        }
    }

    private sealed class FakeApproval : IExternalAgentApproval
    {
        private readonly List<string> _asked = new();

        public Func<CancellationToken, Task<bool>> Agent = _ => Task.FromResult(true);
        public Func<CancellationToken, Task<bool>> Call = _ => Task.FromResult(true);

        public IReadOnlyList<string> Asked
        {
            get { lock (_asked) return _asked.ToArray(); }
        }

        public Task<bool> AllowAgentAsync(ExternalAgent agent, CancellationToken cancellationToken)
        {
            lock (_asked) _asked.Add($"agent {agent.Name} {agent.Folder}");
            return Agent(cancellationToken);
        }

        public Task<bool> AllowCallAsync(ExternalAgent agent, IdeTool tool, CancellationToken cancellationToken)
        {
            lock (_asked) _asked.Add($"call {agent.Name} {tool.Name}");
            return Call(cancellationToken);
        }
    }

    private sealed class FakeProvider : IIdeContextProvider
    {
        public IReadOnlyList<IdeTool> Tools { get; } = new[]
        {
            new IdeTool("echo", "Echo", "Returns the text.", "{\"type\":\"object\"}",
                (args, _) => Task.FromResult(IdeToolResult.Success(
                    "echo: " + (args.TryGetProperty("text", out var t) ? t.GetString() : ""))),
                isReadOnly: true),
            new IdeTool("values", "Reading values", "Returns values.", "{\"type\":\"object\"}",
                (_, _) => Task.FromResult(IdeToolResult.Success("values")),
                isReadOnly: false, IdeToolGroups.DebuggerValues),
        };
    }

    /// <summary>An MCP client with the helper as its server.</summary>
    private sealed class Agent : IDisposable
    {
        private readonly Process _process;
        private readonly StreamWriter _stdin;
        private readonly Dictionary<int, TaskCompletionSource<JsonElement>> _waiting = new();

        public int LastId { get; private set; }

        public Agent(string helper, string arguments, string folder, string instances)
        {
            var start = new ProcessStartInfo(helper, arguments)
            {
                WorkingDirectory = folder,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            start.EnvironmentVariables["VSAGENTIC_INSTANCES_DIR"] = instances;
            _process = Process.Start(start)!;
            _stdin = new StreamWriter(_process.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true };
            _ = Task.Run(ReadAsync);
        }

        private async Task ReadAsync()
        {
            string? line;
            while ((line = await _process.StandardOutput.ReadLineAsync()) != null)
            {
                using var doc = JsonDocument.Parse(line);
                lock (_waiting)
                    _waiting[doc.RootElement.GetProperty("id").GetInt32()].SetResult(
                        doc.RootElement.GetProperty("result").Clone());
            }
        }

        public void Send(string line) => _stdin.Write(line + "\n");

        public Task<JsonElement> RequestAsync(string method, string parameters)
        {
            var waiter = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            var id = ++LastId;
            lock (_waiting) _waiting[id] = waiter;
            Send($"{{\"jsonrpc\":\"2.0\",\"id\":{id},\"method\":\"{method}\",\"params\":{parameters}}}");
            return Limit(waiter.Task);
        }

        public Task<JsonElement> InitializeAsync(string name) => RequestAsync(
            "initialize", "{\"protocolVersion\":\"2024-11-05\",\"capabilities\":{},\"clientInfo\":{\"name\":\"" + name + "\",\"version\":\"1\"}}");

        public Task<JsonElement> CallAsync(string tool, string arguments) => RequestAsync(
            "tools/call", "{\"name\":\"" + tool + "\",\"arguments\":" + arguments + "}");

        public void Dispose()
        {
            if (_process.HasExited) return;
            _stdin.Dispose();
            if (!_process.WaitForExit(5000)) _process.Kill();
        }
    }
}
