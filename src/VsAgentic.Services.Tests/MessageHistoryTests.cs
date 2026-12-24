using System.Linq;
using System.Text.Json;
using VsAgentic.Services.Models;
using VsAgentic.Services.Services;
using Xunit;

namespace VsAgentic.Services.Tests;

/// <summary>
/// The Up and Down keys of the message box go through the messages sent in the
/// chat, and never lose what the user wrote.
/// </summary>
public class MessageHistoryTests
{
    private static MessageHistory With(params string[] messages)
    {
        var history = new MessageHistory();
        foreach (var message in messages) history.Add(message);
        return history;
    }

    [Fact]
    public void An_empty_history_leaves_the_box_alone()
    {
        var history = new MessageHistory();

        Assert.Null(history.Previous("draft"));
        Assert.Null(history.Next("draft"));
    }

    [Fact]
    public void Goes_back_to_the_oldest_and_forward_to_the_unsent_text()
    {
        var history = With("one", "two");

        Assert.Equal("two", history.Previous("draft"));
        Assert.Equal("one", history.Previous("two"));
        Assert.Null(history.Previous("one"));
        Assert.Equal("two", history.Next("one"));
        Assert.Equal("draft", history.Next("two"));
        Assert.Null(history.Next("draft"));
    }

    [Fact]
    public void Forward_from_the_newest_empties_a_box_that_was_empty()
    {
        var history = With("one");

        Assert.Equal("one", history.Previous(""));
        Assert.Equal("", history.Next("one"));
    }

    [Fact]
    public void A_change_to_a_message_brought_back_is_kept_until_the_next_send()
    {
        var history = With("one", "two");

        history.Previous("");
        Assert.Equal("one", history.Previous("two, changed"));
        Assert.Equal("two, changed", history.Next("one"));

        history.Add("two, changed");
        Assert.Equal("two, changed", history.Previous(""));
        Assert.Equal("two", history.Previous("two, changed"));
    }

    [Fact]
    public void Sending_starts_again_from_the_newest()
    {
        var history = With("one", "two");
        history.Previous("draft");
        history.Previous("two");

        history.Add("one");

        Assert.Null(history.Next(""));
        Assert.Equal("one", history.Previous(""));
        Assert.Equal("two", history.Previous("one"));
    }

    [Fact]
    public void An_emptied_box_starts_again_from_the_newest()
    {
        var history = With("one", "two");
        history.Previous("");
        history.Previous("two");

        Assert.Equal("two", history.Previous(""));
    }

    [Fact]
    public void Skips_empty_messages_and_repeats_in_a_row()
    {
        var history = With("one", "", "  ", "two", "two");

        Assert.Equal("two", history.Previous(""));
        Assert.Equal("one", history.Previous("two"));
        Assert.Null(history.Previous("one"));
    }

    [Fact]
    public void Restored_messages_come_before_those_sent_since()
    {
        var history = With("sent");

        history.Restore(new[] { "one", "two" });

        Assert.Equal("sent", history.Previous(""));
        Assert.Equal("two", history.Previous("sent"));
        Assert.Equal("one", history.Previous("two"));
    }

    [Fact]
    public void A_reopened_chat_gives_what_was_typed_without_the_attachments()
    {
        var saved = new[]
        {
            new PersistedMessage { ItemType = "User", Content = "plain" },
            new PersistedMessage { ItemType = "Assistant", Content = "answer" },
            new PersistedMessage { ItemType = "User", Content = "Attached file:\n- `a.cs`\n\nlook", TypedText = "look" },
            new PersistedMessage { ItemType = "User", Content = "Attached file:\n- `a.cs`", TypedText = "" },
        };
        var reopened = JsonSerializer.Deserialize<PersistedMessage[]>(JsonSerializer.Serialize(saved))!;

        Assert.Equal(new[] { "plain", "look", "" }, MessageHistory.TypedTexts(reopened).ToArray());
    }
}
