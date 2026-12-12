using System;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.Common.Map.MiniMap;

public class MiniMapPreprocessor : IDisposable
{
    private readonly MaskCalculator _maskCalculator = new();
    private readonly CameraOrientationCalculator _coCalculator = new();
    // 掩膜和视角计算器会复用原生缓冲，同一次预处理必须持锁完成。
    private readonly object _bufferLock = new();
    private bool _disposed;
    
    public (float, float) PredictRotationWithConfidence(Mat miniMap)
    {
        lock (_bufferLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var (src, mask) = _maskCalculator.Process1(miniMap);
            using (src)
            {
                return _coCalculator.PredictRotation(src, mask);
            }
        }
    }

    public float PredictRotation(Mat miniMap)
    {
        return PredictRotationWithConfidence(miniMap).Item1;
    }

    public (Mat, Mat) GetMiniMapAndMask(Mat miniMap)
    {
        return GetMiniMapAndMask(miniMap, normalizeSize: false);
    }

    /// <summary>天气匹配使用标准视口，并仅在重试时恢复浅色地形。</summary>
    internal (Mat, Mat) GetMiniMapAndMask(Mat miniMap, bool normalizeSize, bool recoverBrightTerrain = false)
    {
        using var bgr = normalizeSize && miniMap.Channels() == 4 ? new Mat() : null;
        if (bgr != null)
        {
            Cv2.CvtColor(miniMap, bgr, ColorConversionCodes.BGRA2BGR);
        }

        var input = bgr ?? miniMap;
        using var resized = normalizeSize && input.Size() != MapAssets.MimiMapRect1080P.Size ? new Mat() : null;
        if (resized != null)
        {
            Cv2.Resize(input, resized, MapAssets.MimiMapRect1080P.Size);
        }

        lock (_bufferLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            //Debug.WriteLine($"输入图片尺寸为{miniMap.Size()} 类型为 {miniMap.Type()}");
            var (src, mask) = _maskCalculator.Process1(resized ?? input, recoverBrightTerrain);
            using (src)
            {
                var (angle, _) = _coCalculator.PredictRotation(src, mask);
                return _maskCalculator.Process2(angle);
            }
        }
    }

    public void Dispose()
    {
        lock (_bufferLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _coCalculator.Dispose();
            _maskCalculator.Dispose();
        }
    }
}
