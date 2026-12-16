using System;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Threading;
using VsAgentic.UI.ViewModels;

namespace VsAgentic.VSExtension.ToolWindows.Banners;

/// <summary>
/// The test plan's steps, on the card above the input box and in the
/// separate window. The DataContext is the chat's view model, so both show
/// the one plan and a report from either goes to the chat's input box.
/// </summary>
public partial class TestPlanControl : UserControl
{
    public static readonly DependencyProperty InChatProperty = DependencyProperty.Register(
        nameof(InChat), typeof(bool), typeof(TestPlanControl),
        new PropertyMetadata(false, (d, e) => d.SetValue(InWindowPropertyKey, !(bool)e.NewValue)));

    private static readonly DependencyPropertyKey InWindowPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(InWindow), typeof(bool), typeof(TestPlanControl), new PropertyMetadata(true));

    public static readonly DependencyProperty InWindowProperty = InWindowPropertyKey.DependencyProperty;

    private ChatSessionViewModel? _viewModel;

    public TestPlanControl()
    {
        InitializeComponent();
        DataContextChanged += (_, e) => Attach(e.NewValue as ChatSessionViewModel);
    }

    /// <summary>
    /// On the card in the chat: the header folds the steps, and the card has
    /// the buttons that close the plan and open the separate window. Not in
    /// the chat, the steps always show.
    /// </summary>
    public bool InChat
    {
        get => (bool)GetValue(InChatProperty);
        set => SetValue(InChatProperty, value);
    }

    /// <summary>The opposite of <see cref="InChat"/>, for bindings.</summary>
    public bool InWindow => (bool)GetValue(InWindowProperty);

    /// <summary>The most the list of steps takes before it scrolls.</summary>
    public double StepsMaxHeight
    {
        get => StepsScroller.MaxHeight;
        set => StepsScroller.MaxHeight = value;
    }

    /// <summary>The button that opens the plan in the separate window.</summary>
    public event EventHandler? OpenWindowRequested;

    private void OnOpenWindowClick(object sender, RoutedEventArgs e) =>
        OpenWindowRequested?.Invoke(this, EventArgs.Empty);

    // The window drops its DataContext when it closes, which lets go of the
    // chat's event here too.
    private void Attach(ChatSessionViewModel? viewModel)
    {
        if (_viewModel is not null) _viewModel.TestPlanUpdated -= OnTestPlanUpdated;
        _viewModel = viewModel;
        if (_viewModel is not null) _viewModel.TestPlanUpdated += OnTestPlanUpdated;
    }

    private void OnTestPlanUpdated(bool currentMoved) =>
        Dispatcher.BeginInvoke(new Action(() => ShowUpdate(currentMoved)), DispatcherPriority.Loaded);

    // After the layout pass, so the peer reads the new name. When the current
    // step changed, the list scrolls to its title; otherwise the list stays
    // where the user scrolled it. Only the card in the chat speaks: the
    // window shows the same change, and Narrator would read it twice.
    private void ShowUpdate(bool currentMoved)
    {
        if (!IsVisible) return;

        if (InChat)
        {
            var peer = UIElementAutomationPeer.FromElement(Header)
                       ?? UIElementAutomationPeer.CreatePeerForElement(Header);
            peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }

        if (currentMoved && _viewModel is { TestPlan.CurrentStep: { } current }
            && StepsScroller.IsVisible
            && StepList.ItemContainerGenerator.ContainerFromItem(current) is FrameworkElement row)
        {
            // The top of the step: a long step would otherwise be brought in
            // by its end, past its title.
            var top = row.TransformToAncestor(StepsScroller).Transform(new Point(0, 0)).Y;
            StepsScroller.ScrollToVerticalOffset(StepsScroller.VerticalOffset + top);
        }
    }
}
