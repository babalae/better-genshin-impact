using OpenCvSharp;

namespace BetterGenshinImpact.Core.Recognition.OpenCv.FeatureMatch;

/// <summary>
/// 已建好 FLANN 索引的训练特征，适合同一组特征反复匹配。
/// 每次匹配都重建索引时，数万个特征要上百毫秒，复用后只要几毫秒。索引自带一份描述子的拷贝
/// </summary>
internal sealed class IndexedTrainFeatures
{
    /// <summary>已训练的匹配器。没有显式释放：使用方停用时后台线程可能仍在匹配，随本对象由 GC 回收。</summary>
    private readonly FlannBasedMatcher _matcher = new();

    /// <summary>建立索引，耗时与特征数成正比。</summary>
    /// <param name="keyPoints">训练图特征点。</param>
    /// <param name="descriptors">训练图描述子，32 位浮点。</param>
    public IndexedTrainFeatures(KeyPoint[] keyPoints, Mat descriptors)
    {
        KeyPoints = keyPoints;
        _matcher.Add([descriptors]);
        _matcher.Train();
    }

    /// <summary>训练图特征点。</summary>
    public KeyPoint[] KeyPoints { get; }

    /// <summary>为每个查询特征查找最接近的两个训练特征。</summary>
    /// <param name="queryDescriptors">查询图描述子，32 位浮点。</param>
    public DMatch[][] KnnMatch(Mat queryDescriptors) => _matcher.KnnMatch(queryDescriptors, 2);
}
