using System;
using VsAgentic.Services.Abstractions;
using Xunit;

namespace VsAgentic.Services.Tests;

/// <summary>
/// The text of the usage panel and the readings (<see cref="UsagePanelText"/>).
/// </summary>
public class UsagePanelTextTests
{
    // Times are built in local time, as the panel shows them.
    private static readonly DateTimeOffset Now = new(new DateTime(2026, 11, 25, 10, 0, 0, DateTimeKind.Local));

    private static PlanLimitWindow Window(string name, double percent, DateTimeOffset? resetsAt = null) =>
        new(name, percent, resetsAt);

    // ---- limit rows

    [Fact]
    public void No_limits_and_no_budget_give_no_rows()
    {
        Assert.Empty(UsagePanelText.LimitRows(SessionUsage.Empty, Now));
        Assert.Equal("", UsagePanelText.LimitsNote(SessionUsage.Empty));
    }

    [Fact]
    public void Reported_limits_give_rows_with_a_bar_and_the_reset_time()
    {
        var usage = SessionUsage.Empty with
        {
            ShortWindowLimit = Window("5h", 13, Now.AddHours(2)),
            LongWindowLimit = Window("7d", 85.4, Now.AddDays(3)),
        };

        var rows = UsagePanelText.LimitRows(usage, Now);

        Assert.Equal(2, rows.Count);
        Assert.Equal("5-hour limit", rows[0].Title);
        Assert.Equal("13%", rows[0].Value);
        Assert.Equal("Resets at 12:00", rows[0].Detail);
        Assert.True(rows[0].ShowBar);
        Assert.Equal(UsageLevel.Normal, rows[0].Level);

        Assert.Equal("Weekly · all models", rows[1].Title);
        Assert.Equal("85%", rows[1].Value);
        Assert.Equal("Resets " + Now.AddDays(3).ToString("ddd", System.Globalization.CultureInfo.InvariantCulture) + " 10:00", rows[1].Detail);
        Assert.Equal(SessionUsage.LevelOf(0.854), rows[1].Level);
        Assert.Null(rows[1].Why);

        Assert.Equal("Limits are reported by Claude Code for your account, so they include use outside VsAgentic.",
            UsagePanelText.LimitsNote(usage));
    }

    [Fact]
    public void A_limit_without_a_reset_time_has_no_detail() =>
        Assert.Equal("", UsagePanelText.LimitRows(
            SessionUsage.Empty with { ShortWindowLimit = Window("5h", 1) }, Now)[0].Detail);

    [Fact]
    public void A_window_reported_without_the_other_shows_Not_reported_with_the_reason()
    {
        var usage = SessionUsage.Empty with
        {
            LongWindowLimit = Window("7d", 40),
            ShortWindowBudget = 1_000_000,
            ShortWindowTokens = 5_000,
        };

        var rows = UsagePanelText.LimitRows(usage, Now);

        var shortRow = rows[0];
        Assert.Equal("5-hour limit", shortRow.Title);
        Assert.Equal("Not reported", shortRow.Detail);
        Assert.Equal("—", shortRow.Value);
        Assert.False(shortRow.ShowBar);
        Assert.Contains("no 5-hour reading", shortRow.Why);
        Assert.Contains("not active, or has just reset", shortRow.Why);

        // The estimate means nothing once the account has plan limits.
        Assert.DoesNotContain("estimate", UsagePanelText.LimitsNote(usage));
    }

    [Fact]
    public void The_weekly_window_not_reported_names_the_weekly_window()
    {
        var rows = UsagePanelText.LimitRows(SessionUsage.Empty with { ShortWindowLimit = Window("5h", 10) }, Now);
        Assert.Equal("Weekly · all models", rows[1].Title);
        Assert.Contains("no weekly reading", rows[1].Why);
    }

    [Fact]
    public void Without_reported_limits_the_budget_gives_estimate_rows_without_a_bar()
    {
        var usage = SessionUsage.Empty with
        {
            ShortWindowBudget = 1_000_000,
            ShortWindowTokens = 250_000,
            LongWindowBudget = 10_000_000,
            LongWindowTokens = 1_500_000,
        };

        var rows = UsagePanelText.LimitRows(usage, Now);

        Assert.Equal(new[] { "Last 5 hours", "Last 7 days" }, new[] { rows[0].Title, rows[1].Title });
        Assert.Equal("Estimate", rows[0].Detail);
        Assert.Equal("250k / ~1M", rows[0].Value);
        Assert.Equal("1.5M / ~10M", rows[1].Value);
        Assert.False(rows[0].ShowBar);
        Assert.Equal(0.25, rows[0].Fraction, 3);
        Assert.StartsWith("Rows without a bar are an estimate", UsagePanelText.LimitsNote(usage));
    }

    [Fact]
    public void Model_windows_follow_with_weekly_added_only_when_missing()
    {
        var usage = SessionUsage.Empty with
        {
            LongWindowLimit = Window("7d", 10),
            ShortWindowLimit = Window("5h", 10),
            ModelLimits = new[] { Window("Fable", 50), Window("Opus weekly", 20) },
        };

        var rows = UsagePanelText.LimitRows(usage, Now);

        Assert.Equal(4, rows.Count);
        Assert.Equal("Weekly · Fable", rows[2].Title);
        Assert.Equal("Opus weekly", rows[3].Title);
    }

    [Fact]
    public void Model_windows_alone_count_as_reported() =>
        Assert.StartsWith("Limits are reported",
            UsagePanelText.LimitsNote(SessionUsage.Empty with { ModelLimits = new[] { Window("Fable", 5) } }));

    [Fact]
    public void Both_notes_when_one_window_is_reported_and_the_other_estimated_by_a_budget_only()
    {
        // A model window is reported, the 5h and 7d are not, and a budget is set.
        var usage = SessionUsage.Empty with
        {
            ModelLimits = new[] { Window("Fable", 5) },
            ShortWindowBudget = 1_000,
        };
        var note = UsagePanelText.LimitsNote(usage);
        Assert.Contains("reported by Claude Code", note);
        Assert.Contains("estimate", note);
    }

    // ---- reset time

    [Fact]
    public void A_reset_one_second_before_the_minute_rounds_up() =>
        Assert.Equal("at 15:00", UsagePanelText.ResetTime(new DateTimeOffset(Now.Date.AddHours(14).AddMinutes(59).AddSeconds(59)), Now));

    [Fact]
    public void A_reset_29_seconds_past_the_minute_rounds_down() =>
        Assert.Equal("at 15:00", UsagePanelText.ResetTime(new DateTimeOffset(Now.Date.AddHours(15).AddSeconds(29)), Now));

    [Fact]
    public void A_reset_within_a_day_shows_the_time_and_later_the_day()
    {
        Assert.Equal("at 09:30", UsagePanelText.ResetTime(Now.AddHours(23.5), Now));
        var later = Now.AddHours(25);
        Assert.Equal(later.ToString("ddd", System.Globalization.CultureInfo.InvariantCulture) + " 11:00",
            UsagePanelText.ResetTime(later, Now));
    }

    [Fact]
    public void A_reset_given_in_UTC_is_shown_in_local_time()
    {
        var utc = Now.ToUniversalTime().AddHours(1);
        Assert.Equal("at 11:00", UsagePanelText.ResetTime(utc, Now));
    }

    // ---- summary and formatting

    [Fact]
    public void The_summary_reads_every_limit_with_its_reset_the_context_and_the_cost()
    {
        var usage = SessionUsage.Empty with
        {
            ShortWindowLimit = Window("5h", 13, Now.AddHours(2)),
            LongWindowLimit = Window("7d", 40),
            InputTokens = 1_000,
            OutputTokens = 500,
            CostUsd = 1.234m,
        };
        var context = new UsageLimitRow("Context window", "31k / 1M", "3%", 0.03, UsageLevel.Normal, showBar: true);

        var summary = UsagePanelText.Summary(usage, UsagePanelText.LimitRows(usage, Now), context);

        Assert.Equal(
            "Usage: 5-hour limit, 13%, Resets at 12:00; Weekly · all models, 40%; context 3%, 31k / 1M; session 1.5k tokens, cost $1.23",
            summary);
    }

    [Fact]
    public void The_cost_is_a_dash_before_the_first_reply()
    {
        Assert.Equal("—", UsagePanelText.Cost(SessionUsage.Empty));
        Assert.Equal("$0.05", UsagePanelText.Cost(SessionUsage.Empty with { CostUsd = 0.054m }));
    }

    [Theory]
    [InlineData(0, "0")]
    [InlineData(-5, "0")]
    [InlineData(950, "950")]
    [InlineData(9_400, "9.4k")]
    [InlineData(127_400, "127k")]
    [InlineData(1_234_567, "1.23M")]
    [InlineData(12_600_000, "13M")]
    public void Tokens_are_compact(long tokens, string expected) =>
        Assert.Equal(expected, UsagePanelText.Tokens(tokens));

    [Theory]
    [InlineData(12.4, "12%")]
    [InlineData(12.6, "13%")]
    [InlineData(99.6, "100%")]
    public void Percent_is_whole(double percent, string expected) =>
        Assert.Equal(expected, UsagePanelText.Percent(percent));

    [Fact]
    public void A_budget_gets_a_tilde_and_none_without_one()
    {
        Assert.Equal("5k / ~1M", UsagePanelText.Budget(5_000, 1_000_000));
        Assert.Equal("5k", UsagePanelText.Budget(5_000, 0));
    }
}
