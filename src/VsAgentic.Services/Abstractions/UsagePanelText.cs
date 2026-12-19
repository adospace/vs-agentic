using System;
using System.Collections.Generic;
using System.Globalization;

namespace VsAgentic.Services.Abstractions;

/// <summary>
/// One limit in the usage panel: a title, when it resets, the reading, and a
/// bar. <see cref="ShowBar"/> is false for a local estimate, whose budget is a
/// guess.
/// </summary>
public sealed class UsageLimitRow
{
    public UsageLimitRow(string title, string detail, string value, double fraction, UsageLevel level, bool showBar, string? why = null)
    {
        Title = title;
        Detail = detail;
        Value = value;
        Fraction = fraction;
        Level = level;
        ShowBar = showBar;
        Why = why;
    }

    public string Title { get; }

    /// <summary>"Resets at 15:40", "Resets Sat 15:00", "Estimate", "Not reported", or empty.</summary>
    public string Detail { get; }

    public string Value { get; }

    public double Fraction { get; }

    public UsageLevel Level { get; }

    public bool ShowBar { get; }

    /// <summary>Why the row reads as it does, when that is not plain: the row's tooltip.</summary>
    public string? Why { get; }

    /// <summary>What a screen reader says for the row: "5-hour limit, 13%, Resets at 15:40".</summary>
    public string Spoken => string.IsNullOrEmpty(Detail)
        ? $"{Title}, {Value}"
        : $"{Title}, {Value}, {Detail}";
}

/// <summary>
/// The text of the usage readings and the usage panel, from a
/// <see cref="SessionUsage"/>. Kept apart from the view so it can be tested.
/// </summary>
public static class UsagePanelText
{
    /// <summary>Shown for a window Claude Code reports nothing for.</summary>
    public const string NotReportedDisplay = "—";

    /// <summary>
    /// The limit rows of the panel: 5-hour, weekly, then one per model with a
    /// weekly window of its own. A window the CLI has not reported shows the
    /// local estimate instead, without a bar, as the status bar does.
    /// </summary>
    public static IReadOnlyList<UsageLimitRow> LimitRows(SessionUsage usage, DateTimeOffset now)
    {
        var rows = new List<UsageLimitRow>();

        if (usage.ShortWindowLimit is { } shortLimit)
            rows.Add(LimitRow("5-hour limit", shortLimit, now));
        else if (usage.ShortWindowNotReported)
            rows.Add(NotReportedRow("5-hour limit", "5-hour"));
        else if (usage.ShortWindowBudget > 0)
            rows.Add(EstimateRow("Last 5 hours", usage.ShortWindowTokens, usage.ShortWindowBudget));

        if (usage.LongWindowLimit is { } longLimit)
            rows.Add(LimitRow("Weekly · all models", longLimit, now));
        else if (usage.LongWindowNotReported)
            rows.Add(NotReportedRow("Weekly · all models", "weekly"));
        else if (usage.LongWindowBudget > 0)
            rows.Add(EstimateRow("Last 7 days", usage.LongWindowTokens, usage.LongWindowBudget));

        foreach (var model in usage.ModelLimits)
        {
            // The CLI names the window ("Fable", or a name that already says
            // it is weekly); the prefix is added only when missing.
            var title = model.Name.IndexOf("week", StringComparison.OrdinalIgnoreCase) >= 0
                ? model.Name
                : $"Weekly · {model.Name}";
            rows.Add(LimitRow(title, model, now));
        }

        return rows;
    }

    /// <summary>Where the numbers in the limit rows come from, which differs per row.</summary>
    public static string LimitsNote(SessionUsage usage)
    {
        var reported = usage.ShortWindowLimit is not null || usage.LongWindowLimit is not null || usage.ModelLimits.Count > 0;
        var estimated = (usage.ShortWindowLimit is null && !usage.ShortWindowNotReported && usage.ShortWindowBudget > 0)
                        || (usage.LongWindowLimit is null && !usage.LongWindowNotReported && usage.LongWindowBudget > 0);

        var notes = new List<string>();
        if (reported)
            notes.Add("Limits are reported by Claude Code for your account, so they include use outside VsAgentic.");
        if (estimated)
            notes.Add("Rows without a bar are an estimate from the tokens VsAgentic counted on this machine. "
                      + "Set the budget under Tools → Options → VsAgentic.");
        return string.Join("\n", notes);
    }

    /// <summary>Cumulative cost the CLI reported; a dash before the first reply.</summary>
    public static string Cost(SessionUsage usage) => usage.CostUsd is { } cost
        ? cost.ToString("C2", CultureInfo.GetCultureInfo("en-US"))
        : "—";

    /// <summary>
    /// What a screen reader hears on the button that opens the panel: every
    /// limit with its reset time, the context, the session's tokens and cost.
    /// </summary>
    public static string Summary(SessionUsage usage, IReadOnlyList<UsageLimitRow> limitRows, UsageLimitRow contextRow)
    {
        var parts = new List<string>();
        foreach (var row in limitRows)
            parts.Add(row.Spoken);
        parts.Add($"context {contextRow.Value}, {contextRow.Detail}");
        parts.Add($"session {Tokens(usage.TotalTokens)} tokens, cost {Cost(usage)}");
        return "Usage: " + string.Join("; ", parts);
    }

    private static UsageLimitRow LimitRow(string title, PlanLimitWindow limit, DateTimeOffset now) => new(
        title,
        limit.ResetsAt is { } resetsAt ? $"Resets {ResetTime(resetsAt, now)}" : "",
        Percent(limit.Percent),
        limit.Fraction,
        SessionUsage.LevelOf(limit.Fraction),
        showBar: true);

    // Claude Code reports the other window but not this one: no bar, no estimate.
    private static UsageLimitRow NotReportedRow(string title, string window) => new(
        title,
        // Short, so the row title is not cut off. The tooltip says why.
        "Not reported",
        NotReportedDisplay,
        0d,
        UsageLevel.Normal,
        showBar: false,
        why: $"Claude Code reports no {window} reading for your account right now. "
             + "This happens when the window is not active, or has just reset. "
             + "The row shows a value again when Claude Code reports one.");

    private static UsageLimitRow EstimateRow(string title, long used, long budget) => new(
        title,
        "Estimate",
        Budget(used, budget),
        SessionUsage.Fraction(used, budget),
        UsageLevel.Normal,
        showBar: false);

    // ── Formatting ────────────────────────────────────────────────────────

    /// <summary>Compact form for the status bar, where width is scarce: 950, 12.3k, 1.2M.</summary>
    public static string Tokens(long tokens)
    {
        if (tokens <= 0) return "0";
        if (tokens < 1_000) return tokens.ToString(CultureInfo.InvariantCulture);

        if (tokens < 1_000_000)
        {
            var thousands = tokens / 1_000d;
            // Two significant-ish digits under 10k, none above: "9.4k", "127k".
            return thousands < 10
                ? thousands.ToString("0.#", CultureInfo.InvariantCulture) + "k"
                : Math.Round(thousands).ToString("0", CultureInfo.InvariantCulture) + "k";
        }

        var millions = tokens / 1_000_000d;
        return millions < 10
            ? millions.ToString("0.##", CultureInfo.InvariantCulture) + "M"
            : Math.Round(millions).ToString("0", CultureInfo.InvariantCulture) + "M";
    }

    /// <summary>Whole percent: "13%". The CLI reports whole numbers too.</summary>
    public static string Percent(double percent) =>
        Math.Round(percent).ToString("0", CultureInfo.InvariantCulture) + "%";

    /// <summary>
    /// Local time, with the day added once the reset is more than a day out:
    /// "at 11:49", or "Sat 16:00" for the weekly window.
    /// </summary>
    public static string ResetTime(DateTimeOffset resetsAt, DateTimeOffset now)
    {
        // Rounded to the minute: the CLI reports one window at 14:59:59 and
        // the other at 15:00:00, and "14:59" next to "15:00" reads as two times.
        var local = resetsAt.ToLocalTime().AddSeconds(30);
        local = local.AddTicks(-(local.Ticks % TimeSpan.TicksPerMinute));
        var format = local - now > TimeSpan.FromHours(24) ? "ddd HH:mm" : "'at' HH:mm";
        return local.ToString(format, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The tilde marks the budget as the estimate it is. The count beside it is
    /// measured, so it goes without.
    /// </summary>
    public static string Budget(long used, long budget) =>
        budget > 0
            ? $"{Tokens(used)} / ~{Tokens(budget)}"
            : Tokens(used);
}
