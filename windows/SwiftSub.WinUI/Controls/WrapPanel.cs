using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace SwiftSub.WinUI.Controls;

/// <summary>
/// Lightweight horizontal wrap panel for tags, chips, and restorable module buttons
/// so items wrap cleanly instead of clipping horizontally.
/// </summary>
public sealed partial class WrapPanel : Panel
{
    public double HorizontalSpacing
    {
        get => (double)GetValue(HorizontalSpacingProperty);
        set => SetValue(HorizontalSpacingProperty, value);
    }

    public static readonly DependencyProperty HorizontalSpacingProperty =
        DependencyProperty.Register(
            nameof(HorizontalSpacing),
            typeof(double),
            typeof(WrapPanel),
            new PropertyMetadata(6.0, OnSpacingChanged));

    public double VerticalSpacing
    {
        get => (double)GetValue(VerticalSpacingProperty);
        set => SetValue(VerticalSpacingProperty, value);
    }

    public static readonly DependencyProperty VerticalSpacingProperty =
        DependencyProperty.Register(
            nameof(VerticalSpacing),
            typeof(double),
            typeof(WrapPanel),
            new PropertyMetadata(6.0, OnSpacingChanged));

    private static void OnSpacingChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is WrapPanel panel)
        {
            panel.InvalidateMeasure();
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var infiniteWidth = double.IsInfinity(availableSize.Width);
        var maxWidth = infiniteWidth ? double.MaxValue : availableSize.Width;
        var childMeasureWidth = infiniteWidth ? double.PositiveInfinity : availableSize.Width;
        var hSpacing = HorizontalSpacing;
        var vSpacing = VerticalSpacing;

        double currentX = 0;
        double currentY = 0;
        double lineHeight = 0;
        double desiredWidth = 0;

        foreach (var child in Children)
        {
            if (child.Visibility == Visibility.Collapsed)
            {
                continue;
            }

            child.Measure(new Size(childMeasureWidth, availableSize.Height));
            var sz = child.DesiredSize;

            if (currentX > 0 && currentX + hSpacing + sz.Width > maxWidth)
            {
                desiredWidth = Math.Max(desiredWidth, currentX);
                currentX = 0;
                currentY += lineHeight + vSpacing;
                lineHeight = 0;
            }

            if (currentX > 0)
            {
                currentX += hSpacing;
            }

            currentX += sz.Width;
            lineHeight = Math.Max(lineHeight, sz.Height);
        }

        desiredWidth = Math.Max(desiredWidth, currentX);
        if (!infiniteWidth)
        {
            desiredWidth = Math.Min(desiredWidth, availableSize.Width);
        }

        var totalHeight = lineHeight > 0 ? currentY + lineHeight : currentY;
        return new Size(desiredWidth, totalHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var maxWidth = double.IsInfinity(finalSize.Width) || double.IsNaN(finalSize.Width)
            ? double.MaxValue
            : finalSize.Width;
        var hSpacing = HorizontalSpacing;
        var vSpacing = VerticalSpacing;

        double currentX = 0;
        double currentY = 0;
        double lineHeight = 0;

        foreach (var child in Children)
        {
            if (child.Visibility == Visibility.Collapsed)
            {
                continue;
            }

            var sz = child.DesiredSize;
            if (currentX > 0 && currentX + hSpacing + sz.Width > maxWidth)
            {
                currentX = 0;
                currentY += lineHeight + vSpacing;
                lineHeight = 0;
            }

            if (currentX > 0)
            {
                currentX += hSpacing;
            }

            child.Arrange(new Rect(currentX, currentY, sz.Width, sz.Height));
            currentX += sz.Width;
            lineHeight = Math.Max(lineHeight, sz.Height);
        }

        return finalSize;
    }
}
