using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.VisualStudio.PlatformUI;
using VsAgentic.Services.Abstractions;

namespace VsAgentic.VSExtension.ToolWindows;

/// <summary>
/// The handoff note for a new chat (D127), as text the user can change before
/// anything happens. Start accepts it; Cancel, Escape and the close button
/// leave <see cref="Note"/> null.
/// </summary>
internal sealed class HandoffNoteDialog : DialogWindow
{
    private readonly TextBox _text;
    private readonly TextBlock _hint;
    private readonly Button _start;

    public HandoffNoteDialog(string note, string sourceTitle)
    {
        Title = "Continue in new chat";
        Width = 760;
        Height = 560;
        MinWidth = 420;
        MinHeight = 300;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        HasMinimizeButton = false;
        SetResourceReference(BackgroundProperty, EnvironmentColors.ToolWindowBackgroundBrushKey);

        var intro = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8),
            Text = "Claude wrote this note from \"" + (string.IsNullOrWhiteSpace(sourceTitle) ? "this chat" : sourceTitle.Trim())
                 + "\". Edit it, then choose Start. A new chat in the same folder, with the same model, begins with the note. "
                 + "This chat stays in the session list. Cancel changes nothing.",
        };
        intro.SetResourceReference(TextBlock.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);

        _text = new TextBox
        {
            AcceptsReturn = true,
            AcceptsTab = false,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = new FontFamily("Consolas, Segoe UI"),
            FontSize = 12,
            Padding = new Thickness(6),
            Text = note.Replace("\r\n", "\n").Replace("\n", "\r\n"),
        };
        _text.SetResourceReference(BackgroundProperty, EnvironmentColors.ToolWindowBackgroundBrushKey);
        _text.SetResourceReference(ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
        _text.SetResourceReference(BorderBrushProperty, EnvironmentColors.ToolWindowBorderBrushKey);
        _text.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.CaretBrushProperty, EnvironmentColors.ToolWindowTextBrushKey);
        _text.TextChanged += (_, _) => Refresh();

        _hint = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _hint.SetResourceReference(TextBlock.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);

        _start = MakeButton("_Start", (_, _) => Accept());
        _start.ToolTip = "Start (Ctrl+Enter)";
        _start.IsDefault = false;
        var cancel = MakeButton("Cancel", (_, _) => Close());
        cancel.IsCancel = true;

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(_start);
        buttons.Children.Add(cancel);

        var bar = new DockPanel { Margin = new Thickness(0, 10, 0, 0), LastChildFill = true };
        DockPanel.SetDock(buttons, Dock.Right);
        bar.Children.Add(buttons);
        bar.Children.Add(_hint);

        var root = new DockPanel { Margin = new Thickness(12), LastChildFill = true };
        DockPanel.SetDock(intro, Dock.Top);
        DockPanel.SetDock(bar, Dock.Bottom);
        root.Children.Add(intro);
        root.Children.Add(bar);
        root.Children.Add(_text);
        Content = root;

        // Enter in the text adds a line, so Start has its own shortcut.
        // Escape is handled here too: in a Visual Studio modal dialog the
        // Cancel button's IsCancel did not close it.
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape)
            {
                e.Handled = true;
                Close();
                return;
            }

            if (e.Key == System.Windows.Input.Key.Enter
                && (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Control) != 0
                && _start.IsEnabled)
            {
                e.Handled = true;
                Accept();
            }
        };

        Refresh();
        Loaded += (_, _) =>
        {
            _text.Focus();
            _text.CaretIndex = 0;
        };
    }

    /// <summary>The note as edited; null unless the user chose Start.</summary>
    public string? Note { get; private set; }

    private static Button MakeButton(string label, RoutedEventHandler click)
    {
        var button = new Button
        {
            Content = label,
            MinWidth = 86,
            Height = 24,
            Margin = new Thickness(8, 0, 0, 0),
            Padding = new Thickness(10, 0, 10, 0),
        };
        // The Visual Studio button style, which follows the theme; a plain
        // WPF button stays light in the dark theme.
        button.SetResourceReference(FrameworkElement.StyleProperty, Microsoft.VisualStudio.Shell.VsResourceKeys.ButtonStyleKey);
        button.Click += click;
        return button;
    }

    // Start needs a note; missing sections are said, not enforced: the user
    // may have cut one on purpose.
    private void Refresh()
    {
        var empty = string.IsNullOrWhiteSpace(_text.Text);
        _start.IsEnabled = !empty;

        var missing = ChatHandoff.MissingSections(_text.Text);
        _hint.Text = empty
            ? "The note is empty."
            : missing.Count == 0
                ? ""
                : "No heading for: " + string.Join(", ", missing) + ".";
    }

    private void Accept()
    {
        Note = _text.Text.Replace("\r\n", "\n");
        DialogResult = true;
    }
}
