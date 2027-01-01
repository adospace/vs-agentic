using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using VsAgentic.Services.LiveSessions;
using Xunit;

namespace VsAgentic.Services.Tests;

public class LiveSessionRegistryTests : IDisposable
{
    private static readonly DateTime Start = new(2026, 12, 13, 8, 0, 0, DateTimeKind.Utc);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "vsagentic-live-" + Guid.NewGuid().ToString("N"));
    private readonly HashSet<int> _running = new();

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private LiveSessionRegistry Registry() => new(_folder, (pid, _) => _running.Contains(pid));

    private static LiveInstanceState Instance(int pid, string solution, string suffix = "") => new()
    {
        ProcessId = pid,
        ProcessStartUtc = Start,
        RootSuffix = suffix,
        SolutionName = solution,
        Sessions =
        {
            new LiveSessionState
            {
                Id = "s" + pid,
                Title = "Session of " + solution,
                Activity = LiveActivity.Waiting,
                ActivitySinceUtc = Start,
                Status = "Waiting for you",
                ContextFraction = 0.22
            }
        }
    };

    [Fact]
    public void Reads_the_colors_and_the_last_use_of_an_instance()
    {
        _running.Add(2);
        var instance = Instance(2, "ProjectB");
        instance.ActivatedUtc = Start.AddMinutes(5);
        instance.Colors = new LiveInstanceColors { Background = "#000000", Text = "#00FF41" };
        Registry().Write(instance);

        var other = Assert.Single(Registry().ReadOthers(ownProcessId: 1, rootSuffix: ""));

        Assert.Equal(Start.AddMinutes(5), other.ActivatedUtc);
        Assert.Equal(("#000000", "#00FF41"), (other.Colors!.Background, other.Colors.Text));
    }

    [Fact]
    public void Reads_what_another_instance_wrote()
    {
        _running.UnionWith(new[] { 1, 2 });
        Registry().Write(Instance(2, "ProjectB"));

        var others = Registry().ReadOthers(ownProcessId: 1, rootSuffix: "");

        var other = Assert.Single(others);
        Assert.Equal("ProjectB", other.SolutionName);
        var session = Assert.Single(other.Sessions);
        Assert.Equal(LiveActivity.Waiting, session.Activity);
        Assert.Equal("Waiting for you", session.Status);
        Assert.Equal(0.22, session.ContextFraction);
    }

    [Fact]
    public void Leaves_out_its_own_file()
    {
        _running.Add(1);
        Registry().Write(Instance(1, "ProjectA"));

        Assert.Empty(Registry().ReadOthers(1, ""));
    }

    [Fact]
    public void Leaves_out_another_root_suffix()
    {
        _running.UnionWith(new[] { 1, 2, 3 });
        Registry().Write(Instance(2, "ProjectB", "Exp"));
        Registry().Write(Instance(3, "ProjectC"));

        Assert.Equal("ProjectC", Assert.Single(Registry().ReadOthers(1, "")).SolutionName);
        Assert.Equal("ProjectB", Assert.Single(Registry().ReadOthers(1, "exp")).SolutionName);
    }

    [Fact]
    public void Deletes_the_file_of_a_process_that_no_longer_runs()
    {
        _running.Add(1);
        Registry().Write(Instance(2, "ProjectB"));

        Assert.Empty(Registry().ReadOthers(1, ""));
        Assert.False(File.Exists(Registry().GetPath(2)));
    }

    [Fact]
    public void A_second_write_replaces_the_first()
    {
        _running.UnionWith(new[] { 1, 2 });
        var state = Instance(2, "ProjectB");
        Registry().Write(state);
        state.Sessions[0].Activity = LiveActivity.Working;
        Registry().Write(state);

        Assert.Equal(LiveActivity.Working, Registry().ReadOthers(1, "").Single().Sessions[0].Activity);
        Assert.Single(Directory.GetFiles(_folder));
    }

    [Fact]
    public void Skips_a_file_that_is_not_valid_json()
    {
        _running.UnionWith(new[] { 1, 2 });
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "2.json"), "{ not json");

        Assert.Empty(Registry().ReadOthers(1, ""));
    }

    [Fact]
    public void Reads_a_file_another_process_holds_open()
    {
        _running.UnionWith(new[] { 1, 2 });
        Registry().Write(Instance(2, "ProjectB"));

        using var held = new FileStream(Registry().GetPath(2), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        Registry().Write(Instance(2, "ProjectB2"));

        Assert.Equal("ProjectB2", Registry().ReadOthers(1, "").Single().SolutionName);
    }

    [Fact]
    public void Keeps_the_file_a_new_process_with_the_same_id_wrote_during_the_read()
    {
        // The check for the dead process is where a new process with the same
        // ID writes its file, as if it had started at that moment.
        var registry = default(LiveSessionRegistry);
        registry = new LiveSessionRegistry(_folder, (pid, start) =>
        {
            if (start == Start)
            {
                var fresh = Instance(2, "ProjectNew");
                fresh.ProcessStartUtc = Start.AddHours(1);
                fresh.UpdatedUtc = Start.AddHours(1);
                registry!.Write(fresh);
                return false;
            }
            return true;
        });
        registry.Write(Instance(2, "ProjectOld"));

        Assert.Empty(registry.ReadOthers(1, ""));
        Assert.True(File.Exists(registry.GetPath(2)));
        Assert.Equal("ProjectNew", registry.ReadOthers(1, "").Single().SolutionName);
    }

    [Fact]
    public void A_file_with_the_right_id_but_another_start_time_is_stale()
    {
        var registry = new LiveSessionRegistry(_folder, (pid, start) => pid == 2 && start == Start.AddHours(1));
        registry.Write(Instance(2, "ProjectB"));

        Assert.Empty(registry.ReadOthers(1, ""));
        Assert.False(File.Exists(registry.GetPath(2)));
    }

    [Fact]
    public void A_file_without_sessions_reads_as_an_instance_with_none()
    {
        _running.UnionWith(new[] { 1, 2 });
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "2.json"),
            "{\"processId\":2,\"processStartUtc\":\"2026-12-13T08:00:00Z\",\"solutionName\":\"ProjectB\",\"sessions\":null}");

        var other = Assert.Single(Registry().ReadOthers(1, ""));
        Assert.Empty(other.Sessions);
        Assert.Empty(LiveSessionOverview.BuildRows(new[] { other }, Start));
    }

    [Fact]
    public void Delete_removes_the_file()
    {
        _running.UnionWith(new[] { 1, 2 });
        Registry().Write(Instance(2, "ProjectB"));
        Registry().Delete(2);

        Assert.Empty(Registry().ReadOthers(1, ""));
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public void Missing_folder_reads_as_no_instances()
    {
        Assert.Empty(Registry().ReadOthers(1, ""));
    }

    [Fact]
    public void The_current_process_counts_as_running_and_a_wrong_start_time_does_not()
    {
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        var start = self.StartTime.ToUniversalTime();

        Assert.True(LiveSessionRegistry.IsProcessRunning(self.Id, start));
        Assert.False(LiveSessionRegistry.IsProcessRunning(self.Id, start.AddMinutes(-5)));
    }
}

public class LiveSessionOverviewTests
{
    private static readonly DateTime Now = new(2026, 12, 13, 10, 0, 0, DateTimeKind.Utc);

    private static LiveSessionState Session(string title, LiveActivity activity, int minutesAgo, string status = "") => new()
    {
        Id = title,
        Title = title,
        Activity = activity,
        ActivitySinceUtc = Now.AddMinutes(-minutesAgo),
        Status = status
    };

    private static LiveInstanceState Instance(string solution, params LiveSessionState[] sessions)
    {
        var instance = new LiveInstanceState { ProcessId = solution.GetHashCode(), SolutionName = solution };
        instance.Sessions.AddRange(sessions);
        return instance;
    }

    [Fact]
    public void Orders_waiting_then_done_then_working_and_leaves_out_idle()
    {
        var rows = LiveSessionOverview.BuildRows(new[]
        {
            Instance("ProjectA",
                Session("working", LiveActivity.Working, 1),
                Session("idle", LiveActivity.Idle, 30)),
            Instance("ProjectB",
                Session("background", LiveActivity.Background, 2),
                Session("done", LiveActivity.Done, 3),
                Session("waiting", LiveActivity.Waiting, 4))
        }, Now);

        Assert.Equal(new[] { "waiting", "done", "working", "background" }, rows.Select(r => r.Title));
    }

    [Fact]
    public void Idle_sessions_come_last_when_asked_for_drafts_first_and_do_not_count()
    {
        var draft = Session("draft", LiveActivity.Idle, 50);
        draft.HasDraft = true;
        var busy = Session("busy", LiveActivity.Working, 1, "Reading files…");
        busy.HasDraft = true;

        var rows = LiveSessionOverview.BuildRows(new[]
        {
            Instance("ProjectA", Session("old", LiveActivity.Idle, 30), Session("recent", LiveActivity.Idle, 2)),
            Instance("ProjectB", draft, busy)
        }, Now, includeIdle: true);

        Assert.Equal(new[] { "busy", "draft", "recent", "old" }, rows.Select(r => r.Title));
        Assert.Equal(new[] { "Reading files…", "Draft", "Idle", "Idle" }, rows.Select(r => r.Status));
        Assert.Equal("1 working", LiveSessionOverview.Summarize(rows));
        Assert.Equal("Nothing running", LiveSessionOverview.Summarize(rows.Skip(1).ToList()));
    }

    [Fact]
    public void Within_a_group_the_longest_waiting_comes_first()
    {
        var rows = LiveSessionOverview.BuildRows(new[]
        {
            Instance("ProjectA", Session("recent", LiveActivity.Waiting, 1)),
            Instance("ProjectB", Session("old", LiveActivity.Waiting, 20))
        }, Now);

        Assert.Equal(new[] { "old", "recent" }, rows.Select(r => r.Title));
    }

    [Fact]
    public void Detail_names_the_solution_and_the_status_and_the_time_stands_apart()
    {
        var rows = LiveSessionOverview.BuildRows(new[]
        {
            Instance("ProjectA", Session("a", LiveActivity.Working, 5, "Reading files…")),
            Instance("", Session("b", LiveActivity.Waiting, 65))
        }, Now);

        Assert.Equal("No solution · Waiting for you", rows[0].Detail);
        Assert.Equal("1 h 5 min", rows[0].Duration);
        Assert.Equal("ProjectA · Reading files…", rows[1].Detail);
        Assert.Equal("5 min", rows[1].Duration);
    }

    [Fact]
    public void Done_and_background_have_their_own_words()
    {
        var rows = LiveSessionOverview.BuildRows(new[]
        {
            Instance("ProjectA",
                Session("d", LiveActivity.Done, 0, "ignored"),
                Session("b", LiveActivity.Background, 0, "ignored"))
        }, Now);

        Assert.Equal("Finished", rows[0].Status);
        Assert.Equal("Running in background", rows[1].Status);
    }

    [Fact]
    public void Context_is_a_rounded_percentage_or_empty()
    {
        var with = Session("with", LiveActivity.Working, 0);
        with.ContextFraction = 0.226;
        var without = Session("without", LiveActivity.Working, 1);

        var rows = LiveSessionOverview.BuildRows(new[] { Instance("ProjectA", with, without) }, Now);

        Assert.Equal("", rows.Single(r => r.Title == "without").Context);
        Assert.Equal("23%", rows.Single(r => r.Title == "with").Context);
    }

    [Fact]
    public void Summary_counts_each_group_and_says_when_nothing_runs()
    {
        var rows = LiveSessionOverview.BuildRows(new[]
        {
            Instance("ProjectA",
                Session("w", LiveActivity.Waiting, 0),
                Session("x", LiveActivity.Working, 0),
                Session("y", LiveActivity.Background, 0))
        }, Now);

        Assert.Equal("1 waiting · 2 working", LiveSessionOverview.Summarize(rows));
        Assert.Equal("Nothing running", LiveSessionOverview.Summarize(Array.Empty<LiveSessionRow>()));
    }

    [Theory]
    [InlineData(-30, "under 1 min")]
    [InlineData(59, "under 1 min")]
    [InlineData(60, "1 min")]
    [InlineData(3600, "1 h")]
    [InlineData(3600 + 5 * 60 + 30, "1 h 5 min")]
    public void Durations_read_in_minutes_and_hours(int seconds, string expected)
    {
        Assert.Equal(expected, LiveSessionOverview.FormatDuration(TimeSpan.FromSeconds(seconds)));
    }
}
