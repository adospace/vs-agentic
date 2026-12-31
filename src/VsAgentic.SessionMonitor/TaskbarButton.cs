using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace VsAgentic.SessionMonitor;

/// <summary>Keeps a window off the taskbar.</summary>
/// <remarks>
/// Without its button the window belongs to no virtual desktop, and Windows shows
/// it on all of them. A tool window has no button either, but Windows hides it
/// on the other desktops.
/// </remarks>
internal static class TaskbarButton
{
    /// <summary>Removes the button of the window now and each time Windows makes a new one.</summary>
    public static void Hide(HwndSource window)
    {
        // Sent to the window when its button is made: at the start, and again
        // when Explorer restarts.
        var created = RegisterWindowMessage("TaskbarButtonCreated");
        window.AddHook((IntPtr handle, int message, IntPtr _, IntPtr _, ref bool _) =>
        {
            if (message == created) Remove(handle);
            return IntPtr.Zero;
        });
        Remove(window.Handle);
    }

    public static void Remove(IntPtr window)
    {
        try
        {
            var list = (ITaskbarList)Activator.CreateInstance(
                Type.GetTypeFromCLSID(new Guid("56FDF344-FD6D-11d0-958A-006097C9A090"))!)!;
            list.HrInit();
            list.DeleteTab(window);
            Marshal.ReleaseComObject(list);
        }
        catch (Exception ex)
        {
            MonitorLog.Write("Could not remove the taskbar button", ex);
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegisterWindowMessage(string name);

    [ComImport, Guid("56FDF342-FD6D-11d0-958A-006097C9A090"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList
    {
        void HrInit();
        void AddTab(IntPtr window);
        void DeleteTab(IntPtr window);
        void ActivateTab(IntPtr window);
        void SetActiveAlt(IntPtr window);
    }
}
