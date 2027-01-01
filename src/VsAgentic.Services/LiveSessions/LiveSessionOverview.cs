using System.Globalization;

namespace VsAgentic.Services.LiveSessions;

/// <summary>One session of another instance, ready to show in a list.</summary>
public sealed class LiveSessionRow
{
    public int ProcessId { get; init; }
    public long WindowHandle { get; init; }
    public string SessionId { get; init; } = string.Empty;
    public string SolutionName { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public LiveActivity Activity { get; init; }

    /// <summary>What the session does or asks, e.g. "Waiting for you".</summary>
    public string Status { get; init; } = string.Empty;

    /// <summary>How long the session has been in its state, e.g. "5 min".</summary>
    public string Duration { get; init; } = string.Empty;

    /// <summary>Context in use, e.g. "22%"; empty before the first turn.</summary>
    public string Context { get; init; } = string.Empty;

    /// <summary>
    /// The second line of the row: solution and status. The time is not part
    /// of it, so it stays visible when a long status is cut off.
    /// </summary>
    public string Detail => string.Join(" · ",
        new[] { SolutionName, Status }.Where(s => s.Length > 0));
}

/// <summary>
/// Turns the states of the other instances into the rows and the summary the
/// session list shows.
/// </summary>
public static class LiveSessionOverview
{
    public const string NoSolutionName = "No solution";

    /// <summary>
    /// The sessions that do something, most urgent first: waiting for the
    /// user, then finished and not yet seen, then working. Within each group
    /// the one that has been in its state longest comes first.
    /// </summary>
    /// <param name="includeIdle">
    /// Adds the idle sessions at the end: first those with an unsent message,
    /// then the others, the one used last first. They are left out otherwise;
    /// they need nothing from the user.
    /// </param>
    public static IReadOnlyList<LiveSessionRow> BuildRows(
        IEnumerable<LiveInstanceState> instances, DateTime nowUtc, bool includeIdle = false)
    {
        return instances
            .SelectMany(i => i.Sessions.Select(s => (Instance: i, Session: s)))
            .Where(x => includeIdle || x.Session.Activity != LiveActivity.Idle)
            .OrderBy(x => Rank(x.Session))
            .ThenBy(x => x.Session.Activity == LiveActivity.Idle
                ? -x.Session.ActivitySinceUtc.Ticks
                : x.Session.ActivitySinceUtc.Ticks)
            .ThenBy(x => SolutionName(x.Instance), StringComparer.CurrentCultureIgnoreCase)
            .Select(x => new LiveSessionRow
            {
                ProcessId = x.Instance.ProcessId,
                WindowHandle = x.Instance.WindowHandle,
                SessionId = x.Session.Id,
                SolutionName = SolutionName(x.Instance),
                Title = x.Session.Title,
                Activity = x.Session.Activity,
                Status = StatusText(x.Session),
                Duration = FormatDuration(nowUtc - x.Session.ActivitySinceUtc),
                Context = x.Session.ContextFraction is double f
                    ? Math.Round(f * 100).ToString("0", CultureInfo.InvariantCulture) + "%"
                    : string.Empty
            })
            .ToList();
    }

    /// <summary>
    /// The counts for the section header, e.g. "1 waiting · 2 working".
    /// "Nothing running" when no session of another instance does anything.
    /// </summary>
    public static string Summarize(IReadOnlyCollection<LiveSessionRow> rows)
    {
        var waiting = rows.Count(r => r.Activity == LiveActivity.Waiting);
        var done = rows.Count(r => r.Activity == LiveActivity.Done);
        var working = rows.Count(r => r.Activity is LiveActivity.Working or LiveActivity.Background);

        var parts = new List<string>();
        if (waiting > 0) parts.Add($"{waiting} waiting");
        if (done > 0) parts.Add($"{done} done");
        if (working > 0) parts.Add($"{working} working");

        return parts.Count > 0 ? string.Join(" · ", parts) : "Nothing running";
    }

    /// <summary>
    /// How long a session has been in its state: "under 1 min", "5 min",
    /// "2 h 5 min". A time in the future, from clocks that differ by a
    /// moment, reads as "under 1 min".
    /// </summary>
    public static string FormatDuration(TimeSpan span)
    {
        if (span < TimeSpan.FromMinutes(1)) return "under 1 min";

        var hours = (int)span.TotalHours;
        var minutes = span.Minutes;
        if (hours == 0) return $"{minutes} min";
        return minutes == 0 ? $"{hours} h" : $"{hours} h {minutes} min";
    }

    private static int Rank(LiveSessionState session) => session.Activity switch
    {
        LiveActivity.Waiting => 0,
        LiveActivity.Done => 1,
        LiveActivity.Working => 2,
        LiveActivity.Background => 3,
        _ => session.HasDraft ? 4 : 5
    };

    private static string SolutionName(LiveInstanceState instance)
        => string.IsNullOrWhiteSpace(instance.SolutionName) ? NoSolutionName : instance.SolutionName;

    private static string StatusText(LiveSessionState session) => session.Activity switch
    {
        LiveActivity.Waiting => NonEmpty(session.Status, "Waiting for you"),
        LiveActivity.Working => NonEmpty(session.Status, "Working"),
        LiveActivity.Background => "Running in background",
        LiveActivity.Done => "Finished",
        _ => session.HasDraft ? "Draft" : "Idle"
    };

    private static string NonEmpty(string? value, string fallback)
        => string.IsNullOrWhiteSpace(value) ? fallback : value!.Trim();
}
