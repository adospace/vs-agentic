using VsAgentic.Services.Abstractions;
using Xunit;

namespace VsAgentic.Services.Tests;

public class SideQuestionQuoteTests
{
    [Fact]
    public void Quotes_the_question_and_the_answer_and_leaves_room_to_type()
    {
        Assert.Equal(
            "I asked you on the side:\r\n\r\n> Why?\r\n\r\nYou answered:\r\n\r\n> Because.\r\n\r\n",
            SideQuestionQuote.Build("Why?", "Because.", ""));
    }

    [Fact]
    public void Keeps_what_the_user_was_typing_below_the_quotes()
    {
        Assert.EndsWith("> Because.\r\n\r\nFix it", SideQuestionQuote.Build("Why?", "Because.", " Fix it\r\n"));
    }

    [Fact]
    public void Tells_a_new_chat_that_the_answer_comes_from_another_one()
    {
        Assert.Equal(
            "I asked Claude in another chat:\r\n\r\n> Why?\r\n\r\nClaude answered:\r\n\r\n> Because.\r\n\r\n",
            SideQuestionQuote.BuildForNewChat("Why?", "Because."));
    }

    [Fact]
    public void Quotes_every_line_of_a_code_block()
    {
        var text = SideQuestionQuote.Build("Why?", "See:\r\n\r\n```\n  a\n\nb\n```\n", null);

        Assert.Contains("> See:\r\n>\r\n> ```\r\n>   a\r\n>\r\n> b\r\n> ```\r\n\r\n", text);
    }
}
