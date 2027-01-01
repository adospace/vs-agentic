using System;
using System.IO;
using VsAgentic.Services.Services;
using Xunit;

namespace VsAgentic.Services.Tests;

public sealed class NotificationMuteTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 31, 13, 0, 0, DateTimeKind.Utc);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "vsagentic-mute-" + Guid.NewGuid().ToString("N"));

    private string FilePath => Path.Combine(_folder, "muted-until.txt");

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void Not_muted_without_a_file()
    {
        var mute = new NotificationMute(FilePath);
        Assert.Null(mute.GetEnd(Now));
        mute.Stop();
    }

    [Fact]
    public void Muted_for_an_hour()
    {
        var mute = new NotificationMute(FilePath);
        mute.Start(Now);

        Assert.Equal(Now.AddHours(1), mute.GetEnd(Now));
        Assert.Equal(Now.AddHours(1), mute.GetEnd(Now.AddMinutes(59)));
        Assert.Null(mute.GetEnd(Now.AddHours(1)));
    }

    [Fact]
    public void Another_instance_sees_the_mute_and_its_end()
    {
        var first = new NotificationMute(FilePath);
        var second = new NotificationMute(FilePath);

        first.Start(Now);
        Assert.NotNull(second.GetEnd(Now));

        second.Stop();
        Assert.Null(first.GetEnd(Now));
    }

    [Fact]
    public void Not_muted_after_the_clock_is_set_back()
    {
        var mute = new NotificationMute(FilePath);
        mute.Start(Now);
        Assert.Null(mute.GetEnd(Now.AddDays(-1)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("soon")]
    [InlineData("2026-12-31T13:30:00.0000000")]
    public void Not_muted_by_a_damaged_file(string content)
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(FilePath, content);
        Assert.Null(new NotificationMute(FilePath).GetEnd(Now));
    }
}
