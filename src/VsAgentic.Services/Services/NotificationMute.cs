using System.Globalization;
using System.IO;

namespace VsAgentic.Services.Services;

/// <summary>
/// Silences the spoken and the Windows notifications for an hour. The end time
/// is kept in a file, so it applies to every open Visual Studio at once and
/// lasts through a restart. The notification settings are not changed.
/// </summary>
public sealed class NotificationMute
{
    public static readonly TimeSpan Duration = TimeSpan.FromHours(1);

    private readonly string _path;

    public NotificationMute(string? path = null) =>
        _path = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VsAgentic", "muted-until.txt");

    /// <summary>When the mute ends, in UTC, or null when nothing is muted.</summary>
    public DateTime? GetEnd(DateTime utcNow)
    {
        string text;
        try
        {
            if (!File.Exists(_path)) return null;
            text = File.ReadAllText(_path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An unreadable file must not hold notifications back.
            return null;
        }

        if (!DateTime.TryParseExact(text.Trim(), "o", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var end)
            || end.Kind != DateTimeKind.Utc)
        {
            return null;
        }

        // Further away than a mute lasts: the clock was set back since.
        return end > utcNow && end - utcNow <= Duration ? end : null;
    }

    /// <summary>Starts a mute that ends an hour from now. Throws when the file cannot be written.</summary>
    public void Start(DateTime utcNow)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path, (utcNow + Duration).ToString("o", CultureInfo.InvariantCulture));
    }

    /// <summary>Ends the mute. Throws when the file cannot be deleted.</summary>
    public void Stop()
    {
        if (File.Exists(_path)) File.Delete(_path);
    }
}
