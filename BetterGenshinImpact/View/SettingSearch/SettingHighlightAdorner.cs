using System;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace BetterGenshinImpact.View.SettingSearch;

/// <summary>跳转后短暂显示的高亮框：主题色描边和浅色底，停留一会儿后淡出，不影响鼠标操作。</summary>
internal sealed class SettingHighlightAdorner : Adorner
{
    /// <summary>描边粗细、圆角，以及比设置项向外扩出的距离。</summary>
    private const double BorderThickness = 2, CornerRadius = 6, Inflation = 6;

    /// <summary>底色的不透明度，保证文字仍然清楚。</summary>
    private const double FillOpacity = 0.14;

    /// <summary>淡入、停留、淡出的时长。</summary>
    private static readonly TimeSpan FadeInDuration = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan HoldDuration = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan FadeOutDuration = TimeSpan.FromMilliseconds(500);

    /// <summary>所在的装饰层。</summary>
    private readonly AdornerLayer _layer;

    /// <summary>底色与描边。</summary>
    private readonly Brush _fill;
    private readonly Pen _pen;

    /// <summary>准备画刷，不响应鼠标。</summary>
    private SettingHighlightAdorner(FrameworkElement element, AdornerLayer layer) : base(element)
    {
        _layer = layer;
        IsHitTestVisible = false;
        var accent = element.TryFindResource("AccentFillColorDefaultBrush") as Brush ?? SystemColors.HighlightBrush;
        _fill = accent.Clone();
        _fill.Opacity = FillOpacity;
        _pen = new Pen(accent, BorderThickness);
    }

    /// <summary>在元素上显示高亮，结束后自动移除；没有装饰层时返回 null。</summary>
    /// <param name="element">要高亮的元素</param>
    public static SettingHighlightAdorner? Show(FrameworkElement element)
    {
        if (AdornerLayer.GetAdornerLayer(element) is not { } layer) return null;
        var adorner = new SettingHighlightAdorner(element, layer);
        layer.Add(adorner);
        adorner.Play();
        return adorner;
    }

    /// <summary>立即移除。</summary>
    public void Remove()
    {
        BeginAnimation(OpacityProperty, null);
        _layer.Remove(this);
    }

    /// <summary>画出高亮框。</summary>
    protected override void OnRender(DrawingContext drawingContext)
    {
        var bounds = new Rect(AdornedElement.RenderSize);
        // 整张卡片自带边框，与它对齐；行没有边框，向外扩一些，不贴着文字
        if (AdornedElement is not System.Windows.Controls.Control) bounds.Inflate(Inflation, Inflation);
        drawingContext.DrawRoundedRectangle(_fill, _pen, bounds, CornerRadius, CornerRadius);
    }

    /// <summary>淡入、停留、淡出；系统关闭动画时直接出现和消失。</summary>
    private void Play()
    {
        var animate = SystemParameters.ClientAreaAnimation;
        var fadeIn = animate ? FadeInDuration : TimeSpan.Zero;
        var fadeOut = animate ? FadeOutDuration : TimeSpan.Zero;
        var animation = new DoubleAnimationUsingKeyFrames { Duration = fadeIn + HoldDuration + fadeOut };
        animation.KeyFrames.Add(new DiscreteDoubleKeyFrame(animate ? 0 : 1, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(fadeIn)));
        animation.KeyFrames.Add(new DiscreteDoubleKeyFrame(1, KeyTime.FromTimeSpan(fadeIn + HoldDuration)));
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(fadeIn + HoldDuration + fadeOut)));
        animation.Completed += (_, _) => _layer.Remove(this);
        BeginAnimation(OpacityProperty, animation);
    }
}
