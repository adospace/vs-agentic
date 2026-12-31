using System.Windows;
using System.Windows.Controls;
using VsAgentic.UI.ViewModels.Banners;

namespace VsAgentic.VSExtension.ToolWindows.Banners;

public partial class LargeContextBannerControl : UserControl
{
    public LargeContextBannerControl()
    {
        InitializeComponent();
    }

    // The menu is a separate visual tree and does not inherit the
    // DataContext, so the items call the view model from here.
    private void OnDontAskAgainClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { ContextMenu: { } menu } button)
        {
            menu.PlacementTarget = button;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
            menu.IsOpen = true;
        }
    }

    private void OnInThisChatClick(object sender, RoutedEventArgs e) =>
        (DataContext as LargeContextBannerViewModel)?.NeverInChatCommand.Execute(null);

    private void OnNeverClick(object sender, RoutedEventArgs e) =>
        (DataContext as LargeContextBannerViewModel)?.NeverCommand.Execute(null);
}
