using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using Microsoft.VisualStudio.Imaging;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;

namespace VsAgentic.VSExtension.ToolWindows;

/// <summary>
/// Asks before a linked web page opens in the browser. The Visual Studio
/// message box has no check box, so the question that offers "Don't ask
/// again" has its own dialog. ShowModal returns true only for Yes; No has the
/// focus, so Enter does not open the page.
/// </summary>
internal sealed class OpenWebPageDialog : DialogWindow
{
    private readonly CheckBox _dontAsk;

    public OpenWebPageDialog(string question, string details)
    {
        Title = "VsAgentic";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        HasMinimizeButton = false;
        HasMaximizeButton = false;
        SetResourceReference(BackgroundProperty, EnvironmentColors.ToolWindowBackgroundBrushKey);

        var icon = new CrispImage
        {
            Moniker = KnownMonikers.StatusWarning,
            Width = 32,
            Height = 32,
            Margin = new Thickness(0, 0, 14, 0),
            VerticalAlignment = VerticalAlignment.Top,
        };

        _dontAsk = new CheckBox
        {
            // The option is stored for the user, not for the solution.
            Content = "_Don't ask again for HTML files, in all solutions",
            Margin = new Thickness(0, 14, 0, 0),
            ToolTip = "To be asked again: Tools, Options, VsAgentic, Open HTML files without asking",
        };
        _dontAsk.SetResourceReference(StyleProperty, VsResourceKeys.CheckBoxStyleKey);

        var body = new StackPanel();
        var heading = MakeText(question);
        heading.FontWeight = FontWeights.SemiBold;
        heading.Margin = new Thickness(0, 0, 0, 10);
        body.Children.Add(heading);
        body.Children.Add(MakeText(details));
        body.Children.Add(_dontAsk);

        var yes = MakeButton("_Yes", true);
        var no = MakeButton("_No", false);
        no.IsDefault = true;
        no.IsCancel = true;

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0),
        };
        buttons.Children.Add(yes);
        buttons.Children.Add(no);

        var root = new DockPanel { Margin = new Thickness(16), LastChildFill = true };
        DockPanel.SetDock(buttons, Dock.Bottom);
        DockPanel.SetDock(icon, Dock.Left);
        root.Children.Add(buttons);
        root.Children.Add(icon);
        root.Children.Add(body);
        Content = root;

        // In a Visual Studio modal dialog IsCancel alone does not close it.
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            DialogResult = false;
        };
        Loaded += (_, _) => no.Focus();
    }

    /// <summary>The check box; counts only when the answer was Yes.</summary>
    public bool DontAskAgain => _dontAsk.IsChecked == true;

    // Windows colors the title bar by its own app mode, so a dark Visual
    // Studio on a light Windows would get a white bar above a dark dialog.
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var background = VSColorTheme.GetThemedColor(EnvironmentColors.ToolWindowBackgroundColorKey);
        var dark = background.GetBrightness() < 0.5f ? 1 : 0;
        // Fails with an error code on a Windows without the attribute; the bar then stays as it was.
        _ = DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, UseImmersiveDarkMode, ref dark, sizeof(int));
    }

    private const int UseImmersiveDarkMode = 20;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private static TextBlock MakeText(string text)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        block.SetResourceReference(TextBlock.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
        return block;
    }

    private Button MakeButton(string label, bool result)
    {
        var button = new Button
        {
            Content = label,
            MinWidth = 86,
            Height = 24,
            Margin = new Thickness(8, 0, 0, 0),
            Padding = new Thickness(10, 0, 10, 0),
        };
        button.SetResourceReference(StyleProperty, VsResourceKeys.ButtonStyleKey);
        button.Click += (_, _) => DialogResult = result;
        return button;
    }
}
