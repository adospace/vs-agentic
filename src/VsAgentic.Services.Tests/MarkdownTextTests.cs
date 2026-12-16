using VsAgentic.Services.Abstractions;
using VsAgentic.Services.Diagnostics;
using VsAgentic.Services.Services;
using Xunit;

namespace VsAgentic.Services.Tests;

public class MarkdownTextTests
{
    [Theory]
    [InlineData("Q3 report", "Q3 report")]
    [InlineData("<b>Q3</b> & more", "&lt;b&gt;Q3&lt;/b&gt; &amp; more")]
    [InlineData("a_b *c* [d](e)", @"a\_b \*c\* \[d\]\(e\)")]
    [InlineData("one\r\ntwo", "one two")]
    public void Escape_ShowsTheTextAsWritten(string text, string expected) =>
        Assert.Equal(expected, MarkdownText.Escape(text));

    [Theory]
    [InlineData("Run `claude update` in a terminal.", "Run `claude update` in a terminal.")]
    [InlineData("`a<b>` is not <b>", "`a<b>` is not &lt;b&gt;")]
    [InlineData("**x** [y](z) my_name", @"\*\*x\*\* \[y\](z) my\_name")]
    [InlineData("one ` alone <i>", "one &#96; alone &lt;i&gt;")]
    [InlineData("empty `` pair", "empty &#96;&#96; pair")]
    [InlineData(@"a\b \`<i>`", @"a\\b &#92;`<i>`")]
    [InlineData("one\r\ntwo", "one two")]
    public void EscapeAroundCode_KeepsOnlyCodeSpans(string text, string expected) =>
        Assert.Equal(expected, MarkdownText.EscapeAroundCode(text));

    [Fact]
    public void SetupReport_EscapesTheChatTextAndNotThePlainText()
    {
        var item = new SetupCheckItem(SetupCheckStatus.Warning, "MCP server <b>", "Rejects `a.json`: \"<i>x</i>\".");
        var report = new SetupCheckReport("VS <18>", new[] { new SetupCheckSection("This chat", new[] { item }) });

        var markdown = report.ToMarkdown();
        Assert.Contains("**MCP server &lt;b&gt;**: Rejects `a.json`: \"&lt;i&gt;x&lt;/i&gt;\".", markdown);
        Assert.Contains("_VS &lt;18&gt;_", markdown);
        Assert.Contains("MCP server <b>: Rejects a.json: \"<i>x</i>\".", report.ToPlainText());
    }
}
