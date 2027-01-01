using System.Runtime.InteropServices;
using System.Windows;

namespace VsAgentic.SessionMonitor;

internal static class Program
{
    private const int ASFW_ANY = -1;

    /// <summary>
    /// Started by Visual Studio with the root suffix it runs under, or with no
    /// argument. There is one window per suffix; a second start shows the
    /// window that is already open.
    /// </summary>
    [STAThread]
    private static void Main(string[] args)
    {
        var rootSuffix = args.Length > 0 ? args[0] : string.Empty;
        var name = "VsAgentic.SessionMonitor." + rootSuffix;

        EventWaitHandle show;
        Mutex single;
        bool isFirst;
        try
        {
            // The event first: whoever loses the mutex signals an event the
            // other one sees, also when both start at the same moment.
            show = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Show");
            single = new Mutex(true, name, out isFirst);
        }
        catch (UnauthorizedAccessException ex)
        {
            // The open window belongs to a Visual Studio that runs as administrator.
            MonitorLog.Write("The window that is open runs with other rights", ex);
            return;
        }

        if (!isFirst)
        {
            // This process was started by the click, so it may choose who
            // comes to the front. The open window could not do it alone.
            AllowSetForegroundWindow(ASFW_ANY);
            show.Set();
            return;
        }

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            MonitorLog.Write("Unhandled error", e.ExceptionObject as Exception);

        var app = new Application();
        var window = new MonitorWindow(rootSuffix);
        ThreadPool.RegisterWaitForSingleObject(
            show,
            (_, _) => app.Dispatcher.BeginInvoke(new Action(window.ShowToUser)),
            null, Timeout.Infinite, executeOnlyOnce: false);
        app.Run(window);

        GC.KeepAlive(single);
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);
}
