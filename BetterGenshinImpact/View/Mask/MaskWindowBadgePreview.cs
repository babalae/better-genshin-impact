using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using BetterGenshinImpact.Core.Mask;

namespace BetterGenshinImpact.View.Mask;

/// <summary>
/// 数值徽标预览：在遮罩编辑模式下以示例数值展示徽标外观，与运行时绘制层使用同一套绘制实现。
/// 徽标范围为相对本元素左上角的本层单位
/// </summary>
public sealed class MaskWindowBadgePreview : FrameworkElement
{
    public static readonly DependencyProperty BadgesProperty =
        DependencyProperty.Register(
            nameof(Badges),
            typeof(IReadOnlyList<MaskWindowDrawingBadge>),
            typeof(MaskWindowBadgePreview),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public MaskWindowBadgePreview()
    {
        IsHitTestVisible = false;
    }

    /// <summary>
    /// 要预览的徽标
    /// </summary>
    public IReadOnlyList<MaskWindowDrawingBadge>? Badges
    {
        get => (IReadOnlyList<MaskWindowDrawingBadge>?)GetValue(BadgesProperty);
        set => SetValue(BadgesProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var badges = Badges;
        if (badges == null || badges.Count == 0)
        {
            return;
        }

        // 与绘制层一致：细线按 DIP 换算到本层单位
        var metrics = MaskWindowLayerMetrics.From(this);
        var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        foreach (var badge in badges)
        {
            MaskWindowBadgeRenderer.Draw(dc, badge, badge.Bounds, metrics.DipToUnit, pixelsPerDip);
        }
    }
}
