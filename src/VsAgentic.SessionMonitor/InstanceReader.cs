using System.Windows.Threading;
using VsAgentic.Services.LiveSessions;

namespace VsAgentic.SessionMonitor;

/// <summary>
/// Reads the state of the Visual Studio instances when one of their files
/// changes, and every 20 seconds so the times in the rows move on.
/// </summary>
/// <remarks>All members run on the UI thread; the files are read on another one.</remarks>
internal sealed class InstanceReader : IDisposable
{
    private readonly LiveSessionRegistry _registry = new();
    private readonly string _rootSuffix;
    private readonly Action<IReadOnlyList<LiveInstanceState>> _onRead;
    private readonly int _processId;
    private readonly DispatcherTimer _changeTimer;
    private readonly DispatcherTimer _refreshTimer;
    private FileSystemWatcher? _watcher;
    private bool _reading;
    private bool _readAgain;
    private bool _disposed;

    public InstanceReader(string rootSuffix, Action<IReadOnlyList<LiveInstanceState>> onRead)
    {
        _rootSuffix = rootSuffix;
        _onRead = onRead;
        using (var process = System.Diagnostics.Process.GetCurrentProcess()) _processId = process.Id;

        // Several files can change at once. One read covers them all.
        _changeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _changeTimer.Tick += (_, _) => { _changeTimer.Stop(); ReadNow(); };

        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        _refreshTimer.Tick += (_, _) => { StartWatcher(); ReadNow(); };
    }

    /// <summary>
    /// Reads the instances at once, for the colors the window opens with. The
    /// window would otherwise open in other colors and change them.
    /// </summary>
    public IReadOnlyList<LiveInstanceState> ReadFirst() => _registry.ReadOthers(_processId, _rootSuffix);

    public void Start()
    {
        StartWatcher();
        _refreshTimer.Start();
        ReadNow();
    }

    private void StartWatcher()
    {
        if (_watcher is not null) return;
        try
        {
            Directory.CreateDirectory(_registry.Folder);
            var watcher = new FileSystemWatcher(_registry.Folder, "*.json")
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size
            };
            var dispatcher = Dispatcher.CurrentDispatcher;
            void Changed() => dispatcher.BeginInvoke(new Action(() =>
            {
                // Not restarted while it runs: changes that keep coming would
                // put the read off again and again.
                if (!_disposed && !_changeTimer.IsEnabled) _changeTimer.Start();
            }));
            watcher.Created += (_, _) => Changed();
            watcher.Changed += (_, _) => Changed();
            watcher.Deleted += (_, _) => Changed();
            watcher.Renamed += (_, _) => Changed();
            watcher.Error += (_, e) => dispatcher.BeginInvoke(new Action(() =>
            {
                MonitorLog.Write("The watch on the live sessions folder ended", e.GetException());
                watcher.Dispose();
                if (_watcher == watcher) _watcher = null; // the next refresh starts a new one
            }));
            _watcher = watcher;
            watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex)
        {
            _watcher?.Dispose();
            _watcher = null;
            MonitorLog.Write("Could not watch the live sessions folder", ex);
        }
    }

    private async void ReadNow()
    {
        if (_reading)
        {
            _readAgain = true;
            return;
        }

        _reading = true;
        try
        {
            do
            {
                _readAgain = false;
                var instances = await Task.Run(() => _registry.ReadOthers(_processId, _rootSuffix));
                if (_disposed) return;
                _onRead(instances);
            }
            while (_readAgain && !_disposed);
        }
        catch (Exception ex)
        {
            MonitorLog.Write("Could not read the live sessions", ex);
        }
        finally
        {
            _reading = false;
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _changeTimer.Stop();
        _refreshTimer.Stop();
        _watcher?.Dispose();
    }
}
