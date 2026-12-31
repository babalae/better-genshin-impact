using BetterGenshinImpact.Core.Recognition.OCR;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.Common.BgiVision;
using BetterGenshinImpact.GameTask.Model;
using BetterGenshinImpact.GameTask.Model.Area;
using BetterGenshinImpact.GameTask.Operator;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.UnitTest.CoreTests.RecognitionTests.OCRTests;
using OpenCvSharp;
using Vanara.PInvoke;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.OperatorTests;

/// <summary>检查供 AI 助手和对外接口使用的画面识别，重点是不同分辨率下的坐标换算。</summary>
[Collection("Init Collection")]
public class GameScreenFrameTests(PaddleFixture paddle)
{
    /// <summary>大地图的真实截图，1920×1080。</summary>
    private const string BigMapImage = @"TestData\MapMask\city-surface.webp";

    /// <summary>建立纯黑的画面。</summary>
    private static GameScreenFrame CreateFrame(int width, int height, Action<Mat> draw)
    {
        var image = new Mat(height, width, MatType.CV_8UC3, Scalar.Black);
        draw(image);
        return new GameScreenFrame(new ImageRegion(image, 0, 0));
    }

    /// <summary>在画面中画一个图标，大小 60×40。</summary>
    private static void DrawIcon(Mat image, int x, int y)
    {
        Cv2.Rectangle(image, new Rect(x, y, 60, 40), new Scalar(200, 200, 200), -1);
        Cv2.Circle(image, new Point(x + 20, y + 20), 12, new Scalar(30, 30, 30), -1);
        Cv2.Line(image, new Point(x + 35, y + 5), new Point(x + 55, y + 35), new Scalar(90, 90, 90), 3);
    }

    /// <summary>
    /// 各种分辨率和比例下，返回的坐标交给 <c>GameRegion1080PPosMove</c> 后，与直接点击识别结果（<c>Region.Click</c>）落在同一位置。
    /// 使用真实的画面信息和截图区域树
    /// </summary>
    [Theory]
    [InlineData(1920, 1080, 1920, 1080)]
    [InlineData(1280, 720, 1920, 1080)]
    [InlineData(1600, 900, 1920, 1080)]
    [InlineData(2560, 1440, 1920, 1080)]
    [InlineData(3840, 2160, 1920, 1080)]
    [InlineData(2560, 1080, 2560, 1080)]
    [InlineData(3440, 1440, 2580, 1080)]
    [InlineData(1920, 1200, 1920, 1200)]
    [InlineData(1280, 800, 1920, 1200)]
    public void Coordinates_ShouldMatchRegionClick(int pixelWidth, int pixelHeight, int width, int height)
    {
        var systemInfo = new SystemInfo(new GameViewport(new RECT(100, 50, 100 + pixelWidth, 50 + pixelHeight), 1));
        // 右下方的一块，离原点越远，换算错误越明显
        var block = new Rect(pixelWidth * 4 / 5, pixelHeight * 3 / 4, pixelWidth / 20, pixelHeight / 20);
        var source = new Mat(pixelHeight, pixelWidth, MatType.CV_8UC3, Scalar.Black);
        Cv2.Rectangle(source, block, Scalar.White, -1);

        var image = new CaptureContent(source, 0, 0, systemInfo).CaptureRectArea;
        using var frame = new GameScreenFrame(image);
        Assert.Equal((width, height), (frame.Width, frame.Height));
        Assert.Equal((width, height), GameScreenFrame.GetCoordinateSize(systemInfo));

        var area = Assert.Single(frame.FindColor("#FFFFFF", 5, null, 5, 10).Blocks).Area;
        using var mask = image.SrcMat.CvtColor(ColorConversionCodes.BGR2GRAY).Threshold(250, 255, ThresholdTypes.Binary);
        var (expectedX, expectedY) = image.Derive(Cv2.BoundingRect(mask)).ConvertPositionToDesktopRegion(0, 0);
        var ratio = systemInfo.ScaleTo1080PRatio;
        // 坐标取整带来的误差不超过一个坐标单位
        Assert.InRange(systemInfo.CaptureAreaRect.X + area.X * ratio - expectedX, -1 - ratio, 1 + ratio);
        Assert.InRange(systemInfo.CaptureAreaRect.Y + area.Y * ratio - expectedY, -1 - ratio, 1 + ratio);
        Assert.InRange(area.CenterX * ratio - (block.X + block.Width / 2d), -1 - ratio, 1 + ratio);
        Assert.InRange(area.CenterY * ratio - (block.Y + block.Height / 2d), -1 - ratio, 1 + ratio);
    }

    /// <summary>画面小于 1080P 时，取色和查找颜色的位置仍使用 1920×1080 的坐标。</summary>
    [Fact]
    public void Color_ShouldConvertCoordinates()
    {
        using var frame = CreateFrame(1600, 900, image =>
        {
            Cv2.Rectangle(image, new Rect(800, 450, 100, 50), new Scalar(0x32, 0xCC, 0xFF), -1);
            Cv2.Rectangle(image, new Rect(100, 100, 20, 20), new Scalar(0x32, 0xCC, 0xFF), -1);
            // 一个像素的杂点
            image.Set(10, 10, new Vec3b(0x32, 0xCC, 0xFF));
        });
        Assert.Equal("#FFCC32", frame.GetColor(1000, 560));
        Assert.Equal("#000000", frame.GetColor(1919, 1079));
        Assert.Equal("#000000", frame.GetColor(1920, 1080));

        var (ratio, blocks) = frame.FindColor("#FFC830", 5, null, 5, 10);
        Assert.Equal([new ScreenArea(960, 540, 120, 60), new ScreenArea(120, 120, 24, 24)], blocks.Select(block => block.Area));
        Assert.Equal((1020, 570), (blocks[0].Area.CenterX, blocks[0].Area.CenterY));
        Assert.Equal(1, blocks[0].Fill);
        Assert.Equal(Math.Round(5401 / 1440000d, 4), ratio);

        var (areaRatio, areaBlocks) = frame.FindColor("FFCC32", 0, new ScreenArea(960, 540, 60, 60), 5, 10);
        Assert.Equal(1, areaRatio);
        Assert.Equal(new ScreenArea(960, 540, 60, 60), Assert.Single(areaBlocks).Area);
        Assert.Throws<ArgumentException>(() => frame.FindColor("yellow", 0, null, 5, 10));
        Assert.Throws<ArgumentException>(() => frame.GetColor(-1, 0));
    }

    /// <summary>从画面截取的模板可以在另一帧中找到，位置换算为 1920×1080 的坐标。</summary>
    [Fact]
    public void SavedTemplate_ShouldBeFound()
    {
        var templates = new GameScreenTemplates();
        using (var frame = CreateFrame(1600, 900, image => DrawIcon(image, 100, 200)))
        {
            templates.Save("图标", frame.Copy(new ScreenArea(120, 240, 72, 48)));
            Assert.Throws<ArgumentException>(() => templates.Save("纯色", frame.Copy(new ScreenArea(800, 500, 60, 60))));
        }

        using var other = CreateFrame(1600, 900, image =>
        {
            DrawIcon(image, 700, 300);
            DrawIcon(image, 1200, 600);
        });
        Assert.Equal(["图标"], templates.SavedNames);
        var matches = other.FindTemplate(templates, "图标", null, null, 10);
        Assert.Equal([new ScreenArea(840, 360, 72, 48), new ScreenArea(1440, 720, 72, 48)], matches.Select(match => match.Area).OrderBy(area => area.X));
        Assert.All(matches, match => Assert.True(match.Score > 0.99));
        Assert.Single(other.FindTemplate(templates, "图标", null, null, 1));
        Assert.Equal(1440, Assert.Single(other.FindTemplate(templates, "图标", new ScreenArea(960, 540, 960, 540), null, 10)).Area.X);
        Assert.Empty(other.FindTemplate(templates, "图标", new ScreenArea(0, 0, 400, 400), null, 10));
        Assert.Throws<ArgumentException>(() => templates.Save("a/b", new Mat()));
        Assert.Throws<KeyNotFoundException>(() => other.FindTemplate(templates, "../secret", null, null, 1));
    }

    /// <summary>区域可以只填一部分，但必须在画面内。</summary>
    [Fact]
    public void Area_ShouldFillMissingEdges()
    {
        using var frame = CreateFrame(1920, 1080, _ => { });
        Assert.Null(frame.CreateArea(null, null, null, null));
        Assert.Equal(new ScreenArea(960, 0, 960, 1080), frame.CreateArea(960, null, null, null));
        Assert.Equal(new ScreenArea(0, 0, 300, 200), frame.CreateArea(null, null, 300, 200));
        Assert.Throws<ArgumentException>(() => frame.CreateArea(1900, 0, 100, 100));
        Assert.Throws<ArgumentException>(() => frame.CreateArea(-1, 0, 100, 100));
    }

    /// <summary>截图说明写明图片中的位置怎样换算为坐标，缩小和裁剪后都成立。</summary>
    [Fact]
    public void Encode_ShouldExplainCoordinates()
    {
        using var frame = GameScreenFrame.CreateOriginal(new ImageRegion(new Mat(2160, 3840, MatType.CV_8UC3, Scalar.Black), 0, 0));
        var (bytes, description) = frame.Encode(new ScreenArea(960, 540, 960, 540), 480);
        using var image = Cv2.ImDecode(bytes, ImreadModes.Color);
        Assert.Equal((480, 270), (image.Width, image.Height));
        Assert.Contains("960 + 图片中的横向位置 × 2", description);

        var (_, original) = frame.Encode(null, null);
        Assert.Contains("图片大小 3840×2160", original);
        Assert.Contains("× 0.5", original);
    }

    /// <summary>真实画面：判断界面、用自带模板找到关闭按钮、识别文字。</summary>
    [Fact]
    public void RealScreen_ShouldBeRecognized()
    {
        using var frame = new GameScreenFrame(new ImageRegion(Cv2.ImRead(BigMapImage), 0, 0));
        Assert.Equal((1920, 1080), (frame.Width, frame.Height));
        Assert.Equal(GameUiCategory.BigMap, frame.GetUi());
        Assert.True(frame.HasCloseButton());

        var templates = new GameScreenTemplates();
        Assert.Contains("Common/Element/PaimonMenu", templates.BuiltInNames);
        var button = Assert.Single(frame.FindTemplate(templates, "QuickTeleport/MapCloseButton", null, null, 5)).Area;
        Assert.InRange(button.CenterX, 1810, 1875);
        Assert.InRange(button.CenterY, 15, 80);

        IOcrService ocr = paddle.Get();
        var place = Assert.Single(frame.ReadText(ocr, null, "慈皑 圣原"));
        Assert.InRange(place.Area.CenterX, 1300, 1326);
        Assert.InRange(place.Area.CenterY, 580, 600);
        // 只识别它所在的区域，位置应当相同
        var area = frame.CreateArea(1200, 540, 240, 100);
        var again = Assert.Single(frame.ReadText(ocr, area, "慈皑圣原")).Area;
        Assert.InRange(again.CenterX - place.Area.CenterX, -10, 10);
        Assert.InRange(again.CenterY - place.Area.CenterY, -10, 10);
        Assert.Empty(frame.ReadText(ocr, area, "不存在的文字"));
    }
}
