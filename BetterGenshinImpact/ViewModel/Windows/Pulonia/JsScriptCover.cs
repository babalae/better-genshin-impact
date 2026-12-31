using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace BetterGenshinImpact.ViewModel.Windows.Pulonia;

/// <summary>
/// 自动生成的脚本封面：分类决定配色与背景图案，识别到的用途决定图标，脚本目录名决定图案的位置。
/// 全部为矢量，画布 320×122，图案集中在右侧，左侧留给图标；同样的封面只生成一次。
/// </summary>
public static class JsScriptCover
{
    /// <summary>画布范围。</summary>
    private static readonly Rect Canvas = new(0, 0, 320, 122);

    /// <summary>图案的水平偏移，同类脚本的封面不完全一样。</summary>
    private static readonly double[] Offsets = [-16, -4, 8, 16];

    /// <summary>各分类的同色系三层颜色：底色、图案、亮部；白色图标对底色的对比度不低于 4.5:1。</summary>
    private static readonly IReadOnlyDictionary<JsScriptCategory, (Brush Back, Brush Middle, Brush Light)> Palettes =
        new Dictionary<JsScriptCategory, (Brush, Brush, Brush)>
        {
            [JsScriptCategory.Combat] = Palette(0x6F2B36, 0x8A3D48, 0xA9565F),
            [JsScriptCategory.Daily] = Palette(0x1D4777, 0x2C5E95, 0x4A7DB3),
            [JsScriptCategory.Gathering] = Palette(0x1C5140, 0x2A6B55, 0x43886F),
            [JsScriptCategory.Artifact] = Palette(0x4B3579, 0x614992, 0x7F68B0),
            [JsScriptCategory.Crafting] = Palette(0x73401F, 0x8F552E, 0xB07447),
            [JsScriptCategory.Friendship] = Palette(0x74304F, 0x8F4468, 0xAF6388),
            [JsScriptCategory.Minigame] = Palette(0x17505B, 0x266A76, 0x448893),
            [JsScriptCategory.Tool] = Palette(0x374153, 0x4A566B, 0x66738A),
            [JsScriptCategory.Other] = Palette(0x3B3B42, 0x4E4E57, 0x6A6A75)
        };

    /// <summary>图标路径，24×24 网格的线条图标。</summary>
    private static readonly IReadOnlyDictionary<JsScriptIcon, string> IconPaths = new Dictionary<JsScriptIcon, string>
    {
        [JsScriptIcon.Sword] = "M14.5 17.5L3 6V3h3l11.5 11.5M13 19l6-6M16 16l4 4M19 21l2-2",
        [JsScriptIcon.Gate] = "M5 21V11a7 7 0 0 1 14 0v10M3 21h18M9 21v-8.5a3 3 0 0 1 6 0V21",
        [JsScriptIcon.Star] = "M12 3.5l2.6 5.4 5.9 .8-4.3 4.1 1.1 5.9L12 16.8l-5.3 2.9 1.1-5.9L3.5 9.7l5.9-.8z",
        [JsScriptIcon.Gem] = "M6.5 4h11L21 9l-9 11L3 9zM3 9h18M9.5 4L8 9l4 11 4-11-1.5-5",
        [JsScriptIcon.Fish] = "M2.5 12c3.5-5.5 9.5-6.5 14.5-1.5L21.5 7v10L17 13.5C12 18.5 6 17.5 2.5 12zM7.5 11.2v.1M11.5 8.5c1.3 2.2 1.3 4.8 0 7",
        [JsScriptIcon.Tree] = "M12 21.5V16M12 2.5L17 9h-2.5l4 6.5h-13l4-6.5H7z",
        [JsScriptIcon.Pick] = "M13.5 10.5L4 20M6.5 4.5c5.5-1 12 5 13 13 1.5-6-1-10.5-4-12.5s-6-2-9-.5z",
        [JsScriptIcon.Leaf] = "M5 19C4 10 9 4 20 4c.5 10-5 16-14 14M4.5 21c1-5.5 4.5-9 10-11",
        [JsScriptIcon.Home] = "M3.5 11.5L12 4l8.5 7.5M6 9.5V20h12V9.5M10 20v-5.5h4V20",
        [JsScriptIcon.Cart] = "M2.5 4H5l2.2 11h10.6L20 7.5H5.7M10.2 19.3a1.3 1.3 0 1 1-2.6 0 1.3 1.3 0 0 1 2.6 0zM17.4 19.3a1.3 1.3 0 1 1-2.6 0 1.3 1.3 0 0 1 2.6 0z",
        [JsScriptIcon.Like] = "M7.5 10.5V20.5H4.5a1 1 0 0 1-1-1v-8a1 1 0 0 1 1-1zM7.5 10.5l4-7.5A2.5 2.5 0 0 1 14 5.5V9h4.8a2 2 0 0 1 2 2.4l-1.4 7.5a2 2 0 0 1-2 1.6H7.5",
        [JsScriptIcon.Calendar] = "M5.5 5h13A1.5 1.5 0 0 1 20 6.5v12a1.5 1.5 0 0 1-1.5 1.5h-13A1.5 1.5 0 0 1 4 18.5v-12A1.5 1.5 0 0 1 5.5 5zM4 9.8h16M8 3v4M16 3v4M9 14.8l2.2 2.2 4-4.2",
        [JsScriptIcon.Clipboard] = "M9 4.5H6.5A1.5 1.5 0 0 0 5 6v13.5A1.5 1.5 0 0 0 6.5 21h11a1.5 1.5 0 0 0 1.5-1.5V6a1.5 1.5 0 0 0-1.5-1.5H15M9 3h6v3.5H9zM9 13.5l2.2 2.2 4-4.2",
        [JsScriptIcon.Hammer] = "M4 20.5l8.7-8.7M10.5 8l5.7 5.7 4.3-4.3-5.3-5.3c-2-1.5-5-1.5-7 0 2 .4 3 2 2.3 3.9z",
        [JsScriptIcon.Pot] = "M4.5 10.5h15v5.5a4 4 0 0 1-4 4h-7a4 4 0 0 1-4-4zM2.5 13h2M19.5 13h2M9 7.5c0-1.8 1.2-1.8 1.2-3.5M14 7.5c0-1.8 1.2-1.8 1.2-3.5",
        [JsScriptIcon.Heart] = "M12 20C5.5 15.3 3 12 3 8.7A4.7 4.7 0 0 1 12 6.6a4.7 4.7 0 0 1 9 2.1C21 12 18.5 15.3 12 20z",
        [JsScriptIcon.Music] = "M9 17.5V5.5L20 3.5v12M9 17.5a2.5 2.5 0 1 1-5 0 2.5 2.5 0 0 1 5 0zM20 15.5a2.5 2.5 0 1 1-5 0 2.5 2.5 0 0 1 5 0z",
        [JsScriptIcon.Cards] = "M9.5 5.5h9A1.5 1.5 0 0 1 20 7v12a1.5 1.5 0 0 1-1.5 1.5h-9A1.5 1.5 0 0 1 8 19V7a1.5 1.5 0 0 1 1.5-1.5zM5.5 17.5A1.5 1.5 0 0 1 4 16V4.5A1.5 1.5 0 0 1 5.5 3H14M14 10.2l2.2 2.8-2.2 2.8-2.2-2.8z",
        [JsScriptIcon.Clock] = "M12 3.5a8.5 8.5 0 1 1 0 17 8.5 8.5 0 0 1 0-17zM12 7.5V12l3.2 2",
        [JsScriptIcon.Swap] = "M4 8.5h15l-4-4M20 15.5H5l4 4",
        [JsScriptIcon.Chart] = "M3.5 20.5h17M7 17v-5M12 17V6M17 17V9",
        [JsScriptIcon.Sliders] = "M4 7h9M17 7h3M4 17h3M11 17h9M17 7a2 2 0 1 1-4 0 2 2 0 0 1 4 0zM11 17a2 2 0 1 1-4 0 2 2 0 0 1 4 0z",
        [JsScriptIcon.Code] = "M8.5 7l-5 5 5 5M15.5 7l5 5-5 5"
    };

    /// <summary>只画线条的图标；其余图标内部另有半透明白色填充。</summary>
    private static readonly HashSet<JsScriptIcon> OutlineIcons =
        [JsScriptIcon.Swap, JsScriptIcon.Chart, JsScriptIcon.Code, JsScriptIcon.Music, JsScriptIcon.Cart];

    /// <summary>已生成的封面，键为分类、图标、偏移和图案变化。</summary>
    private static readonly ConcurrentDictionary<(JsScriptCategory, JsScriptIcon, double, uint), Brush> Cache = new();

    /// <summary>
    /// 取得一个脚本的封面。
    /// </summary>
    /// <param name="category">用途分类。</param>
    /// <param name="icon">封面图标。</param>
    /// <param name="scriptId">脚本目录名；同一脚本每次得到相同的封面。</param>
    /// <returns>可跨线程使用的画刷，按目标区域等比放大并居中裁切。</returns>
    public static Brush Get(JsScriptCategory category, JsScriptIcon icon, string scriptId)
    {
        var hash = StableHash(scriptId);
        // 只有“日常”的亮格位置随脚本变化，其他分类不参与缓存键
        var variant = category == JsScriptCategory.Daily ? hash % 4 | (hash >> 5) % 4 << 2 | (hash >> 9) % 4 << 4 : 0;
        return Cache.GetOrAdd((category, icon, Offsets[hash % 4], variant), static key => Create(key.Item1, key.Item2, key.Item3, key.Item4));
    }

    /// <summary>分类标签使用的代表色，与封面同色系。</summary>
    public static Brush GetAccent(JsScriptCategory category) => Palettes[category].Light;

    /// <summary>
    /// 自下而上绘制底色、图案和图标。
    /// </summary>
    private static Brush Create(JsScriptCategory category, JsScriptIcon icon, double offset, uint variant)
    {
        var palette = Palettes[category];
        var (middle, light) = GetScene(category, icon, variant);

        // 1. 底色与两层图案
        var scene = new DrawingGroup { Transform = new TranslateTransform(offset, 0) };
        scene.Children.Add(new GeometryDrawing(palette.Middle, null, ParsePath(middle)));
        scene.Children.Add(new GeometryDrawing(palette.Light, null, ParsePath(light)));

        // 2. 图标：24 网格放大 2.5 倍，垂直居中
        var pen = new Pen(Brushes.White, 1.3)
        {
            StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round
        };
        var fill = OutlineIcons.Contains(icon) ? null : new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF));
        var glyph = new DrawingGroup { Transform = new MatrixTransform(2.5, 0, 0, 2.5, 20, 31) };
        glyph.Children.Add(new GeometryDrawing(fill, pen, ParsePath(IconPaths[icon])));

        // 3. 图案会超出画布，裁切后作为画刷使用
        var cover = new DrawingGroup { ClipGeometry = new RectangleGeometry(Canvas) };
        cover.Children.Add(new GeometryDrawing(palette.Back, null, new RectangleGeometry(Canvas)));
        cover.Children.Add(scene);
        cover.Children.Add(glyph);
        var brush = new DrawingBrush(cover)
        {
            Viewbox = Canvas, ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.UniformToFill
        };
        brush.Freeze();
        return brush;
    }

    /// <summary>
    /// 各分类的背景图案。
    /// </summary>
    /// <returns>图案与亮部的路径。</returns>
    private static (string Middle, string Light) GetScene(JsScriptCategory category, JsScriptIcon icon, uint variant) => category switch
    {
        // 斜向剑痕
        JsScriptCategory.Combat => ("M172 122L246 0h34L206 122zM262 122L336 0h34L296 122z", "M226 122L300 0h12L238 122z"),
        // 打卡方格，每行一格点亮
        JsScriptCategory.Daily => (
            string.Concat(Enumerable.Range(0, 15).Select(index => DailyCell((uint)index % 5, index / 5))),
            string.Concat(Enumerable.Range(0, 3).Select(row => DailyCell(variant >> row * 2 & 3, row)))),
        // 山丘与太阳
        JsScriptCategory.Gathering => ("M118 122C164 62 206 58 244 84S318 92 350 62V122z" + Circle(214, 30, 14),
            "M196 122C232 92 282 84 350 108V122z"),
        // 五瓣花
        JsScriptCategory.Artifact => (string.Concat(Enumerable.Range(0, 5).Select(index =>
        {
            var angle = index * 72 * Math.PI / 180;
            return Circle(248 + 33 * Math.Sin(angle), 61 - 33 * Math.Cos(angle), 27);
        })), Circle(248, 61, 15)),
        // 锅沿的热气圈
        JsScriptCategory.Crafting => ("M152 122a94 94 0 0 1 188 0h-26a68 68 0 0 0 -136 0z", "M202 122a44 44 0 0 1 88 0h-22a22 22 0 0 0 -44 0z"),
        // 一大一小两个圆
        JsScriptCategory.Friendship => (Circle(224, 74, 50), Circle(284, 42, 34)),
        // 演奏使用音波，其他玩法使用卡牌
        JsScriptCategory.Minigame when icon == JsScriptIcon.Music => (
            Bar(176, 34) + Bar(220, 92) + Bar(264, 72) + Bar(286, 44) + Bar(308, 26), Bar(198, 68) + Bar(242, 50)),
        JsScriptCategory.Minigame => (Card(216, 74, 52, 78, -22) + Card(292, 74, 52, 78, 22), Card(254, 64, 52, 78, 0)),
        // 三条滑块
        JsScriptCategory.Tool => (RoundRect(168, 26, 170, 12, 6) + RoundRect(168, 55, 170, 12, 6) + RoundRect(168, 84, 170, 12, 6),
            Circle(274, 32, 12) + Circle(212, 61, 12) + Circle(248, 90, 12)),
        // 斜条
        _ => (Card(220, 61, 30, 130, 24) + Card(286, 61, 30, 130, 24), Card(253, 61, 10, 130, 24))
    };

    /// <summary>“日常”图案中的一个方格。</summary>
    private static string DailyCell(uint column, int row) => RoundRect(176 + column * 30, 18 + row * 30, 24, 24, 5);

    /// <summary>“演奏”图案中垂直居中的一条音波。</summary>
    private static string Bar(double x, double height) => RoundRect(x, 61 - height / 2, 13, height, 6);

    /// <summary>圆的路径。</summary>
    private static string Circle(double x, double y, double radius)
        => Path($"M{x - radius} {y}a{radius} {radius} 0 1 0 {2 * radius} 0a{radius} {radius} 0 1 0 {-2 * radius} 0z");

    /// <summary>圆角矩形的路径，坐标为左上角。</summary>
    private static string RoundRect(double x, double y, double width, double height, double radius) => Path(
        $"M{x + radius} {y}h{width - 2 * radius}a{radius} {radius} 0 0 1 {radius} {radius}v{height - 2 * radius}a{radius} {radius} 0 0 1 {-radius} {radius}h{2 * radius - width}a{radius} {radius} 0 0 1 {-radius} {-radius}v{2 * radius - height}a{radius} {radius} 0 0 1 {radius} {-radius}z");

    /// <summary>旋转的圆角卡片路径，坐标为中心，角度顺时针。</summary>
    private static string Card(double centerX, double centerY, double width, double height, double degrees)
    {
        const double radius = 7;
        var (sin, cos) = Math.SinCos(degrees * Math.PI / 180);
        double halfWidth = width / 2, halfHeight = height / 2;
        // 依次为四个角：进入点、角点（二次曲线控制点）、离开点；窄条的圆角不超过半宽
        var r = Math.Min(radius, halfWidth);
        (double X, double Y)[] points =
        [
            (-halfWidth, r - halfHeight), (-halfWidth, -halfHeight), (r - halfWidth, -halfHeight),
            (halfWidth - r, -halfHeight), (halfWidth, -halfHeight), (halfWidth, r - halfHeight),
            (halfWidth, halfHeight - r), (halfWidth, halfHeight), (halfWidth - r, halfHeight),
            (r - halfWidth, halfHeight), (-halfWidth, halfHeight), (-halfWidth, halfHeight - r)
        ];
        var corners = points.Select(point => Path($"{centerX + point.X * cos - point.Y * sin} {centerY + point.X * sin + point.Y * cos}")).ToArray();
        return $"M{corners[0]}Q{corners[1]} {corners[2]}L{corners[3]}Q{corners[4]} {corners[5]}L{corners[6]}Q{corners[7]} {corners[8]}L{corners[9]}Q{corners[10]} {corners[11]}z";
    }

    /// <summary>路径中的数字固定使用小数点，不受系统区域设置影响。</summary>
    private static string Path(FormattableString path) => path.ToString(CultureInfo.InvariantCulture);

    /// <summary>解析路径，重叠部分保持填充（F1 为非零环绕规则）。</summary>
    private static Geometry ParsePath(string path) => Geometry.Parse("F1 " + path);

    /// <summary>由三个 RGB 颜色建立不可变画刷。</summary>
    private static (Brush, Brush, Brush) Palette(int back, int middle, int light) => (Solid(back), Solid(middle), Solid(light));

    /// <summary>由 RGB 颜色建立不可变画刷。</summary>
    private static Brush Solid(int rgb)
    {
        var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        brush.Freeze();
        return brush;
    }

    /// <summary>与进程无关的字符串哈希（FNV-1a），与插件占位封面的算法相同。</summary>
    private static uint StableHash(string text)
    {
        var hash = 2166136261u;
        foreach (var c in text)
            hash = (hash ^ c) * 16777619u;
        return hash;
    }
}
