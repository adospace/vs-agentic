using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using VsAgentic.Services.InterruptedWork;
using Xunit;

namespace VsAgentic.Services.Tests;

/// <summary>
/// Work saved by one Visual Studio and offered by the next. Each store stands
/// for a Visual Studio process; <see cref="_running"/> holds those still alive.
/// </summary>
public sealed class InterruptedWorkStoreTests : IDisposable
{
    private const string Folder = @"C:\code\solution";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vsagentic-interrupted-" + Guid.NewGuid().ToString("N"));
    private readonly HashSet<int> _running = new();
    private static readonly DateTime Started = new(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private InterruptedWorkStore Start(int processId)
    {
        _running.Add(processId);
        return new InterruptedWorkStore(
            _dir, f => f.Substring(3).Replace('\\', '_'), (id, started) => _running.Contains(id) && started == Started, (processId, Started));
    }

    private static InterruptedWorkRecord Work(int sessionId, bool answering = false, params string[] background) =>
        new() { SessionId = sessionId, IsAnswering = answering, BackgroundWork = background.ToList() };

    [Fact]
    public void Lists_work_after_a_crash()
    {
        Start(1).Save(Folder, "a", Work(5, true, "Run the full browser suite"));
        _running.Clear();

        var work = Assert.Single(Start(2).List(Folder));
        Assert.Equal(5, work.SessionId);
        Assert.True(work.IsAnswering);
        Assert.Equal("Run the full browser suite", Assert.Single(work.BackgroundWork));
    }

    [Fact]
    public void Lists_released_work_while_its_process_still_runs()
    {
        var store = Start(1);
        store.Save(Folder, "a", Work(5, true));
        Assert.Empty(store.List(Folder));

        store.Save(Folder, "a", Work(5, true), released: true);
        Assert.Single(store.List(Folder));
        Assert.Single(Start(2).List(Folder));
    }

    [Fact]
    public void Leaves_out_a_chat_open_in_another_Visual_Studio()
    {
        Start(1).Save(Folder, "a", Work(5, true));
        _running.Clear();
        // Open there, and idle.
        Start(2).Save(Folder, "b", Work(5));

        var third = Start(3);
        Assert.Empty(third.List(Folder));
        Assert.False(third.TryClaim(Folder, 5));
    }

    [Fact]
    public void Leaves_out_and_removes_a_chat_that_was_idle()
    {
        Start(1).Save(Folder, "a", Work(5));
        _running.Clear();

        Assert.Empty(Start(2).List(Folder));
        Assert.Empty(Directory.GetFiles(_dir, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void Leaves_out_deleted_records_and_other_folders()
    {
        var store = Start(1);
        store.Save(Folder, "a", Work(5, true));
        store.Delete(Folder, 5, "a");
        store.Save(@"C:\code\other", "b", Work(6, true));
        _running.Clear();

        Assert.Empty(Start(2).List(Folder));
    }

    [Fact]
    public void Only_one_process_claims_the_work()
    {
        Start(1).Save(Folder, "a", Work(5, true));
        _running.Clear();
        var first = Start(2);
        var second = Start(3);

        Assert.True(first.TryClaim(Folder, 5));
        Assert.False(second.TryClaim(Folder, 5));
        Assert.Empty(second.List(Folder));
    }

    [Fact]
    public void Claims_a_chat_the_user_already_opened_here()
    {
        Start(1).Save(Folder, "a", Work(5, true));
        _running.Clear();
        var store = Start(2);
        store.Save(Folder, "b", Work(5));

        Assert.True(store.TryClaim(Folder, 5));
    }

    [Fact]
    public void Forgotten_work_does_not_come_back()
    {
        Start(1).Save(Folder, "a", Work(5, true));
        Start(1).Save(Folder, "b", Work(6, true));
        _running.Clear();

        Start(2).Forget(Folder, 5);
        Assert.Equal(6, Assert.Single(Start(3).List(Folder)).SessionId);
    }

    [Fact]
    public void A_damaged_file_does_not_hide_the_others()
    {
        Start(1).Save(Folder, "a", Work(5, true));
        _running.Clear();
        var folder = Path.GetDirectoryName(Directory.GetFiles(_dir, "*.json", SearchOption.AllDirectories)[0])!;
        File.WriteAllText(Path.Combine(folder, "7-x.json"), "{\"SessionId\":");

        Assert.Single(Start(2).List(Folder));
    }

    [Fact]
    public void Message_names_the_stopped_work()
    {
        var text = ResumeMessage.Build(Work(5, true, "Run the full\r\n  browser suite", " "));

        Assert.Contains("\n- Run the full browser suite\n", text);
        Assert.Contains("last answer in this chat was not finished", text);
        Assert.Contains("Check the current state first", text);
        Assert.Equal(1, text.Split('\n').Count(l => l.StartsWith("- ")));
    }

    [Fact]
    public void Message_without_background_work_has_no_list()
    {
        Assert.DoesNotContain("background", ResumeMessage.Build(Work(5, true)));
        Assert.DoesNotContain("last answer", ResumeMessage.Build(Work(5, false, "Build")));
    }

    [Fact]
    public void Message_shortens_a_long_description()
    {
        var line = Assert.Single(ResumeMessage.Describe(Work(5, false, new string('x', 500))));
        Assert.Equal(200, line.Length);
    }
}
