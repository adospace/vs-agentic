using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace VsAgentic.SessionMonitor;

/// <summary>
/// The colors of the window. They follow the theme of the Visual Studio used
/// last, unless the user picked the light or dark setting of Windows or one of
/// the two.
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

    /// <param name="visualStudio">The colors of the Visual Studio used last, when they are known.</param>
    public static void Apply(ResourceDictionary resources, MonitorColors colors, VisualStudioColors? visualStudio)
    {
        var values = GetValues(colors, visualStudio);
        for (var i = 0; i < Keys.Length; i++)
        {
            var brush = new SolidColorBrush(GetColor(i, values));
            brush.Freeze();
            resources[Keys[i]] = brush;
        }
    }

    private static Color GetColor(int index, Rgb[] values)
    {
        // A contrast theme sets the colors itself. The shapes of the icons and
        // the frame around a button carry the meaning there.
        if (SystemParameters.HighContrast)
            return Keys[index] is "WindowBrush" or "HoverBrush" ? SystemColors.WindowColor : SystemColors.WindowTextColor;

        return Color.FromRgb(values[index].R, values[index].G, values[index].B);
    }

    private static Rgb[] GetValues(MonitorColors colors, VisualStudioColors? visualStudio)
    {
        if (colors != MonitorColors.VisualStudio || visualStudio is null)
            return Parse(IsLight(colors) ? Light : Dark);

        // The states keep their own colors, so that they mean the same in
        // every theme.
        var states = Parse(visualStudio.IsLight ? Light : Dark).Skip(5).Select(visualStudio.ReadableHere);
        return [visualStudio.Window, visualStudio.Edge, visualStudio.Text, visualStudio.Muted, visualStudio.Hover, .. states];
    }

    private static Rgb[] Parse(string[] values) => values.Select(v => Rgb.Parse(v)!.Value).ToArray();

    private static bool IsLight(MonitorColors colors)
    {
        if (colors == MonitorColors.Light) return true;
        if (colors == MonitorColors.Dark) return false;

        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is not 0;
    }
}
