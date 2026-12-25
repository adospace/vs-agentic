using System;
using System.IO;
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

    [Fact]
    public void Remembers_its_settings()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "monitor.json");
        try
        {
            new MonitorSettings { Left = -5, Top = 7, Width = 400, Height = 250, IsStrip = true }.Save(path);
            var read = MonitorSettings.Load(path);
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
