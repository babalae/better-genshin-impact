using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace BetterGenshinImpact.View.Controls.Llm;

/// <summary>模型选择器，内容见 LlmModelPickerViewModel；是否展开由控件自己负责，同一个选择可以显示在多个地方。</summary>
public partial class LlmModelPicker : UserControl
{
    /// <summary>是否使用没有边框的样式，用在输入框里。</summary>
    public static readonly DependencyProperty IsInlineProperty =
        DependencyProperty.Register(nameof(IsInline), typeof(bool), typeof(LlmModelPicker), new PropertyMetadata(false));

    /// <summary>列表与触发区右侧对齐，优先放在下面，放不下时放在上面。</summary>
    public static CustomPopupPlacementCallback PlaceList { get; } = (popup, target, _) =>
    [
        new CustomPopupPlacement(new Point(target.Width - popup.Width, target.Height), PopupPrimaryAxis.Horizontal),
        new CustomPopupPlacement(new Point(target.Width - popup.Width, -popup.Height), PopupPrimaryAxis.Horizontal)
    ];

    /// <summary>是否使用没有边框的样式，用在输入框里。</summary>
    public bool IsInline
    {
        get => (bool)GetValue(IsInlineProperty);
        set => SetValue(IsInlineProperty, value);
    }

    /// <summary>建立控件。</summary>
    public LlmModelPicker() => InitializeComponent();

    /// <summary>点击列表中的任何按钮后收起。</summary>
    private void CloseList(object sender, RoutedEventArgs e) => Trigger.IsChecked = false;

    /// <summary>滚轮只滚动列表，不传给所在的页面。</summary>
    private void KeepWheel(object sender, MouseWheelEventArgs e) => e.Handled = true;
}
