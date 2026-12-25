using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace VsAgentic.SessionMonitor;

/// <summary>
/// The colors of the window. They follow the light or dark setting of Windows,
/// not the theme of a Visual Studio, because the window belongs to all of them.
/// </summary>
internal static class MonitorTheme
{
    private static readonly string[] Keys =
        ["WindowBrush", "EdgeBrush", "TextBrush", "MutedBrush", "HoverBrush", "WaitingBrush", "DoneBrush", "WorkingBrush"];

    // In the order of the keys. Text and icons have a contrast of at least 4.5.
    private static readonly string[] Dark =
        ["#1F1F1F", "#555555", "#F0F0F0", "#B8B8B8", "#333333", "#FFB454", "#6CCB5F", "#60B4FF"];

    private static readonly string[] Light =
        ["#FAFAFA", "#C0C0C0", "#1B1B1B", "#595959", "#E8E8E8", "#8F4A00", "#0F7B0F", "#005FB8"];

    public static void Apply(ResourceDictionary resources)
    {
        for (var i = 0; i < Keys.Length; i++)
        {
            var brush = new SolidColorBrush(GetColor(i));
            brush.Freeze();
            resources[Keys[i]] = brush;
        }
    }

    private static Color GetColor(int index)
    {
        // A contrast theme sets the colors itself. The shapes of the icons and
        // the frame around a button carry the meaning there.
        if (SystemParameters.HighContrast)
            return Keys[index] is "WindowBrush" or "HoverBrush" ? SystemColors.WindowColor : SystemColors.WindowTextColor;

        return (Color)ColorConverter.ConvertFromString((IsLight() ? Light : Dark)[index]);
    }

    private static bool IsLight()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is not 0;
    }
}
