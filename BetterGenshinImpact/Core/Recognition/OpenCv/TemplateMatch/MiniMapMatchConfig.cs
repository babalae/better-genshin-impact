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

    /// <summary>
    /// 0.5x 优化模式下精确匹配时的地图尺寸
    /// </summary>
    public const int HalfExactSize = 130;

    public const int RoughZoom = 5;
    public const int ExactZoom = 1;

    /// <summary>
    /// 0.5x 优化模式下精确匹配底图相对 1.0x 的缩放倍率
    /// </summary>
    public const int HalfExactZoom = 2;

    public const int RoughSearchRadius = 50;
    public const int ExactSearchRadius = 20;

    /// <summary>
    /// 0.5x 优化模式下精确匹配搜索半径（像素）
    /// </summary>
    public const int HalfExactSearchRadius = 10;

    /// <summary>
    /// 0.5x 优化模式下追踪态快速精确匹配搜索半径（像素）
    /// </summary>
    public const int HalfExactTrackRadius = 5;

    public static readonly float[] ConfidenceThresholds = { 0.99f, 0.97f, 0.95f };
    
}