using System.Text.Json.Serialization;

namespace BetterGI.Plugin.GeminiTeleport;

/// <summary>
/// 特殊相邻传送点清单条目（用户 JSON 位于插件数据目录的 special_adjacent_tp_points.json）。
/// </summary>
public class SpecialAdjacentTpPoint
{
    [JsonPropertyName("x")]
    public double X { get; set; }

    [JsonPropertyName("y")]
    public double Y { get; set; }

    /// <summary>可选专属缩放；null 时使用调用方提供的默认缩放。</summary>
    [JsonPropertyName("zoom")]
    public double? Zoom { get; set; }

    [JsonPropertyName("remark")]
    public string? Remark { get; set; }
}
