using System.Runtime.InteropServices;

namespace VsAgentic.Services.LiveSessions;

/// <summary>The main window of another Visual Studio instance.</summary>
public static class InstanceWindow
{
    private const int SW_RESTORE = 9;

    /// <summary>
    /// Brings the main window of another Visual Studio to the front, restoring
    /// it if it is minimized. Windows switches to its virtual desktop. Works
    /// only while this process is in front, so call it straight from the click.
    /// </summary>
    /// <returns>False when the window is gone or Windows refused.</returns>
    public static bool BringToFront(long windowHandle, int processId)
    {
        var hwnd = new IntPtr(windowHandle);

        // Windows reuses handles, so the window may be another program's by now.
        if (GetWindowThreadProcessId(hwnd, out var owner) == 0 || owner != (uint)processId) return false;

        // Async: an instance that hangs must not hang this one.
        if (IsIconic(hwnd)) ShowWindowAsync(hwnd, SW_RESTORE);
        return SetForegroundWindow(hwnd);
    }

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);
}
