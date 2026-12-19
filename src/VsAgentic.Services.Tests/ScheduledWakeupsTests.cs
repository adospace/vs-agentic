using System;
using System.Text.Json;
using VsAgentic.Services.ClaudeCli;
using Xunit;

namespace VsAgentic.Services.Tests;

/// <summary>
/// The checks a restart for remote control waits for. The results are the
/// ones CLI 2.1.310 sent (cli-2.1.310-tests, t5-loop and t5-cron, 26. 10. 2026).
/// </summary>
public class ScheduledWakeupsTests
{
    private const long Now = 1_793_037_000_000;
    private static readonly long Grace = (long)ScheduledWakeups.Grace.TotalMilliseconds;

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void Nothing_scheduled_is_nothing_pending()
    {
        Assert.False(new ScheduledWakeups().AnyPending(Now));
    }

    [Fact]
    public void A_loop_waits_until_its_firing_and_a_stop_ends_it()
    {
        var w = new ScheduledWakeups();
        w.WakeupScheduled(Json("""{"scheduledFor":1793037060000,"clampedDelaySeconds":60,"wasClamped":false}"""));
        Assert.True(w.AnyPending(Now));

        w.Fired("loop_wakeup", Now + 60_000);
        Assert.False(w.AnyPending(Now + 60_000));

        w.WakeupScheduled(Json("""{"scheduledFor":1793037120000,"clampedDelaySeconds":60,"wasClamped":false}"""));
        w.WakeupScheduled(Json("""{"scheduledFor":0,"clampedDelaySeconds":0,"wasClamped":false,"stopped":true,"cancelledWakeups":1}"""));
        Assert.False(w.AnyPending(Now));
    }

    [Fact]
    public void A_one_time_job_ends_when_it_fires()
    {
        var w = new ScheduledWakeups();
        w.CronCreated(Json("""{"id":"7a05c62d","humanSchedule":"36 18 26 10 *","recurring":false,"durable":false,"nextFireAt":1793037060000}"""));
        Assert.True(w.AnyPending(Now));

        // A loop's firing is not the job's.
        w.Fired("loop_wakeup", 1793037060000);
        Assert.True(w.AnyPending(Now));

        w.Fired("schedule_wakeup", 1793037060500);
        Assert.False(w.AnyPending(Now));
    }

    [Fact]
    public void A_recurring_job_waits_until_deleted()
    {
        var w = new ScheduledWakeups();
        w.CronCreated(Json("""{"id":"r1","recurring":true,"nextFireAt":1793037060000}"""));
        w.Fired("schedule_wakeup", Now + 10 * Grace);
        Assert.True(w.AnyPending(Now + 10 * Grace));

        w.CronDeleted("r1");
        Assert.False(w.AnyPending(Now));
    }

    [Fact]
    public void A_check_long_overdue_no_longer_holds_a_restart()
    {
        var w = new ScheduledWakeups();
        w.WakeupScheduled(Json("""{"scheduledFor":1793037060000}"""));
        w.CronCreated(Json("""{"id":"once","recurring":false,"nextFireAt":1793037060000}"""));

        Assert.True(w.AnyPending(1793037060000 + Grace));
        Assert.False(w.AnyPending(1793037060000 + Grace + 1));
    }

    [Fact]
    public void A_new_process_has_none()
    {
        var w = new ScheduledWakeups();
        w.WakeupScheduled(Json("""{"scheduledFor":1793037060000}"""));
        w.CronCreated(Json("""{"id":"r1","recurring":true,"nextFireAt":1793037060000}"""));
        w.Clear();
        Assert.False(w.AnyPending(Now));
    }

    [Fact]
    public void Results_without_the_fields_change_nothing()
    {
        var w = new ScheduledWakeups();
        w.WakeupScheduled(Json("""{"error":"x"}"""));
        w.CronCreated(Json("""{"recurring":true}"""));
        w.CronDeleted(null);
        Assert.False(w.AnyPending(Now));
    }
}
