using System.Linq;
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
    public void Question_without_a_block_has_no_options() =>
        Assert.Empty(OpenQuestion.Find("Do you agree?")!.Options);

    [Fact]
    public void Question_block_gives_the_question_and_its_answers()
    {
        var q = OpenQuestion.Find(
            "Two points are open.\n\n> [!QUESTION]\n> Keep the double order **as in Kiner**?\n>\n> - Keep it as in Kiner\n> - Prevent the `second` order\n");

        Assert.Equal("Keep the double order as in Kiner?", q!.Text);
        Assert.Equal(new[] { "Keep it as in Kiner", "Prevent the second order" }, q.Options);
    }

    [Fact]
    public void Question_block_counts_wherever_it_is()
    {
        var q = OpenQuestion.Find("> [!QUESTION]\n> Which one?\n> 1. First\n> 2. Second\n\nI stop here until you answer.");

        Assert.Equal("Which one?", q!.Text);
        Assert.Equal(new[] { "First", "Second" }, q.Options);
    }

    [Fact]
    public void Question_block_wins_over_a_last_paragraph_with_a_question_mark()
    {
        var q = OpenQuestion.Find("> [!QUESTION]\n> Open the PR?\n> - Yes\n> - No\n\nOr shall I wait?");
        Assert.Equal("Open the PR?", q!.Text);
    }

    [Fact]
    public void Last_question_block_counts()
    {
        var q = OpenQuestion.Find("> [!QUESTION]\n> First?\n\nText.\n\n> [!question]\n> Second?\n> - A");
        Assert.Equal("Second?", q!.Text);
        Assert.Equal(new[] { "A" }, q.Options);
    }

    [Fact]
    public void Question_on_the_marker_line_and_without_a_question_mark()
    {
        var q = OpenQuestion.Find("> [!QUESTION] I still need your answer about point 2.\n> - Keep\n> - Change");
        Assert.Equal("I still need your answer about point 2.", q!.Text);
        Assert.Equal(2, q.Options.Count);
    }

    [Fact]
    public void Answer_continued_on_an_indented_line_stays_whole()
    {
        var q = OpenQuestion.Find("> [!QUESTION]\n> Which?\n> - Keep it\n>   as it is\n> - Change it");
        Assert.Equal(new[] { "Keep it as it is", "Change it" }, q!.Options);
    }

    [Fact]
    public void Block_with_answers_only_gets_a_question()
    {
        var q = OpenQuestion.Find("> [!QUESTION]\n> - Yes\n> - No");
        Assert.Equal("Choose an answer.", q!.Text);
        Assert.Equal(2, q.Options.Count);
    }

    [Fact]
    public void Empty_block_or_one_in_a_code_block_does_not_count()
    {
        Assert.Null(OpenQuestion.Find("> [!QUESTION]\n\nDone."));
        Assert.Null(OpenQuestion.Find("```\n> [!QUESTION]\n> Really?\n```\n\nDone."));
    }

    [Fact]
    public void Plain_quote_is_not_a_question_block() =>
        Assert.Null(OpenQuestion.Find("> Run this prompt?\n\nDone."));

    [Fact]
    public void Slash_command_is_not_offered_as_an_answer()
    {
        var q = OpenQuestion.Find("> [!QUESTION]\n> Start over?\n> - /clear\n> - Keep going");
        Assert.Equal(new[] { "Keep going" }, q!.Options);
    }

    [Fact]
    public void Answers_are_capped()
    {
        var items = string.Concat(System.Linq.Enumerable.Range(1, 9).Select(i => $"> - Answer {i}\n"));
        var q = OpenQuestion.Find("> [!QUESTION]\n> Which?\n" + items);
        Assert.Equal(OpenQuestion.MaxOptions, q!.Options.Count);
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
