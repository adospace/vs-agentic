using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using VsAgentic.Services.ClaudeCli;
using VsAgentic.Services.ClaudeCli.Permissions;
using VsAgentic.Services.ClaudeCli.Questions;
using VsAgentic.Services.Configuration;
using Xunit;

namespace VsAgentic.Services.Tests;

/// <summary>
/// The browser tools are there only when the user turned them on. A CLI too old
/// to know --chrome would not start with it, so nothing is sent while it is off.
/// </summary>
public class ChromeOptionTests
{
    private static string Arguments(VsAgenticOptions options)
    {
        using var host = new ClaudeCliProcessHost(
            Options.Create(options),
            new PermissionBroker(NullLogger<PermissionBroker>.Instance),
            new UserQuestionBroker(NullLogger<UserQuestionBroker>.Instance),
            NullLogger<ClaudeCliProcessHost>.Instance);
        return host.BuildArguments(@"C:\temp\mcp.json", settingsPath: null, addDirs: new string[0]);
    }

    [Fact]
    public void Off_by_default_and_then_not_sent() => Assert.DoesNotContain("--chrome", Arguments(new VsAgenticOptions()));

    [Fact]
    public void On_adds_the_flag_and_nothing_else()
    {
        var on = Arguments(new VsAgenticOptions { UseChrome = true });

        Assert.Contains(" --chrome ", on);
        Assert.Equal(Arguments(new VsAgenticOptions()), on.Replace(" --chrome", ""));
    }
}
