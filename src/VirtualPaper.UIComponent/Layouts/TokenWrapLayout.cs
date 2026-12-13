using System;
using System.Collections.Specialized;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace VirtualPaper.UIComponent.Layouts;

/// <summary>少量信息标签按实际宽度换行，超宽项重新按容器宽度测量，保留完整文字</summary>
public sealed partial class TokenWrapLayout : VirtualizingLayout {
    private sealed record LayoutState(UIElement[] Children);
    public double Spacing {
        get => (double)GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register(
        nameof(Spacing), typeof(double), typeof(TokenWrapLayout),
        new PropertyMetadata(6d, (owner, _) => ((TokenWrapLayout)owner).InvalidateMeasure()));

    protected override Size MeasureOverride(VirtualizingLayoutContext context, Size availableSize) {
        double width = Math.Max(0, availableSize.Width);
        // ItemsRepeater 重置数据源时按当前索引重新获取元素，不枚举适配器中已回收的旧子项
        var children = new UIElement[context.ItemCount];
        for (int i = 0; i < children.Length; i++) {
            var child = context.GetOrCreateElementAt(i);
            children[i] = child;
            child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            if (child.DesiredSize.Width > width) child.Measure(new Size(width, double.PositiveInfinity));
        }
        context.LayoutState = new LayoutState(children);
        Size result = Place(children, width, arrange: false);
        return new Size(double.IsFinite(width) ? width : result.Width, result.Height);
    }

    protected override Size ArrangeOverride(VirtualizingLayoutContext context, Size finalSize) {
        Place((context.LayoutState as LayoutState)?.Children ?? [], Math.Max(0, finalSize.Width), arrange: true);
        return finalSize;
    }

    protected override void OnItemsChangedCore(VirtualizingLayoutContext context, object source, NotifyCollectionChangedEventArgs args) {
        RecycleChildren(context);
        InvalidateMeasure();
    }

    protected override void UninitializeForContextCore(VirtualizingLayoutContext context) => RecycleChildren(context);

    private static void RecycleChildren(VirtualizingLayoutContext context) {
        if (context.LayoutState is LayoutState state) {
            foreach (var child in state.Children) {
                // 整体替换 ItemsSource 时虚拟布局负责回收；集合通知已回收的元素则跳过
                if (VisualTreeHelper.GetParent(child) is ItemsRepeater owner && owner.GetElementIndex(child) >= 0)
                    context.RecycleElement(child);
            }
        }
        context.LayoutState = null;
    }

    private Size Place(UIElement[] children, double width, bool arrange) {
        double gap = double.IsFinite(Spacing) ? Math.Max(0, Spacing) : 6;
        double x = 0, y = 0, lineHeight = 0, usedWidth = 0;
        foreach (var child in children) {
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
