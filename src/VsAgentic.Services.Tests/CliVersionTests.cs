using System;
using VsAgentic.Services.ClaudeCli;
using Xunit;

namespace VsAgentic.Services.Tests;

/// <summary>Which CLIs get <c>--permission-prompts none</c>.</summary>
public class CliVersionTests
{
    [Theory]
    [InlineData("2.1.258", false)]
    [InlineData("2.1.259", true)]
    [InlineData("2.1.332", true)]
    [InlineData("2.2.0", true)]
    public void TheFlagGoesToCliFrom2_1_259(string version, bool hasFlag)
    {
        Assert.Equal(hasFlag, CliVersion.HasPermissionPromptsFlag(Version.Parse(version)));
    }

    [Fact]
    public void AnUnknownVersionGetsTheFlag_AsBefore()
    {
        Assert.True(CliVersion.HasPermissionPromptsFlag(null));
    }

    [Fact]
    public void AReportedVersionIsUsed_WithoutAskingTheCli()
    {
        // No such file: a probe would find nothing. The reported version answers.
        var path = @"C:\no such folder\claude-" + Guid.NewGuid().ToString("N") + ".exe";
        CliVersion.Report(path, "2.1.332");

        Assert.Equal(new Version(2, 1, 332), CliVersion.GetAsync(path, default).GetAwaiter().GetResult());
    }

    [Fact]
    public void AnOldReportedVersionIsAskedAgain()
    {
        // Updated since: the reported old version is not trusted for a refusal.
        var path = @"C:\no such folder\claude-" + Guid.NewGuid().ToString("N") + ".exe";
        CliVersion.Report(path, "2.1.250 (Claude Code)");

        // The CLI cannot be asked here, so the version is unknown and the flag goes.
        Assert.Null(CliVersion.GetAsync(path, default).GetAwaiter().GetResult());
    }
}
