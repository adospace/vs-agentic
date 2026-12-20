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
    public void FirstMessage_LongTitle_IsCutToOneLine()
    {
        var message = ChatHandoff.FirstMessage("n", new string('a', 200) + "\nsecond line");
        var first = message.Split('\n')[0];
        Assert.DoesNotContain("second line", first);
        Assert.Contains("\u2026\"", first);
    }
}
