using System;
using System.Windows;

namespace BetterGenshinImpact.GameTask.SkillCd;

/// <summary>
/// 技能 CD 计时器的布局：以侧边栏 4 个角色头像为锚点，按用户偏移和缩放计算计时器位置。
/// 坐标单位由调用方决定（捕获像素或遮罩窗口单位），只要传入的画面尺寸与之同单位即可。
/// 运行时绘制和编辑模式下的拖拽预览共用这一份计算，保证两者位置一致
/// </summary>
public static class SkillCdOverlayLayout
{
    /// <summary>
    /// 队伍槽位数量
    /// </summary>
    public const int SlotCount = 4;

    /// <summary>
    /// 1080P 下头像中心到画面右边缘的距离。侧边栏靠右对齐，与 AutoFightAssets.AvatarSideIconRectList 一致（155 - 76 / 2）
    /// </summary>
    private const double AvatarCenterRightOffset = 117;

    /// <summary>
    /// 1080P 下第 1 个槽位的中心纵坐标与槽位间距，取自 AutoFightAssets.AvatarIndexRectList 的序号白块（256 + 24 / 2，间距 96）
    /// </summary>
    private const double FirstSlotCenterY = 268;
    private const double SlotSpacing = 96;

    /// <summary>
    /// 1080P、缩放 1 倍时的计时器尺寸
    /// </summary>
    private const double BadgeWidth = 74;
    private const double BadgeHeight = 36;

    /// <summary>
    /// 默认偏移：计时器中心位于头像中心左侧 250 像素，避开角色名与元素爆发就绪图标（与旧版默认横坐标 1520 的位置相当）
    /// </summary>
    public const double DefaultOffsetX = -250;
    public const double DefaultOffsetY = 0;

    /// <summary>
    /// 可调整范围（1080P 像素）：横向从头像中心到其左侧 300 像素，纵向不超过槽位间距的一半，避免与相邻角色混淆
    /// </summary>
    public const double MinOffsetX = -300;
    public const double MaxOffsetX = 0;
    public const double MinOffsetY = -40;
    public const double MaxOffsetY = 40;

    /// <summary>
    /// 计时器缩放范围
    /// </summary>
    public const double MinScale = 0.6;
    public const double MaxScale = 2.0;

    /// <summary>
    /// 计算 4 个计时器的范围
    /// </summary>
    /// <param name="area">游戏画面尺寸</param>
    /// <param name="offsetX">计时器中心相对头像中心的横向偏移（1080P 像素）</param>
    /// <param name="offsetY">计时器中心相对头像中心的纵向偏移（1080P 像素）</param>
    /// <param name="scale">计时器缩放</param>
    public static Rect[] GetBadgeRects(Size area, double offsetX, double offsetY, double scale)
    {
        var rects = new Rect[SlotCount];
        var ratio = GetRatio(area);
        if (ratio <= 0)
        {
            return rects;
        }

        var width = BadgeWidth * ClampScale(scale) * ratio;
        var height = BadgeHeight * ClampScale(scale) * ratio;
        var centerX = area.Width - (AvatarCenterRightOffset - ClampOffsetX(offsetX)) * ratio;
        for (var i = 0; i < SlotCount; i++)
        {
            var centerY = (FirstSlotCenterY + SlotSpacing * i + ClampOffsetY(offsetY)) * ratio;
            rects[i] = new Rect(centerX - width / 2, centerY - height / 2, width, height);
        }

        return rects;
    }

    /// <summary>
    /// 4 个计时器整体的外接矩形，编辑模式下作为拖拽区域
    /// </summary>
    public static Rect GetGroupBounds(Size area, double offsetX, double offsetY, double scale)
    {
        var rects = GetBadgeRects(area, offsetX, offsetY, scale);
        var bounds = rects[0];
        for (var i = 1; i < rects.Length; i++)
        {
            bounds.Union(rects[i]);
        }

        return bounds;
    }

    /// <summary>
    /// 计时器整体可移动的范围（偏移取到上下限时外接矩形的并集）
    /// </summary>
    public static Rect GetDragArea(Size area, double scale)
    {
        var bounds = GetGroupBounds(area, MinOffsetX, MinOffsetY, scale);
        bounds.Union(GetGroupBounds(area, MaxOffsetX, MaxOffsetY, scale));
        return bounds;
    }

    /// <summary>
    /// 由拖拽后外接矩形的左上角反算偏移，结果限制在可调整范围内并保留一位小数
    /// </summary>
    public static (double OffsetX, double OffsetY) ToOffset(Size area, Point groupTopLeft, double scale)
    {
        var ratio = GetRatio(area);
        if (ratio <= 0)
        {
            return (DefaultOffsetX, DefaultOffsetY);
        }

        var origin = GetGroupBounds(area, 0, 0, scale).TopLeft;
        var offsetX = Math.Round((groupTopLeft.X - origin.X) / ratio, 1);
        var offsetY = Math.Round((groupTopLeft.Y - origin.Y) / ratio, 1);
        return (ClampOffsetX(offsetX), ClampOffsetY(offsetY));
    }

    /// <summary>
    /// 横向偏移限制在可调整范围内，非法值回到默认值
    /// </summary>
    public static double ClampOffsetX(double value)
    {
        return double.IsFinite(value) ? Math.Clamp(value, MinOffsetX, MaxOffsetX) : DefaultOffsetX;
    }

    /// <summary>
    /// 纵向偏移限制在可调整范围内，非法值回到默认值
    /// </summary>
    public static double ClampOffsetY(double value)
    {
        return double.IsFinite(value) ? Math.Clamp(value, MinOffsetY, MaxOffsetY) : DefaultOffsetY;
    }

    /// <summary>
    /// 缩放限制在可调整范围内，非法值回到 1 倍
    /// </summary>
    public static double ClampScale(double value)
    {
        return double.IsFinite(value) ? Math.Clamp(value, MinScale, MaxScale) : 1.0;
    }

    /// <summary>
    /// 画面相对 1080P 的缩放，与 SystemInfo.ScaleTo1080PRatio 一致（取宽高缩放比中的较小值）
    /// </summary>
    private static double GetRatio(Size area)
    {
        if (area.Width <= 0 || area.Height <= 0 || !double.IsFinite(area.Width) || !double.IsFinite(area.Height))
        {
            return 0;
        }

        return Math.Min(area.Width / 1920d, area.Height / 1080d);
    }
}
