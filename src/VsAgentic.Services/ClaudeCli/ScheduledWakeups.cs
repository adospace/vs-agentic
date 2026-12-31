using System.Text.Json;

namespace VsAgentic.Services.ClaudeCli;

/// <summary>
/// The checks Claude has scheduled in the running CLI process: the next
/// firing of a <c>/loop</c> (ScheduleWakeup) and the CronCreate jobs. They
/// live in the process only, so a restart drops them. Thread-safe.
/// </summary>
/// <remarks>
/// Read from the tool results, as CLI 2.1.310 sent them:
/// ScheduleWakeup <c>{"scheduledFor":…}</c>, or <c>{"stopped":true}</c> when
/// the loop ends; CronCreate <c>{"id":…,"recurring":…,"nextFireAt":…}</c>.
/// A check the CLI should have fired long ago no longer counts, so a missed
/// event cannot hold a restart for good.
/// </remarks>
public sealed class ScheduledWakeups
{
    /// <summary>How long after its time a check still counts as pending.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromMinutes(10);

    private readonly object _lock = new();
    private long? _loopDue;
    private readonly Dictionary<string, (bool Recurring, long Due)> _crons = new(StringComparer.Ordinal);

    /// <summary>A ScheduleWakeup call succeeded with <paramref name="result"/>.</summary>
    public void WakeupScheduled(JsonElement result)
    {
        if (result.ValueKind != JsonValueKind.Object) return;
        lock (_lock)
        {
            if (result.TryGetProperty("stopped", out var s) && s.ValueKind == JsonValueKind.True)
            {
                _loopDue = null;
                return;
            }
            if (result.TryGetProperty("scheduledFor", out var f) && f.TryGetInt64(out var due) && due > 0)
                _loopDue = due;
        }
    }

    /// <summary>A CronCreate call succeeded with <paramref name="result"/>.</summary>
    public void CronCreated(JsonElement result)
    {
        if (result.ValueKind != JsonValueKind.Object) return;
        var id = CliProcessInfo.ReadString(result, "id");
        if (string.IsNullOrEmpty(id)) return;

        var recurring = result.TryGetProperty("recurring", out var r) && r.ValueKind == JsonValueKind.True;
        var due = result.TryGetProperty("nextFireAt", out var n) && n.TryGetInt64(out var at) ? at : 0;
        lock (_lock) _crons[id!] = (recurring, due);
    }

    /// <summary>A CronDelete call for <paramref name="id"/> succeeded.</summary>
    public void CronDeleted(string? id)
    {
        if (string.IsNullOrEmpty(id)) return;
        lock (_lock) _crons.Remove(id!);
    }

    /// <summary>
    /// The CLI started a turn for a check (<c>command_lifecycle</c> with
    /// <c>wakeup_source</c>). A loop's firing is used up; so is every
    /// one-time job that was due by <paramref name="nowMs"/>.
    /// </summary>
    public void Fired(string? source, long nowMs)
    {
        lock (_lock)
        {
            if (source == "loop_wakeup")
            {
                _loopDue = null;
                return;
            }
            if (source != "schedule_wakeup") return;

            foreach (var id in _crons.Where(c => !c.Value.Recurring && c.Value.Due <= nowMs).Select(c => c.Key).ToList())
                _crons.Remove(id);
        }
    }

    /// <summary>Whether a check is still to fire at <paramref name="nowMs"/>.</summary>
    public bool AnyPending(long nowMs)
    {
        var grace = (long)Grace.TotalMilliseconds;
        lock (_lock)
        {
            if (_loopDue is { } due && nowMs <= due + grace) return true;
            return _crons.Values.Any(c => c.Recurring || nowMs <= c.Due + grace);
        }
    }

    /// <summary>The process ended, and its checks with it.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            _loopDue = null;
            _crons.Clear();
        }
    }
}
