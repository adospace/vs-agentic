using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using VsAgentic.Services.LiveSessions;

namespace VsAgentic.SessionMonitor;

/// <summary>One change of a session, or a Visual Studio that closed.</summary>
internal sealed class MonitorEvent
{
    public DateTime TimeUtc { get; init; }

    /// <summary>What happened, e.g. "Finished".</summary>
    public string Text { get; init; } = string.Empty;

    /// <summary>The state the session went to; picks the icon.</summary>
    public LiveActivity Activity { get; init; }

    /// <summary>The session title; empty when the event is about Visual Studio itself.</summary>
    public string Title { get; init; } = string.Empty;
    public string SolutionName { get; init; } = string.Empty;
    public int ProcessId { get; init; }
    public string SessionId { get; init; } = string.Empty;

    public string Time => TimeUtc.ToLocalTime().ToString("HH:mm");

    /// <summary>The whole event, for the tooltip and a screen reader.</summary>
    public string Description => string.Join(" · ",
        new[] { SolutionName, TimeUtc.ToLocalTime().ToString("HH:mm:ss"), Text, Title }.Where(s => s.Length > 0));
}

/// <summary>
/// The last changes of the sessions, newest first. A session leaves the list of
/// the monitor when it has nothing more to say; this tells what became of it.
/// </summary>
internal sealed class MonitorHistory
{
    public const int Limit = 50;

    /// <summary>
    /// How long an instance has to be missing before it counts as closed. A
    /// file that is being replaced at the moment of a read is missing from it.
    /// </summary>
    public static readonly TimeSpan MissingGrace = TimeSpan.FromSeconds(5);

    private readonly Dictionary<(int, DateTime), Known> _known = new();
    private bool _started;

    public ObservableCollection<MonitorEvent> Events { get; } = new();

    /// <summary>
    /// Compares a read with the one before it. The first read only sets the
    /// start: what happened before the window opened is not known.
    /// </summary>
    public void Update(IReadOnlyList<LiveInstanceState> instances, DateTime nowUtc)
    {
        var events = new List<MonitorEvent>();
        var seen = new HashSet<(int, DateTime)>();

        foreach (var instance in instances)
        {
            var key = (instance.ProcessId, instance.ProcessStartUtc);
            seen.Add(key);
            _known.TryGetValue(key, out var before);
            if (_started) Compare(before?.State, instance, nowUtc, events);
            _known[key] = new Known(instance);
        }

        foreach (var pair in _known.Where(k => !seen.Contains(k.Key)).ToList())
        {
            var known = pair.Value;
            known.MissingSinceUtc ??= nowUtc;
            if (nowUtc - known.MissingSinceUtc < MissingGrace) continue;

            _known.Remove(pair.Key);
            events.Add(new MonitorEvent
            {
                TimeUtc = known.MissingSinceUtc.Value,
                Text = "Visual Studio closed",
                SolutionName = SolutionName(known.State),
                ProcessId = known.State.ProcessId
            });
        }

        _started = true;
        foreach (var e in events.OrderBy(e => e.TimeUtc)) Events.Insert(0, e);
        while (Events.Count > Limit) Events.RemoveAt(Events.Count - 1);
    }

    private static void Compare(
        LiveInstanceState? before, LiveInstanceState now, DateTime nowUtc, List<MonitorEvent> events)
    {
        foreach (var session in now.Sessions)
        {
            var old = before?.Sessions.FirstOrDefault(s => s.Id == session.Id)?.Activity ?? LiveActivity.Idle;
            if (Describe(old, session.Activity) is { } text)
                events.Add(Create(now, session, text, session.Activity, session.ActivitySinceUtc));
        }

        if (before is null) return;
        foreach (var session in before.Sessions)
        {
            // An idle session was not in the list, so nothing went away.
            if (session.Activity != LiveActivity.Idle && now.Sessions.All(s => s.Id != session.Id))
                events.Add(Create(before, session, "Session closed", LiveActivity.Idle, nowUtc));
        }
    }

    /// <summary>What a change of state means to the user; null when nothing changed.</summary>
    private static string? Describe(LiveActivity from, LiveActivity to)
    {
        if (from == to) return null;
        return to switch
        {
            LiveActivity.Waiting => "Waiting for you",
            LiveActivity.Working => from is LiveActivity.Waiting or LiveActivity.Background ? "Continued" : "Started",
            LiveActivity.Background => "Running in background",
            LiveActivity.Done => "Finished",
            // A session the user is looking at goes from working to idle at once.
            _ => from == LiveActivity.Done ? "Viewed" : "Finished"
        };
    }

    private static MonitorEvent Create(
        LiveInstanceState instance, LiveSessionState session, string text, LiveActivity activity, DateTime timeUtc) => new()
    {
        TimeUtc = timeUtc,
        Text = text,
        // The check mark also for a session that was on screen when it finished.
        Activity = text == "Finished" ? LiveActivity.Done : activity,
        Title = session.Title,
        SolutionName = SolutionName(instance),
        ProcessId = instance.ProcessId,
        SessionId = session.Id
    };

    private static string SolutionName(LiveInstanceState instance) =>
        string.IsNullOrWhiteSpace(instance.SolutionName) ? LiveSessionOverview.NoSolutionName : instance.SolutionName;

    private sealed class Known
    {
        public Known(LiveInstanceState state) => State = state;
        public LiveInstanceState State { get; }
        public DateTime? MissingSinceUtc { get; set; }
    }
}
