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
}
