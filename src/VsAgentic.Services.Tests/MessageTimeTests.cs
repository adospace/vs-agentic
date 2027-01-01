using System;
using System.Globalization;
using VsAgentic.Services.Abstractions;
using Xunit;

namespace VsAgentic.Services.Tests;

public class MessageTimeTests
{
    [Fact]
    public void Uses_the_local_day_and_the_given_format()
    {
        var local = new DateTime(2026, 12, 31, 23, 57, 0, DateTimeKind.Local);

        var time = MessageTime.From(local.ToUniversalTime(), CultureInfo.GetCultureInfo("de-DE"))!;

        Assert.Equal("2026-12-31", time.Day);
        Assert.Equal("23:57", time.Time);
        Assert.Equal("31.12.2026", time.Date);
        Assert.Equal("Donnerstag, 31. Dezember 2026 23:57", time.Full);
    }

    [Fact]
    public void A_message_without_a_time_has_none()
    {
        Assert.Null(MessageTime.From(default));
    }
}
