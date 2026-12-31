using System;
using BetterGenshinImpact.Core.Recognition.OpenCv;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GameTask.Common.Map.MiniMap;
using OpenCvSharp;

namespace BetterGenshinImpact.GuideRoute.Pointer;

/// <summary>
/// 从一帧游戏画面读出的小地图和镜头朝向
/// </summary>
/// <param name="MiniMap">小地图外接正方形，1080P 大小，BGR 三通道</param>
/// <param name="Angle">镜头朝向（度），向右为 0，顺时针为正</param>
/// <param name="Confidence">置信度，由 <see cref="CameraAngleFilter"/> 决定是否采用</param>
public sealed record PlayerMiniMapView(Mat MiniMap, float Angle, float Confidence) : IDisposable
{
    /// <summary>
    /// 释放小地图
    /// </summary>
    public void Dispose() => MiniMap.Dispose();
}

/// <summary>
/// 从游戏画面识别镜头朝向。每帧调用，只处理画面左上角。识别算法内部有可变缓冲，因此使用自己的实例，不支持并发
/// </summary>
public sealed class CameraAngleReader : IDisposable
{
    /// <summary>1080P 下包含派蒙图标和小地图的左上角范围</summary>
    private static readonly Size CornerSize = new(320, 260);

    /// <summary>1080P 下查找派蒙图标的范围。图标位置固定，范围小可以省下一半耗时</summary>
    private static readonly Rect PaimonArea = new(0, 0, 120, 120);

    /// <summary>镜头朝向识别</summary>
    private readonly MiniMapPreprocessor _preprocessor = new();

    /// <summary>
    /// 识别一帧，不在主界面时返回 null
    /// </summary>
    /// <param name="frame">原始分辨率的游戏画面，BGR 三通道</param>
    public PlayerMiniMapView? Read(Mat frame)
    {
        using var corner = CropCorner(frame);
        if (corner == null || !IsInMainUi(corner))
        {
            return null;
        }

        using var source = new Mat(corner, MapAssets.MimiMapRect1080P);
        var miniMap = source.Clone();
        var (angle, confidence) = _preprocessor.PredictRotationWithConfidence(miniMap);
        return new PlayerMiniMapView(miniMap, angle, confidence);
    }

    /// <summary>
    /// 裁出左上角并缩放到 1080P 大小。识别算法按固定像素取小地图中心，其他分辨率必须先缩放
    /// </summary>
    private static Mat? CropCorner(Mat frame)
    {
        var scale = Math.Min(frame.Width / 1920d, frame.Height / 1080d);
        var rect = new Rect(0, 0, (int)Math.Round(CornerSize.Width * scale), (int)Math.Round(CornerSize.Height * scale));
        if (rect.Width < 1 || rect.Height < 1)
        {
            return null;
        }

        using var corner = new Mat(frame, rect);
        return rect.Size == CornerSize
            ? corner.Clone()
            : corner.Resize(CornerSize, interpolation: scale > 1 ? InterpolationFlags.Area : InterpolationFlags.Linear);
    }

    /// <summary>
    /// 左上角有派蒙图标时在主界面。每帧都要判断，因此不缩放整帧，也不检查复活提示
    /// </summary>
    private static bool IsInMainUi(Mat corner)
    {
        var paimon = ElementRecognition.Get("PaimonMenu", 1920, 1080);
        using var area = new Mat(corner, PaimonArea);
        using var gray = area.CvtColor(ColorConversionCodes.BGR2GRAY);
        return MatchTemplateHelper.FindBestMatch(gray, paimon.TemplateImageGreyMat!, paimon.TemplateMatchMode, null, paimon.Threshold) != null;
    }

    /// <summary>
    /// 释放识别算法的缓冲
    /// </summary>
    public void Dispose() => _preprocessor.Dispose();
}
