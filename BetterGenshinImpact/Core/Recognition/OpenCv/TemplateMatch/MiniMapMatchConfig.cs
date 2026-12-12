namespace BetterGenshinImpact.Core.Recognition.OpenCv.TemplateMatch;

public static class MiniMapMatchConfig
{
    /// <summary>
    /// 原始小地图尺寸
    /// </summary>
    public const int OriginalSize = 156;

    /// <summary>
    /// 粗匹配时的地图尺寸
    /// </summary>
    public const int RoughSize = 52;

    /// <summary>
    /// 精确匹配时的地图尺寸
    /// </summary>
    public const int ExactSize = 260;

    public const int RoughZoom = 5;
    public const int ExactZoom = 1;
    public const int RoughSearchRadius = 50;
    public const int ExactSearchRadius = 20;
    // 粗搜在地图原有的小尺寸图层上滤波。
    internal const int RoughHighPassKernelSize = 9;

    // 精搜先按整数倍率缩小，再在缩小后的像素网格上滤波。
    internal const int FineHighPassDownsample = 2;

    // 精搜高斯核在缩小后的像素网格中为 17×17。
    internal const int FineHighPassKernelSize = 17;

    // 结构门控和浅色地形恢复共用的最低圆内覆盖率。
    internal const float MinimumMaskCoverage = 0.25f;

    public static readonly float[] ConfidenceThresholds = { 0.99f, 0.97f, 0.95f };
    
}