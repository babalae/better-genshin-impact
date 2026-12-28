using OpenCvSharp;
using System;

namespace BetterGenshinImpact.GameTask.Operator;

/// <summary>
/// 游戏画面中的一块区域。坐标以 1920×1080 的画面为准，左上角为 (0, 0)，与实际分辨率无关，可以直接用来点击
/// </summary>
/// <param name="X">左边</param>
/// <param name="Y">上边</param>
/// <param name="Width">宽度</param>
/// <param name="Height">高度</param>
public sealed record ScreenArea(int X, int Y, int Width, int Height)
{
    /// <summary>
    /// 中心的横坐标，点击时使用
    /// </summary>
    public int CenterX => X + Width / 2;

    /// <summary>
    /// 中心的纵坐标，点击时使用
    /// </summary>
    public int CenterY => Y + Height / 2;

    /// <summary>
    /// 把图片中的像素位置换算为坐标
    /// </summary>
    /// <param name="rect">图片中的位置</param>
    /// <param name="scale">图片像素与坐标之比</param>
    internal static ScreenArea FromPixels(Rect rect, double scale) => new(
        (int)Math.Round(rect.X / scale), (int)Math.Round(rect.Y / scale), (int)Math.Round(rect.Width / scale), (int)Math.Round(rect.Height / scale));

    /// <summary>
    /// 换算为图片中的像素位置，至少 1 像素；左上角向下取整，保证不会落到图片外
    /// </summary>
    /// <param name="scale">图片像素与坐标之比</param>
    internal Rect ToPixels(double scale) => new((int)(X * scale), (int)(Y * scale),
        Math.Max(1, (int)Math.Round(Width * scale)), Math.Max(1, (int)Math.Round(Height * scale)));
}

/// <summary>
/// 画面中的一段文字
/// </summary>
/// <param name="Text">文字</param>
/// <param name="Score">可信程度，0～1</param>
/// <param name="Area">位置</param>
public sealed record ScreenText(string Text, double Score, ScreenArea Area);

/// <summary>
/// 画面中与模板相同的一处
/// </summary>
/// <param name="Score">相似程度，0～1</param>
/// <param name="Area">位置</param>
public sealed record ScreenMatch(double Score, ScreenArea Area);

/// <summary>
/// 画面中颜色相近、连在一起的一块
/// </summary>
/// <param name="Area">外接矩形</param>
/// <param name="Fill">相近的像素占外接矩形的比例，0～1</param>
public sealed record ScreenColorBlock(ScreenArea Area, double Fill);
