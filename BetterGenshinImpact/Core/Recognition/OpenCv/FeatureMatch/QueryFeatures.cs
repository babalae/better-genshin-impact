using System;
using OpenCvSharp;

namespace BetterGenshinImpact.Core.Recognition.OpenCv.FeatureMatch;

/// <summary>查询图的特征。提取一次后可与多组训练特征匹配。</summary>
internal sealed class QueryFeatures : IDisposable
{
    /// <summary>8 位描述子，用于匹配同样以 8 位存储的训练特征，按需转换。</summary>
    private Mat? _byteDescriptors;

    /// <summary>接管描述子的所有权，随本对象一起释放。</summary>
    public QueryFeatures(KeyPoint[] keyPoints, Mat descriptors, Size imageSize)
    {
        KeyPoints = keyPoints;
        Descriptors = descriptors;
        ImageSize = imageSize;
    }

    /// <summary>特征点，坐标为查询图像素。</summary>
    public KeyPoint[] KeyPoints { get; }

    /// <summary>32 位浮点描述子。</summary>
    public Mat Descriptors { get; }

    /// <summary>查询图尺寸。</summary>
    public Size ImageSize { get; }

    /// <summary>未提取到任何特征。空描述子会让 knnMatch 抛出异常，匹配前需先判断。</summary>
    public bool IsEmpty => KeyPoints.Length == 0 || Descriptors.Empty();

    /// <summary>返回与训练描述子类型一致的描述子。SIFT 描述子本身是 0～255 的整数，转为 8 位不损失精度。</summary>
    public Mat GetDescriptors(MatType trainType)
    {
        if (trainType != MatType.CV_8UC1)
        {
            return Descriptors;
        }

        if (_byteDescriptors == null)
        {
            _byteDescriptors = new Mat();
            Descriptors.ConvertTo(_byteDescriptors, MatType.CV_8UC1);
        }

        return _byteDescriptors;
    }

    /// <summary>释放描述子。</summary>
    public void Dispose()
    {
        Descriptors.Dispose();
        _byteDescriptors?.Dispose();
    }
}
