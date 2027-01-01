using System;
using System.IO;
using System.Linq;
using VsAgentic.Services.LiveSessions;
using VsAgentic.SessionMonitor;
using Xunit;

namespace VsAgentic.Services.Tests;

public class SessionMonitorTests
{
    private static readonly PixelRect Screen = new(0, 0, 1920, 1040);
    private static readonly DateTime Start = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Stays_open_while_an_instance_runs()
    {
        var lifetime = new MonitorLifetime();
        Assert.False(lifetime.Update(1, Start));
        Assert.False(lifetime.Update(1, Start.AddHours(5)));
    }

    [Fact]
    public void Closes_some_time_after_the_last_instance()
    {
        var lifetime = new MonitorLifetime();
        lifetime.Update(1, Start);
        Assert.False(lifetime.Update(0, Start.AddHours(1)));
        Assert.False(lifetime.Update(0, Start.AddHours(1) + MonitorLifetime.Grace - TimeSpan.FromSeconds(1)));
        Assert.True(lifetime.Update(0, Start.AddHours(1) + MonitorLifetime.Grace));
    }

    [Fact]
    public void A_restart_of_an_instance_starts_the_wait_again()
    {
        var lifetime = new MonitorLifetime();
        lifetime.Update(0, Start);
        lifetime.Update(1, Start.AddMinutes(1));
        Assert.False(lifetime.Update(0, Start.AddMinutes(3)));
    }

    [Fact]
    public void Opens_down_and_right_from_the_top_left()
    {
        var full = WindowPlacement.Resize(new PixelRect(100, 50, 200, 34), 360, 300, Screen);
        Assert.Equal(new PixelRect(100, 50, 360, 300), full);
    }

    [Fact]
    public void Opens_up_and_left_from_the_bottom_right_and_folds_back()
    {
        var strip = new PixelRect(1700, 1000, 200, 34);
        var full = WindowPlacement.Resize(strip, 360, 300, Screen);
        Assert.Equal((strip.Right, strip.Bottom), (full.Right, full.Bottom));
        Assert.Equal(strip, WindowPlacement.Resize(full, 200, 34, Screen));
    }

    [Fact]
    public void Works_on_a_screen_left_of_the_main_one()
    {
        var left = new PixelRect(-1920, 0, 1920, 1040);
        var full = WindowPlacement.Resize(new PixelRect(-210, 10, 200, 34), 360, 300, left);
        Assert.Equal(new PixelRect(-370, 10, 360, 300), full);
    }

    [Fact]
    public void Comes_back_from_a_screen_that_is_gone()
    {
        Assert.Equal(new PixelRect(1560, 740, 360, 300),
            WindowPlacement.KeepInside(new PixelRect(2500, 1300, 360, 300), Screen));
    }

    [Fact]
    public void Fits_a_window_larger_than_the_screen()
    {
        Assert.Equal(Screen, WindowPlacement.KeepInside(new PixelRect(-50, -50, 3000, 2000), Screen));
    }

    private static LiveInstanceState Instance(params (string Id, LiveActivity Activity)[] sessions) => new()
    {
        ProcessId = 1,
        ProcessStartUtc = Start,
        SolutionName = "Shop",
        Sessions = sessions.Select(s => new LiveSessionState
        {
            Id = s.Id, Title = "Session " + s.Id, Activity = s.Activity, ActivitySinceUtc = Start
        }).ToList()
    };

    private static string[] Texts(MonitorHistory history) => history.Events.Select(e => e.Text).ToArray();

    [Theory]
    [InlineData(LiveActivity.Idle, LiveActivity.Working, "Started")]
    [InlineData(LiveActivity.Done, LiveActivity.Working, "Started")]
    [InlineData(LiveActivity.Working, LiveActivity.Waiting, "Waiting for you")]
    [InlineData(LiveActivity.Waiting, LiveActivity.Working, "Continued")]
    [InlineData(LiveActivity.Working, LiveActivity.Background, "Running in background")]
    [InlineData(LiveActivity.Working, LiveActivity.Done, "Finished")]
    [InlineData(LiveActivity.Working, LiveActivity.Idle, "Finished")]
    [InlineData(LiveActivity.Done, LiveActivity.Idle, "Viewed")]
    public void Records_what_a_session_did(LiveActivity from, LiveActivity to, string expected)
    {
        var history = new MonitorHistory();
        history.Update(new[] { Instance(("a", from)) }, Start);
        Assert.Empty(history.Events); // the first read is only the start
        history.Update(new[] { Instance(("a", to)) }, Start);
        history.Update(new[] { Instance(("a", to)) }, Start);

        var e = Assert.Single(history.Events);
        Assert.Equal((expected, "Session a", "Shop"), (e.Text, e.Title, e.SolutionName));
    }

    [Fact]
    public void Records_a_closed_session_unless_it_was_idle()
    {
        var history = new MonitorHistory();
        history.Update(new[] { Instance(("a", LiveActivity.Done), ("b", LiveActivity.Idle)) }, Start);
        history.Update(new[] { Instance() }, Start);
        Assert.Equal(new[] { "Session closed" }, Texts(history));
    }

    [Fact]
    public void Records_a_closed_instance_but_not_one_missing_from_a_single_read()
    {
        var history = new MonitorHistory();
        var none = Array.Empty<LiveInstanceState>();
        history.Update(new[] { Instance(("a", LiveActivity.Working)) }, Start);
        history.Update(none, Start.AddSeconds(1));
        history.Update(new[] { Instance(("a", LiveActivity.Working)) }, Start.AddSeconds(20));
        Assert.Empty(history.Events);

        history.Update(none, Start.AddSeconds(30));
        history.Update(none, Start.AddSeconds(50));
        history.Update(none, Start.AddSeconds(70));
        var e = Assert.Single(history.Events);
        Assert.Equal(("Visual Studio closed", Start.AddSeconds(30)), (e.Text, e.TimeUtc));
    }

    [Fact]
    public void Keeps_the_last_events_newest_first()
    {
        var history = new MonitorHistory();
        for (var i = 0; i <= MonitorHistory.Limit + 5; i++)
            history.Update(new[] { Instance(("a", i % 2 == 0 ? LiveActivity.Waiting : LiveActivity.Working)) }, Start);
        Assert.Equal(MonitorHistory.Limit, history.Events.Count);
        Assert.Equal("Continued", history.Events[0].Text);
    }

    private static LiveInstanceState Themed(string background, DateTime? activated, string text = "#F0F0F0", string muted = "#B8B8B8", string edge = "#555555") => new()
    {
        ProcessStartUtc = Start,
        ActivatedUtc = activated,
        Colors = new LiveInstanceColors { Background = background, Text = text, MutedText = muted, Edge = edge }
    };

    [Fact]
    public void Takes_the_colors_of_the_instance_used_last()
    {
        var colors = VisualStudioColors.OfLastUsed(new[]
        {
            Themed("#101010", Start.AddMinutes(1)),
            Themed("#202020", Start.AddMinutes(3)),
            Themed("#303030", null),
            new LiveInstanceState { ActivatedUtc = Start.AddMinutes(9) } // an older version
        });
        Assert.Equal(new Rgb(0x20, 0x20, 0x20), colors!.Window);
        Assert.Equal(new Rgb(0xF0, 0xF0, 0xF0), colors.Text);
        Assert.False(colors.IsLight);
    }

    [Theory]
    [InlineData("")]
    [InlineData("#12345")]
    [InlineData("#GG0000")]
    [InlineData(null)]
    public void Takes_no_colors_it_cannot_read(string? background)
    {
        Assert.Null(VisualStudioColors.OfLastUsed(new[] { Themed(background!, Start) }));
        Assert.Null(VisualStudioColors.OfLastUsed(Array.Empty<LiveInstanceState>()));
    }

    [Theory]
    [InlineData("#000000", "#00FF41", "#003B00", "#001000", false)]
    [InlineData("#FFFFFF", "#1B1B1B", "#DDDDDD", "#F0F0F0", true)]
    [InlineData("#808080", "#808080", "#808080", "#808080", true)]
    public void Keeps_every_theme_readable(string background, string text, string muted, string edge, bool light)
    {
        var colors = VisualStudioColors.OfLastUsed(new[] { Themed(background, Start, text, muted, edge) })!;
        Assert.Equal(light, colors.IsLight);
        Assert.True(colors.Text.Contrast(colors.Window) >= 4.5);
        Assert.True(colors.Muted.Contrast(colors.Window) >= 4.5);
        Assert.True(colors.Edge.Contrast(colors.Window) >= 1.5);
        Assert.True(colors.ReadableHere(new Rgb(0x60, 0xB4, 0xFF)).Contrast(colors.Window) >= 4.5);
    }

    [Fact]
    public void Follows_the_theme_of_Visual_Studio_until_the_user_picks_another() =>
        Assert.Equal(MonitorColors.VisualStudio, new MonitorSettings().Colors);

    [Fact]
    public void Remembers_its_settings()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "monitor.json");
        try
        {
            new MonitorSettings { Left = -5, Top = 7, Width = 400, Height = 250, IsStrip = true, ShowRecent = false, Colors = MonitorColors.Dark }.Save(path);
            var read = MonitorSettings.Load(path);
            Assert.False(read.ShowRecent);
            Assert.Equal(MonitorColors.Dark, read.Colors);
            Assert.Equal((-5, 7, 400d, 250d, true), (read.Left!.Value, read.Top!.Value, read.Width, read.Height, read.IsStrip));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"Width\":0,\"Height\":-3}")]
    public void Uses_the_defaults_for_settings_it_cannot_use(string content)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, content);
            var read = MonitorSettings.Load(path);
            Assert.Equal((MonitorSettings.DefaultWidth, MonitorSettings.DefaultHeight), (read.Width, read.Height));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
