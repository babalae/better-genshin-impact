using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BetterGenshinImpact.Helpers.Ui;
using BetterGenshinImpact.View.Converters;

namespace BetterGenshinImpact.UnitTest.ServiceTests.Agent;

/// <summary>AI 助手页的显示转换。</summary>
public class AgentViewModelTests
{
    /// <summary>回复中的图片一律变成链接，不会自动联网加载。</summary>
    [Theory]
    [InlineData("看![图](https://a.com/x.png)", "看[图](https://a.com/x.png)")]
    [InlineData("!!![图](https://a.com/x.png)", "[图](https://a.com/x.png)")]
    [InlineData("完成！[说明](https://a.com)", "完成！[说明](https://a.com)")]
    public void Images_ShouldBecomeLinks(string markdown, string expected)
        => Assert.Equal(expected, new MarkdownWithoutImagesConverter().Convert(markdown, typeof(string), null, CultureInfo.InvariantCulture));

    /// <summary>粘贴的图片等比缩小并去掉透明度；同时有文字时粘贴文字；复制的文件只取其中的图片。</summary>
    [Fact]
    public void PastedImages_ShouldBeReadAsJpeg()
    {
        // 部分软件放进剪贴板的图片透明度全为 0
        var pixels = Enumerable.Range(0, 400 * 100).SelectMany(_ => new byte[] { 0, 0, 255, 0 }).ToArray();
        var image = BitmapSource.Create(400, 100, 96, 96, PixelFormats.Bgra32, null, pixels, 400 * 4);
        var data = new DataObject();
        data.SetImage(image);
        Assert.True(DataObjectImages.HasImages(data));
        using (var stream = new MemoryStream(Assert.Single(DataObjectImages.ReadAsJpeg(data, 200))))
        {
            var result = BitmapFrame.Create(stream);
            Assert.Equal((200, 50), (result.PixelWidth, result.PixelHeight));
            var pixel = new byte[4];
            new FormatConvertedBitmap(result, PixelFormats.Bgr32, null, 0).CopyPixels(new Int32Rect(100, 25, 1, 1), pixel, 4, 0);
            Assert.InRange(pixel[2], 240, 255);
            Assert.InRange(pixel[0], 0, 15);
        }

        data.SetText("表格中的文字");
        Assert.False(DataObjectImages.HasImages(data));

        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".PNG");
        try
        {
            using (var stream = File.Create(path))
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(image));
                encoder.Save(stream);
            }

            var files = new DataObject(DataFormats.FileDrop, new[] { path, @"C:\说明.txt" });
            Assert.True(DataObjectImages.HasImages(files));
            Assert.Single(DataObjectImages.ReadAsJpeg(files, 2000));
            Assert.False(DataObjectImages.HasImages(new DataObject(DataFormats.FileDrop, new[] { @"C:\说明.txt" })));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
