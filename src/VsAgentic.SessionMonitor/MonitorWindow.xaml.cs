using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Win32;
using VsAgentic.Services.LiveSessions;
using VsAgentic.UI.ViewModels;

namespace VsAgentic.SessionMonitor;

/// <summary>
/// The sessions of all open solutions in one small window: the counts alone, or
/// the counts and the list. Stays on top, on every virtual desktop.
/// </summary>
/// <remarks>
/// Its place is kept in physical pixels, because the screens can have different
/// scaling and only pixels mean the same on all of them.
/// </remarks>
internal partial class MonitorWindow : Window
{
    private const double MinFullWidth = 240;
    private const double MinFullHeight = 160;

    private readonly OtherSolutionsViewModel _view = new(includeIdle: true);
    private readonly MonitorHistory _history = new();
    private readonly MonitorLifetime _lifetime = new();
    private readonly InstanceReader _reader;
    private readonly string _settingsPath;
    private readonly MonitorSettings _settings;
    private readonly DispatcherTimer _saveTimer;
    private readonly DispatcherTimer _messageTimer;
    private IReadOnlyList<LiveInstanceState> _instances = Array.Empty<LiveInstanceState>();
    // Those of the last Visual Studio stay when it closes.
    private VisualStudioColors? _visualStudioColors;
    private IntPtr _handle;
    private bool _placed;

    public MonitorWindow(string rootSuffix)
    {
        _settingsPath = MonitorSettings.GetPath(rootSuffix);
        _settings = MonitorSettings.Load(_settingsPath);
        _reader = new InstanceReader(rootSuffix, OnRead);

        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _saveTimer.Tick += (_, _) => Save();
        _messageTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        _messageTimer.Tick += (_, _) => ShowMessage(null);

        InitializeComponent();
        _visualStudioColors = VisualStudioColors.OfLastUsed(_reader.ReadFirst());
        ApplyColors();
        DataContext = _view;
        RecentList.ItemsSource = _history.Events;
        _history.Events.CollectionChanged += (_, _) => ShowRecentHint();
        ShowRecentHint();

        _view.OpenRequested += OpenSession;
        _view.PropertyChanged += (_, e) =>
        {
            // The strip is as wide as its counts.
            if (e.PropertyName == nameof(_view.Summary) && _settings.IsStrip) FitStripLater();
        };
        LocationChanged += (_, _) => RememberPlace();
        SizeChanged += (_, _) => RememberPlace();
        DpiChanged += (_, _) => { if (_settings.IsStrip) FitStripLater(); };
        // Snapped to the top edge; the window has no use for the whole screen.
        StateChanged += (_, _) => { if (WindowState == WindowState.Maximized) WindowState = WindowState.Normal; };
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _handle = new WindowInteropHelper(this).Handle;

        // Round corners on Windows 11; Windows 10 does not know the value.
        var round = 2;
        DwmSetWindowAttribute(_handle, 33, ref round, sizeof(int));

        TaskbarButton.Hide(HwndSource.FromHwnd(_handle));
        ApplyMode();
        ApplyRecent();
        PlaceFirst();
        VirtualDesktops.Watch(() => Dispatcher.BeginInvoke(
            new Action(FollowDesktop)));
        _reader.Start();
    }

    protected override void OnClosed(EventArgs e)
    {
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _reader.Dispose();
        if (_saveTimer.IsEnabled) Save();
        base.OnClosed(e);
    }

    /// <summary>Brings the window to the user who asked for it again.</summary>
    public void ShowToUser()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        FollowDesktop();
        KeepOnScreen();
        Activate();
    }

    // Without a taskbar button the window shows on every desktop by itself. The
    // move is for the case that Windows gave it one again.
    private void FollowDesktop()
    {
        VirtualDesktops.MoveToCurrent(_handle);
        TaskbarButton.Remove(_handle);
    }

    private void OnRead(IReadOnlyList<LiveInstanceState> instances)
    {
        var now = DateTime.UtcNow;
        _instances = instances;
        if (VisualStudioColors.OfLastUsed(instances) is { } colors && colors != _visualStudioColors)
        {
            _visualStudioColors = colors;
            ApplyColors();
        }
        _view.Update(instances, now);
        _history.Update(instances, now);
        if (_lifetime.Update(instances.Count, now)) Close();
    }

    private void OnEventClick(object sender, RoutedEventArgs e)
    {
        var picked = (MonitorEvent)((FrameworkElement)sender).DataContext;
        var instance = _instances.FirstOrDefault(i => i.ProcessId == picked.ProcessId);
        if (instance is null)
        {
            ShowMessage($"The Visual Studio window of {picked.SolutionName} is closed.");
            return;
        }
        if (instance.Sessions.All(s => s.Id != picked.SessionId))
        {
            ShowMessage("This session is no longer open.");
            return;
        }
        OpenSession(new LiveSessionRow
        {
            ProcessId = instance.ProcessId,
            WindowHandle = instance.WindowHandle,
            SessionId = picked.SessionId,
            SolutionName = picked.SolutionName
        });
    }

    private void OpenSession(LiveSessionRow row)
    {
        ShowMessage(null);

        // First, and from here: this process is in front because of the click,
        // so Windows lets it choose the next window. Visual Studio could not.
        if (!InstanceWindow.BringToFront(row.WindowHandle, row.ProcessId))
        {
            MonitorLog.Write($"Could not bring the window of process {row.ProcessId} to the front");
            ShowMessage($"Could not switch to the Visual Studio window of {row.SolutionName}.");
        }

        _ = AskToOpenAsync(row);
    }

    private async Task AskToOpenAsync(LiveSessionRow row)
    {
        try
        {
            var result = await Task.Run(() => OpenSessionRequest.SendAsync(
                row.ProcessId, row.SessionId, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10)));
            // When it is no longer open, Visual Studio says so itself.
            if (result != OpenSessionResult.Failed) return;
            MonitorLog.Write($"Process {row.ProcessId} could not open the session");
        }
        catch (Exception ex)
        {
            MonitorLog.Write($"Process {row.ProcessId} did not open the session", ex);
        }
        ShowMessage($"Could not open the session in {row.SolutionName}.");
    }

    private void ShowMessage(string? text)
    {
        _messageTimer.Stop();
        MessageText.Text = text ?? string.Empty;
        MessageText.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        if (text is not null) _messageTimer.Start();
    }

    // ---- colors ----

    private void OnColorsClick(object sender, RoutedEventArgs e)
    {
        _settings.Colors = (MonitorColors)((FrameworkElement)sender).Tag;
        ApplyColors();
        Save();
    }

    private void ApplyColors()
    {
        MonitorTheme.Apply(Resources, _settings.Colors, _visualStudioColors);
        // The menu is a window of its own and does not find the colors here.
        MonitorTheme.Apply(ColorsMenu.Resources, _settings.Colors, _visualStudioColors);
        foreach (MenuItem item in ColorsMenu.Items) item.IsChecked = (MonitorColors)item.Tag == _settings.Colors;
    }

    // ---- size and place ----

    private void OnHeaderMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) ToggleMode();
        else if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void OnSizeClick(object sender, RoutedEventArgs e) => ToggleMode();

    private void OnRecentClick(object sender, RoutedEventArgs e)
    {
        _settings.ShowRecent = !_settings.ShowRecent;
        ApplyRecent();
        RememberPlace();
    }

    private void ApplyRecent()
    {
        var show = _settings.ShowRecent;
        RecentBody.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        RecentRow.Height = show ? new GridLength(2, GridUnitType.Star) : GridLength.Auto;
        RecentGlyph.Data = Geometry.Parse(show ? "M1,3 L5,7 L9,3" : "M3,1 L7,5 L3,9");
        AutomationProperties.SetHelpText(RecentButton, show ? "Hide the recent events" : "Show the recent events");
    }

    private void ShowRecentHint() =>
        RecentHint.Visibility = _history.Events.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void ToggleMode()
    {
        _placed = false;
        _settings.IsStrip = !_settings.IsStrip;
        ApplyMode();
        SetSize();
        _placed = true;
        RememberPlace();
    }

    private void ApplyMode()
    {
        var strip = _settings.IsStrip;
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 0,
            CornerRadius = new CornerRadius(0),
            GlassFrameThickness = new Thickness(0),
            ResizeBorderThickness = new Thickness(strip ? 0 : 5)
        });
        // Without a resize frame Windows allows the strip to be this low.
        ResizeMode = strip ? ResizeMode.CanMinimize : ResizeMode.CanResize;
        MinWidth = strip ? 0 : MinFullWidth;
        MinHeight = strip ? 0 : MinFullHeight;

        // The strip has no second line; its counts are beside the name.
        TitleText.Text = strip ? "VsAgentic" : "VsAgentic Monitor";
        StripCounts.Visibility = strip ? Visibility.Visible : Visibility.Collapsed;
        FullCounts.Visibility = strip ? Visibility.Collapsed : Visibility.Visible;

        SizeGlyph.Data = Geometry.Parse(strip ? "M1,3 L5,7 L9,3" : "M1,7 L5,3 L9,7");
        var name = strip ? "Show the sessions" : "Show only the counts";
        SizeButton.ToolTip = name;
        AutomationProperties.SetName(SizeButton, name);
    }

    private void PlaceFirst()
    {
        int left, top;
        if (_settings is { Left: { } savedLeft, Top: { } savedTop })
        {
            (left, top) = (savedLeft, savedTop);
        }
        else
        {
            // Top right of the main screen, away from its edges.
            var area = GetWorkArea(IntPtr.Zero);
            var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            var margin = (int)(16 * scale);
            left = area.Right - (int)(_settings.Width * scale) - margin;
            top = area.Top + margin;
        }

        // The move first: the size depends on the scaling of the screen the
        // window lands on.
        SetWindowPos(_handle, IntPtr.Zero, left, top, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        SetSize(keepCorner: true);
        _placed = true;
    }

    private void FitStripLater() => Dispatcher.BeginInvoke(new Action(() =>
    {
        if (_settings.IsStrip && _handle != IntPtr.Zero && WindowState == WindowState.Normal) SetSize();
    }), DispatcherPriority.Loaded);

    /// <summary>Gives the window the size of its mode, on the screen it is on.</summary>
    private void SetSize(bool keepCorner = false)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        double width = _settings.Width, height = _settings.Height;
        if (_settings.IsStrip)
        {
            Header.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            // One more on each side for the border around the window, and two
            // because a text that fits exactly is trimmed after rounding.
            width = Header.DesiredSize.Width + 4;
            height = Header.DesiredSize.Height + 2;
            Header.InvalidateMeasure();
        }

        var now = GetBounds();
        var area = GetWorkArea(_handle);
        var pixelWidth = (int)Math.Ceiling(width * dpi.DpiScaleX);
        var pixelHeight = (int)Math.Ceiling(height * dpi.DpiScaleY);
        Place(keepCorner
            ? WindowPlacement.KeepInside(new PixelRect(now.Left, now.Top, pixelWidth, pixelHeight), area)
            : WindowPlacement.Resize(now, pixelWidth, pixelHeight, area));
    }

    private void KeepOnScreen()
    {
        if (WindowState == WindowState.Normal)
            Place(WindowPlacement.KeepInside(GetBounds(), GetWorkArea(_handle)));
    }

    private void RememberPlace()
    {
        if (!_placed || WindowState != WindowState.Normal) return;

        var bounds = GetBounds();
        _settings.Left = bounds.Left;
        _settings.Top = bounds.Top;
        if (!_settings.IsStrip)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            _settings.Width = bounds.Width / dpi.DpiScaleX;
            _settings.Height = bounds.Height / dpi.DpiScaleY;
        }

        // Dragging changes the place many times a second.
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void Save()
    {
        _saveTimer.Stop();
        try
        {
            _settings.Save(_settingsPath);
        }
        catch (Exception ex)
        {
            MonitorLog.Write("Could not save the settings of the window", ex);
        }
    }

    // ---- Windows ----

    // Both events can come on another thread.
    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e) =>
        Dispatcher.BeginInvoke(new Action(ApplyColors));

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(new Action(KeepOnScreen));

    private PixelRect GetBounds()
    {
        GetWindowRect(_handle, out var r);
        return r.ToPixelRect();
    }

    private void Place(PixelRect to) =>
        SetWindowPos(_handle, IntPtr.Zero, to.Left, to.Top, to.Width, to.Height, SWP_NOZORDER | SWP_NOACTIVATE);

    /// <summary>The screen a window is on or nearest to, without the taskbar; the main one for zero.</summary>
    private static PixelRect GetWorkArea(IntPtr window)
    {
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfo(
            MonitorFromWindow(window, window == IntPtr.Zero ? MONITOR_DEFAULTTOPRIMARY : MONITOR_DEFAULTTONEAREST),
            ref info);
        return info.rcWork.ToPixelRect();
    }

    private const uint MONITOR_DEFAULTTOPRIMARY = 1;
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const uint SWP_NOSIZE = 0x1;
    private const uint SWP_NOZORDER = 0x4;
    private const uint SWP_NOACTIVATE = 0x10;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
        public readonly PixelRect ToPixelRect() => new(Left, Top, Right - Left, Bottom - Top);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr window, out RECT rect);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(
        IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
