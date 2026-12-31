using System.ComponentModel;
using System.Drawing.Design;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;
using VsAgentic.Services.IdeContext.External;

namespace VsAgentic.VSExtension.Options;

/// <summary>
/// Shows how to add the Visual Studio tools to each agent, with a Copy button.
/// Opened from Tools → Options. It changes no agent's configuration itself.
/// </summary>
internal sealed class ConnectAgentDialog : DialogWindow
{
    private readonly StackPanel _agents;
    private readonly bool _isAllowed;

    public ConnectAgentDialog(bool isAllowed)
    {
        _isAllowed = isAllowed;
        Title = "Set up access from another agent";
        Width = 720;
        Height = 560;
        MinWidth = 420;
        MinHeight = 300;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        HasMinimizeButton = false;
        SetResourceReference(BackgroundProperty, EnvironmentColors.ToolWindowBackgroundBrushKey);

        _agents = new StackPanel();
        _agents.Children.Add(MakeText("Preparing the helper program…"));

        var close = MakeButton("Close");
        close.Click += (_, _) => Close();
        close.IsCancel = true;
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.Margin = new Thickness(0, 10, 0, 0);

        var root = new DockPanel { Margin = new Thickness(12), LastChildFill = true };
        DockPanel.SetDock(close, Dock.Bottom);
        root.Children.Add(close);
        root.Children.Add(new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _agents,
        });
        Content = root;

        Loaded += (_, _) => _ = LoadAsync();
    }

    // Started on the dialog's thread, so it resumes there.
    private async System.Threading.Tasks.Task LoadAsync()
    {
        string helperPath;
        try
        {
            var task = VsAgenticPackage.InstallExternalAgentHelperAsync();
            if (task is null)
            {
                ShowMessage("VsAgentic is not loaded yet. Open the VsAgentic session list, then try again.");
                return;
            }
            helperPath = await task;
        }
        catch (Exception ex)
        {
            ShowMessage("The helper program could not be installed: " + ex.Message);
            return;
        }

        _agents.Children.Clear();
        if (!_isAllowed)
        {
            var warning = MakeText(
                "Other agents cannot connect yet. Set \"Let other agents use Visual Studio tools\" to True " +
                "and click OK in Options.");
            warning.FontWeight = FontWeights.SemiBold;
            warning.Margin = new Thickness(0, 0, 0, 10);
            _agents.Children.Add(warning);
        }
        _agents.Children.Add(MakeText(
            "Add the tools to an agent once. The agent then finds the Visual Studio that has its folder open. " +
            "Visual Studio asks you when an agent uses the tools for the first time."));

        foreach (var command in ExternalAgentSetup.BuildCommands(helperPath))
            AddAgent(command);
    }

    private void AddAgent(ExternalAgentCommand command)
    {
        var title = MakeText(command.Agent);
        title.FontWeight = FontWeights.SemiBold;
        title.Margin = new Thickness(0, 14, 0, 2);
        _agents.Children.Add(title);

        var copy = MakeButton("Copy");
        copy.VerticalAlignment = VerticalAlignment.Top;
        copy.Margin = new Thickness(8, 0, 0, 0);
        copy.Click += (_, _) => copy.Content = TryCopy(command.Text) ? "Copied" : "Copy failed";
        AutomationProperties.SetName(copy, "Copy for " + command.Agent);

        var text = new TextBox
        {
            Text = command.Text,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 12,
            Padding = new Thickness(6),
        };
        text.SetResourceReference(BackgroundProperty, EnvironmentColors.ToolWindowBackgroundBrushKey);
        text.SetResourceReference(ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
        text.SetResourceReference(BorderBrushProperty, EnvironmentColors.ToolWindowBorderBrushKey);
        AutomationProperties.SetName(text, command.Agent + ". " + command.Hint);

        var row = new DockPanel { Margin = new Thickness(0, 4, 0, 0), LastChildFill = true };
        DockPanel.SetDock(copy, Dock.Right);
        row.Children.Add(copy);
        row.Children.Add(text);

        _agents.Children.Add(MakeText(command.Hint));
        _agents.Children.Add(row);
    }

    private void ShowMessage(string message)
    {
        _agents.Children.Clear();
        _agents.Children.Add(MakeText(message));
    }

    private static TextBlock MakeText(string text)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        block.SetResourceReference(TextBlock.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
        return block;
    }

    private static Button MakeButton(string label)
    {
        var button = new Button { Content = label, MinWidth = 86, MinHeight = 24 };
        button.SetResourceReference(StyleProperty, VsResourceKeys.ThemedDialogButtonStyleKey);
        return button;
    }

    private static bool TryCopy(string text)
    {
        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            // Another program can hold the clipboard for a moment.
            return false;
        }
    }
}

/// <summary>Shows the "…" button on the "Set up access from another agent" row of the options grid.</summary>
internal sealed class ConnectAgentEditor : UITypeEditor
{
    public override UITypeEditorEditStyle GetEditStyle(ITypeDescriptorContext? context) => UITypeEditorEditStyle.Modal;

    public override object? EditValue(ITypeDescriptorContext? context, IServiceProvider? provider, object? value)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        // The value in the grid, also before the user clicks OK in Options.
        new ConnectAgentDialog((context?.Instance as VsAgenticOptionsPage)?.AllowOtherAgents == true).ShowModal();
        return value;
    }
}
