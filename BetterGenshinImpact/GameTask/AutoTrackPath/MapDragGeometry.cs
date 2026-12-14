using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.AutoTrackPath;

internal static class MapDragGeometry
{
    // 分层按钮栏以画面右边缘为锚点，尺寸按游戏 UI 等比缩放。
    public static Rect2d GetLayerPanel(double width, double scale)
        => new(width - 140d * scale, 250d * scale, 140d * scale, 570d * scale);
}
