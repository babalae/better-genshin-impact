using OpenCvSharp;

namespace BetterGenshinImpact.GuideRoute.Locating;

/// <summary>
/// 检测视频画面中小地图的位置。作者常把小地图放大到画面左上角，不能假设固定位置。只在识别线程上使用
/// </summary>
public interface IVideoMiniMapDetector
{
    /// <summary>
    /// 检测模型是否存在
    /// </summary>
    bool IsAvailable { get; }

    /// <summary>
    /// 检测小地图
    /// </summary>
    /// <param name="frame">整帧画面，BGR 三通道</param>
    /// <returns>小地图圆形的外接正方形。圆被画面边缘裁掉一部分时，会超出画面；没有小地图时返回 null</returns>
    Rect? Detect(Mat frame);
}
