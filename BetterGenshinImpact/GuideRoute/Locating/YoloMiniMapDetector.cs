using System;
using System.Linq;
using BetterGenshinImpact.Core.Recognition.ONNX;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using OpenCvSharp;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Rect = OpenCvSharp.Rect;
using Size = OpenCvSharp.Size;

namespace BetterGenshinImpact.GuideRoute.Locating;

/// <summary>
/// 用 YOLO 模型检测小地图位置。模型在首次检测时加载
/// </summary>
/// <param name="createPredictor">创建推理器</param>
public sealed class YoloMiniMapDetector(Func<BgiYoloPredictor> createPredictor) : IVideoMiniMapDetector, IDisposable
{
    /// <summary>最低置信度</summary>
    private const float MinConfidence = 0.5f;

    /// <summary>框的边离画面边缘多少像素以内算作被裁切</summary>
    private const int EdgeTolerance = 3;

    /// <summary>与游戏原本的小地图位置重合度达到多少时，认为作者没有放大小地图</summary>
    private const double NativeIoU = 0.8;

    /// <summary>推理器</summary>
    private readonly Lazy<BgiYoloPredictor> _predictor = new(createPredictor);

    /// <inheritdoc />
    public bool IsAvailable => BgiOnnxModel.IsModelExist(BgiOnnxModel.MiniMapDetect);

    /// <inheritdoc />
    public unsafe Rect? Detect(Mat frame)
    {
        using var rgb = frame.CvtColor(ColorConversionCodes.BGR2RGB);
        using var image = Image.WrapMemory<Rgb24>(rgb.DataPointer, (int)(rgb.Step() * rgb.Height), rgb.Width, rgb.Height);
        var best = _predictor.Value.Detect(image).Where(box => box.Confidence >= MinConfidence).MaxBy(box => box.Confidence);
        if (best == null)
        {
            return null;
        }

        var box = RestoreSquare(new Rect(best.Bounds.X, best.Bounds.Y, best.Bounds.Width, best.Bounds.Height), frame.Size());

        // 没有放大的小地图在画面中的位置是固定的，直接使用准确值，避免几个像素的检测误差
        var native = GetNativeBox(frame.Size());
        return GetIoU(native, box) >= NativeIoU ? native : box;
    }

    /// <summary>
    /// 游戏原本的小地图位置，按画面高度缩放
    /// </summary>
    private static Rect GetNativeBox(Size frameSize)
    {
        var rect = MapAssets.MimiMapRect1080P;
        var scale = frameSize.Height / 1080d;
        var size = (int)Math.Round(rect.Width * scale);
        return new Rect((int)Math.Round(rect.X * scale), (int)Math.Round(rect.Y * scale), size, size);
    }

    /// <summary>
    /// 两个框的重合度，0–1
    /// </summary>
    internal static double GetIoU(Rect a, Rect b)
    {
        var intersection = a & b;
        double overlap = intersection.Width * intersection.Height;
        return overlap / (a.Width * a.Height + b.Width * b.Height - overlap);
    }

    /// <summary>
    /// 还原完整的外接正方形。小地图贴着画面左、上边缘时，圆的一部分在画面外，检测框只包含可见部分，
    /// 框的中心不是人物位置。以较长的边作为直径，从没有被裁切的一侧往回量
    /// </summary>
    /// <param name="box">检测框</param>
    /// <param name="frameSize">画面尺寸</param>
    internal static Rect RestoreSquare(Rect box, Size frameSize)
    {
        var size = Math.Max(box.Width, box.Height);
        return new Rect(Restore(box.Left, box.Right, frameSize.Width), Restore(box.Top, box.Bottom, frameSize.Height), size, size);

        int Restore(int start, int end, int limit)
        {
            if (start <= EdgeTolerance)
            {
                return end - size;
            }

            return end >= limit - EdgeTolerance ? start : (start + end - size) / 2;
        }
    }

    /// <summary>
    /// 释放推理器
    /// </summary>
    public void Dispose()
    {
        if (_predictor.IsValueCreated)
        {
            _predictor.Value.Dispose();
        }
    }
}
