using VsAgentic.Services.Services;
using Xunit;

namespace VsAgentic.Services.Tests;

/// <summary>
/// Which answers end with a question for the user, and the text the pinned
/// notice shows for it.
/// </summary>
public class OpenQuestionTests
{
    [Fact]
    public void Last_paragraph_with_a_question_mark_is_a_question()
    {
        var q = OpenQuestion.Find("Two points are open.\n\n1. Timeout.\n2. Double order.\n\nDo you agree with the proposal in point 2?");
        Assert.Equal("Do you agree with the proposal in point 2?", q!.Text);
    }

    [Fact]
    public void Question_earlier_in_the_answer_does_not_count()
    {
        Assert.Null(OpenQuestion.Find("Should I go on? I went on.\n\nDone."));
        Assert.Null(OpenQuestion.Find("Do you agree?\n\nI still need your answer about point 2."));
    }

    [Theory]
    [InlineData("Ali se strinjate?")]
    [InlineData("Ali se strinjate?\n\n")]
    [InlineData("Ali se strinjate?\r\n")]
    [InlineData("**Ali se strinjate?**")]
    [InlineData("Ali se strinjate s predlogom (točka 2)?")]
    [InlineData("Vprašanje: »Ali se strinjate?«")]
    [InlineData("(Do you agree?)")]
    [InlineData("> Do you agree?")]
    [InlineData("Do you agree？")]
    public void Question_mark_may_carry_markdown_or_closing_quotes(string markdown) =>
        Assert.NotNull(OpenQuestion.Find(markdown));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \n\n")]
    [InlineData("Done.")]
    [InlineData("## What next?")]
    [InlineData("| a | b? |")]
    [InlineData("Run this:\n\n```\nls?\n```")]
    [InlineData("Run this:\n\n```\nwhy?")]
    public void Not_a_question(string? markdown) =>
        Assert.Null(OpenQuestion.Find(markdown));

    [Fact]
    public void Text_after_a_code_block_is_its_own_paragraph()
    {
        var q = OpenQuestion.Find("Here:\n```\nfoo\n\nbar\n```\nShall I run it?");
        Assert.Equal("Shall I run it?", q!.Text);
    }

    [Fact]
    public void Question_inside_a_code_block_is_not_one()
    {
        Assert.Null(OpenQuestion.Find("Before.\n\n```\nfirst\n\nAre you sure?\n```"));
    }

    [Fact]
    public void List_ending_in_a_question_gives_its_last_item()
    {
        var q = OpenQuestion.Find("Open points:\n- Timeout is set.\n- Keep it as in Kiner?");
        Assert.Equal("Keep it as in Kiner?", q!.Text);
    }

    [Fact]
    public void List_item_continued_on_the_next_line_stays_whole()
    {
        var q = OpenQuestion.Find("1. First.\n2. Keep it\n   as it is?");
        Assert.Equal("Keep it as it is?", q!.Text);
    }

    [Fact]
    public void Paragraph_on_several_lines_is_joined()
    {
        var q = OpenQuestion.Find("Shall I open\nthe issue?");
        Assert.Equal("Shall I open the issue?", q!.Text);
    }

    [Fact]
    public void Markdown_is_taken_out_of_the_text()
    {
        var q = OpenQuestion.Find("Shall I change `Find` in [OpenQuestion.cs](src/OpenQuestion.cs) **now**?");
        Assert.Equal("Shall I change Find in OpenQuestion.cs now?", q!.Text);
    }

    [Fact]
    public void Long_paragraph_keeps_its_last_sentences()
    {
        var lead = string.Concat(System.Linq.Enumerable.Repeat("This sentence explains the background in detail. ", 8));
        var q = OpenQuestion.Find(lead + "Do you agree?");

        Assert.StartsWith("… ", q!.Text);
        Assert.EndsWith("Do you agree?", q.Text);
        Assert.True(q.Text.Length <= OpenQuestion.MaxShownLength);
        Assert.Equal(lead + "Do you agree?", q.Paragraph);
    }

    [Fact]
    public void Long_single_sentence_keeps_its_end()
    {
        var text = string.Concat(System.Linq.Enumerable.Repeat("word ", 80)) + "right?";
        var q = OpenQuestion.Find(text);

        Assert.EndsWith("right?", q!.Text);
        Assert.True(q.Text.Length <= OpenQuestion.MaxShownLength);
    }
}
