using System;
using System.Windows;
using System.Windows.Controls;

namespace VsAgentic.UI.Controls;

/// <summary>
/// Shows one child: the first that fits the width on offer, or the last when
/// none does. For a label with shorter forms, listed from long to short.
/// Visibility is left alone, because changing it here would start another
/// layout pass.
/// </summary>
public sealed class FirstFitPanel : Panel
{
    private UIElement? _shown;

    protected override Size MeasureOverride(Size availableSize)
    {
        _shown = null;
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(new Size(double.PositiveInfinity, availableSize.Height));
            if (_shown is not null) continue;

            // The tolerance covers the rounding of layout to device pixels.
            if (child.DesiredSize.Width <= availableSize.Width + 0.5)
                _shown = child;
        }

        if (_shown is null && InternalChildren.Count > 0)
            _shown = InternalChildren[InternalChildren.Count - 1];

        return _shown?.DesiredSize ?? default;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        // A child arranged in an empty rectangle is clipped to nothing.
        foreach (UIElement child in InternalChildren)
            child.Arrange(child == _shown ? new Rect(finalSize) : default);

        return finalSize;
    }
}
