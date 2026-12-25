using System;

namespace VsAgentic.SessionMonitor;

/// <summary>A rectangle on the screen, in physical pixels.</summary>
internal readonly record struct PixelRect(int Left, int Top, int Width, int Height)
{
    public int Right => Left + Width;
    public int Bottom => Top + Height;
}

/// <summary>Where the window goes when its size or its screen changes.</summary>
internal static class WindowPlacement
{
    /// <summary>
    /// Gives the window a new size. The edges nearer to the edge of the screen
    /// stay where they are, so a strip in the bottom right corner opens up and
    /// to the left, and folds back into the corner.
    /// </summary>
    public static PixelRect Resize(PixelRect window, int width, int height, PixelRect workArea)
    {
        var nearRight = window.Left - workArea.Left > workArea.Right - window.Right;
        var nearBottom = window.Top - workArea.Top > workArea.Bottom - window.Bottom;
        return KeepInside(
            new PixelRect(
                nearRight ? window.Right - width : window.Left,
                nearBottom ? window.Bottom - height : window.Top,
                width, height),
            workArea);
    }

    /// <summary>
    /// Moves the window so that all of it is on the screen, and makes it
    /// smaller when it does not fit. A saved position can be on a screen that
    /// is no longer connected.
    /// </summary>
    public static PixelRect KeepInside(PixelRect window, PixelRect workArea)
    {
        var width = Math.Min(window.Width, workArea.Width);
        var height = Math.Min(window.Height, workArea.Height);
        return new PixelRect(
            Math.Max(workArea.Left, Math.Min(window.Left, workArea.Right - width)),
            Math.Max(workArea.Top, Math.Min(window.Top, workArea.Bottom - height)),
            width, height);
    }
}
