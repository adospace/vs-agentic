using System.Collections.Generic;
using System.Linq;
using VsAgentic.Services.Models;
using VsAgentic.Services.Services;
using Xunit;

namespace VsAgentic.Services.Tests;

/// <summary>
/// The card of a turn's file changes is saved after the turn's answer, so a
/// reopened session shows it below the answer. What is saved, and in which
/// order, is the order of the reopened session.
/// </summary>
public class HeldMessageTests
{
    private readonly List<string> _saved = new();
    private readonly HeldMessage _held;

    public HeldMessageTests() => _held = new HeldMessage(m => _saved.Add(m.Content));

    private static PersistedMessage Message(string content) => new() { Content = content };

    // The view model saves items through the same list, so the order of the
    // list is the order of messages.json.
    private void SaveItem(string id)
    {
        _saved.Add(id);
        _held.ItemSaved(id);
    }

    [Fact]
    public void With_no_answer_open_the_card_is_saved_at_once()
    {
        _held.Hold(Message("card"), new string[0]);

        Assert.Equal(new[] { "card" }, _saved);
        Assert.False(_held.IsHolding);
    }

    [Fact]
    public void The_card_waits_for_every_answer_item()
    {
        _held.Hold(Message("card"), new[] { "a1", "a2" });
        SaveItem("a1");
        Assert.True(_held.IsHolding);
        SaveItem("a2");

        Assert.Equal(new[] { "a1", "a2", "card" }, _saved);
    }

    [Fact]
    public void Other_items_do_not_release_the_card()
    {
        _held.Hold(Message("card"), new[] { "answer" });
        SaveItem("step");

        Assert.True(_held.IsHolding);
        Assert.Equal(new[] { "step" }, _saved);
    }

    [Fact]
    public void A_new_card_saves_the_held_one_first()
    {
        _held.Hold(Message("card 1"), new[] { "answer 1" });
        _held.Hold(Message("card 2"), new[] { "answer 2" });
        SaveItem("answer 1");   // too late for card 1, which is already saved
        SaveItem("answer 2");

        Assert.Equal(new[] { "card 1", "answer 1", "answer 2", "card 2" }, _saved);
    }

    [Fact]
    public void A_turn_that_starts_on_its_own_comes_after_the_card()
    {
        // OnUnsolicitedTurnStarted flushes before it saves the turn's mark.
        _held.Hold(Message("card"), new[] { "answer" });
        _held.Flush();
        _saved.Add("scheduled check mark");
        SaveItem("answer");

        Assert.Equal(new[] { "card", "scheduled check mark", "answer" }, _saved);
    }

    [Fact]
    public void Closing_the_chat_saves_the_held_card()
    {
        _held.Hold(Message("card"), new[] { "answer never completed" });

        _held.Flush();   // Dispose

        Assert.Equal(new[] { "card" }, _saved);
        Assert.False(_held.IsHolding);
    }

    [Fact]
    public void A_step_still_open_when_the_turn_is_cut_short_comes_before_the_card()
    {
        // Measured in Exp: closing the chat while an Edit was open ended the
        // turn with no answer; the card was saved first and the Edit after it.
        // The view model now holds the card for its own open steps too.
        _held.Hold(Message("card"), new[] { "edit" });
        SaveItem("edit");

        Assert.Equal(new[] { "edit", "card" }, _saved);
    }

    [Fact]
    public void Flushing_twice_saves_once()
    {
        _held.Hold(Message("card"), new[] { "answer" });
        _held.Flush();
        _held.Flush();
        SaveItem("answer");

        Assert.Equal(1, _saved.Count(s => s == "card"));
    }

    [Fact]
    public void Clearing_the_chat_drops_the_card()
    {
        _held.Hold(Message("card"), new[] { "answer" });
        _held.Discard();
        SaveItem("answer");
        _held.Flush();

        Assert.Equal(new[] { "answer" }, _saved);
    }
}
