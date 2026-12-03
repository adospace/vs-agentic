using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using VsAgentic.UI.ViewModels.Banners;

namespace VsAgentic.VSExtension.ToolWindows.Banners;

/// <summary>
/// The answers on the pinned question. The keys are the card's: Alt+N picks
/// the nth row, Other included, and Ctrl+Enter sends. Unlike the card, the
/// list does not take the focus when it comes up: it comes up when a turn
/// ends, and the user may be typing somewhere else by then.
/// </summary>
public partial class PinnedQuestionAnswersControl : UserControl
{
    public PinnedQuestionAnswersControl()
    {
        InitializeComponent();
    }

    // On the tunnelling event, so the Other box does not see the keys first.
    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not PinnedQuestionViewModel { Choice: { } choice } vm) return;

        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            if (vm.SendAnswerCommand.CanExecute(null))
                vm.SendAnswerCommand.Execute(null);
            e.Handled = true;
            return;
        }

        // Alt turns the real key into SystemKey.
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (Keyboard.Modifiers != ModifierKeys.Alt || OrdinalOf(key) is not int ordinal) return;

        if (ordinal == choice.OtherOrdinal)
        {
            choice.SelectOther();
            OtherTextBox.Focus();
            e.Handled = true;
            return;
        }

        if (!choice.SelectOption(ordinal)) return;
        FindOptions(this).FirstOrDefault(o => o.DataContext is OptionViewModel option && option.Ordinal == ordinal)?.Focus();
        e.Handled = true;
    }

    private static IEnumerable<ToggleButton> FindOptions(DependencyObject root)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ToggleButton { DataContext: OptionViewModel } toggle)
            {
                yield return toggle;
                continue;
            }
            foreach (var nested in FindOptions(child)) yield return nested;
        }
    }

    private static int? OrdinalOf(Key key) => key switch
    {
        >= Key.D1 and <= Key.D9 => key - Key.D1 + 1,
        >= Key.NumPad1 and <= Key.NumPad9 => key - Key.NumPad1 + 1,
        _ => null,
    };
}
