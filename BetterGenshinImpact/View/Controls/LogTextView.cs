using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using BetterGenshinImpact.ViewModel.Games;
using Serilog.Events;

namespace BetterGenshinImpact.View.Controls;

/// <summary>
/// 只读的日志文字，可以跨行选中复制。默认停在最新一条；用户往上翻或选中文字后停住，见 <see cref="IsFollowing"/>。
/// </summary>
public sealed class LogTextView : RichTextBox
{
    /// <summary>
    /// 时间占用的宽度，换行后的正文与第一行对齐
    /// </summary>
    private const double TimeWidth = 62;

    /// <summary>
    /// 要显示的日志，从旧到新
    /// </summary>
    public static readonly DependencyProperty ItemsProperty = DependencyProperty.Register(
        nameof(Items), typeof(ObservableCollection<GameLogItem>), typeof(LogTextView), new PropertyMetadata(null, OnItemsChanged));

    /// <summary>
    /// 是否跟随最新一条；设为 true 时滚动到最新
    /// </summary>
    public static readonly DependencyProperty IsFollowingProperty = DependencyProperty.Register(
        nameof(IsFollowing), typeof(bool), typeof(LogTextView), new PropertyMetadata(true, OnIsFollowingChanged));

    /// <summary>
    /// 右键菜单针对的文字：选中的内容，没有选中时为鼠标所在的一条
    /// </summary>
    private static readonly DependencyPropertyKey MenuTextPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(MenuText), typeof(string), typeof(LogTextView), new PropertyMetadata(string.Empty));

    /// <inheritdoc cref="MenuTextPropertyKey" />
    public static readonly DependencyProperty MenuTextProperty = MenuTextPropertyKey.DependencyProperty;

    /// <summary>
    /// 创建没有内容的控件
    /// </summary>
    public LogTextView()
    {
        IsReadOnly = true;
        IsUndoEnabled = false;
        // 上方的空白随内容滚动：第一行不贴着边缘，往下滚动后不占位置
        Document = new FlowDocument { PagePadding = new Thickness(0, 10, 0, 0) };
        AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnScrollChanged));
    }

    /// <inheritdoc cref="ItemsProperty" />
    public ObservableCollection<GameLogItem>? Items
    {
        get => (ObservableCollection<GameLogItem>?)GetValue(ItemsProperty);
        set => SetValue(ItemsProperty, value);
    }

    /// <inheritdoc cref="IsFollowingProperty" />
    public bool IsFollowing
    {
        get => (bool)GetValue(IsFollowingProperty);
        set => SetValue(IsFollowingProperty, value);
    }

    /// <inheritdoc cref="MenuTextPropertyKey" />
    public string MenuText => (string)GetValue(MenuTextProperty);

    /// <summary>
    /// 换成另一份日志，例如切换了账号：重新显示全部内容并回到最新
    /// </summary>
    private static void OnItemsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var view = (LogTextView)d;
        if (e.OldValue is ObservableCollection<GameLogItem> oldItems)
        {
            CollectionChangedEventManager.RemoveHandler(oldItems, view.OnCollectionChanged);
        }

        if (e.NewValue is ObservableCollection<GameLogItem> newItems)
        {
            CollectionChangedEventManager.AddHandler(newItems, view.OnCollectionChanged);
        }

        view.Rebuild();
        view.SetCurrentValue(IsFollowingProperty, true);
    }

    /// <summary>
    /// 日志只会在末尾增加、从开头删除，或者清空
    /// </summary>
    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add:
                foreach (GameLogItem item in e.NewItems!)
                {
                    Document.Blocks.Add(CreateParagraph(item));
                }

                break;
            case NotifyCollectionChangedAction.Remove:
                Document.Blocks.Remove(Document.Blocks.FirstBlock);
                break;
            default:
                Rebuild();
                break;
        }
    }

    /// <summary>
    /// 重新生成全部内容
    /// </summary>
    private void Rebuild()
    {
        BeginChange();
        Document.Blocks.Clear();
        foreach (var item in Items ?? [])
        {
            Document.Blocks.Add(CreateParagraph(item));
        }

        EndChange();
    }

    /// <summary>
    /// 一条日志：时间颜色较浅，警告和错误的正文用颜色区分
    /// </summary>
    private static Paragraph CreateParagraph(GameLogItem item)
    {
        // 数字等宽，每一行的正文才能对齐
        var time = new Run(item.Time + "  ") { Typography = { NumeralAlignment = FontNumeralAlignment.Tabular } };
        time.SetResourceReference(TextElement.ForegroundProperty, "TextFillColorTertiaryBrush");
        var text = new Run(item.Text);
        if (item.Level >= LogEventLevel.Warning)
        {
            text.SetResourceReference(TextElement.ForegroundProperty,
                item.Level == LogEventLevel.Warning ? "SystemFillColorCautionBrush" : "SystemFillColorCriticalBrush");
        }

        return new Paragraph { Margin = new Thickness(TimeWidth, 0, 0, 3), TextIndent = -TimeWidth, Inlines = { time, text } };
    }

    /// <summary>
    /// 回到最新时取消选中，否则新日志到来时又会停住
    /// </summary>
    private static void OnIsFollowingChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
        {
            var view = (LogTextView)d;
            view.Selection.Select(view.Document.ContentEnd, view.Document.ContentEnd);
            view.ScrollToEnd();
        }
    }

    /// <summary>
    /// 内容或大小变化时跟到最新；只有位置变化时是用户在滚动，滚到底部恢复跟随
    /// </summary>
    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0)
        {
            if (IsFollowing)
            {
                ScrollToEnd();
            }
        }
        else if (e.VerticalChange != 0)
        {
            SetCurrentValue(IsFollowingProperty, e.VerticalOffset + e.ViewportHeight >= e.ExtentHeight - 1);
        }
    }

    /// <summary>
    /// 打开菜单前记下它针对的文字
    /// </summary>
    protected override void OnContextMenuOpening(ContextMenuEventArgs e)
    {
        var range = Selection.IsEmpty && GetPositionFromPoint(Mouse.GetPosition(this), true)?.Paragraph is { } line
            ? new TextRange(line.ContentStart, line.ContentEnd)
            : Selection;
        SetValue(MenuTextPropertyKey, range.Text.Trim());
        base.OnContextMenuOpening(e);
    }

    /// <summary>
    /// 选中文字后停住，避免正在选的内容被新日志推走
    /// </summary>
    protected override void OnSelectionChanged(RoutedEventArgs e)
    {
        base.OnSelectionChanged(e);
        if (!Selection.IsEmpty)
        {
            SetCurrentValue(IsFollowingProperty, false);
        }
    }
}
