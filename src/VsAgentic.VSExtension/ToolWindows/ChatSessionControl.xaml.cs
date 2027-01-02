using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Ellipse = System.Windows.Shapes.Ellipse;
using System.Windows.Threading;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;
using VsAgentic.Services.Abstractions;
using VsAgentic.Services.Mail;
using VsAgentic.Services.Services;
using VsAgentic.UI.Controls;
using VsAgentic.UI.ViewModels;

namespace VsAgentic.VSExtension.ToolWindows;

public partial class ChatSessionControl : UserControl
{
    private const double InputMinHeight = 36;

    /// <summary>
    /// How many lines the input grows to before it scrolls. About the height
    /// at which the chat caps a long prompt behind "Show more".
    /// </summary>
    private const int InputDefaultLines = 10;

    private bool _isResizing;
    private double _resizeStartScreenY;
    private double _resizeStartHeight;

    // The height the user dragged the box to, or null while it fits its text.
    // The box keeps it until the input is emptied or the grip double-clicked.
    private double? _inputHeldHeight;

    // -1 when no mention is active. Otherwise, the caret position right after
    // the triggering '@' — text from this index up to the caret is the filter.
    private int _mentionStart = -1;
    private List<MentionEntry>? _mentionCache;

    // Commits, the branch and pull requests offered in the same menu. Read
    // again each time it opens; the generation drops answers that come back
    // after a newer read has started.
    private List<MentionEntry> _gitEntries = new();
    private List<MentionEntry> _pullRequestEntries = new();
    private int _gitLoadGeneration;
    private const int MaxCommitEntries = 30;
    private const int MaxPullRequestEntries = 30;
    private const int DefaultCommitEntries = 3;
    private const int DefaultPullRequestEntries = 3;
    private bool _suppressTextChanged;

    public ChatSessionControl()
    {
        // A WPF control: built by the tool window on the UI thread.
        ThreadHelper.ThrowIfNotOnUIThread();
        InitializeComponent();
        InitializeDictationInput();

        // The input grows with its text up to a limit, which also never takes
        // more than half the window, so it follows the window's height. The
        // line height is read off the box once it is laid out, hence the
        // box's own SizeChanged too.
        UpdateInputHeight();
        RootPanel.SizeChanged += (_, _) => UpdateInputHeight();
        RootPanel.SizeChanged += (_, _) => UpdateTestPlanHeight();
        InputTextBox.SizeChanged += (_, _) => UpdateInputHeight();

        // The model panel opens above its button with their right edges in
        // line. The button sits near the right of the status bar, so a panel
        // aligned to its left edge would run past the window. Above or, if
        // there is no room, below.
        ModelPickerPopup.CustomPopupPlacementCallback = PlaceAboveRightAligned;

        // The usage panel opens the same way. It opens with the focus on its
        // first row, so a screen reader reads the rows; Tab goes round them
        // and Escape closes it and gives the focus back to the readings.
        UsagePopup.CustomPopupPlacementCallback = PlaceAboveRightAligned;
        UsageToggle.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && UsageToggle.IsChecked == true)
            {
                UsageToggle.IsChecked = false;
                e.Handled = true;
            }
        };
        UsagePopup.Opened += (_, _) =>
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (UsagePopup.IsOpen && UsagePopup.Child is UIElement panel)
                    panel.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            }));
        UsagePopup.Closed += (_, _) =>
        {
            // Focus left in the closed panel would sit in a hidden window. A
            // click elsewhere has already moved it, and keeps it there.
            if (Keyboard.FocusedElement is not DependencyObject focused || IsInside(focused, UsagePopup.Child))
                UsageToggle.Focus();
        };

        // The panel works from the keyboard: it opens with the focus on the
        // session's model, the arrow keys and Tab move inside it, and Escape
        // closes it. The content is laid out after Opened, hence the post.
        ModelPickerPopup.Opened += (_, _) =>
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(FocusSelectedModelRow));
        ModelPickerPopup.Closed += (_, _) =>
        {
            // Focus left in the closed panel would sit in a hidden window. A
            // click elsewhere has already moved it, and keeps it there.
            if (Keyboard.FocusedElement is not DependencyObject focused || IsInModelPickerPanel(focused))
                ModelPickerToggle.Focus();
        };
        ModelPickerToggle.PreviewKeyDown += ModelPickerToggle_PreviewKeyDown;
    }

    private static CustomPopupPlacement[] PlaceAboveRightAligned(Size popupSize, Size targetSize, Point offset) => new[]
    {
        new CustomPopupPlacement(new Point(targetSize.Width - popupSize.Width, -popupSize.Height), PopupPrimaryAxis.Horizontal),
        new CustomPopupPlacement(new Point(targetSize.Width - popupSize.Width, targetSize.Height), PopupPrimaryAxis.Horizontal),
    };

    // Alt+Down and F4 open the panel, as they open a dropdown list.
    private void ModelPickerToggle_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var altDown = e.Key == Key.System && e.SystemKey == Key.Down;
        if ((altDown || e.Key == Key.F4) && ModelPickerToggle.IsChecked != true)
        {
            ModelPickerToggle.IsChecked = true;
            e.Handled = true;
        }
    }

    private void ModelPickerPanel_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var altUp = e.Key == Key.System && e.SystemKey == Key.Up;
        if (e.Key == Key.Escape || altUp || e.Key == Key.F4)
        {
            ModelPickerToggle.IsChecked = false;
            ModelPickerToggle.Focus();
            e.Handled = true;
        }
    }

    private void FocusSelectedModelRow()
    {
        if (!ModelPickerPopup.IsOpen) return;

        var row = FindDescendants<Button>(ModelPickerPanel)
            .FirstOrDefault(b => b.DataContext is ModelOption { IsSelected: true } && b.IsVisible);
        if (row is not null)
            row.Focus();
        else
            ModelPickerPanel.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    private bool IsInModelPickerPanel(DependencyObject element) => IsInside(element, ModelPickerPanel);

    private static bool IsInside(DependencyObject element, DependencyObject? container)
    {
        for (var node = element; node is not null;
             node = node is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
        {
            if (ReferenceEquals(node, container)) return true;
        }
        return false;
    }

    private void UsagePanel_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            UsageToggle.IsChecked = false;
            UsageToggle.Focus();
            e.Handled = true;
        }
    }

    private static IEnumerable<T> FindDescendants<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in FindDescendants<T>(child)) yield return nested;
        }
    }

    public void Initialize(ChatSessionViewModel viewModel)
    {
        DataContext = viewModel;

        // "/model", "/effort" and "/fast", picked or typed, open the panel.
        viewModel.OpenModelPanel = OpenModelPanel;

        viewModel.MessageAdded += (id, type, data) =>
            _ = ChatWebView.AddMessageAsync(id, type, data);

        viewModel.MessageContentUpdated += (id, content) =>
            _ = ChatWebView.UpdateContentAsync(id, content);

        viewModel.MessageStatusUpdated += (id, status, expanderTitle) =>
            _ = ChatWebView.UpdateStatusAsync(id, status, expanderTitle);

        viewModel.MessageBodySet += (id, body, mode) =>
            _ = ChatWebView.SetBodyAsync(id, body, mode);

        viewModel.MessageImagesSet += (id, images) =>
            _ = ChatWebView.SetImagesAsync(id, images);

        viewModel.MessageBackgroundStateSet += (id, state, summary) =>
            _ = ChatWebView.SetBackgroundStateAsync(id, state, summary);

        viewModel.MessageCanMoveToBackground += (id) =>
            _ = ChatWebView.SetCanMoveToBackgroundAsync(id);

        viewModel.MessageFileChangeSet += (id, summary) =>
            _ = ChatWebView.SetFileChangeAsync(id, summary);

        viewModel.TurnFileDiffGone += (cardId, index) =>
            _ = ChatWebView.DropTurnDiffAsync(cardId, index);

        viewModel.FileDiffRequested += OnFileDiffRequested;

        viewModel.MessageProgressSummarySet += (id, summary) =>
            _ = ChatWebView.SetStepProgressAsync(id, summary);

        viewModel.MessageCompleted += (id) =>
            _ = ChatWebView.CompleteMessageAsync(id);

        viewModel.AllCleared += () =>
            _ = ChatWebView.ClearAllAsync();

        viewModel.MessagesRestored += (messages) =>
            _ = ChatWebView.LoadMessagesAsync(messages);

        viewModel.TurnEnded += () =>
            _ = ChatWebView.EndActivityAsync();

        viewModel.SideQuestionAsked += (id, question) =>
            _ = ChatWebView.ShowSideQuestionAsync(id, question);

        viewModel.SideQuestionAnswered += (id, answer, error) =>
            _ = ChatWebView.SetSideAnswerAsync(id, answer, error);

        viewModel.MessageRevealRequested += (id) =>
            _ = ChatWebView.RevealMessageAsync(id);

        // A live region is read when it says it changed, not when it shows.
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(ChatSessionViewModel.PinnedQuestion)) return;
            Dispatcher.BeginInvoke(new Action(OnPinnedQuestionChanged), DispatcherPriority.Loaded);
        };

        // The test plan: a report put in the input box takes the focus there.
        // From the separate window, Visual Studio and this chat come to the
        // front first, as the user may have minimised them to test.
        viewModel.InputFocusRequested += () =>
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (!IsKeyboardFocusWithin) BringChatToFront();
                InputTextBox.Focus();
                InputTextBox.CaretIndex = InputTextBox.Text.Length;
            }));

        // The dots before the status text. While a banner waits for the user,
        // Claude is not working.
        SetWorkingDots(viewModel.IsWorking);
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(ChatSessionViewModel.IsWorking)) return;
            if (Dispatcher.CheckAccess())
                SetWorkingDots(viewModel.IsWorking);
            else
                Dispatcher.BeginInvoke(new Action(() => SetWorkingDots(viewModel.IsWorking)));
        };

        // Banner mounting is now driven by the ActiveBanner property on the VM —
        // the BannerHost ContentControl in XAML binds to it and DataTemplates
        // pick the right UserControl by VM type.

        // Apply VS theme colors to the WebView
        ApplyThemeColors();
        ApplyShellBrushes();

        // Re-apply when VS theme changes
        VSColorTheme.ThemeChanged += OnThemeChanged;

        // Ctrl+wheel and Ctrl+/- over the chat itself are seen by the browser,
        // not by WPF; the page relays them.
        ChatWebView.ZoomChangeRequested += OnZoomChangeRequested;
        ChatWebView.AttachFilesRequested += OnAttachFilesRequested;

        // The "Run in background" button on a running step.
        ChatWebView.MoveToBackgroundRequested += OnMoveToBackgroundRequested;

        // The "Diff" button on a step that changed a file.
        ChatWebView.DiffRequested += OnDiffRequested;
        // The same on a file of the card that ends a turn.
        ChatWebView.TurnDiffRequested += OnTurnDiffRequested;
        // The setup check's fix buttons.
        InitializeSetupFixes(viewModel);

        // Zoom is one setting across every chat window, so follow it rather
        // than own it. Applied without the toast here: this is the window
        // adopting the level it was born into, not the user changing it.
        ChatZoom.Changed += OnZoomChanged;
        ApplyZoom(ChatZoom.Level);

        // Three ways to say "seen it", between them covering everywhere a
        // pending Completed indicator should stop:
        //
        //  - Keyboard focus arriving, see UpdateSessionFocus. It arrives when
        //    VS activates the tab and also when the user comes back to VS from
        //    another window. GotFocus only covers the first: logical focus
        //    stays in the input box while VS is in the background, so it does
        //    not fire again when keyboard focus returns there.
        //  - PreviewMouseDown catches a click on the chrome that takes no
        //    focus: the status bar, the usage meters, a header, bare margin.
        //  - Clicked is relayed by the page, because the transcript itself is
        //    a browser child window that WPF sees no mouse events from.
        ChatWebView.Clicked += OnChatClicked;

        // The same focus tells the view model whether the user is in this
        // session at the moment a turn ends, so one that ends under their nose
        // raises no indicator at all. Two halves: WPF reports its own chrome,
        // the page reports itself.
        IsKeyboardFocusWithinChanged += OnKeyboardFocusWithinChanged;
        ChatWebView.ContentFocusChanged += OnChatContentFocusChanged;
    }

    // After the layout pass that shows the notice, so the peer reads the new
    // name. Nothing to say when the notice went away.
    private void OnPinnedQuestionChanged()
    {
        if (PinnedQuestionNotice.Visibility != Visibility.Visible) return;
        var peer = UIElementAutomationPeer.FromElement(PinnedQuestionText)
                   ?? UIElementAutomationPeer.CreatePeerForElement(PinnedQuestionText);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    /// <summary>
    /// Shows this chat's tool window frame. Set by the tool window: the
    /// control does not know its frame.
    /// </summary>
    public Action? ShowPane { get; set; }

    // The test plan in a window of its own, while it is open.
    private Banners.TestPlanWindow? _testPlanWindow;

    private void OnOpenTestPlanWindow(object? sender, EventArgs e)
    {
        if (_testPlanWindow is not null)
        {
            _testPlanWindow.Reveal();
            return;
        }
        if (DataContext is not ChatSessionViewModel viewModel) return;

        var window = new Banners.TestPlanWindow(viewModel);
        PlaceBesideChat(window);
        window.Closed += (_, _) => { if (_testPlanWindow == window) _testPlanWindow = null; };
        _testPlanWindow = window;
        window.Show();
    }

    // Over the top right of the chat, where the card was in view. In device
    // independent units of the screen, which WPF window positions use.
    private void PlaceBesideChat(Window window)
    {
        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget is null || ActualWidth <= 0) return;
        var toDip = source.CompositionTarget.TransformFromDevice;
        var topRight = toDip.Transform(PointToScreen(new Point(ActualWidth, 0)));
        window.Left = Math.Max(0, topRight.X - window.Width - 16);
        window.Top = Math.Max(0, topRight.Y + 16);
    }

    // The tab of this chat, then the Visual Studio window it is in, restored
    // if minimised.
    private void BringChatToFront()
    {
        try { ShowPane?.Invoke(); } catch (Exception ex) { Debug.WriteLine(ex); }
        if (Window.GetWindow(this) is { } window)
        {
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Activate();
        }
    }

    // The dots' ring: seconds per turn, and seconds per turn of the two axes
    // that tilt it. Periods with no common factor keep the shape from repeating.
    private const double DotsRingPeriod = 1.8;
    private const double DotsTiltXPeriod = 4.3;
    private const double DotsTiltYPeriod = 6.7;
    private const double DotsRingRadius = 6;
    private const double DotsMinSize = 1.2;
    private const double DotsMaxSize = 4.5;

    private readonly Stopwatch _workingDotsClock = new();
    private TimeSpan _workingDotsLastFrame;

    /// <summary>
    /// Shows the dots and moves them on every frame while they show. Hidden
    /// dots take no frames, so an idle window costs nothing.
    /// </summary>
    private void SetWorkingDots(bool working)
    {
        var shown = WorkingDots.Visibility == Visibility.Visible;
        if (working == shown) return;
        WorkingDots.Visibility = working ? Visibility.Visible : Visibility.Collapsed;

        if (working)
        {
            _workingDotsClock.Restart();
            PlaceWorkingDots(0);
            CompositionTarget.Rendering += OnWorkingDotsFrame;
        }
        else
        {
            CompositionTarget.Rendering -= OnWorkingDotsFrame;
            _workingDotsClock.Stop();
        }
    }

    private void OnWorkingDotsFrame(object? sender, EventArgs e)
    {
        // Rendering can fire more than once for the same frame.
        var frame = ((RenderingEventArgs)e).RenderingTime;
        if (frame == _workingDotsLastFrame) return;
        _workingDotsLastFrame = frame;
        PlaceWorkingDots(_workingDotsClock.Elapsed.TotalSeconds);
    }

    /// <summary>
    /// Three points a third of a turn apart on a ring that turns while it tilts
    /// about two axes. Each point is projected flat; the nearer it is, the
    /// larger it is drawn and the higher it sits in the stack.
    /// </summary>
    private void PlaceWorkingDots(double t)
    {
        var tiltX = 2 * Math.PI * t / DotsTiltXPeriod;
        var tiltY = 2 * Math.PI * t / DotsTiltYPeriod;
        var center = WorkingDots.Width / 2;

        for (var i = 0; i < WorkingDots.Children.Count; i++)
        {
            var angle = 2 * Math.PI * (t / DotsRingPeriod + i / 3.0);
            var x = Math.Cos(angle);
            var y = Math.Sin(angle) * Math.Cos(tiltX);
            var z = Math.Sin(angle) * Math.Sin(tiltX);
            var depth = z * Math.Cos(tiltY) - x * Math.Sin(tiltY);
            x = x * Math.Cos(tiltY) + z * Math.Sin(tiltY);

            var size = DotsMinSize + (DotsMaxSize - DotsMinSize) * (depth + 1) / 2;
            var dot = (Ellipse)WorkingDots.Children[i];
            dot.Width = size;
            dot.Height = size;
            Canvas.SetLeft(dot, center + DotsRingRadius * x - size / 2);
            Canvas.SetTop(dot, center + DotsRingRadius * y - size / 2);
            Panel.SetZIndex(dot, (int)(depth * 100));
        }
    }

    private void OnChatClicked()
    {
        if (DataContext is ChatSessionViewModel vm) vm.NotifySessionSeen();
    }

    private void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is ChatSessionViewModel vm) vm.NotifySessionSeen();
    }

    /// <summary>True while the page reports focus; see <see cref="UpdateSessionFocus"/>.</summary>
    private bool _chatContentFocused;

    private void OnChatContentFocusChanged(bool hasFocus)
    {
        _chatContentFocused = hasFocus;
        UpdateSessionFocus();
    }

    private void OnKeyboardFocusWithinChanged(object sender, DependencyPropertyChangedEventArgs e) =>
        UpdateSessionFocus();

    /// <summary>
    /// Answers "is the user in this session right now?". Keyboard focus rather
    /// than logical focus or visibility: it goes false when another pane takes
    /// over and when VS is sent to the background, both of which mean the user
    /// is no longer watching — whereas a docked window stays visible either
    /// way. The page's own answer is OR'd in because focus inside the browser
    /// child window does not always register as focus within the host.
    /// Focus coming in also means the user now sees the session, so it clears
    /// a pending Completed indicator.
    /// </summary>
    private void UpdateSessionFocus()
    {
        if (DataContext is not ChatSessionViewModel vm) return;

        vm.IsSessionFocused = IsKeyboardFocusWithin || _chatContentFocused;
        if (vm.IsSessionFocused) vm.NotifySessionSeen();
    }

    /// <summary>
    /// Drops the static-event subscriptions this control took out in
    /// <see cref="Initialize"/>. Called when the tool window closes — not on
    /// Unloaded, which VS also raises when the window is merely tabbed away.
    /// </summary>
    public void Shutdown()
    {
        // A git or gh lookup for the @ menu must not outlive the window.
        try { _gitLoadCts?.Cancel(); } catch (ObjectDisposedException) { }

        VSColorTheme.ThemeChanged -= OnThemeChanged;
        ChatZoom.Changed -= OnZoomChanged;
        ChatWebView.ZoomChangeRequested -= OnZoomChangeRequested;
        ChatWebView.AttachFilesRequested -= OnAttachFilesRequested;
        ChatWebView.MoveToBackgroundRequested -= OnMoveToBackgroundRequested;
        ChatWebView.DiffRequested -= OnDiffRequested;
        ChatWebView.TurnDiffRequested -= OnTurnDiffRequested;
        ChatWebView.NoticeActionRequested -= OnNoticeActionRequested;
        ChatWebView.Clicked -= OnChatClicked;
        ChatWebView.ContentFocusChanged -= OnChatContentFocusChanged;
        IsKeyboardFocusWithinChanged -= OnKeyboardFocusWithinChanged;
        SetWorkingDots(false);
        AbortDictation();

        // A popup is its own window and would outlive the pane it belongs to.
        _zoomToastTimer?.Stop();
        ZoomToast.IsOpen = false;

        // So is the test plan's window, which has no owner to close it.
        _testPlanWindow?.Close();
    }

    private void OnThemeChanged(ThemeChangedEventArgs e)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            ApplyThemeColors();
            ApplyShellBrushes();
        }));
    }

    private void ApplyThemeColors()
    {
        var colors = new Dictionary<string, string>();

        void Map(string cssVar, ThemeResourceKey resourceKey)
        {
            var wpfColor = VSColorTheme.GetThemedColor(resourceKey);
            colors[cssVar] = $"#{wpfColor.R:X2}{wpfColor.G:X2}{wpfColor.B:X2}";
        }

        // Where the shell palette has the color, it comes from the theme the
        // user picked; the environment key is what a Visual Studio 2026 theme
        // leaves to its fallback. See ShellPalette.
        void MapShell(string cssVar, string shellColor, ThemeResourceKey fallback)
        {
            if (ShellPalette.TryGetColor(shellColor) is not Color color)
            {
                Map(cssVar, fallback);
                return;
            }

            // Some of these colors are meant to sit over what is behind them,
            // a control edge above all, so the alpha is passed on.
            colors[cssVar] = color.A == byte.MaxValue
                ? $"#{color.R:X2}{color.G:X2}{color.B:X2}"
                : $"#{color.R:X2}{color.G:X2}{color.B:X2}{color.A:X2}";
        }

        Map("--bg-primary", EnvironmentColors.ToolWindowBackgroundColorKey);
        Map("--bg-secondary", EnvironmentColors.CommandBarGradientBeginColorKey);
        MapShell("--bg-input", "ControlFillActiveInput", EnvironmentColors.ComboBoxBackgroundColorKey);
        MapShell("--text-primary", "TextFillPrimary", EnvironmentColors.ToolWindowTextColorKey);
        MapShell("--text-heading", "TextFillPrimary", EnvironmentColors.ToolWindowTextColorKey);
        MapShell("--text-muted", "TextFillSecondary", EnvironmentColors.CommandBarTextInactiveColorKey);
        MapShell("--border", "ControlStrokeDefault", EnvironmentColors.ToolWindowBorderColorKey);
        Map("--code-bg", EnvironmentColors.ToolWindowContentGridColorKey);
        Map("--pre-bg", EnvironmentColors.ToolWindowBackgroundColorKey);
        Map("--thinking-bg", EnvironmentColors.CommandBarGradientBeginColorKey);

        var accent = ThemeAccent();
        colors["--accent"] = ToCssHex(accent);

        var toolWindowBackground = VSColorTheme.GetThemedColor(EnvironmentColors.ToolWindowBackgroundColorKey);

        // Token colors for code blocks: the VS Code Dark+ and Light+ palettes,
        // picked by the brightness of the tool window background.
        var light = RelativeLuminance(toolWindowBackground) >= 0.5;
        colors["--hl-comment"] = light ? "#008000" : "#6a9955";
        colors["--hl-keyword"] = light ? "#0000ff" : "#569cd6";
        colors["--hl-string"] = light ? "#a31515" : "#ce9178";
        colors["--hl-number"] = light ? "#098658" : "#b5cea8";
        colors["--hl-type"] = light ? "#267f99" : "#4ec9b0";
        colors["--hl-function"] = light ? "#795e26" : "#dcdcaa";
        colors["--hl-variable"] = light ? "#001080" : "#9cdcfe";
        colors["--hl-meta"] = light ? "#af00db" : "#c586c0";

        var promptAccent = PromptAccent(accent);
        var promptBorderBase = VSColorTheme.GetThemedColor(EnvironmentColors.ToolWindowBorderColorKey);
        var promptBgBlend = RelativeLuminance(toolWindowBackground) >= 0.5 ? 0.08 : 0.12;

        colors["--prompt-bg"] = ToCssHex(Blend(toolWindowBackground, promptAccent, promptBgBlend));
        colors["--prompt-border"] = ToCssHex(Blend(promptBorderBase, promptAccent, 0.35));
        colors["--prompt-accent"] = ToCssHex(promptAccent);

        // Scrollbar: derive from gray/muted text for subtle appearance
        var gray = VSColorTheme.GetThemedColor(EnvironmentColors.ScrollBarThumbBackgroundColorKey);
        colors["--scrollbar-thumb"] = $"rgba({gray.R}, {gray.G}, {gray.B}, 0.5)";
        var grayHover = VSColorTheme.GetThemedColor(EnvironmentColors.ScrollBarThumbMouseOverBackgroundColorKey);
        colors["--scrollbar-thumb-hover"] = $"rgba({grayHover.R}, {grayHover.G}, {grayHover.B}, 0.8)";

        _ = ChatWebView.SetThemeColorsAsync(colors);
    }

    /// <summary>
    /// The color the chat uses for links and focus borders, and for the prompt
    /// where the theme names no accent.
    /// </summary>
    /// <remarks>
    /// The OS system highlight is deliberately not used: on Windows 11 it is
    /// often violet and clashes with the VS theme.
    /// </remarks>
    private static System.Drawing.Color ThemeAccent() =>
        // A theme written for the Visual Studio 2026 shell leaves PanelHyperlink
        // to its fallback theme, so ask the shell palette first and keep the
        // environment key for Visual Studio 2022. See ShellPalette.
        ShellPalette.TryGetColor("HyperlinkFillPrimary") is Color accent
            ? System.Drawing.Color.FromArgb(accent.A, accent.R, accent.G, accent.B)
            : VSColorTheme.GetThemedColor(EnvironmentColors.PanelHyperlinkColorKey);

    /// <summary>
    /// The edge of the prompt box.
    /// </summary>
    /// <remarks>
    /// Not the combo box edge the rest of the window takes: its shell color,
    /// ControlStrokeDefault, is black at 6% in the Light theme, and
    /// ControlStrokeSecondary is no stronger there. Held here because the XAML
    /// compiler resolves CommonControlsColors to a null key.
    /// </remarks>
    public static object PromptBoxBorderKey => CommonControlsColors.TextBoxBorderBrushKey;

    /// <summary>
    /// The edge of the prompt box while the focus is inside it.
    /// </summary>
    /// <remarks>
    /// The theme accent, not the link color the chat uses for its own focus: a
    /// theme may pick a link color unrelated to its accent, such as cyan in a
    /// green theme.
    /// </remarks>
    public static object PromptBoxFocusBorderKey => CommonControlsColors.TextBoxBorderFocusedBrushKey;

    /// <summary>
    /// The fill of the prompt box.
    /// </summary>
    /// <remarks>
    /// Its own key, apart from the combo box fill, because the popups and
    /// banners keep that one. The color is set from code, see
    /// ApplyPromptBoxBackground.
    /// </remarks>
    public static object PromptBoxBackgroundKey => CommonControlsColors.TextBoxBackgroundBrushKey;

    /// <summary>
    /// The color that marks the user's own messages.
    /// </summary>
    /// <remarks>
    /// A theme may give links a color of their own, apart from its accent, and
    /// the prompt is no link. The shell palette names the accent; where it has
    /// none, which is every Visual Studio 2022, the prompt keeps
    /// <paramref name="linkAccent"/> as before.
    /// </remarks>
    private static System.Drawing.Color PromptAccent(System.Drawing.Color linkAccent) =>
        ShellPalette.TryGetColor("AccentFillDefault") is Color accent
            ? System.Drawing.Color.FromArgb(accent.A, accent.R, accent.G, accent.B)
            : linkAccent;

    /// <summary>
    /// The environment brushes the chrome of this window binds to, each paired
    /// with the shell color that carries the same meaning in a Visual Studio
    /// 2026 theme.
    /// </summary>
    // VsBrushes exposes its keys as object, which is also what a resource
    // dictionary takes, so the pairs are held that way.
    private static readonly (object Brush, string ShellColor)[] ChromeBrushes =
    {
        (VsBrushes.ComboBoxBackgroundKey, "ControlFillActiveInput"),
        (VsBrushes.ComboBoxBorderKey, "ControlStrokeDefault"),
        (PromptBoxBorderKey, "SurfaceStrokeDefault"),
        (PromptBoxFocusBorderKey, "AccentFillDefault"),
        (VsBrushes.WindowTextKey, "TextFillPrimary"),
        (VsBrushes.GrayTextKey, "TextFillSecondary"),
        (VsBrushes.PanelHyperlinkKey, "HyperlinkFillPrimary"),
        (VsBrushes.CommandBarMouseOverBackgroundGradientKey, "SubtleFillSecondary"),
        (VsBrushes.CommandBarMouseDownBackgroundGradientKey, "SubtleFillTertiary"),
        (VsBrushes.CommandBarSelectedKey, "SubtleFillTertiary"),
    };

    /// <summary>
    /// Points the prompt box and the rest of the chrome at the shell palette, so
    /// that a theme which defines only the shell colors still reaches them. The
    /// status row has no fill of its own: it shows the prompt box fill.
    /// </summary>
    private void ApplyShellBrushes()
    {
        ShellPalette.OverrideBrushes(this, ChromeBrushes);
        ApplyPromptBoxBackground();
        ApplyPromptSuggestionBrush();
        ApplyStatusStripBrushes();
    }

    /// <summary>
    /// The suggested prompt is a step dimmer than the placeholder, so it does
    /// not read as text already typed: the shell's tertiary text against the
    /// placeholder's secondary. Visual Studio 2022 has no tertiary text, and
    /// there the suggestion takes the placeholder's color.
    /// </summary>
    private void ApplyPromptSuggestionBrush()
    {
        if (ShellPalette.TryGetColor("TextFillTertiary") is Color tertiary)
        {
            var brush = new SolidColorBrush(tertiary);
            brush.Freeze();
            Resources["PromptSuggestionBrush"] = brush;
        }
        else
        {
            Resources["PromptSuggestionBrush"] = FindResource(VsBrushes.GrayTextKey);
        }
    }

    /// <summary>
    /// Puts the suggested prompt into the empty input box, ready to edit or
    /// send. False with text in the box or no suggestion.
    /// </summary>
    private bool TryAcceptPromptSuggestion()
    {
        if (!string.IsNullOrEmpty(InputTextBox.Text) ||
            DataContext is not ChatSessionViewModel { PromptSuggestion: { } suggestion })
        {
            return false;
        }

        InputTextBox.Text = suggestion;
        InputTextBox.CaretIndex = suggestion.Length;
        return true;
    }

    /// <summary>
    /// The suggestion lies over the input box. A click on the Tab chip takes
    /// the suggestion; a click anywhere else on it focuses the box, as a click
    /// on the box would.
    /// </summary>
    private void PromptSuggestion_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (PromptSuggestionChip.IsMouseOver) TryAcceptPromptSuggestion();
        InputTextBox.Focus();
        Keyboard.Focus(InputTextBox);
        e.Handled = true;
    }

    /// <summary>
    /// The prompt box fill and shadow. The fill is the chat background with
    /// some of the text color mixed in on a dark background, white on a light
    /// one, and then a faint tint of the color that marks the user's messages,
    /// so the box shows where to click even without the focus. A high contrast
    /// theme keeps its own text box fill and has no shadow.
    /// </summary>
    /// <remarks>
    /// Taken from the chat background rather than from a palette color,
    /// because no palette color keeps its distance from it in every theme: the
    /// Dark theme draws the chat in #282828, and both ControlFillActiveInput
    /// and SolidBackgroundFillQuaternary come out within 4 steps of it, so the
    /// box merged into the chat. 8% of the text color is about 17 steps there.
    /// A light background has no room above it, so there the box is white
    /// before the tint, and the tint and the shadow set it apart.
    /// </remarks>
    private void ApplyPromptBoxBackground()
    {
        if (SystemParameters.HighContrast)
        {
            Resources.Remove(PromptBoxBackgroundKey);
            PromptBoxShadow.Visibility = Visibility.Collapsed;
            return;
        }

        var background = VSColorTheme.GetThemedColor(EnvironmentColors.ToolWindowBackgroundColorKey);
        var light = RelativeLuminance(background) >= 0.5;
        var raised = light
            ? System.Drawing.Color.White
            : Blend(background, ShellPalette.TryGetColor("TextFillPrimary") is Color text
                ? System.Drawing.Color.FromArgb(text.R, text.G, text.B)
                : VSColorTheme.GetThemedColor(EnvironmentColors.ToolWindowTextColorKey), 0.08);
        var fill = Blend(raised, PromptAccent(ThemeAccent()), light ? 0.06 : 0.08);

        var brush = new SolidColorBrush(Color.FromRgb(fill.R, fill.G, fill.B));
        brush.Freeze();
        Resources[PromptBoxBackgroundKey] = brush;

        // Black shows little on a dark background, so it is stronger there.
        PromptBoxShadow.Visibility = Visibility.Visible;
        PromptBoxShadowEffect.Opacity = light ? 0.16 : 0.55;
    }

    /// <summary>
    /// The strip under the chat that says what Claude is doing. Its background
    /// is the window background with a little of the text color mixed in, so
    /// it reads as a separate strip in any theme, also where all text has one
    /// color. Not the accent tint the user's messages have: the strip must not
    /// look like a message.
    ///
    /// The bar, the text and the dots are orange, the color the Claude apps
    /// give the line that says Claude is working. A theme accent cannot do
    /// that job: a theme whose text has the accent color, such as a green
    /// terminal theme, would show no difference, and the accent also marks the
    /// user's messages. The orange is darker on a light background, for
    /// contrast. A high contrast theme keeps its own colors.
    /// </summary>
    private void ApplyStatusStripBrushes()
    {
        var background = VSColorTheme.GetThemedColor(EnvironmentColors.ToolWindowBackgroundColorKey);
        var text = ShellPalette.TryGetColor("TextFillPrimary") is Color shellText
            ? System.Drawing.Color.FromArgb(shellText.R, shellText.G, shellText.B)
            : VSColorTheme.GetThemedColor(EnvironmentColors.ToolWindowTextColorKey);
        var light = RelativeLuminance(background) >= 0.5;

        if (SystemParameters.HighContrast)
        {
            Resources[StatusStripBackgroundKey] = FindResource(VsBrushes.ToolWindowBackgroundKey);
            Resources[StatusStripAccentKey] = FrozenBrush(ThemeAccent());
            Resources[StatusStripTextKey] = FindResource(VsBrushes.GrayTextKey);
            return;
        }

        // A dark background needs more of the text color to show the same step.
        Resources[StatusStripBackgroundKey] = FrozenBrush(Blend(background, text, light ? 0.05 : 0.10));

        var orange = FrozenBrush(light ? StatusOrangeOnLight : StatusOrangeOnDark);
        Resources[StatusStripAccentKey] = orange;
        Resources[StatusStripTextKey] = orange;
    }

    // At least 4.5:1 against the strip background, as small text needs:
    // 4.7:1 on the Light theme's #F4F4F4, 4.7:1 on the Dark theme's #353535.
    private static readonly System.Drawing.Color StatusOrangeOnLight = System.Drawing.Color.FromArgb(0xB0, 0x50, 0x2C);
    private static readonly System.Drawing.Color StatusOrangeOnDark = System.Drawing.Color.FromArgb(0xE4, 0x89, 0x5F);

    /// <summary>Resource keys the status strip in ChatSessionControl.xaml binds.</summary>
    public const string StatusStripBackgroundKey = "StatusStripBackgroundBrush";
    public const string StatusStripAccentKey = "StatusStripAccentBrush";
    public const string StatusStripTextKey = "StatusStripTextBrush";

    private static SolidColorBrush FrozenBrush(System.Drawing.Color color)
    {
        var brush = new SolidColorBrush(Color.FromRgb(color.R, color.G, color.B));
        brush.Freeze();
        return brush;
    }

    private static System.Drawing.Color Blend(System.Drawing.Color from, System.Drawing.Color to, double amount)
    {
        amount = Math.Max(0, Math.Min(1, amount));

        byte BlendChannel(byte fromChannel, byte toChannel) =>
            (byte)Math.Round(fromChannel + ((toChannel - fromChannel) * amount));

        return System.Drawing.Color.FromArgb(
            BlendChannel(from.R, to.R),
            BlendChannel(from.G, to.G),
            BlendChannel(from.B, to.B));
    }

    private static double RelativeLuminance(System.Drawing.Color color)
    {
        var r = ToLinear(color.R);
        var g = ToLinear(color.G);
        var b = ToLinear(color.B);

        return (0.2126 * r) + (0.7152 * g) + (0.0722 * b);
    }

    private static double ToLinear(byte channel)
    {
        var c = channel / 255.0;
        return c <= 0.04045
            ? c / 12.92
            : Math.Pow((c + 0.055) / 1.055, 2.4);
    }

    private static string ToCssHex(System.Drawing.Color color) =>
        $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    private void RemoveAttachment_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is ChatSessionViewModel vm &&
            sender is FrameworkElement { DataContext: IChatAttachment attachment })
        {
            vm.RemoveAttachment(attachment);
        }
    }

    /// <summary>
    /// Attaches a selection sent from the editor's context menu. The input box
    /// takes focus once the window has come forward, so the user can type the
    /// question straight away.
    /// </summary>
    public void AttachFromEditor(EditorContext context)
    {
        if (DataContext is not ChatSessionViewModel vm) return;

        vm.Attach(context);
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => InputTextBox.Focus()));
    }

    /// <summary>
    /// Puts a request such as "Fix this error" in the input box, with its
    /// places attached, and leaves the caret at its end so the user can add
    /// to it before sending.
    /// </summary>
    public void FillFromIde(string text, IReadOnlyList<EditorContext> locations)
    {
        if (DataContext is not ChatSessionViewModel vm) return;

        vm.FillFromIde(text, locations);
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            InputTextBox.Focus();
            InputTextBox.CaretIndex = InputTextBox.Text.Length;
        }));
    }

    /// <summary>
    /// Puts the unsent input of another chat into this one, with the caret at
    /// the end of the text.
    /// </summary>
    public void SetUnsentInput(UnsentInput input, bool focus)
    {
        if (DataContext is not ChatSessionViewModel vm) return;

        vm.SetUnsentInput(input);

        // Later, because the box of a window that has just opened may not have
        // the text yet, and the caret would stay at the start.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (focus) InputTextBox.Focus();
            InputTextBox.CaretIndex = InputTextBox.Text.Length;
        }));
    }

    private void AcceptEditorContext_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is ChatSessionViewModel vm &&
            sender is FrameworkElement { DataContext: EditorContext suggestion })
        {
            vm.AcceptEditorContext(suggestion);

            // The next thing the user does is type the question about it.
            InputTextBox.Focus();
        }
    }

    // The selection only changes while the user is in the editor, so coming
    // back to the input box is when the suggestion has to catch up. The mouse
    // gets there first when the user goes straight for the suggestion, and
    // the button must name what a click attaches.
    private void InputTextBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        (DataContext as ChatSessionViewModel)?.RefreshEditorContext();
    }

    private void PromptBox_MouseEnter(object sender, MouseEventArgs e)
    {
        (DataContext as ChatSessionViewModel)?.RefreshEditorContext();
    }

    // ------------------------------------------------------------------
    // Zoom
    // ------------------------------------------------------------------

    private static readonly TimeSpan ZoomToastHold = TimeSpan.FromMilliseconds(900);

    private DispatcherTimer? _zoomToastTimer;

    private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) != ModifierKeys.Control || e.Delta == 0)
            return;

        ChatZoom.Step(e.Delta > 0 ? 1 : -1);
        e.Handled = true;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) != ModifierKeys.Control) return;
        if (TryAttachFiles(e)) return;

        // Numpad and main-row alike, as a browser does. Marking the key handled
        // matters beyond WPF: Ctrl+Minus is Navigate Backward in Visual Studio,
        // and anything left unhandled here goes on to the shell's commands.
        int? step = e.Key switch
        {
            Key.Add or Key.OemPlus => 1,
            Key.Subtract or Key.OemMinus => -1,
            Key.NumPad0 or Key.D0 => 0,
            _ => null,
        };

        if (step is null) return;

        ChatZoom.Step(step.Value);
        e.Handled = true;
    }

    /// <summary>
    /// Opens the find bar over the chat. Called by the tool window for Edit.Find.
    /// </summary>
    public void OpenFind() => _ = ChatWebView.OpenFindAsync();

    /// <summary>
    /// Steps through the matches. Called by the tool window for Edit.FindNext
    /// (+1) and Edit.FindPrevious (-1).
    /// </summary>
    public void FindNext(int direction) => _ = ChatWebView.FindNextAsync(direction);

    private void OnZoomChangeRequested(int step) => ChatZoom.Step(step);

    // The Debugger switch: a click opens the three levels.
    private void OnDebuggerAccessClick(object sender, RoutedEventArgs e) =>
        DebuggerAccessPopup.IsOpen = !DebuggerAccessPopup.IsOpen;

    private void OnDebuggerAccessPick(object sender, RoutedEventArgs e)
    {
        DebuggerAccessPopup.IsOpen = false;
        if (DataContext is ChatSessionViewModel vm
            && sender is FrameworkElement { Tag: string tag }
            && Enum.TryParse<VsAgentic.Services.IdeContext.DebuggerAccessLevel>(tag, out var level))
        {
            vm.DebuggerAccess = level;
        }
    }

    private void OnMoveToBackgroundRequested(string stepId)
    {
        if (DataContext is ChatSessionViewModel vm)
            _ = vm.MoveStepToBackgroundAsync(stepId);
    }

    private void OnDiffRequested(string stepId) =>
        (DataContext as ChatSessionViewModel)?.OpenStepDiff(stepId);

    private void OnTurnDiffRequested(string cardId, int index) =>
        (DataContext as ChatSessionViewModel)?.OpenTurnFileDiff(cardId, index);

    private void OnFileDiffRequested(FileDiffContent diff)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        try
        {
            Editor.FileDiffViewer.Open(diff);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            System.Diagnostics.Debug.WriteLine($"VsAgentic: Could not open the diff for {diff.FilePath}: {ex.Message}");
        }
    }

    // Read the output as the tooltip opens rather than on a timer: nobody
    // looks at it most of the time, and each read is a request to the CLI.
    // The tooltip shows the last text it had and changes when the answer
    // comes, in a few milliseconds.
    private void BackgroundTask_ToolTipOpening(object sender, ToolTipEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is BackgroundTaskItemViewModel task)
            _ = task.RefreshOutputAsync();
    }

    private void OnZoomChanged(double level)
    {
        ApplyZoom(level);

        // Every open chat window follows the level, but only the one being
        // looked at flashes the reading. A popup belongs to no pane in
        // particular once it is open, so a background tab would put its pill
        // on top of whatever the user is actually working in.
        if (IsVisible) ShowZoomToast(level);
    }

    /// <summary>
    /// The factor the chrome is currently scaled by. Read off the transform
    /// rather than <see cref="ChatZoom.Level"/> so anything measuring against
    /// it stays right even mid-change.
    /// </summary>
    private double ZoomScale =>
        Resources["ChromeZoom"] is ScaleTransform chrome && chrome.ScaleY > 0
            ? chrome.ScaleY
            : 1.0;

    private void ApplyZoom(double level)
    {
        ChatWebView.ZoomFactor = level;

        if (Resources["ChromeZoom"] is ScaleTransform chrome)
        {
            chrome.ScaleX = level;
            chrome.ScaleY = level;
        }

        // Half the window holds fewer unscaled pixels at a higher zoom.
        UpdateInputHeight();
        UpdateTestPlanHeight();
    }

    /// <summary>
    /// The steps of the test plan take at most a third of the window and
    /// scroll past that, so the chat keeps the most room. In unscaled pixels,
    /// as the card is scaled with the chrome.
    /// </summary>
    private void UpdateTestPlanHeight()
    {
        var height = RootPanel.ActualHeight;
        if (height <= 0) return;
        TestPlanView.StepsMaxHeight = Math.Max(60, height / 3 / ZoomScale);
    }

    private void ShowZoomToast(double level)
    {
        ZoomToastText.Text = ZoomLevels.Format(level);
        ZoomToast.CustomPopupPlacementCallback ??= PlaceZoomToast;

        // Reopening an already-open popup does not re-run placement, and the
        // reading changes width between "90%" and "100%"; closing first keeps
        // it pinned to the corner instead of drifting left as it grows.
        ZoomToast.IsOpen = false;
        ZoomToast.IsOpen = true;

        _zoomToastTimer ??= CreateZoomToastTimer();
        _zoomToastTimer.Stop();
        _zoomToastTimer.Start();
    }

    /// <summary>
    /// Pins the reading to the chat's top-right corner. A callback rather than
    /// a fixed offset because only here are both sizes known, and the popup's
    /// width moves with the number in it.
    /// </summary>
    private static CustomPopupPlacement[] PlaceZoomToast(Size popupSize, Size targetSize, Point offset) =>
        new[]
        {
            new CustomPopupPlacement(
                new Point(targetSize.Width - popupSize.Width - 12, 8),
                PopupPrimaryAxis.None)
        };

    private DispatcherTimer CreateZoomToastTimer()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher) { Interval = ZoomToastHold };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            // PopupAnimation="Fade" carries the close, so there is no animation
            // to run or unwind here.
            ZoomToast.IsOpen = false;
        };
        return timer;
    }

    private void InputTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter &&
            (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            if (DataContext is ChatSessionViewModel vm)
            {
                if (vm.SendCommand.CanExecute(null))
                {
                    vm.SendCommand.Execute(null);
                    e.Handled = true;
                }
                else if (vm.TryAskTypedSideQuestion())
                {
                    e.Handled = true;
                }
            }
        }

        // Escape empties the input, which Ctrl+Z brings back. In the empty box
        // the next Escape hides the suggested prompt, and the one after it
        // removes the attachments, so each press takes one thing away. An open
        // @ list takes the key first, in PreviewKeyDown, so the first Escape
        // only closes it. With nothing left the key goes on to Visual Studio.
        if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
        {
            if (!string.IsNullOrEmpty(InputTextBox.Text))
            {
                InputTextBox.Clear();
                e.Handled = true;
            }
            else if (DataContext is ChatSessionViewModel session && session.DismissPromptSuggestion())
            {
                e.Handled = true;
            }
            else if (DataContext is ChatSessionViewModel vm && vm.RemoveAllAttachments())
            {
                e.Handled = true;
            }
        }
    }

    private void SideQuestionButton_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is ChatSessionViewModel vm)
            AskSideQuestionFromInput(vm);
    }

    /// <summary>
    /// Asks the input as a side question. With no question in it, writes
    /// "/btw " in front of the caret's text so the user can type one.
    /// </summary>
    private void AskSideQuestionFromInput(ChatSessionViewModel vm)
    {
        InputTextBox.Focus();
        if (vm.AskInputAsSideQuestion()) return;

        var prefix = "/" + ChatSessionViewModel.SideQuestionCommand + " ";
        var text = (InputTextBox.Text ?? "").Trim();
        if (!text.StartsWith(prefix.TrimEnd(), StringComparison.OrdinalIgnoreCase))
            text = prefix + text;
        else if (!text.EndsWith(" ", StringComparison.Ordinal))
            text += " ";
        SetInputText(text, text.Length);
    }

    private void ResizeGrip_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not IInputElement grip) return;

        // A double-click lets the box fit its text again.
        if (e.ClickCount == 2)
        {
            ReleaseInputHeight();
            e.Handled = true;
            return;
        }

        _isResizing = true;
        // Use screen-space coordinates so we are not affected by the textbox
        // resizing under us during drag (which would change positions in
        // the local coordinate system).
        _resizeStartScreenY = PointToScreen(e.GetPosition(this)).Y;
        _resizeStartHeight = InputTextBox.ActualHeight > 0
            ? InputTextBox.ActualHeight
            : InputTextBox.MinHeight;

        Mouse.Capture(grip);
        e.Handled = true;
    }

    private void ResizeGrip_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isResizing) return;

        var currentScreenY = PointToScreen(e.GetPosition(this)).Y;
        // Dragging upward decreases Y, which should grow the input box.
        // The drag is measured outside the zoom transform and the height is set
        // inside it, so divide: at 200% the box would otherwise grow twice as
        // fast as the pointer, and the same factor applies to the cap.
        var zoom = ZoomScale;
        var delta = (_resizeStartScreenY - currentScreenY) / zoom;
        var requested = _resizeStartHeight + delta;

        var newHeight = SnapToInputLines(requested, InputHalfWindowHeight());

        // The box takes the dragged height and keeps it after the release:
        // what the user drags is what stays. Dragged down to one line, the
        // box fits its text again.
        _inputHeldHeight = newHeight > InputMinHeight ? newHeight : null;
        InputTextBox.MinHeight = newHeight;
        InputTextBox.MaxHeight = newHeight;
    }

    /// <summary>
    /// Rounds a dragged height to whole lines, so that a box full of text
    /// does not show half a line at the top, and keeps it within the cap and
    /// above the minimum. Before the box is laid out there is nothing to
    /// measure a line by, and the height is only clamped.
    /// </summary>
    private double SnapToInputLines(double height, double cap)
    {
        var box = InputTextBox;
        var clamped = Math.Max(InputMinHeight, Math.Min(height, cap));
        var line = box.GetRectFromCharacterIndex(0).Height;
        if (box.ActualHeight <= 0 || double.IsNaN(line) || double.IsInfinity(line) || line <= 0)
            return clamped;

        var chrome = box.ActualHeight - box.ViewportHeight;
        var lines = Math.Max(1, Math.Round((clamped - chrome) / line));
        var snapped = chrome + lines * line;
        if (snapped > cap && lines > 1) snapped -= line;
        return Math.Max(InputMinHeight, Math.Ceiling(snapped));
    }

    private void ResizeGrip_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isResizing) return;

        EndInputResize();
        if (Mouse.Captured is IInputElement captured && ReferenceEquals(captured, sender))
        {
            Mouse.Capture(null);
        }
        e.Handled = true;
    }

    // The capture can also go without a button release, for example when
    // another window takes the focus mid-drag. The drag ends there too.
    private void ResizeGrip_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_isResizing) EndInputResize();
    }

    private void EndInputResize()
    {
        _isResizing = false;
        UpdateInputHeight();
    }

    /// <summary>
    /// Returns the box to fitting its text: after a double-click on the grip,
    /// and when the input is emptied, which is also what sending does. A
    /// dragged height is meant for the message being written.
    /// </summary>
    private void ReleaseInputHeight()
    {
        if (_inputHeldHeight is null) return;
        _inputHeldHeight = null;
        UpdateInputHeight();
    }

    /// <summary>
    /// Sets the input's height range. The box is at least as high as the user
    /// dragged it, or one line. It grows with its text up to
    /// <see cref="InputDefaultLines"/> lines or the dragged height, whichever
    /// is more, and never past half the window. Above that it scrolls and
    /// keeps the caret in view.
    /// </summary>
    private void UpdateInputHeight()
    {
        if (_isResizing) return;

        var cap = InputHalfWindowHeight();
        var min = Math.Max(InputMinHeight, Math.Min(_inputHeldHeight ?? InputMinHeight, cap));
        InputTextBox.MinHeight = min;

        var lines = InputDefaultHeight();
        if (double.IsNaN(lines))
        {
            // Not laid out: keep the limit it has, but never below the floor.
            if (InputTextBox.MaxHeight < min) InputTextBox.MaxHeight = min;
            return;
        }

        InputTextBox.MaxHeight = Math.Max(min, Math.Min(lines, cap));
    }

    /// <summary>
    /// The height of the first <see cref="InputDefaultLines"/> lines of the
    /// input: no limit while the text has no more lines than that, and NaN
    /// while the box is not laid out, which keeps the limit it has.
    /// </summary>
    /// <remarks>
    /// Measured on the text itself, from the top of the first line to the top
    /// of the line after the last one shown, plus the padding and the edge
    /// (the box height less the viewport). Worked out from the font, the
    /// height came out short: Visual Studio draws text in Display mode, which
    /// rounds each line to whole pixels (Segoe UI at 13 takes 18 px, not
    /// 17.3). The extent over the line count did not hold either: on a paste
    /// the line count is already new while the extent is not, so the limit
    /// came out at a line or two, and a box at its limit never changes size
    /// again to correct it. With no limit until line 11, a short text cannot
    /// be held back by a wrong measurement.
    /// </remarks>
    private double InputDefaultHeight()
    {
        var box = InputTextBox;
        var lines = box.LineCount;
        if (lines < 0 || box.ActualHeight <= 0) return double.NaN;
        if (lines <= InputDefaultLines) return double.PositiveInfinity;

        var first = box.GetRectFromCharacterIndex(0);
        var next = box.GetRectFromCharacterIndex(box.GetCharacterIndexFromLineIndex(InputDefaultLines));
        if (first.IsEmpty || next.IsEmpty) return double.NaN;

        var chrome = box.ActualHeight - box.ViewportHeight;
        return Math.Ceiling(next.Top - first.Top + chrome);
    }

    /// <summary>
    /// Half the window's height in the input's own, unscaled units. Before the
    /// first layout the window has no height yet, so there is no cap.
    /// </summary>
    private double InputHalfWindowHeight()
    {
        if (RootPanel.ActualHeight <= 0) return double.PositiveInfinity;
        return Math.Max(InputMinHeight, RootPanel.ActualHeight / (2 * ZoomScale));
    }

    // ------------------------------------------------------------------
    // @-mention file/folder picker
    // ------------------------------------------------------------------

    private void AtMentionButton_Click(object sender, RoutedEventArgs e)
    {
        // Insert '@' at the caret (or after a leading space) and open the popup
        // explicitly. We suppress TextChanged because it fires before we get a
        // chance to update CaretIndex, which would confuse the trigger logic.
        InputTextBox.Focus();
        var text = InputTextBox.Text ?? "";
        var caret = Math.Min(InputTextBox.CaretIndex, text.Length);

        var needsLeadingSpace = caret > 0 && !char.IsWhiteSpace(text[caret - 1]);
        var insert = needsLeadingSpace ? " @" : "@";

        _suppressTextChanged = true;
        try
        {
            InputTextBox.Text = text.Insert(caret, insert);
            InputTextBox.CaretIndex = caret + insert.Length;
        }
        finally
        {
            _suppressTextChanged = false;
        }

        _mentionStart = caret + insert.Length;
        ShowMentionPopup("");
    }

    private void AttachFileButton_Click(object sender, RoutedEventArgs e) => AttachFiles();

    /// <summary>
    /// Ctrl+U anywhere in the chat window opens the file picker. Exactly
    /// Ctrl: AltGr arrives as Ctrl+Alt and types a character on some layouts.
    /// A dictation shortcut set to the same keys in Options wins.
    /// </summary>
    private bool TryAttachFiles(KeyEventArgs e)
    {
        if (e.Key != Key.U || Keyboard.Modifiers != ModifierKeys.Control) return false;
        if (ShortcutMatches(CurrentShortcut(), Key.U)) return false;

        e.Handled = true;
        if (!e.IsRepeat) OnAttachFilesRequested();
        return true;
    }

    // Posted, because the picker is modal: opened from inside a key or a
    // WebView2 event, it would hold that event until it closes.
    private void OnAttachFilesRequested() =>
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(AttachFiles));

    private void AttachFiles()
    {
        if (DataContext is not ChatSessionViewModel vm) return;

        // No type filter: the CLI reads whatever it is handed, and the picker
        // reaching only the kinds we inline would hide every other file the
        // model can be asked about.
        var picker = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Attach to message",
            Filter = "All files (*.*)|*.*",
            Multiselect = true,
            CheckFileExists = true,
        };

        if (picker.ShowDialog() != true) return;

        Attach(vm, picker.FileNames);
        InputTextBox.Focus();
    }

    private void PromptBox_PreviewDragOver(object sender, DragEventArgs e)
    {
        // Anything that is not a file or an email is left alone, so text
        // dragged out of an editor still drops into the textbox as text.
        if (!OutlookTransfer.CanRead(e.Data) && !TryGetDroppedPaths(e.Data, out _)) return;

        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
        DropHighlight.Visibility = Visibility.Visible;
    }

    private void PromptBox_PreviewDragLeave(object sender, DragEventArgs e)
    {
        // Hidden without asking where the cursor went. The textbox takes drops of
        // its own, so crossing from the box's chrome into it also raises a leave,
        // but WPF hands the leave and the next DragOver to us in one pass over
        // the same mouse move, and the DragOver puts the highlight straight back.
        // Leaving for good, and a drag cancelled with Escape, both end here too,
        // which a test on the cursor position would miss: Escape reports the last
        // point inside the box.
        DropHighlight.Visibility = Visibility.Collapsed;
    }

    private void PromptBox_PreviewDrop(object sender, DragEventArgs e)
    {
        DropHighlight.Visibility = Visibility.Collapsed;

        if (DataContext is not ChatSessionViewModel vm) return;

        if (OutlookTransfer.CanRead(e.Data))
        {
            // Read now: the data object is only valid during the drop.
            // Read catches what the source throws; this runs inside WPF's
            // drop handling, so nothing else may escape either.
            OutlookTransfer transfer;
            try
            {
                transfer = OutlookTransfer.Read(e.Data, MailExport.NewFolder(create: false));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                vm.ShowAttachmentNotice($"_What you dropped could not be read: {MarkdownText.Escape(ex.Message)}_");
                e.Handled = true;
                return;
            }
            if (transfer.Failed && transfer.IsEmpty)
                vm.ShowAttachmentNotice("_What you dropped could not be read from the program it came from. Save it to a file first, then drag the file in._");
            else
                AttachMail(vm, transfer.Files, transfer);
        }
        else if (TryGetDroppedPaths(e.Data, out var paths))
        {
            Attach(vm, paths!);
        }
        else
        {
            return;
        }

        // Otherwise the textbox would go on to handle the same drop.
        e.Handled = true;
        InputTextBox.Focus();
    }

    /// <summary>
    /// Reads the paths a drag is carrying, if it is carrying any. The data
    /// object belongs to the source process and can fail on either call, which
    /// is not a reason to lose the drop's other formats.
    /// </summary>
    private static bool TryGetDroppedPaths(IDataObject data, out string[]? paths)
    {
        paths = null;
        try
        {
            if (!data.GetDataPresent(DataFormats.FileDrop)) return false;
            paths = data.GetData(DataFormats.FileDrop) as string[];
        }
        catch
        {
            return false;
        }
        return paths is { Length: > 0 };
    }

    private static void Attach(ChatSessionViewModel vm, IEnumerable<string?> paths)
    {
        var list = paths.ToList();
        if (MailAttachments.HasMailFile(list))
        {
            AttachMail(vm, list, null);
            return;
        }
        foreach (var attachment in AttachmentReader.FromPaths(list))
            vm.Attach(attachment);
    }

    /// <summary>
    /// Converts emails to Markdown off the UI thread and attaches the result,
    /// with a notice for each email that could not be read.
    /// </summary>
    private static void AttachMail(ChatSessionViewModel vm, IEnumerable<string?> paths, OutlookTransfer? transfer)
    {
        _ = AttachMailAsync();

        async Task AttachMailAsync()
        {
            MailAttachments.Result result;
            try
            {
                result = await MailAttachments.ConvertAsync(paths, transfer);
            }
            catch (Exception ex)
            {
                vm.ShowAttachmentNotice($"_The email could not be attached: {MarkdownText.Escape(ex.Message)}_");
                return;
            }
            // The await resumes on the UI thread.
            foreach (var attachment in AttachmentReader.FromPaths(result.Paths))
                vm.Attach(attachment);
            foreach (var notice in result.Notices)
                vm.ShowAttachmentNotice(notice);
        }
    }

    private void InputTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        // Before the suppression check, so an input emptied from code also
        // lets go of a dragged height.
        if (string.IsNullOrEmpty(InputTextBox.Text)) ReleaseInputHeight();

        if (_suppressTextChanged) return;

        UpdateSlashPopup();

        var text = InputTextBox.Text ?? "";
        var caret = InputTextBox.CaretIndex;

        if (_mentionStart < 0)
        {
            // Look for a freshly typed '@' immediately before the caret that
            // qualifies as a trigger (start of text or preceded by whitespace).
            if (caret > 0 && caret <= text.Length && text[caret - 1] == '@'
                && (caret == 1 || char.IsWhiteSpace(text[caret - 2])))
            {
                _mentionStart = caret;
                ShowMentionPopup("");
            }
            return;
        }

        // Mention is active — re-validate and refilter.
        if (caret < _mentionStart
            || _mentionStart > text.Length
            || _mentionStart == 0
            || text[_mentionStart - 1] != '@')
        {
            CloseMentionPopup();
            return;
        }

        var filter = text.Substring(_mentionStart, caret - _mentionStart);
        if (filter.Any(char.IsWhiteSpace))
        {
            CloseMentionPopup();
            return;
        }

        ApplyMentionFilter(filter);
    }

    private void InputTextBox_SelectionChanged(object sender, RoutedEventArgs e)
    {
        // Moving the caret out of the command's name closes the menu.
        if (SlashPopup.IsOpen && !TryGetSlashToken(InputTextBox.Text ?? "", InputTextBox.CaretIndex, out _))
            CloseSlashPopup();

        if (_mentionStart < 0) return;

        var caret = InputTextBox.CaretIndex;
        if (caret < _mentionStart) CloseMentionPopup();
    }

    private void InputTextBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // Don't close if focus moved into the popup (clicking a list item).
        if (e.NewFocus is DependencyObject d && (IsDescendantOf(d, MentionPopup.Child) || IsDescendantOf(d, SlashPopup.Child))) return;
        CloseMentionPopup();
        CloseSlashPopup();
    }

    private static bool IsDescendantOf(DependencyObject? node, DependencyObject? root)
    {
        if (root == null) return false;
        while (node != null)
        {
            if (ReferenceEquals(node, root)) return true;
            node = VisualTreeHelper.GetParent(node) ?? LogicalTreeHelper.GetParent(node);
        }
        return false;
    }

    private void InputTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Ctrl+V is caught here rather than through DataObject.Pasting. A
        // screenshot sits on the clipboard as a bitmap with no text format, so
        // TextBoxBase.CanPaste is false, the paste command never runs, and the
        // Pasting event never fires — the keystroke would be swallowed silently.
        //
        // Which clipboard formats lose to plain text is decided in TryRead: it
        // is the one place that knows whether what it found is a bitmap, which
        // text beats, or a file the user copied deliberately, which it does not.
        //
        // Alt must be up: Windows reports AltGr as Ctrl+Alt, and AltGr+V types
        // a character on many layouts (@ on the Slovenian one).
        if (e.Key == Key.V && (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == ModifierKeys.Control)
        {
            if (DataContext is ChatSessionViewModel vm)
            {
                if (ClipboardAttachments.TryReadMail(out var mailPaths, out var transfer))
                {
                    AttachMail(vm, mailPaths, transfer);
                    e.Handled = true;
                    return;
                }

                var attachments = ClipboardAttachments.TryRead();
                if (attachments.Count > 0)
                {
                    foreach (var attachment in attachments) vm.Attach(attachment);
                    // Otherwise a file copied in Explorer would also paste its path.
                    e.Handled = true;
                    return;
                }
            }
        }

        // Ctrl+Shift+Enter asks on the side (/btw), as the button does. Here,
        // before the text box, which would take Shift+Enter as a new line.
        if (e.Key == Key.Enter && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)
            && DataContext is ChatSessionViewModel side && side.CanAskSideQuestions)
        {
            CloseSlashPopup();
            AskSideQuestionFromInput(side);
            e.Handled = true;
            return;
        }

        if (SlashPopup.IsOpen && HandleSlashKey(e))
        {
            e.Handled = true;
            return;
        }

        // Tab takes the suggested prompt into the empty box, ready to edit or
        // send. With text in the box, or no suggestion, Tab moves focus on as
        // before.
        if (e.Key == Key.Tab && Keyboard.Modifiers == ModifierKeys.None &&
            TryAcceptPromptSuggestion())
        {
            e.Handled = true;
            return;
        }

        if (!MentionPopup.IsOpen) return;

        switch (e.Key)
        {
            case Key.Down:
                MoveMentionSelection(+1);
                e.Handled = true;
                break;
            case Key.Up:
                MoveMentionSelection(-1);
                e.Handled = true;
                break;
            case Key.Enter:
            case Key.Tab:
                if (CommitMentionSelection()) e.Handled = true;
                break;
            case Key.Escape:
                CloseMentionPopup();
                e.Handled = true;
                break;
        }
    }

    private void MentionList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!MentionPopup.IsOpen) return;
        // Handle on PreviewMouseDown so the click commits BEFORE the default
        // ListBoxItem mouse-down logic moves keyboard focus away from the
        // input textbox.
        if (e.OriginalSource is DependencyObject src)
        {
            var item = FindAncestor<ListBoxItem>(src);
            if (item?.DataContext is MentionEntry entry)
            {
                CommitMention(entry);
                InputTextBox.Focus();
                e.Handled = true;
            }
        }
    }

    private static T? FindAncestor<T>(DependencyObject node) where T : DependencyObject
    {
        DependencyObject? current = node;
        while (current != null)
        {
            if (current is T t) return t;
            // A click on a row's text lands on a Run, which is a content
            // element: VisualTreeHelper throws on it, so walk those up through
            // the content or logical tree instead.
            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current)
                : current is ContentElement ce
                    ? ContentOperations.GetParent(ce) ?? LogicalTreeHelper.GetParent(current)
                    : LogicalTreeHelper.GetParent(current);
        }
        return null;
    }

    private void MoveMentionSelection(int delta)
    {
        var count = MentionList.Items.Count;
        if (count == 0) return;

        var idx = MentionList.SelectedIndex;
        if (idx < 0) idx = delta > 0 ? -1 : 0;
        var next = ((idx + delta) % count + count) % count;
        MentionList.SelectedIndex = next;
        if (MentionList.SelectedItem is { } sel)
            MentionList.ScrollIntoView(sel);
    }

    private bool CommitMentionSelection()
    {
        if (MentionList.SelectedItem is MentionEntry entry)
        {
            CommitMention(entry);
            return true;
        }
        return false;
    }

    private void CommitMention(MentionEntry entry)
    {
        if (_mentionStart < 0) return;

        var text = InputTextBox.Text ?? "";
        var caret = InputTextBox.CaretIndex;
        if (_mentionStart - 1 < 0 || _mentionStart - 1 >= text.Length)
        {
            CloseMentionPopup();
            return;
        }

        var atIndex = _mentionStart - 1;
        var endIndex = Math.Min(Math.Max(caret, _mentionStart), text.Length);

        // A commit, branch or pull request is a chip, not text: the "@…" the
        // user typed to find it goes away.
        if (entry.Git is { } git)
        {
            _suppressTextChanged = true;
            try
            {
                InputTextBox.Text = text.Remove(atIndex, endIndex - atIndex);
                InputTextBox.CaretIndex = atIndex;
            }
            finally
            {
                _suppressTextChanged = false;
            }

            CloseMentionPopup();
            if (DataContext is ChatSessionViewModel vm)
            {
                vm.Attach(git);
                if (entry.NeedsLookup && vm.WorkingDirectory is { } root)
                    _ = CompletePullRequestAsync(vm, root, git);
            }
            return;
        }

        var path = entry.RelativePath;
        if (path.IndexOf(' ') >= 0) path = "\"" + path + "\"";

        _suppressTextChanged = true;
        try
        {
            InputTextBox.Text = text.Remove(atIndex, endIndex - atIndex).Insert(atIndex, path);
            InputTextBox.CaretIndex = atIndex + path.Length;
        }
        finally
        {
            _suppressTextChanged = false;
        }

        CloseMentionPopup();
    }

    private void ShowMentionPopup(string filter)
    {
        EnsureMentionCache();
        StartGitLoad();
        ApplyMentionFilter(filter);
    }

    /// <summary>
    /// Reads the branch, the latest commits and the open pull requests again
    /// each time the menu opens: Claude may have committed since. The previous
    /// list stays in the menu until the new one arrives. Pull requests come
    /// from GitHub and arrive last; the rest does not wait for them.
    /// </summary>
    private void StartGitLoad()
    {
        var root = (DataContext as ChatSessionViewModel)?.WorkingDirectory;
        if (string.IsNullOrWhiteSpace(root)) return;

        // The lookup of the previous opening is no longer wanted: its git and
        // gh processes stop instead of running on to their time limit.
        _gitLoadCts?.Cancel();
        _gitLoadCts?.Dispose();
        _gitLoadCts = new CancellationTokenSource();

        var generation = ++_gitLoadGeneration;
        _ = LoadGitEntriesAsync(root!, generation, _gitLoadCts.Token);
    }

    private CancellationTokenSource? _gitLoadCts;

    private async Task LoadGitEntriesAsync(string root, int generation, CancellationToken ct)
    {
        try
        {
            // Off the UI thread: starting a process is not free, and there are
            // several.
            var branchTask = Task.Run(() => GitReferences.GetBranchChangesAsync(root, ct));
            var commitsTask = Task.Run(() => GitReferences.GetRecentCommitsAsync(root, MaxCommitEntries, ct));
            var pullRequestsTask = Task.Run(() => GitReferences.GetOpenPullRequestsAsync(root, MaxPullRequestEntries, ct));

            var branch = await branchTask;
            var commits = await commitsTask;
            if (generation != _gitLoadGeneration) return;

            var entries = new List<MentionEntry>();
            if (branch is not null) entries.Add(new MentionEntry(branch));
            entries.AddRange(commits.Select(c => new MentionEntry(c)));
            _gitEntries = entries;
            RefreshOpenMention();

            var pullRequests = await pullRequestsTask;
            if (generation != _gitLoadGeneration) return;

            _pullRequestEntries = pullRequests.Select(p => new MentionEntry(p)).ToList();
            RefreshOpenMention();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[VsAgentic] Reading git references failed: {ex.Message}");
        }
    }

    /// <summary>
    /// A pull request picked by number goes on as a bare chip at once; its
    /// title and size replace it when gh answers, unless the message has gone
    /// out or the chip was removed in the meantime.
    /// </summary>
    private static async Task CompletePullRequestAsync(ChatSessionViewModel vm, string root, ChatGitAttachment bare)
    {
        try
        {
            var number = int.Parse(bare.Id, System.Globalization.CultureInfo.InvariantCulture);
            var found = await Task.Run(() => GitReferences.GetPullRequestAsync(root, number));
            if (found is null) return;

            var index = vm.PendingAttachments.IndexOf(bare);
            if (index >= 0) vm.PendingAttachments[index] = found;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[VsAgentic] Looking up the pull request failed: {ex.Message}");
        }
    }

    /// <summary>Filters the open menu again, after entries arrived.</summary>
    private void RefreshOpenMention()
    {
        if (_mentionStart < 0) return;

        var text = InputTextBox.Text ?? "";
        var caret = InputTextBox.CaretIndex;
        if (caret < _mentionStart || _mentionStart > text.Length) return;

        ApplyMentionFilter(text.Substring(_mentionStart, caret - _mentionStart));
    }

    /// <summary>
    /// The commits, branch and pull requests that go above the files. With
    /// nothing typed, only the branch and the latest few, so the files stay in
    /// reach; typing narrows the full lists. A number that is not an open pull
    /// request is offered as one anyway: it may be closed, or gh may be slow.
    /// </summary>
    private List<MentionEntry> GitMatches(string filter)
    {
        if (string.IsNullOrEmpty(filter))
        {
            return _gitEntries.Where(e => e.Git!.Kind == GitReferenceKind.Branch)
                .Concat(_gitEntries.Where(e => e.Git!.Kind == GitReferenceKind.Commit).Take(DefaultCommitEntries))
                .Concat(_pullRequestEntries.Take(DefaultPullRequestEntries))
                .ToList();
        }

        var matches = _gitEntries.Concat(_pullRequestEntries)
            .Where(e => e.SearchText.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
            .ToList();

        var digits = filter.TrimStart('#');
        if (digits.Length > 0 && digits.Length <= 7 && digits.All(char.IsDigit)
            && int.TryParse(digits, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number)
            && number > 0
            && (DataContext as ChatSessionViewModel)?.WorkingDirectory is { Length: > 0 }
            && !_pullRequestEntries.Any(e => e.Git!.Id == digits))
        {
            matches.Insert(0, new MentionEntry(ChatGitAttachment.PullRequest(number, null), needsLookup: true));
        }

        return matches;
    }

    private void CloseMentionPopup()
    {
        _mentionStart = -1;
        MentionPopup.IsOpen = false;
        MentionList.ItemsSource = null;
    }

    private void ApplyMentionFilter(string filter)
    {
        if (_mentionCache == null)
        {
            MentionList.ItemsSource = Array.Empty<MentionEntry>();
            return;
        }

        IEnumerable<MentionEntry> q = _mentionCache;
        if (!string.IsNullOrEmpty(filter))
        {
            q = q.Where(e =>
                e.RelativePath.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        var results = GitMatches(filter).Concat(q).Take(200).ToList();
        MentionList.ItemsSource = results;
        if (results.Count > 0) MentionList.SelectedIndex = 0;

        if (results.Count == 0) MentionPopup.IsOpen = false;
        else MentionPopup.IsOpen = true;
    }

    private void EnsureMentionCache()
    {
        if (_mentionCache != null) return;

        var root = (DataContext as ChatSessionViewModel)?.WorkingDirectory;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            _mentionCache = new List<MentionEntry>();
            return;
        }

        _mentionCache = EnumerateEntries(root!).ToList();
    }

    private static IEnumerable<MentionEntry> EnumerateEntries(string root)
    {
        const int maxEntries = 5000;
        var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".git", ".vs", "bin", "obj", "node_modules", ".idea", "packages", "TestResults"
        };

        var stack = new Stack<string>();
        stack.Push(root);
        var count = 0;

        while (stack.Count > 0 && count < maxEntries)
        {
            var current = stack.Pop();

            string[] dirs;
            string[] files;
            try
            {
                dirs = Directory.GetDirectories(current);
                files = Directory.GetFiles(current);
            }
            catch
            {
                continue;
            }

            foreach (var dir in dirs)
            {
                var name = Path.GetFileName(dir);
                if (skip.Contains(name) || name.StartsWith("."))
                    continue;
                yield return new MentionEntry(ToRelative(root, dir), name, isDirectory: true);
                if (++count >= maxEntries) yield break;
                stack.Push(dir);
            }

            foreach (var file in files)
            {
                yield return new MentionEntry(
                    ToRelative(root, file), Path.GetFileName(file), isDirectory: false);
                if (++count >= maxEntries) yield break;
            }
        }
    }

    private static string ToRelative(string root, string fullPath)
    {
        var rooted = root.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        var rel = fullPath.StartsWith(rooted, StringComparison.OrdinalIgnoreCase)
            ? fullPath.Substring(rooted.Length)
            : fullPath;
        return rel.Replace('\\', '/');
    }
}
