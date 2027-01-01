using System.Drawing;
using BetterGenshinImpact.View.Controls.SidePanel;

namespace BetterGenshinImpact.UnitTest.ViewTests;

/// <summary>打开侧栏时，按窗口所在显示器的剩余空间决定窗口怎样变化。</summary>
public class SidePanelPlacementTests
{
    /// <summary>右边够时只加宽，不够时左移，放不下时占满；不伸到旁边的显示器。</summary>
    [Theory]
    [InlineData(100, 1050, 360, 0)]
    [InlineData(800, 1050, 360, 290)]
    [InlineData(0, 1700, 220, 0)]
    [InlineData(120, 1800, 120, 120)]
    [InlineData(0, 1920, 0, 0)]
    // 窗口有一部分在屏幕左侧或右侧之外
    [InlineData(-200, 1050, 360, 0)]
    [InlineData(1000, 1050, 360, 360)]
    public void Calculate_ShouldStayInWorkArea(int left, int width, int grow, int shift)
    {
        // 主显示器左边还有一台显示器，坐标为负
        Assert.Equal(new SidePanelPlacement(grow, shift),
            SidePanelPlacement.Calculate(new Rectangle(left, 50, width, 700), new Rectangle(0, 0, 1920, 1040), 360));
        Assert.Equal(new SidePanelPlacement(grow, shift),
            SidePanelPlacement.Calculate(new Rectangle(left - 1920, 50, width, 700), new Rectangle(-1920, 0, 1920, 1040), 360));
    }
}
