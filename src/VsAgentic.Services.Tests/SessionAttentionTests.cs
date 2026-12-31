using VsAgentic.Services.Services;
using Xunit;
using A = VsAgentic.Services.Services.AttentionActivity;

namespace VsAgentic.Services.Tests;

/// <summary>
/// When a session calls the user back with a Windows notification and a
/// flashing taskbar button (<see cref="SessionAttention"/>, <see cref="TaskbarFlashState"/>).
/// </summary>
public class SessionAttentionTests
{
    private const bool Away = false;
    private const bool InVs = true;

    [Fact]
    public void A_finished_turn_is_announced_when_the_user_is_away()
    {
        var s = new SessionAttention();
        Assert.Equal(AttentionAction.Remove, s.Change(A.Busy, Away));
        Assert.Equal(AttentionAction.Announce, s.Change(A.Completed, Away));
        Assert.True(s.IsCallingBack);
    }

    [Fact]
    public void A_finished_turn_is_not_announced_while_the_user_is_in_Visual_Studio()
    {
        var s = new SessionAttention();
        s.Change(A.Busy, InVs);
        Assert.Equal(AttentionAction.Remove, s.Change(A.Completed, InVs));
        Assert.False(s.IsCallingBack);
    }

    [Fact]
    public void Seen_while_the_next_turn_runs_then_a_turn_ending_away_is_announced()
    {
        // /loop 5m: turn 1 ends while the user is away; they come back and
        // watch turn 2 run; they leave, and turn 2 ends.
        var s = new SessionAttention();
        s.Change(A.Busy, Away);
        Assert.Equal(AttentionAction.Announce, s.Change(A.Completed, Away));
        Assert.Equal(AttentionAction.None, s.Change(A.Busy, Away));

        Assert.Equal(AttentionAction.Remove, s.Seen());
        // Leaving now does not flash for the chat just looked at.
        Assert.False(s.IsCallingBack);
        Assert.Equal(AttentionAction.None, s.Leave(Away));

        Assert.Equal(AttentionAction.Announce, s.Change(A.Completed, Away));
        Assert.True(s.IsCallingBack);
    }

    [Fact]
    public void Seen_changes_nothing_when_nothing_was_announced_or_a_question_waits()
    {
        var s = new SessionAttention();
        s.Change(A.Busy, InVs);
        Assert.Equal(AttentionAction.None, s.Seen());

        s.Change(A.AwaitingUser, Away);
        Assert.True(s.IsCallingBack);
        Assert.Equal(AttentionAction.None, s.Seen());
        Assert.True(s.IsCallingBack);
    }

    [Fact]
    public void Turns_that_follow_an_unseen_announced_turn_are_not_announced_again()
    {
        // /loop 1m with the user away: one notification, not one per minute.
        var s = new SessionAttention();
        s.Change(A.Busy, Away);
        Assert.Equal(AttentionAction.Announce, s.Change(A.Completed, Away));

        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(AttentionAction.None, s.Change(A.Busy, Away));
            Assert.True(s.IsCallingBack);
            Assert.Equal(AttentionAction.None, s.Change(A.Completed, Away));
            Assert.True(s.IsCallingBack);
        }
    }

    [Fact]
    public void Seeing_the_session_ends_the_call_back_and_the_next_turn_is_announced()
    {
        var s = new SessionAttention();
        s.Change(A.Busy, Away);
        s.Change(A.Completed, Away);

        Assert.Equal(AttentionAction.Remove, s.Change(A.Idle, InVs));
        Assert.False(s.IsCallingBack);

        Assert.Equal(AttentionAction.Remove, s.Change(A.Busy, Away));
        Assert.Equal(AttentionAction.Announce, s.Change(A.Completed, Away));
    }

    [Fact]
    public void A_turn_that_ended_in_Visual_Studio_is_announced_by_the_first_turn_after_the_user_left()
    {
        var s = new SessionAttention();
        s.Change(A.Busy, InVs);
        s.Change(A.Completed, InVs);   // unseen, user in another chat

        Assert.Equal(AttentionAction.Remove, s.Change(A.Busy, Away));
        Assert.Equal(AttentionAction.Announce, s.Change(A.Completed, Away));
        Assert.Equal(AttentionAction.None, s.Change(A.Busy, Away));
    }

    [Fact]
    public void A_question_is_announced_even_after_an_unseen_announced_turn()
    {
        var s = new SessionAttention();
        s.Change(A.Busy, Away);
        s.Change(A.Completed, Away);
        s.Change(A.Busy, Away);

        Assert.Equal(AttentionAction.Announce, s.Change(A.AwaitingUser, Away));
        Assert.True(s.IsCallingBack);
    }

    [Fact]
    public void After_a_question_the_next_finished_turn_is_announced()
    {
        // The user answered the question, so they saw the session.
        var s = new SessionAttention();
        s.Change(A.Busy, Away);
        s.Change(A.Completed, Away);
        s.Change(A.Busy, Away);
        s.Change(A.AwaitingUser, Away);

        Assert.Equal(AttentionAction.Remove, s.Change(A.Busy, InVs));
        Assert.Equal(AttentionAction.Announce, s.Change(A.Completed, Away));
    }

    [Fact]
    public void A_question_that_came_up_in_Visual_Studio_is_announced_when_the_user_leaves()
    {
        var s = new SessionAttention();
        Assert.Equal(AttentionAction.Remove, s.Change(A.AwaitingUser, InVs));
        Assert.False(s.IsCallingBack);

        Assert.Equal(AttentionAction.Announce, s.Leave(Away));
        Assert.True(s.IsCallingBack);
        Assert.Equal(AttentionAction.None, s.Leave(Away));
    }

    [Fact]
    public void Leaving_does_not_announce_a_finished_turn_or_an_idle_session()
    {
        var s = new SessionAttention();
        Assert.Equal(AttentionAction.None, s.Leave(Away));
        s.Change(A.Busy, InVs);
        s.Change(A.Completed, InVs);
        Assert.Equal(AttentionAction.None, s.Leave(Away));
    }

    [Fact]
    public void Leaving_does_not_announce_while_Visual_Studio_is_still_in_front()
    {
        var s = new SessionAttention();
        s.Change(A.AwaitingUser, InVs);
        Assert.Equal(AttentionAction.None, s.Leave(InVs));
    }

    [Fact]
    public void The_same_activity_twice_does_nothing()
    {
        var s = new SessionAttention();
        s.Change(A.Busy, Away);
        s.Change(A.Completed, Away);
        Assert.Equal(AttentionAction.None, s.Change(A.Completed, Away));
        Assert.True(s.IsCallingBack);
    }

    [Fact]
    public void The_flash_starts_once_and_stops_once()
    {
        var f = new TaskbarFlashState();
        Assert.Null(f.Update(false));
        Assert.True(f.Update(true));
        Assert.Null(f.Update(true));
        Assert.False(f.Update(false));
        Assert.Null(f.Update(false));
    }

    [Fact]
    public void Coming_back_stops_a_running_flash()
    {
        var f = new TaskbarFlashState();
        Assert.False(f.Activated());

        f.Update(true);
        Assert.True(f.Activated());
        Assert.False(f.Flashing);
        Assert.False(f.Activated());

        // The next call-back starts a new flash.
        Assert.True(f.Update(true));
    }
}
