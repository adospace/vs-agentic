namespace VsAgentic.SessionMonitor;

/// <summary>Writes to a daily file beside the logs of the extension.</summary>
internal static class MonitorLog
{
    private static readonly object Gate = new();

    public static void Write(string message, Exception? exception = null)
    {
        try
        {
            var folder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VsAgentic", "logs");
            var now = DateTime.Now;
            lock (Gate)
            {
                Directory.CreateDirectory(folder);
                File.AppendAllText(
                    Path.Combine(folder, $"vsagentic-monitor-{now:yyyyMMdd}.log"),
                    $"{now:HH:mm:ss.fff} {message}{(exception is null ? "" : ": " + exception)}{Environment.NewLine}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Without a log the window still works.
        }
    }
}
