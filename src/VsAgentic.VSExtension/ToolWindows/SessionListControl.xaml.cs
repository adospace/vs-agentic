using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;
using VsAgentic.UI.ViewModels;

namespace VsAgentic.VSExtension.ToolWindows;

public partial class SessionListControl : UserControl
{
    private bool _initialized;

    /// <summary>
    /// Set while a row action button (rename, delete) is being clicked, so the
    /// selection change it causes doesn't also open the session window.
    /// </summary>
    private bool _suppressOpenOnSelection;

    /// <summary>
    /// The environment brushes this window binds, each paired with the palette
    /// color that carries the same meaning in a Visual Studio 2026 theme. See
    /// <see cref="ShellPalette"/> for why the pairing is needed.
    /// </summary>
    // VsBrushes exposes its keys as object, which is also what a resource
    // dictionary takes, so the pairs are held that way.
    private static readonly (object Key, string ShellColor)[] ChromeBrushes =
    {
        (VsBrushes.ButtonFaceKey, "ControlFillDefault"),
        (VsBrushes.ButtonTextKey, "TextFillPrimary"),
        (VsBrushes.ComboBoxBackgroundKey, "ControlFillActiveInput"),
        (VsBrushes.ComboBoxBorderKey, "ControlStrokeDefault"),
        (VsBrushes.WindowTextKey, "TextFillPrimary"),
        (VsBrushes.GrayTextKey, "TextFillSecondary"),
        (VsBrushes.CommandBarMouseOverBackgroundGradientKey, "SubtleFillSecondary"),
        (VsBrushes.CommandBarMouseDownBackgroundGradientKey, "SubtleFillTertiary"),
        (VsBrushes.CommandBarSelectedKey, "SubtleFillTertiary"),
        (VsBrushes.CommandBarTextActiveKey, "TextFillPrimary"),
        (VsBrushes.CommandBarTextHoverKey, "TextFillPrimary"),
    };

    public SessionListControl()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        IsVisibleChanged += OnIsVisibleChanged;

        ApplyShellBrushes();
        VSColorTheme.ThemeChanged += OnThemeChanged;
    }

    /// <summary>
    /// Drops the static-event subscription this control took out in its
    /// constructor. Called when the tool window closes.
    /// </summary>
    public void Shutdown()
    {
        VSColorTheme.ThemeChanged -= OnThemeChanged;
    }

    private void OnThemeChanged(ThemeChangedEventArgs e)
    {
        Dispatcher.BeginInvoke(new Action(ApplyShellBrushes));
    }

    private void ApplyShellBrushes()
    {
        ShellPalette.OverrideBrushes(this, ChromeBrushes);
        ApplyMenuBrushes();
    }

    /// <summary>
    /// The context menu takes the raised surface and the flyout edge of the
    /// palette. Both are partly transparent, meant to lie over the window,
    /// but the menu opens in a popup of its own, where whatever is under it
    /// would show through. They are laid over the window background instead.
    /// The icons are themed against the same color.
    /// </summary>
    private void ApplyMenuBrushes()
    {
        if (ShellPalette.TryGetColor("CardBackgroundFillTertiary") is not Color surface)
        {
            Resources.Remove(VsBrushes.CommandBarMenuBackgroundGradientKey);
            Resources.Remove(VsBrushes.CommandBarMenuBorderKey);
            Resources.Remove(VsColors.CommandBarMenuBackgroundGradientBeginKey);
            return;
        }

        var window = VSColorTheme.GetThemedColor(EnvironmentColors.ToolWindowBackgroundColorKey);
        var background = Over(surface, Color.FromRgb(window.R, window.G, window.B));
        Resources[VsBrushes.CommandBarMenuBackgroundGradientKey] = Frozen(background);
        Resources[VsColors.CommandBarMenuBackgroundGradientBeginKey] = background;

        if (ShellPalette.TryGetColor("SurfaceStrokeFlyout") is Color edge)
            Resources[VsBrushes.CommandBarMenuBorderKey] = Frozen(Over(edge, background));
        else
            Resources.Remove(VsBrushes.CommandBarMenuBorderKey);

        static Color Over(Color top, Color bottom)
        {
            var a = top.A / 255.0;
            byte Mix(byte t, byte b) => (byte)Math.Round(t * a + b * (1 - a));
            return Color.FromRgb(Mix(top.R, bottom.R), Mix(top.G, bottom.G), Mix(top.B, bottom.B));
        }

        static SolidColorBrush Frozen(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_initialized) return;

        if (!BindIfNeeded())
        {
            // Package hasn't initialized yet (VS restored the window before the package loaded).
            // Subscribe to be notified when it's ready.
            VsAgenticPackage.Initialized += OnPackageInitialized;
        }
    }

    /// <summary>
    /// Checks the "Last activity" dates when the window comes into view. The
    /// midnight timer covers a list that stays open, but it can fire late, for
    /// example after the computer slept over midnight.
    /// </summary>
    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true && DataContext is SessionListViewModel vm)
            vm.RefreshActivityTimes();
    }

    private void OnPackageInitialized()
    {
        VsAgenticPackage.Initialized -= OnPackageInitialized;
        BindIfNeeded();
    }

    /// <summary>
    /// Binds the ViewModel if not already bound.
    /// Called both from the package and when the control loads (for VS-restored windows).
    /// </summary>
    /// <returns>True if binding succeeded.</returns>
    public bool BindIfNeeded()
    {
        if (_initialized) return true;

        var vm = VsAgenticPackage.SessionListVM;
        if (vm is null) return false;

        DataContext = vm;
        _initialized = true;
        return true;
    }

    /// <summary>
    /// Puts the caret in the search box, with its text selected, so typing
    /// replaces an earlier term. For "Find VsAgentic Session".
    /// </summary>
    public void FocusSearch()
    {
        // The window has just been shown and the shell moves the focus into
        // it; this runs after that.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            SearchBox.Focus();
            Keyboard.Focus(SearchBox);
            SearchBox.SelectAll();
        }));
    }

    /// <summary>
    /// Moves the focus to the selected session, or to the first one when the
    /// selection is not in the list. Enter then opens it.
    /// </summary>
    public void FocusList()
    {
        // Loaded priority: the rows of a list that has just been shown or
        // filtered have no containers before layout.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            var target = SessionList.SelectedItem is { } selected && SessionList.Items.Contains(selected)
                ? selected
                : SessionList.Items.Cast<object>().FirstOrDefault();

            if (target is null)
            {
                SessionList.Focus();
                return;
            }

            // Moving the focus selects nothing. The selection follows it, as
            // with the arrow keys, and does not open the session either.
            _selectingWithKeyboard = true;
            try
            {
                SessionList.SelectedItem = target;
            }
            finally
            {
                _selectingWithKeyboard = false;
            }

            SessionList.ScrollIntoView(target);
            if (SessionList.ItemContainerGenerator.ContainerFromItem(target) is ListBoxItem row)
            {
                row.Focus();
                Keyboard.Focus(row);
            }
        }));
    }

    /// <summary>
    /// Set while a key moves the selection. A click opens the session it
    /// selects; the arrow keys only select, so walking through the list does
    /// not open every session on the way. Enter opens.
    /// </summary>
    private bool _selectingWithKeyboard;

    private void ListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressOpenOnSelection || _selectingWithKeyboard)
            return;

        if (e.AddedItems.Count > 0
            && e.AddedItems[0] is SessionInfo session
            && DataContext is SessionListViewModel vm)
        {
            vm.OpenSessionCommand.Execute(session);
        }
    }

    private void ListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // A double-click inside the rename box selects a word; it must not
        // open the session.
        if (e.OriginalSource is DependencyObject source && FindAncestor<TextBox>(source) is not null)
            return;

        // Handles re-opening a session whose window was closed while it's
        // still the selected item (SelectionChanged won't fire in that case).
        if (DataContext is SessionListViewModel vm && vm.SelectedSession is not null)
        {
            vm.OpenSessionCommand.Execute(vm.SelectedSession);
        }
    }

    private void ListBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not SessionListViewModel vm) return;

        if (e.Key == Key.F2)
        {
            if (vm.SelectedSession is not null)
            {
                vm.BeginRenameCommand.Execute(vm.SelectedSession);
                e.Handled = true;
            }
            return;
        }

        // Only keys pressed on a row. The rename box and the row buttons
        // inside a row take Enter for themselves.
        if (e.OriginalSource is not ListBoxItem { DataContext: SessionInfo session }) return;

        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
        {
            Open(vm, session);
            e.Handled = true;
            return;
        }

        // The list moves the selection while it handles this key, after this
        // handler. The flag is cleared once the key has been handled.
        _selectingWithKeyboard = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => _selectingWithKeyboard = false));
    }

    /// <summary>
    /// Down moves from the search box to the list. Enter opens the selected
    /// session when the search leaves it in the list, else the first one.
    /// </summary>
    private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None) return;

        if (e.Key == Key.Down)
        {
            FocusList();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && DataContext is SessionListViewModel vm)
        {
            var target = SessionList.SelectedItem is SessionInfo selected && SessionList.Items.Contains(selected)
                ? selected
                : SessionList.Items.OfType<SessionInfo>().FirstOrDefault();

            if (target is not null)
                Open(vm, target);
            e.Handled = true;
        }
    }

    /// <summary>
    /// Opens a session from the keyboard. Opening selects it, and the
    /// selection must not open it a second time.
    /// </summary>
    private void Open(SessionListViewModel vm, SessionInfo session)
    {
        _selectingWithKeyboard = true;
        try
        {
            vm.OpenSessionCommand.Execute(session);
        }
        finally
        {
            _selectingWithKeyboard = false;
        }
    }

    private void ListBox_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        => _suppressOpenOnSelection = false;

    private void RowAction_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        => _suppressOpenOnSelection = true;

    private void RowMenuButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;

        // The row owns the menu; the button only drops it below itself, the
        // way a "..." overflow reads elsewhere.
        var menu = FindAncestorContextMenu(button);
        if (menu is null) return;

        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private static ContextMenu? FindAncestorContextMenu(DependencyObject start)
    {
        for (DependencyObject? node = start; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is FrameworkElement element && element.ContextMenu is not null)
                return element.ContextMenu;
        }
        return null;
    }

    private void RenameBox_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not TextBox box || !box.IsVisible) return;

        // The box is revealed by a template trigger, so it isn't focusable yet
        // at this point — focus it once the layout pass is done.
        box.Dispatcher.BeginInvoke(new Action(() =>
        {
            box.Focus();
            Keyboard.Focus(box);
            box.SelectAll();
        }), DispatcherPriority.Input);
    }

    private void RenameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox box
            || box.DataContext is not SessionInfo session
            || DataContext is not SessionListViewModel vm)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            vm.CommitRenameCommand.Execute(session);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            vm.CancelRenameCommand.Execute(session);
            e.Handled = true;
        }
    }

    private void RenameBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // Clicking away keeps what was typed. Enter and Escape have already
        // left rename mode, so the command is a no-op in those cases.
        if (sender is TextBox box
            && box.DataContext is SessionInfo session
            && DataContext is SessionListViewModel vm)
        {
            vm.CommitRenameCommand.Execute(session);
        }
    }

    private static T? FindAncestor<T>(DependencyObject start) where T : DependencyObject
    {
        for (DependencyObject? node = start; node is not null;)
        {
            if (node is T match) return match;

            // Inline content (Run, Hyperlink) has no visual parent, so fall
            // back to the logical tree for those nodes.
            node = node is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(node)
                : LogicalTreeHelper.GetParent(node);
        }
        return null;
    }
}
