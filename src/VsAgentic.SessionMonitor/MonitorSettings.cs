using System;
using System.IO;
using System.Text.Json;

namespace VsAgentic.SessionMonitor;

/// <summary>The colors the user picked. The numbers are in the settings file.</summary>
internal enum MonitorColors
{
    /// <summary>The theme of the Visual Studio used last.</summary>
    VisualStudio = 0,

    /// <summary>Light or dark as Windows says.</summary>
    Windows = 1,
    Light = 2,
    Dark = 3
}

/// <summary>What the window remembers between runs.</summary>
internal sealed class MonitorSettings
{
    public const double DefaultWidth = 360;
    public const double DefaultHeight = 400;

    /// <summary>The top left corner in physical pixels; null before the first run.</summary>
    public int? Left { get; set; }
    public int? Top { get; set; }

    /// <summary>The size of the full view, in device-independent units.</summary>
    public double Width { get; set; } = DefaultWidth;
    public double Height { get; set; } = DefaultHeight;

    /// <summary>Whether only the counts show.</summary>
    public bool IsStrip { get; set; }

    /// <summary>Whether the last events show under the sessions.</summary>
    public bool ShowRecent { get; set; } = true;

    public MonitorColors Colors { get; set; }

    public static string GetPath(string rootSuffix) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "VsAgentic", $"monitor{rootSuffix}.json");

    /// <summary>The saved settings, or the defaults when there are none that can be used.</summary>
    public static MonitorSettings Load(string path)
    {
        try
        {
            if (File.Exists(path)
                && JsonSerializer.Deserialize<MonitorSettings>(File.ReadAllText(path)) is { } settings)
            {
                if (!(settings.Width > 0)) settings.Width = DefaultWidth;
                if (!(settings.Height > 0)) settings.Height = DefaultHeight;
                return settings;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // The window opens at its default place.
        }
        return new MonitorSettings();
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(this));
    }
}
