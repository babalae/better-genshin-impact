using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace BetterGenshinImpact.View.Controls.Agent;

/// <summary>
/// 等待助手回复时的一句话：一道亮光从左到右反复扫过，表示还在处理；换成另一句时淡入并略微上移。
/// 系统关闭了动画效果时，只显示静止的文字。
/// </summary>
public sealed class AgentWaitingTextBlock : TextBlock
{
    /// <summary>亮光扫过一遍的时间。</summary>
    private static readonly TimeSpan SweepDuration = TimeSpan.FromSeconds(2);

    /// <summary>亮光从中间到边缘的宽度，以整句话的宽度为 1。</summary>
    private const double GlowRadius = 0.35;

    /// <summary>亮光以外的文字的不透明度，接近次要文字的颜色。</summary>
    private const double DimOpacity = 0.6;

    /// <summary>换一句话时过渡的时间。</summary>
    private static readonly TimeSpan TransitionDuration = TimeSpan.FromMilliseconds(200);

    /// <summary>换一句话时上移的距离。</summary>
    private const double TransitionOffset = 4;

    /// <summary>亮光中间的位置：0 为句首，1 为句尾。平时停在句首之外，看不到亮光。</summary>
    private readonly TranslateTransform _glow = new(-GlowRadius, 0);

    /// <summary>换一句话时的上移。</summary>
    private readonly TranslateTransform _offset = new();

    /// <summary>换成另一句时重新播放；原有的处理仍然执行。</summary>
    static AgentWaitingTextBlock() => TextProperty.OverrideMetadata(typeof(AgentWaitingTextBlock),
        new FrameworkPropertyMetadata((sender, _) => ((AgentWaitingTextBlock)sender).Play()));

    /// <summary>准备亮光。用遮罩而不是渐变的文字颜色，这样不用关心主题，也不受句子长短的影响。</summary>
    public AgentWaitingTextBlock()
    {
        var dim = Color.FromScRgb((float)DimOpacity, 0, 0, 0);
        OpacityMask = new LinearGradientBrush([new GradientStop(dim, 0), new GradientStop(Colors.Black, 0.5), new GradientStop(dim, 1)],
            new Point(-GlowRadius, 0), new Point(GlowRadius, 0)) { RelativeTransform = _glow };
        RenderTransform = _offset;
        IsVisibleChanged += (_, _) => Play();
    }

    /// <summary>播放过渡和亮光。看不见时必须停下：循环的动画不会自己停，会让界面一直重绘。</summary>
    private void Play()
    {
        var isPlaying = IsVisible && Text.Length > 0 && SystemParameters.ClientAreaAnimation;

        // 1. 过渡
        BeginAnimation(OpacityProperty, isPlaying ? new DoubleAnimation(0, 1, TransitionDuration) : null);
        _offset.BeginAnimation(TranslateTransform.YProperty,
            isPlaying ? new DoubleAnimation(TransitionOffset, 0, TransitionDuration) { EasingFunction = new QuadraticEase() } : null);

        // 2. 亮光：从句首之外扫到句尾之外，循环时看不出接缝
        _glow.BeginAnimation(TranslateTransform.XProperty,
            isPlaying ? new DoubleAnimation(-GlowRadius, 1 + GlowRadius, SweepDuration) { RepeatBehavior = RepeatBehavior.Forever } : null);
    }
}
