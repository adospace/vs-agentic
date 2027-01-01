using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace VsAgentic.SessionMonitor;

/// <summary>
/// Notices a switch to another virtual desktop and moves a window there.
/// </summary>
/// <remarks>
/// Windows has a documented call that moves a window of the own process, but
/// none that tells the current desktop. That comes from a value Explorer keeps
/// in the registry, which is undocumented. Without it the window stays on the
/// desktop it was opened on, and everything else works.
/// </remarks>
internal static class VirtualDesktops
{
    private const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops";
    private const int REG_NOTIFY_CHANGE_LAST_SET = 4;

    private static IVirtualDesktopManager? _manager;

    /// <summary>
    /// Calls <paramref name="switched"/> on a background thread after every
    /// change of the current desktop, for as long as the process runs.
    /// </summary>
    public static void Watch(Action switched)
    {
        new Thread(() =>
        {
            try
            {
                WatchLoop(switched);
            }
            catch (Exception ex)
            {
                MonitorLog.Write("Could not watch the virtual desktops; the window stays on its desktop", ex);
            }
        })
        { IsBackground = true, Name = "Virtual desktops" }.Start();
    }

    private static void WatchLoop(Action switched)
    {
        using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
        if (key is null)
        {
            MonitorLog.Write("Windows does not tell the current virtual desktop; the window stays on its desktop");
            return;
        }

        using var changed = new AutoResetEvent(false);
        var last = ReadCurrent(key);
        while (true)
        {
            // Asked for before the read, so no change falls in between.
            var error = RegNotifyChangeKeyValue(
                key.Handle, false, REG_NOTIFY_CHANGE_LAST_SET, changed.SafeWaitHandle, true);
            if (error != 0) throw new System.ComponentModel.Win32Exception(error);

            var current = ReadCurrent(key);
            if (current != last)
            {
                last = current;
                switched();
            }
            changed.WaitOne();
        }
    }

    /// <summary>Moves a window of this process to the current desktop, if it is on another one.</summary>
    public static void MoveToCurrent(IntPtr window)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
            if (key is null || ReadCurrent(key) is not { } desktop) return;

            _manager ??= (IVirtualDesktopManager)Activator.CreateInstance(
                Type.GetTypeFromCLSID(new Guid("aa509086-5ca9-4c25-8f95-589d3c07b48a"))!)!;
            if (_manager.GetWindowDesktopId(window, out var own) == 0
                && (own == desktop || own == Guid.Empty)) return; // empty: on no desktop, so shown on all

            var result = _manager.MoveWindowToDesktop(window, ref desktop);
            if (result != 0)
            {
                // The manager stops working when Explorer restarts. The next
                // switch tries with a new one.
                _manager = null;
                MonitorLog.Write($"Could not move the window to the current desktop, 0x{result:X8}");
            }
        }
        catch (Exception ex)
        {
            _manager = null;
            MonitorLog.Write("Could not move the window to the current desktop", ex);
        }
    }

    private static Guid? ReadCurrent(RegistryKey key) =>
        key.GetValue("CurrentVirtualDesktop") is byte[] { Length: 16 } bytes ? new Guid(bytes) : null;

    [DllImport("advapi32.dll")]
    private static extern int RegNotifyChangeKeyValue(
        SafeRegistryHandle key, bool watchSubtree, int filter, SafeWaitHandle changed, bool asynchronous);

    [ComImport, Guid("a5cd92ff-29be-454c-8d04-d82879fb3f1b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVirtualDesktopManager
    {
        [PreserveSig] int IsWindowOnCurrentVirtualDesktop(IntPtr window, out int onCurrent);
        [PreserveSig] int GetWindowDesktopId(IntPtr window, out Guid desktop);
        [PreserveSig] int MoveWindowToDesktop(IntPtr window, ref Guid desktop);
    }
}
