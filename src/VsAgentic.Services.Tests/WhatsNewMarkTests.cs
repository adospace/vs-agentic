using System;
using System.IO;
using VsAgentic.Services.Configuration;
using Xunit;

namespace VsAgentic.Services.Tests;

/// <summary>When the first start after an update says what is new.</summary>
public sealed class WhatsNewMarkTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "vsagentic-whatsnew-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private WhatsNewMark Mark(string instance = "18.0_test") => new(_folder, instance);

    private void HasSessions() => Directory.CreateDirectory(Path.Combine(_folder, "workspaces"));

    private void LastVersion(string version, string instance = "18.0_test")
    {
        Directory.CreateDirectory(Path.Combine(_folder, "last-version"));
        File.WriteAllText(Path.Combine(_folder, "last-version", instance + ".txt"), version);
    }

    [Fact]
    public void EachInstanceHasItsOwnMark()
    {
        LastVersion("3.15.0", "18.0_test");
        LastVersion("3.15.99", "18.0_testExp");

        Assert.Null(Mark("18.0_testExp").Update(new Version(3, 15, 99)));
        Assert.Null(Mark("18.0_test").Update(new Version(3, 15, 0)));
        Assert.Null(Mark("18.0_testExp").Update(new Version(3, 15, 99)));
    }

    [Fact]
    public void AFirstInstallSaysNothing()
    {
        Assert.Null(Mark().Update(new Version(3, 16, 0)));
        Assert.Null(Mark().Update(new Version(3, 16, 0)));
    }

    [Fact]
    public void AnUpdateFromAVersionWithoutTheMarkIsTold_WhenSessionsExist()
    {
        HasSessions();

        Assert.Equal(new Version(3, 16, 0), Mark().Update(new Version(3, 16, 0)));
    }

    [Fact]
    public void AnUpdateIsToldOnce()
    {
        LastVersion("3.15.0");

        Assert.Equal(new Version(3, 16, 0), Mark().Update(new Version(3, 16, 0)));
        Assert.Null(Mark().Update(new Version(3, 16, 0)));
    }

    [Fact]
    public void AnOlderVersionSaysNothing_AndTheNextUpdateIsToldAgain()
    {
        LastVersion("3.16.0");

        Assert.Null(Mark().Update(new Version(3, 15, 0)));
        Assert.Equal(new Version(3, 16, 0), Mark().Update(new Version(3, 16, 0)));
    }

    [Fact]
    public void AFourthPartDoesNotMakeTheSameVersionNew()
    {
        LastVersion("3.16.0");

        Assert.Null(Mark().Update(new Version(3, 16, 0, 0)));
    }

    [Fact]
    public void AnUnreadableMarkCountsAsNoMark()
    {
        HasSessions();
        LastVersion("not a version");

        Assert.Equal(new Version(3, 16, 0), Mark().Update(new Version(3, 16, 0)));
    }
}
