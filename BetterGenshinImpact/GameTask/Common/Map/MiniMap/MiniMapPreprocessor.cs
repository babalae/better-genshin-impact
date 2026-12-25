using System;
using System.Diagnostics;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.Common.Map.MiniMap;

public class MiniMapPreprocessor : IDisposable
{
    private readonly MaskCalculator _maskCalculator = new();
    private readonly CameraOrientationCalculator _coCalculator = new();
    private bool _disposed;

    private const int StandardMiniMapSize = 212;

    public (float, float) PredictRotationWithConfidence(Mat miniMap)
    {
        Mat? resized = null;
        try
        {
            Mat input = miniMap;
            if (miniMap.Width != StandardMiniMapSize || miniMap.Height != StandardMiniMapSize)
            {
                resized = new Mat();
                Cv2.Resize(miniMap, resized, new Size(StandardMiniMapSize, StandardMiniMapSize), 0, 0, InterpolationFlags.Linear);
                input = resized;
            }

            var (src, mask) = _maskCalculator.Process1(input);
            using (src)
            {
                return _coCalculator.PredictRotation(src, mask);
            }
        }
        finally
        {
            resized?.Dispose();
        }
    }

    public float PredictRotation(Mat miniMap)
    {
        return PredictRotationWithConfidence(miniMap).Item1;
    }

    public (Mat, Mat) GetMiniMapAndMask(Mat miniMap)
    {
        //Debug.WriteLine($"输入图片尺寸为{miniMap.Size()} 类型为 {miniMap.Type()}");
        Mat? resized = null;
        try
        {
            Mat input = miniMap;
            if (miniMap.Width != StandardMiniMapSize || miniMap.Height != StandardMiniMapSize)
            {
                resized = new Mat();
                Cv2.Resize(miniMap, resized, new Size(StandardMiniMapSize, StandardMiniMapSize), 0, 0, InterpolationFlags.Linear);
                input = resized;
            }

            var (src, mask) = _maskCalculator.Process1(input);
            using (src)
            {
                var (angle, _) = _coCalculator.PredictRotation(src, mask);
                return _maskCalculator.Process2(angle);
            }
        }
        finally
        {
            resized?.Dispose();
        }
    }

    public void Dispose()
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
