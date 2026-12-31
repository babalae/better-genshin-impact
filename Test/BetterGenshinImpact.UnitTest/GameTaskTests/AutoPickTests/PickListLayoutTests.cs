using BetterGenshinImpact.GameTask.AutoPick;
using OpenCvSharp;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.AutoPickTests;

/// <summary>
/// F 选项列表布局的计算
/// </summary>
public class PickListLayoutTests
{
    /// <summary>
    /// 选中行在列表的不同位置时，只返回可见范围内的行，由近到远、下方优先
    /// </summary>
    [Theory]
    [InlineData(396, new[] { 1, 2, 3, 4 })] // 5 行时选中第 1 行
    [InlineData(684, new[] { -1, -2, -3, -4 })] // 5 行时选中第 5 行
    [InlineData(540, new[] { 1, -1, 2, -2 })] // 只有 1 行，或选中中间一行
    [InlineData(504, new[] { 1, -1, 2 })] // 2 行时选中第 1 行，也可能是 4 行时选中第 2 行
    [InlineData(432, new[] { 1, 2, 3 })] // 4 行时选中第 1 行
    public void GetOtherRows_ReturnsVisibleRowsNearestFirst(int pickCenterY, int[] expectedOffsets)
    {
        var rows = PickListLayout.GetOtherRows(new Rect(1100, pickCenterY - 16, 32, 32), 1);

        Assert.Equal(expectedOffsets, rows.Select(row => row.Offset));
        Assert.All(rows, row => Assert.Equal(new Rect(1100, pickCenterY - 16 + row.Offset * 72, 32, 32), row.PickRect));
    }

    /// <summary>
    /// 低于 1080p 时行距随画面缩放
    /// </summary>
    [Fact]
    public void GetOtherRows_ScalesWithCapture()
    {
        const double scale = 900d / 1080;
        var rows = PickListLayout.GetOtherRows(new Rect(917, 317, 26, 26), scale);

        Assert.Equal([1, 2, 3, 4], rows.Select(row => row.Offset));
        Assert.Equal([377, 437, 497, 557], rows.Select(row => row.PickRect.Y));
    }
}
