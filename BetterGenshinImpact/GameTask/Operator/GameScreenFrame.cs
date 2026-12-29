using BetterGenshinImpact.Core.Recognition;
using BetterGenshinImpact.Core.Recognition.OCR;
using BetterGenshinImpact.Core.Recognition.OpenCv;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Common.BgiVision;
using BetterGenshinImpact.GameTask.Model;
using BetterGenshinImpact.GameTask.Model.Area;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Service;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace BetterGenshinImpact.GameTask.Operator;

/// <summary>
/// 供 AI 助手和对外接口查看的一帧游戏画面。截取时就遮住 UID，参数和结果都使用 <see cref="ScreenArea"/> 的坐标，
/// 调用方不需要知道实际分辨率。缩放比例全部取自 <see cref="ISystemInfo"/> 和截图区域树，这里不另外计算
/// </summary>
public sealed class GameScreenFrame : IDisposable
{
    /// <summary>
    /// JPEG 质量
    /// </summary>
    private const int JpegQuality = 85;

    /// <summary>
    /// 画面
    /// </summary>
    private readonly ImageRegion _image;

    /// <summary>
    /// 画面像素与坐标之比
    /// </summary>
    private readonly double _scale;

    /// <summary>
    /// 包装用于识别的画面，即 <c>runtime.CaptureToRectArea()</c> 的结果
    /// </summary>
    /// <param name="image">画面，所有权交给本对象</param>
    public GameScreenFrame(ImageRegion image) : this(image, image.GetAssetScale())
    {
    }

    /// <summary>
    /// 包装一帧画面
    /// </summary>
    /// <param name="image">画面，所有权交给本对象</param>
    /// <param name="scale">画面像素与坐标之比</param>
    private GameScreenFrame(ImageRegion image, double scale)
    {
        _image = image;
        _scale = scale;
        (Width, Height) = GetCoordinateSize(image.Width, image.Height, scale);
    }

    /// <summary>
    /// 画面宽度（坐标），16:9 时为 1920
    /// </summary>
    public int Width { get; }

    /// <summary>
    /// 画面高度（坐标），16:9 时为 1080
    /// </summary>
    public int Height { get; }

    /// <summary>
    /// 截取用于识别的画面，大于 1080P 时缩小到 1080P，内置模板都按这个大小制作
    /// </summary>
    /// <param name="runtime">运行环境</param>
    /// <exception cref="InvalidOperationException">取不到当前画面</exception>
    public static GameScreenFrame Capture(GameRuntime runtime)
    {
        var image = CaptureImage(runtime, runtime.CaptureToRectArea);
        GameScreenshotService.CoverUid(image.SrcMat);
        return new GameScreenFrame(image);
    }

    /// <summary>
    /// 截取原始大小的画面，用于给人或模型看
    /// </summary>
    /// <param name="runtime">运行环境</param>
    /// <exception cref="InvalidOperationException">取不到当前画面</exception>
    public static GameScreenFrame CaptureOriginal(GameRuntime runtime)
    {
        var image = CaptureImage(runtime, () => TaskControl.CaptureGameImage(runtime.Capture));
        GameScreenshotService.CoverUid(image);
        return CreateOriginal(new ImageRegion(image, 0, 0));
    }

    /// <summary>
    /// 包装没有缩小过的原始画面
    /// </summary>
    /// <param name="image">画面，所有权交给本对象</param>
    internal static GameScreenFrame CreateOriginal(ImageRegion image) => new(image, image.GetScaleTo1080PRatio());

    /// <summary>
    /// 游戏画面的坐标范围，16:9 时为 1920×1080
    /// </summary>
    /// <param name="systemInfo">画面信息</param>
    public static (int Width, int Height) GetCoordinateSize(ISystemInfo systemInfo)
        => GetCoordinateSize(systemInfo.CaptureAreaRect.Width, systemInfo.CaptureAreaRect.Height, systemInfo.ScaleTo1080PRatio);

    /// <summary>
    /// 把可以省略的四个边界合成一块区域：没有左上角时从画面左上角开始，没有宽高时到画面边缘
    /// </summary>
    /// <returns>区域；全部省略时为 null，表示整个画面</returns>
    /// <exception cref="ArgumentException">区域不在画面内</exception>
    public ScreenArea? CreateArea(int? x, int? y, int? width, int? height)
    {
        if (x is null && y is null && width is null && height is null)
        {
            return null;
        }

        var area = new ScreenArea(x ?? 0, y ?? 0, width ?? Width - (x ?? 0), height ?? Height - (y ?? 0));
        if (area.X < 0 || area.Y < 0 || area.Width <= 0 || area.Height <= 0 || area.X + area.Width > Width || area.Y + area.Height > Height)
        {
            throw new ArgumentException($"区域要在 {Width}×{Height} 的画面内。");
        }

        return area;
    }

    /// <summary>
    /// 判断当前是哪类界面
    /// </summary>
    public GameUiCategory GetUi() => Bv.WhichGameUi(_image);

    /// <summary>
    /// 右上角是否有关闭按钮，按 Esc 可以关闭这类界面
    /// </summary>
    public bool HasCloseButton() => Bv.IsInAnyClosableUi(_image);

    /// <summary>
    /// 是否有提示框或确认框
    /// </summary>
    public bool HasDialog() => Bv.IsInPromptDialog(_image);

    /// <summary>
    /// 是否在秘境中
    /// </summary>
    public bool IsInDomain() => Bv.IsInDomain(_image);

    /// <summary>
    /// 识别文字
    /// </summary>
    /// <param name="ocr">文字识别服务</param>
    /// <param name="area">只识别这块区域；为 null 时识别整个画面</param>
    /// <param name="keyword">只返回包含它的文字，比较时忽略空格；为 null 时全部返回</param>
    /// <returns>文字，从上到下、从左到右</returns>
    public IReadOnlyList<ScreenText> ReadText(IOcrService ocr, ScreenArea? area = null, string? keyword = null)
    {
        using var source = Crop(area, out var origin);
        var expected = StringUtils.RemoveAllSpace(keyword ?? string.Empty);
        return ocr.OcrResult(source).Regions
            // 旋转文本框的外接矩形可能略微超出图片
            .Select(region => (region.Text, region.Score, Rect: region.Rect.BoundingRect().ClampTo(source)))
            .Where(item => item.Rect is { Width: > 0, Height: > 0 } && !string.IsNullOrWhiteSpace(item.Text)
                && StringUtils.RemoveAllSpace(item.Text).Contains(expected, StringComparison.OrdinalIgnoreCase))
            .OrderBy(item => item.Rect.Y).ThenBy(item => item.Rect.X)
            .Select(item => new ScreenText(item.Text, Math.Round(item.Score, 2), ScreenArea.FromPixels(item.Rect + origin, _scale)))
            .ToArray();
    }

    /// <summary>
    /// 查找模板
    /// </summary>
    /// <param name="templates">模板</param>
    /// <param name="name">模板名称</param>
    /// <param name="area">只在这块区域查找；为 null 时使用模板自带的区域，没有自带区域时查找整个画面</param>
    /// <param name="threshold">相似程度要求；为 null 时使用模板自带的要求</param>
    /// <param name="maxCount">最多返回几处</param>
    /// <returns>找到的位置，最相似的在前</returns>
    public IReadOnlyList<ScreenMatch> FindTemplate(GameScreenTemplates templates, string name, ScreenArea? area, double? threshold, int maxCount)
    {
        var template = templates.Get(name, _image.Width, _image.Height);
        // 模板是共用的，这次查找的要求写在副本上
        var target = template.Clone();
        target.UseBinaryMatch = template.UseBinaryMatch;
        target.BinaryThreshold = template.BinaryThreshold;
        target.DrawOnWindow = false;
        target.MaxMatchCount = maxCount;
        target.Threshold = threshold ?? template.Threshold;
        if (area is not null)
        {
            target.RegionOfInterest = area.ToPixels(_scale).ClampTo(_image.SrcMat);
        }

        return _image.FindMulti(target)
            .Select(region => new ScreenMatch(Math.Round(region.MatchScore ?? 0, 3),
                ScreenArea.FromPixels(new Rect(region.X, region.Y, region.Width, region.Height), _scale)))
            .OrderByDescending(match => match.Score).ToArray();
    }

    /// <summary>
    /// 取得一个位置的颜色
    /// </summary>
    /// <returns>颜色，格式为 #RRGGBB</returns>
    /// <exception cref="ArgumentException">位置不在画面内</exception>
    public string GetColor(int x, int y)
    {
        if (x < 0 || y < 0 || x > Width || y > Height)
        {
            throw new ArgumentException($"位置要在 {Width}×{Height} 的画面内。");
        }

        var color = _image.SrcMat.At<Vec3b>(Math.Min((int)(y * _scale), _image.Height - 1), Math.Min((int)(x * _scale), _image.Width - 1));
        return $"#{color.Item2:X2}{color.Item1:X2}{color.Item0:X2}";
    }

    /// <summary>
    /// 查找颜色相近的部分
    /// </summary>
    /// <param name="color">颜色，格式为 #RRGGBB</param>
    /// <param name="tolerance">红、绿、蓝各自允许的差值</param>
    /// <param name="area">只在这块区域查找；为 null 时查找整个画面</param>
    /// <param name="minSize">宽和高都小于它的部分视为杂点，不返回</param>
    /// <param name="maxCount">最多返回几块</param>
    /// <returns>相近的像素占查找区域的比例，以及连在一起的各块，最大的在前</returns>
    public (double Ratio, IReadOnlyList<ScreenColorBlock> Blocks) FindColor(string color, int tolerance, ScreenArea? area, int minSize, int maxCount)
    {
        var (red, green, blue) = ParseColor(color);
        using var source = Crop(area, out var origin);
        using var mask = new Mat();
        Cv2.InRange(source, new Scalar(blue - tolerance, green - tolerance, red - tolerance),
            new Scalar(blue + tolerance, green + tolerance, red + tolerance), mask);

        using var labels = new Mat();
        using var stats = new Mat();
        using var centroids = new Mat();
        var count = Cv2.ConnectedComponentsWithStats(mask, labels, stats, centroids);
        var blocks = new List<(Rect Rect, int Pixels)>();
        // 第 0 块是背景
        for (var i = 1; i < count; i++)
        {
            var rect = new Rect(stats.At<int>(i, (int)ConnectedComponentsTypes.Left), stats.At<int>(i, (int)ConnectedComponentsTypes.Top),
                stats.At<int>(i, (int)ConnectedComponentsTypes.Width), stats.At<int>(i, (int)ConnectedComponentsTypes.Height));
            if (Math.Max(rect.Width, rect.Height) >= minSize * _scale)
            {
                blocks.Add((rect, stats.At<int>(i, (int)ConnectedComponentsTypes.Area)));
            }
        }

        return (Math.Round(Cv2.CountNonZero(mask) / (double)(mask.Width * mask.Height), 4), blocks
            .OrderByDescending(block => block.Pixels).Take(maxCount)
            .Select(block => new ScreenColorBlock(ScreenArea.FromPixels(block.Rect + origin, _scale),
                Math.Round(block.Pixels / (double)(block.Rect.Width * block.Rect.Height), 2)))
            .ToArray());
    }

    /// <summary>
    /// 复制一块画面，用作模板
    /// </summary>
    /// <param name="area">区域</param>
    public Mat Copy(ScreenArea area)
    {
        using var source = Crop(area, out _);
        return source.Clone();
    }

    /// <summary>
    /// 把外部提供的图片缩放到与画面相同的比例，用作模板
    /// </summary>
    /// <param name="image">从 1920×1080 画面中截取的图片，由调用方释放</param>
    public Mat Fit(Mat image) => _scale < 1 ? image.Resize(new Size(), _scale, _scale, InterpolationFlags.Area) : image.Clone();

    /// <summary>
    /// 生成 JPEG 图片
    /// </summary>
    /// <param name="area">只要这块区域；为 null 时为整个画面</param>
    /// <param name="maxWidth">图片最大宽度，超过时等比缩小；为 null 时不缩小</param>
    /// <returns>图片，以及图片中的位置怎样换算为坐标的说明</returns>
    public (byte[] Bytes, string Description) Encode(ScreenArea? area, int? maxWidth)
    {
        using var source = Crop(area, out _);
        using var image = new Mat();
        if (source.Width > maxWidth)
        {
            var ratio = (double)maxWidth.Value / source.Width;
            Cv2.Resize(source, image, new Size(), ratio, ratio, InterpolationFlags.Area);
        }

        var result = image.Empty() ? source : image;
        Cv2.ImEncode(".jpg", result, out var bytes, new ImageEncodingParam(ImwriteFlags.JpegQuality, JpegQuality));

        var shown = area ?? new ScreenArea(0, 0, Width, Height);
        var step = (shown.Width / (double)result.Width).ToString("0.###", CultureInfo.InvariantCulture);
        return (bytes, $"图片大小 {result.Width}×{result.Height}，对应坐标 ({shown.X}, {shown.Y}) 到 ({shown.X + shown.Width}, {shown.Y + shown.Height})："
            + $"横坐标 = {shown.X} + 图片中的横向位置 × {step}，纵坐标 = {shown.Y} + 图片中的纵向位置 × {step}。");
    }

    /// <inheritdoc />
    public void Dispose() => _image.Dispose();

    /// <summary>
    /// 截取当前画面，取不到时说明原因
    /// </summary>
    /// <param name="runtime">运行环境</param>
    /// <param name="capture">截取方法</param>
    private static T CaptureImage<T>(GameRuntime runtime, Func<T> capture)
    {
        if (runtime.Window.IsMinimized)
        {
            // 最小化后画面不再更新，截图器可能返回之前的画面
            throw new InvalidOperationException("游戏窗口已最小化，看不到画面。");
        }

        try
        {
            return capture();
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException("没有取得游戏画面：" + exception.Message, exception);
        }
    }

    /// <summary>
    /// 把画面的像素大小换算为坐标范围
    /// </summary>
    private static (int Width, int Height) GetCoordinateSize(int pixelWidth, int pixelHeight, double scale)
        => ((int)Math.Round(pixelWidth / scale), (int)Math.Round(pixelHeight / scale));

    /// <summary>
    /// 取出一块画面，不复制像素
    /// </summary>
    /// <param name="area">区域；为 null 时为整个画面</param>
    /// <param name="origin">区域左上角在画面中的像素位置</param>
    private Mat Crop(ScreenArea? area, out Point origin)
    {
        var rect = (area ?? new ScreenArea(0, 0, Width, Height)).ToPixels(_scale).ClampTo(_image.SrcMat);
        origin = rect.Location;
        return new Mat(_image.SrcMat, rect);
    }

    /// <summary>
    /// 解析颜色
    /// </summary>
    /// <exception cref="ArgumentException">格式不正确</exception>
    private static (int Red, int Green, int Blue) ParseColor(string color)
    {
        var text = color.TrimStart('#');
        return text.Length == 6 && int.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value)
            ? (value >> 16, value >> 8 & 0xFF, value & 0xFF)
            : throw new ArgumentException("颜色的格式是 #RRGGBB，例如 #FFCC32。");
    }
}
