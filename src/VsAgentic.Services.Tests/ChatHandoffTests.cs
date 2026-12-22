using System.Linq;
using VsAgentic.Services.Abstractions;
using Xunit;

namespace VsAgentic.Services.Tests;

public class ChatHandoffTests
{
    private static string FullNote() =>
        string.Join("\n\n", ChatHandoff.Sections.Select(s => "## " + s + "\n- None"));

    [Theory]
    [InlineData("/handoff", true)]
    [InlineData("/HANDOFF", true)]
    [InlineData("  /handoff  ", true)]
    [InlineData("/handoff now", false)]
    [InlineData("/handoffs", false)]
    [InlineData("handoff", false)]
    [InlineData("please /handoff", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsCommand_MatchesOnlyTheBareCommand(string? message, bool expected) =>
        Assert.Equal(expected, ChatHandoff.IsCommand(message));

    [Fact]
    public void Prompt_NamesEverySectionInOrderAndForbidsTools()
    {
        var prompt = ChatHandoff.BuildPrompt();
        var last = -1;
        foreach (var section in ChatHandoff.Sections)
        {
            var at = prompt.IndexOf("## " + section, System.StringComparison.Ordinal);
            Assert.True(at > last, section);
            last = at;
        }
        Assert.Contains("Use no tools", prompt);
        Assert.Contains("`None`", prompt);
        Assert.Contains("secrets", prompt);
    }

    [Fact]
    public void Normalize_TrimsAndDropsAWrappingFence()
    {
        Assert.Equal("## Goal\n- x", ChatHandoff.NormalizeNote("  \r\n## Goal\r\n- x\r\n\r\n"));
        Assert.Equal("## Goal\n- x", ChatHandoff.NormalizeNote("```markdown\n## Goal\n- x\n```"));
    }

    [Fact]
    public void Normalize_KeepsAFenceInsideTheNote()
    {
        var note = "## Goal\n```\ncode\n```\nmore\n```\nother\n```";
        Assert.Equal(note, ChatHandoff.NormalizeNote(note));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  \n ")]
    [InlineData("```\n\n```")]
    public void Normalize_NothingLeft_ReturnsNull(string? answer) =>
        Assert.Null(ChatHandoff.NormalizeNote(answer));

    [Fact]
    public void MissingSections_CompleteNote_IsEmpty() =>
        Assert.Empty(ChatHandoff.MissingSections(FullNote()));

    // A WPF text box ends its lines with \r\n.
    [Fact]
    public void MissingSections_WindowsLineEnds_CompleteNote_IsEmpty() =>
        Assert.Empty(ChatHandoff.MissingSections(FullNote().Replace("\r\n", "\n").Replace("\n", "\r\n")));

    [Fact]
    public void MissingSections_ListsTheOnesWithoutAHeading()
    {
        var note = FullNote().Replace("## Open questions", "Open questions was removed").Replace("## Git state", "## Something else");
        Assert.Equal(new[] { "Open questions", "Git state" }, ChatHandoff.MissingSections(note));
    }

    [Fact]
    public void MissingSections_AcceptsBoldAndColonAndAnyLevel()
    {
        var note = "# Goal\n**Current state**\n### Done and verified:\n**In progress:**\n## next steps\n## Decisions and constraints\n## Open questions\n## How to verify\n## Git state";
        Assert.Empty(ChatHandoff.MissingSections(note));
    }

    [Fact]
    public void MissingSections_AWordInsideASentenceIsNotAHeading() =>
        Assert.Contains("Goal", ChatHandoff.MissingSections("The goal is clear.\n" + FullNote().Replace("## Goal", "")));

    [Fact]
    public void MissingSections_NullNote_ListsAll() =>
        Assert.Equal(ChatHandoff.Sections, ChatHandoff.MissingSections(null));

    [Fact]
    public void FirstMessage_NamesTheSourceChatAndKeepsTheNote()
    {
        var message = ChatHandoff.FirstMessage("\n## Goal\n- ship it\n", "Fix the \"login\"   bug");
        Assert.StartsWith("This chat continues \"Fix the 'login' bug\"", message);
        Assert.EndsWith("## Goal\n- ship it", message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public void FirstMessage_WithoutATitle_SaysThePreviousChat(string? title) =>
        Assert.StartsWith("This chat continues the previous chat,", ChatHandoff.FirstMessage("n", title));

    [Fact]
    public void ContinuedTitle_PrefixesTheOldTitleOnOneLine() =>
        Assert.Equal("Continued: Fix the login bug", ChatHandoff.ContinuedTitle("  Fix the\nlogin   bug "));

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public void ContinuedTitle_WithoutATitle_IsPlain(string? title) =>
        Assert.Equal("Continued chat", ChatHandoff.ContinuedTitle(title));

    [Fact]
    public void LongTitle_IsNeverCutInsideASurrogatePair()
    {
        // 78 letters, then a pair that would straddle the cut at 79.
        var title = new string('a', 78) + "\U0001F600\U0001F600 tail";
        foreach (var text in new[] { ChatHandoff.ContinuedTitle(title), ChatHandoff.FirstMessage("n", title) })
        {
            for (var i = 0; i < text.Length; i++)
                if (char.IsHighSurrogate(text[i]))
                    Assert.True(i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]));
            Assert.DoesNotContain("tail", text.Split('\n')[0]);
        }
    }

    [Fact]
    public void FirstMessage_LongTitle_IsCutToOneLine()
    {
        var message = ChatHandoff.FirstMessage("n", new string('a', 200) + "\nsecond line");
        var first = message.Split('\n')[0];
        Assert.DoesNotContain("second line", first);
        Assert.Contains("\u2026\"", first);
    }
}
