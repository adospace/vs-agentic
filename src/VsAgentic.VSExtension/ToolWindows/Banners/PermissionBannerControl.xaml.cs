using System;
using System.Windows;
using System.Windows.Controls;

namespace VsAgentic.VSExtension.ToolWindows.Banners;

public partial class PermissionBannerControl : UserControl
{
    public PermissionBannerControl()
    {
        InitializeComponent();
    }

    private void MoreAllowButton_Click(object sender, RoutedEventArgs e)
    {
        MoreAllowPopup.IsOpen = !MoreAllowPopup.IsOpen;
    }

    /// <summary>
    /// A click inside the popup does not close it, so each choice closes it
    /// itself. The bound command still runs: Click fires alongside it.
    /// </summary>
    private void MoreAllowChoice_Click(object sender, RoutedEventArgs e)
    {
        MoreAllowPopup.IsOpen = false;
    }

    /// <summary>
    /// Other... shows the text box: the cursor goes into it, so the answer can
    /// be typed at once. Back hides it again: when the cursor was in it, it
    /// goes to Other..., so the keyboard user stays on the banner rather than
    /// losing the focus with the hidden box.
    ///
    /// Deferred to the next layout pass, because the other half of the banner
    /// changes its visibility in the same change and a collapsed element
    /// cannot take the focus. The question card waits the same way.
    /// </summary>
    private void AlternativeBox_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
        {
            FocusWhenShown(AlternativeBox);
        }
        else if (AlternativeBox.IsKeyboardFocusWithin)
        {
            FocusWhenShown(OtherButton);
        }
    }

    private void FocusWhenShown(UIElement element)
    {
        // The subscription drops itself after the first pass.
        void Focus(object? _, EventArgs __)
        {
            LayoutUpdated -= Focus;
            if (element.IsVisible) element.Focus();
        }

        LayoutUpdated += Focus;
    }
}
