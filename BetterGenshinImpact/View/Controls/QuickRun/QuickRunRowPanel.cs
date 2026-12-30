using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using BetterGenshinImpact.ViewModel.Pages.QuickRun;

namespace BetterGenshinImpact.View.Controls.QuickRun;

/// <summary>
/// 把一行内容按列放置：列宽相等，每个内容从指定的列开始，可以占几列。
/// 列表滚动时一行会反复换成别的内容，这里沿用已经建立的控件，只更换数据。
/// </summary>
public sealed class QuickRunRowPanel : Panel
{
    /// <summary><see cref="Slots"/> 的依赖属性。</summary>
    public static readonly DependencyProperty SlotsProperty = DependencyProperty.Register(nameof(Slots), typeof(IReadOnlyList<QuickRunSlot>),
        typeof(QuickRunRowPanel), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure,
            (sender, _) => ((QuickRunRowPanel)sender).UpdateChildren()));

    /// <summary><see cref="Columns"/> 的依赖属性。</summary>
    public static readonly DependencyProperty ColumnsProperty = DependencyProperty.Register(nameof(Columns), typeof(int),
        typeof(QuickRunRowPanel), new FrameworkPropertyMetadata(1, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary><see cref="ItemTemplate"/> 的依赖属性。</summary>
    public static readonly DependencyProperty ItemTemplateProperty = DependencyProperty.Register(nameof(ItemTemplate), typeof(DataTemplate),
        typeof(QuickRunRowPanel), new PropertyMetadata(null, (sender, _) => ((QuickRunRowPanel)sender).UpdateChildren()));

    /// <summary><see cref="Host"/> 的依赖属性。</summary>
    public static readonly DependencyProperty HostProperty = DependencyProperty.Register(nameof(Host), typeof(object),
        typeof(QuickRunRowPanel), new PropertyMetadata(null));

    /// <summary>
    /// 页面的数据，内容里的按钮从这里取命令。列表回收的行会暂时脱离界面，这时新建的内容向上找不到页面，
    /// 按钮会一直没有命令；行本身是在界面里建立的，所以由它保存。
    /// </summary>
    public object? Host
    {
        get => GetValue(HostProperty);
        set => SetValue(HostProperty, value);
    }

    /// <summary>要显示的内容与位置；没有时整行不占高度。</summary>
    public IReadOnlyList<QuickRunSlot>? Slots
    {
        get => (IReadOnlyList<QuickRunSlot>?)GetValue(SlotsProperty);
        set => SetValue(SlotsProperty, value);
    }

    /// <summary>一共分成几列。</summary>
    public int Columns
    {
        get => (int)GetValue(ColumnsProperty);
        set => SetValue(ColumnsProperty, value);
    }

    /// <summary>每个内容的模板。</summary>
    public DataTemplate? ItemTemplate
    {
        get => (DataTemplate?)GetValue(ItemTemplateProperty);
        set => SetValue(ItemTemplateProperty, value);
    }

    /// <summary>列之间的距离。</summary>
    public double Gap { get; set; } = 12;

    /// <summary>更换各个内容；多出来的控件隐藏，留给以后更长的行。</summary>
    private void UpdateChildren()
    {
        // 模板还没有设置时建立的控件没有外观，等设置后再建立
        if (ItemTemplate is null) return;
        var slots = Slots ?? [];
        for (var i = 0; i < Math.Max(slots.Count, Children.Count); i++)
        {
            if (i == Children.Count) Children.Add(new ContentPresenter { ContentTemplate = ItemTemplate });
            var child = (ContentPresenter)Children[i];
            child.Visibility = i < slots.Count ? Visibility.Visible : Visibility.Collapsed;
            if (i < slots.Count) child.Content = slots[i].Content;
        }
    }

    /// <inheritdoc />
    protected override Size MeasureOverride(Size availableSize)
    {
        var slots = Slots ?? [];
        var height = 0d;
        for (var i = 0; i < slots.Count && i < Children.Count; i++)
        {
            Children[i].Measure(new Size(GetWidth(availableSize.Width, slots[i].ColumnSpan), double.PositiveInfinity));
            height = Math.Max(height, Children[i].DesiredSize.Height);
        }

        return new Size(double.IsFinite(availableSize.Width) ? availableSize.Width : 0, height);
    }

    /// <inheritdoc />
    protected override Size ArrangeOverride(Size finalSize)
    {
        var slots = Slots ?? [];
        for (var i = 0; i < slots.Count && i < Children.Count; i++)
            Children[i].Arrange(new Rect(slots[i].Column * (GetWidth(finalSize.Width, 1) + Gap), 0,
                GetWidth(finalSize.Width, slots[i].ColumnSpan), finalSize.Height));
        return finalSize;
    }

    /// <summary>几列内容的宽度，包括它们之间的距离。</summary>
    private double GetWidth(double total, int span)
    {
        var column = (total - Gap * (Columns - 1)) / Math.Max(1, Columns);
        return double.IsFinite(column) ? Math.Max(0, column * span + Gap * (span - 1)) : double.PositiveInfinity;
    }
}
