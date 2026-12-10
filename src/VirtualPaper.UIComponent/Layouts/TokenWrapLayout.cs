using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace VirtualPaper.UIComponent.Layouts;

/// <summary>少量信息标签按实际宽度换行，超宽项重新按容器宽度测量，保留完整文字</summary>
public sealed partial class TokenWrapLayout : NonVirtualizingLayout {
    public double Spacing {
        get => (double)GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register(
        nameof(Spacing), typeof(double), typeof(TokenWrapLayout),
        new PropertyMetadata(6d, (owner, _) => ((TokenWrapLayout)owner).InvalidateMeasure()));

    protected override Size MeasureOverride(NonVirtualizingLayoutContext context, Size availableSize) {
        double width = Math.Max(0, availableSize.Width);
        foreach (var child in context.Children) {
            child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            if (child.DesiredSize.Width > width) child.Measure(new Size(width, double.PositiveInfinity));
        }
        Size result = Place(context, width, arrange: false);
        return new Size(double.IsFinite(width) ? width : result.Width, result.Height);
    }

    protected override Size ArrangeOverride(NonVirtualizingLayoutContext context, Size finalSize) {
        Place(context, Math.Max(0, finalSize.Width), arrange: true);
        return finalSize;
    }

    private Size Place(NonVirtualizingLayoutContext context, double width, bool arrange) {
        double gap = double.IsFinite(Spacing) ? Math.Max(0, Spacing) : 6;
        double x = 0, y = 0, lineHeight = 0, usedWidth = 0;
        foreach (var child in context.Children) {
            double itemWidth = Math.Min(width, child.DesiredSize.Width);
            double itemHeight = child.DesiredSize.Height;
            if (x > 0 && x + itemWidth > width) {
                y += lineHeight + gap;
                x = lineHeight = 0;
            }
            if (arrange) child.Arrange(new Rect(x, y, itemWidth, itemHeight));
            usedWidth = Math.Max(usedWidth, x + itemWidth);
            x += itemWidth + gap;
            lineHeight = Math.Max(lineHeight, itemHeight);
        }
        return new Size(usedWidth, y + lineHeight);
    }
}
