using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using VsAgentic.Services.Abstractions;
using VsAgentic.Services.ClaudeCli;
using VsAgentic.Services.ClaudeCli.Permissions;
using VsAgentic.Services.ClaudeCli.Questions;
using VsAgentic.Services.Configuration;
using Xunit;

namespace VsAgentic.Services.Tests;

/// <summary>
/// A new CLI process must not lose its background tasks to the clean-up of the
/// one before it. The processes are real, but it is the fake CLI that runs.
/// </summary>
public sealed class CliRestartTests : IDisposable
{
    private const string Command = "npm run dev";

    // For a turn that never ends, which is one of the ways this can fail.
    private static readonly TimeSpan TurnTimeout = TimeSpan.FromSeconds(30);

    private readonly ClaudeCliChatService _chat;
    private readonly ConcurrentQueue<(string StepId, BackgroundStepState State, string? Text)> _steps = new();
    private readonly ManualResetEventSlim _newTaskListed = new();
    private bool _holdCleanUp;

    // For the dispatcher that hangs: it is held in the first list that this
    // accepts, until the test lets it go.
    private Func<IReadOnlyList<BackgroundTask>, bool>? _hangOn;
    private readonly ManualResetEventSlim _hanging = new();
    private readonly ManualResetEventSlim _letGo = new();

    public CliRestartTests()
    {
        var options = Options.Create(new VsAgenticOptions
        {
            ClaudeCliPath = Path.Combine(AppContext.BaseDirectory, "fake-claude.exe"),
            WorkingDirectory = AppContext.BaseDirectory,
        });
        var host = new ClaudeCliProcessHost(
            options,
            new PermissionBroker(NullLogger<PermissionBroker>.Instance),
            new UserQuestionBroker(NullLogger<UserQuestionBroker>.Instance),
            NullLogger<ClaudeCliProcessHost>.Instance)
        {
            // The fake CLI starts no MCP server, so none is unpacked into the user's profile.
            HelperExePath = Path.Combine(AppContext.BaseDirectory, "no-helper.exe"),
        };
        _chat = new ClaudeCliChatService(options, new NoOutput(), host, NullLogger<ClaudeCliChatService>.Instance);
        _chat.StepBackgroundStateChanged += (stepId, state, summary, _) => _steps.Enqueue((stepId, state, summary));
        _chat.BackgroundTasksChanged += OnBackgroundTasksChanged;
    }

    public void Dispose()
    {
        _letGo.Set();
        _chat.Dispose();
    }

    // The clean-up of a process empties the list first. Holding it there, until
    // the new process has listed its own task, makes it clear that one away. A
    // new process that waits for the clean-up lists nothing until the hold ends.
    private void OnBackgroundTasksChanged(IReadOnlyList<BackgroundTask> tasks)
    {
        if (Volatile.Read(ref _hangOn) is { } hangOn && hangOn(tasks))
        {
            Volatile.Write(ref _hangOn, null);
            _hanging.Set();
            _letGo.Wait(TurnTimeout);
            return;
        }

        if (!Volatile.Read(ref _holdCleanUp)) return;
        if (tasks.Count == 0) _newTaskListed.Wait(TimeSpan.FromSeconds(1));
        else _newTaskListed.Set();
    }

    private async Task SendAsync(string message)
    {
        using var timeout = new CancellationTokenSource(TurnTimeout);
        await foreach (var _ in _chat.SendMessageAsync(message, cancellationToken: timeout.Token)) { }
    }

    private async Task AssertNewProcessKeepsItsTaskAsync(string oldStepId, Task oldDispatcher, bool hangs = false)
    {
        await SendAsync("start-task");
        var stepId = _steps.Last(s => s.State == BackgroundStepState.Running).StepId;
        Assert.NotEqual(oldStepId, stepId);

        // One that hung goes on only now. Whatever damage the old dispatcher does is done when it ends.
        if (hangs)
        {
            Assert.False(oldDispatcher.IsCompleted);
            _letGo.Set();
        }
        Assert.Same(oldDispatcher, await Task.WhenAny(oldDispatcher, Task.Delay(TurnTimeout)));
        Assert.Equal(Command, Assert.Single(_chat.BackgroundTasks).Description);

        await SendAsync("end-task");
        Assert.Equal(Command, Assert.Single(_chat.BackgroundTasks).Description);
        Assert.Equal(
            new (BackgroundStepState, string?)[]
            {
                (BackgroundStepState.Running, null),
                (BackgroundStepState.Completed, $"Background command \"{Command}\" completed (exit code 0)"),
            },
            _steps.Where(s => s.StepId == stepId).Select(s => (s.State, s.Text)));
    }

    private async Task<string> StartTaskInFirstProcessAsync()
    {
        await SendAsync("start-task");
        Assert.Equal(Command, Assert.Single(_chat.BackgroundTasks).Description);
        Volatile.Write(ref _holdCleanUp, true);
        return Assert.Single(_steps).StepId;
    }

    [Fact]
    public async Task A_new_process_keeps_its_task_after_the_old_one_was_stopped()
    {
        var oldStepId = await StartTaskInFirstProcessAsync();
        var oldDispatcher = _chat.DispatcherTask!;
        _chat.ClearHistory();
        await AssertNewProcessKeepsItsTaskAsync(oldStepId, oldDispatcher);
    }

    [Fact]
    public async Task A_new_process_keeps_its_task_after_the_old_one_crashed()
    {
        var oldStepId = await StartTaskInFirstProcessAsync();
        var oldDispatcher = _chat.DispatcherTask!;
        await SendAsync("crash");
        await AssertNewProcessKeepsItsTaskAsync(oldStepId, oldDispatcher);
        Assert.Contains(_steps, s => s.StepId == oldStepId && s.State == BackgroundStepState.Stopped);
    }

    // The next two: the old dispatcher hangs for longer than a start waits, and
    // comes back when the new process has a task of its own.
    [Fact]
    public async Task A_new_process_keeps_its_task_when_the_clean_up_of_the_old_one_hangs()
    {
        _chat.EndedDispatcherTimeout = TimeSpan.FromMilliseconds(300);
        await SendAsync("start-task");
        var oldStepId = Assert.Single(_steps).StepId;

        Volatile.Write(ref _hangOn, tasks => tasks.Count == 0);
        var oldDispatcher = _chat.DispatcherTask!;
        _chat.ClearHistory();
        Assert.True(_hanging.Wait(TurnTimeout));

        await AssertNewProcessKeepsItsTaskAsync(oldStepId, oldDispatcher, hangs: true);
    }

    [Fact]
    public async Task A_side_question_does_not_wait_for_a_process_that_ended()
    {
        _chat.EndedDispatcherTimeout = TimeSpan.FromMilliseconds(300);
        await SendAsync("start-task");
        var answer = _chat.AskSideQuestionAsync("Why?", CancellationToken.None);
        await Task.Delay(300);
        Assert.False(answer.IsCompleted);

        // The clean-up hangs before it gets to the question.
        Volatile.Write(ref _hangOn, tasks => tasks.Count == 0);
        _chat.ClearHistory();
        Assert.True(_hanging.Wait(TurnTimeout));
        Assert.False(answer.IsCompleted);

        await SendAsync("start-task");
        Assert.Same(answer, await Task.WhenAny(answer, Task.Delay(5000)));
    }

    [Fact]
    public async Task A_new_process_keeps_its_task_when_the_old_one_hangs_in_an_event()
    {
        _chat.EndedDispatcherTimeout = TimeSpan.FromMilliseconds(300);
        await SendAsync("start-task");
        var oldStepId = Assert.Single(_steps).StepId;

        Volatile.Write(ref _hangOn, tasks => tasks.Count == 1);
        var oldTurn = SendAsync("end-task");
        Assert.True(_hanging.Wait(TurnTimeout));
        var oldDispatcher = _chat.DispatcherTask!;
        _chat.ClearHistory();

        await AssertNewProcessKeepsItsTaskAsync(oldStepId, oldDispatcher, hangs: true);
        await oldTurn;
    }

    private sealed class NoOutput : IOutputListener
    {
        public void OnStepStarted(OutputItem item) { }
        public void OnStepUpdated(OutputItem item) { }
        public void OnStepCompleted(OutputItem item) { }
    }
}
