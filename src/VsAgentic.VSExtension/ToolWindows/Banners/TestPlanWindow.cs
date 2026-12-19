using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using Microsoft.VisualStudio.Shell;
using VsAgentic.UI.ViewModels;

namespace VsAgentic.VSExtension.ToolWindows.Banners;

/// <summary>
/// The test plan of one chat in a window of its own, on top of the other
/// windows, so the steps stay in view while the user tests another app.
/// It has no owner: a window owned by Visual Studio is hidden with it, and
/// the user minimises Visual Studio to test. It closes when the plan does,
/// and when the chat closes.
/// </summary>
internal sealed class TestPlanWindow : Window
{
    private readonly ChatSessionViewModel _viewModel;

    public TestPlanWindow(ChatSessionViewModel viewModel)
    {
        _viewModel = viewModel;

        Topmost = true;
        ShowInTaskbar = true;
        Width = 380;
        Height = 480;
        MinWidth = 220;
        MinHeight = 120;
        WindowStartupLocation = WindowStartupLocation.Manual;
        SetResourceReference(BackgroundProperty, VsBrushes.ToolWindowBackgroundKey);
        SetResourceReference(ForegroundProperty, VsBrushes.WindowTextKey);

        DataContext = viewModel;
        SetBinding(TitleProperty, new Binding(nameof(ChatSessionViewModel.DisplayTitle))
        {
            StringFormat = "Test plan – {0}",
        });
        Content = new TestPlanControl { Margin = new Thickness(4) };

        viewModel.PropertyChanged += OnViewModelPropertyChanged;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ChatSessionViewModel.TestPlan)) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_viewModel.TestPlan is null) Close();
        }));
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        // Lets go of the chat's events in the control too.
        DataContext = null;
        base.OnClosed(e);
    }

    /// <summary>Brings the window back if it is open behind others or minimised.</summary>
    public void Reveal()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }
}
