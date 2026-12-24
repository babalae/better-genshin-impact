using System;
using System.Collections.Generic;
using System.Linq;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.AutoPick;

/// <summary>
/// F 选项列表中的一行
/// </summary>
/// <param name="Offset">与当前选中行相差的行数，向下为正，向上为负，也就是需要滚动的格数</param>
/// <param name="PickRect">选中这一行时 F 键所在的位置</param>
public readonly record struct PickListRow(int Offset, Rect PickRect);

/// <summary>
/// F 选项列表的固定布局。行距固定、整体上下居中，所以由 F 键的位置就能算出其他行的位置，不需要检测文字。
/// </summary>
/// <remarks>暂不处理超过一屏的列表，只计算可见的行。</remarks>
public static class PickListLayout
{
    /// <summary>
    /// 1080p 下相邻两行的间距
    /// </summary>
    public const int RowPitch = 72;

    /// <summary>
    /// 1080p 下列表中心的纵坐标
    /// </summary>
    private const int CenterY = 540;

    /// <summary>
    /// 一屏最多显示的行数
    /// </summary>
    private const int MaxVisibleRows = 5;

    /// <summary>
    /// 计算除当前行以外可能存在的行，由近到远排列，距离相同时下方优先。
    /// 只按位置推算，不保证该行真的有选项。
    /// </summary>
    /// <param name="pickRect">F 键的位置，也就是当前选中行</param>
    /// <param name="scale">画面相对 1080p 的缩放比例</param>
    public static List<PickListRow> GetOtherRows(Rect pickRect, double scale)
    {
        var pitch = RowPitch * scale;
        var pickCenterY = pickRect.Y + pickRect.Height / 2d;
        // 最外侧一行的中心到列表中心的距离，多留四分之一行容纳识别误差
        var maxDistance = ((MaxVisibleRows - 1) / 2d + 0.25) * pitch;

        return Enumerable.Range(1, MaxVisibleRows - 1)
            .SelectMany(distance => new[] { distance, -distance })
            .Where(offset => Math.Abs(pickCenterY + offset * pitch - CenterY * scale) <= maxDistance)
            .Select(offset => new PickListRow(offset,
                new Rect(pickRect.X, pickRect.Y + (int)Math.Round(offset * pitch), pickRect.Width, pickRect.Height)))
            .ToList();
    }
}
