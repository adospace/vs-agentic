using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;

namespace VsAgentic.VSExtension.ExternalAgents;

/// <summary>
/// One question with Allow and Deny in a small window above all others, on the
/// screen the user works on: they are in the agent's window, and Visual Studio
/// may be behind it. The window does not take the focus, so keys typed for the
/// agent cannot answer it. Closing the window counts as Deny.
/// </summary>
internal sealed class ExternalAgentQuestion : DialogWindow
{
    // A click meant for the window underneath must not answer the question.
    private static readonly TimeSpan ClickDelay = TimeSpan.FromMilliseconds(600);

    private readonly TaskCompletionSource<bool> _answer =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly IntPtr _previousWindow = GetForegroundWindow();
    private bool _isPlaced;

    private ExternalAgentQuestion(string question, string details)
    {
        Title = "VsAgentic";
        Width = 480;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        // No owner: an owned window is hidden while Visual Studio is minimized.
        Topmost = true;
        ShowActivated = false;
        ShowInTaskbar = false;
        HasMinimizeButton = false;
        HasMaximizeButton = false;
        SetResourceReference(BackgroundProperty, EnvironmentColors.ToolWindowBackgroundBrushKey);

        var heading = MakeText(question);
        heading.FontWeight = FontWeights.SemiBold;
        heading.FontSize = 15;
        heading.Margin = new Thickness(0, 0, 0, 10);

        var allow = MakeButton("_Allow", true);
        var deny = MakeButton("_Deny", false);
        deny.IsCancel = true;
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0),
            IsEnabled = false,
        };
        buttons.Children.Add(allow);
        buttons.Children.Add(deny);

        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(heading);
        root.Children.Add(MakeText(details));
        root.Children.Add(buttons);
        Content = root;

        // Moving to a screen with another scale changes the size, so the
        // window is centered again until the user sees it.
        SourceInitialized += (_, _) => Center();
        SizeChanged += (_, _) => { if (!_isPlaced) Center(); };
        ContentRendered += (_, _) =>
        {
            Center();
            _isPlaced = true;
            var timer = new DispatcherTimer { Interval = ClickDelay };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                buttons.IsEnabled = true;
                // For the user who activates the window: Enter then denies.
                FocusManager.SetFocusedElement(this, deny);
            };
            timer.Start();
        };
        Closed += (_, _) => _answer.TrySetResult(false);
    }

    /// <summary>
    /// Shows the question and waits for the answer. The window closes when the
    /// token is cancelled.
    /// </summary>
    public static async Task<bool> AskAsync(string question, string details, CancellationToken cancellationToken)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

        var window = new ExternalAgentQuestion(question, details);
        try
        {
            window.Show();
            using (cancellationToken.Register(() => window._answer.TrySetCanceled()))
                return await window._answer.Task;
        }
        finally
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            // Does nothing when the user already closed the window.
            window.Close();
        }
    }

    private void Answer(bool allowed)
    {
        _answer.TrySetResult(allowed);
        // Back to the agent. Otherwise Windows may bring Visual Studio forward.
        if (IsActive && _previousWindow != IntPtr.Zero) SetForegroundWindow(_previousWindow);
        Close();
    }

    private Button MakeButton(string label, bool allowed)
    {
        var button = new Button
        {
            Content = label,
            MinWidth = 96,
            MinHeight = 28,
            Margin = new Thickness(8, 0, 0, 0),
        };
        button.SetResourceReference(StyleProperty, VsResourceKeys.ThemedDialogButtonStyleKey);
        button.Click += (_, _) => Answer(allowed);
        return button;
    }

    private static TextBlock MakeText(string text)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        block.SetResourceReference(TextBlock.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
        return block;
    }

    /// <summary>Centers the window on the screen of the window the user works in.</summary>
    private void Center()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(MonitorFromWindow(_previousWindow, MONITOR_DEFAULTTOPRIMARY), ref info)
            || !GetWindowRect(hwnd, out var rect))
            return;

        var work = info.rcWork;
        SetWindowPos(
            hwnd, IntPtr.Zero,
            work.Left + (work.Right - work.Left - (rect.Right - rect.Left)) / 2,
            work.Top + (work.Bottom - work.Top - (rect.Bottom - rect.Top)) / 2,
            0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    private const uint MONITOR_DEFAULTTOPRIMARY = 1;
    private const uint SWP_NOSIZE = 0x1;
    private const uint SWP_NOZORDER = 0x4;
    private const uint SWP_NOACTIVATE = 0x10;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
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
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);
}
