using System.Windows;
using System.Windows.Media;
using BetterGenshinImpact.Core.Mask;
using BetterGenshinImpact.View.Mask;

namespace BetterGenshinImpact.UnitTest.CoreTests.MaskTests;

/// <summary>文字面板自动缩小字号：正文必须完整显示，不能截断。</summary>
public sealed class MaskWindowTextPanelRendererTests
{
    /// <summary>默认字号与 1920x1080 下的默认展示区域。</summary>
    private const double FontSize = 26;
    private const double Width = 1080;
    private const double Height = 360;

    /// <summary>放得下时保持用户设置的字号。</summary>
    [Fact]
    public void FitFontSize_ShortBody_KeepsFontSize()
    {
        Assert.Equal(FontSize, MaskWindowTextPanelRenderer.FitFontSize(CreatePanel(70), FontSize, 1, Width, Height, 1));
    }

    /// <summary>放不下时缩小字号，缩小后完整内容不超出展示区域。</summary>
    [Fact]
    public void FitFontSize_LongBody_ShrinksUntilContentFits()
    {
        var panel = CreatePanel(640);

        var fontSize = MaskWindowTextPanelRenderer.FitFontSize(panel, FontSize, 1, Width, Height, 1);

        Assert.InRange(fontSize, 10, FontSize - 1);
        Assert.InRange(MaskWindowTextPanelRenderer.MeasureHeight(panel, fontSize, Width, 1), 0, Height);
    }

    /// <summary>区域过小时停在字号下限，不会缩到无法辨认；原字号更小时不会反而放大。</summary>
    [Theory]
    [InlineData(FontSize, 10)]
    [InlineData(8, 8)]
    public void FitFontSize_TinyArea_StopsAtMinimum(double fontSize, double expected)
    {
        Assert.Equal(expected, MaskWindowTextPanelRenderer.FitFontSize(CreatePanel(640), fontSize, 1, 200, 80, 1));
    }

    /// <summary>创建指定正文字数的面板。</summary>
    private static MaskWindowDrawingTextPanel CreatePanel(int length) => new(
        Rect.Empty,
        new string('文', length),
        new MaskWindowDrawingTextPanelStyle(Colors.White, Colors.Black, Colors.Gold, FontSize),
        "剧情简介");
}
