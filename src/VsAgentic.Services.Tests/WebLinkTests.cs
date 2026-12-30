using VsAgentic.Services.Services;
using Xunit;

namespace VsAgentic.Services.Tests;

public class WebLinkTests
{
    [Theory]
    [InlineData("https://console.cloud.google.com/")]
    [InlineData("http://example.com/a?b=c#d")]
    [InlineData("HTTPS://Example.com")]
    [InlineData("mailto:someone@example.com")]
    [InlineData("  https://example.com  ")]
    public void ToOpenableUri_AcceptsWebAndMailLinks(string url) =>
        Assert.NotNull(WebLink.ToOpenableUri(url));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("file:///C:/Windows/System32/calc.exe")]
    [InlineData(@"C:\Windows\System32\calc.exe")]
    [InlineData(@"\\server\share\run.bat")]
    [InlineData("javascript:alert(1)")]
    [InlineData("ms-settings:privacy")]
    [InlineData("docs/readme.md")]
    [InlineData("#section")]
    public void ToOpenableUri_RejectsEverythingElse(string? url) =>
        Assert.Null(WebLink.ToOpenableUri(url));
}
