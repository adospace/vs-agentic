using System.Globalization;

namespace VsAgentic.Services.Abstractions;

/// <summary>
/// When a message was sent, in local time and in the format set in Windows.
/// The chat page cannot format it: its own locale is the browser's.
/// </summary>
public sealed class MessageTime
{
    /// <summary>The local day as yyyy-MM-dd, which the page compares with today.</summary>
    public string Day { get; private set; } = "";

    public string Time { get; private set; } = "";

    public string Date { get; private set; } = "";

    /// <summary>The long date and the time, for the tooltip.</summary>
    public string Full { get; private set; } = "";

    /// <summary>Null when the message was stored without a time.</summary>
    public static MessageTime? From(DateTime utc, CultureInfo? culture = null)
    {
        if (utc == default) return null;

        culture ??= CultureInfo.CurrentCulture;
        var local = utc.ToLocalTime();
        return new MessageTime
        {
            Day = local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            Time = local.ToString("t", culture),
            Date = local.ToString("d", culture),
            Full = local.ToString("D", culture) + " " + local.ToString("t", culture)
        };
    }
}
