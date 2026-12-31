using Newtonsoft.Json;

namespace BetterGenshinImpact.GameTask.MapMask.Track;

/// <summary>
/// 轨迹文件中的一行。格式见 Docs/design/map-track.md 第 4 节，由独立站点读取，
/// 字段改名、含义或单位改变时必须增加 <see cref="MapTrackHeadLine.CurrentVersion"/>，增加字段不用
/// </summary>
/// <param name="kind">行的类型</param>
[JsonObject(ItemNullValueHandling = NullValueHandling.Ignore)]
public abstract class MapTrackLine(string kind)
{
    /// <summary>行的类型，固定写在最前面（未指定顺序的字段按 -1 排列）</summary>
    [JsonProperty("k", Order = -2)]
    public string Kind { get; } = kind;
}

/// <summary>
/// 文件头，每个文件的第一行
/// </summary>
public sealed class MapTrackHeadLine() : MapTrackLine("head")
{
    /// <summary>当前的格式版本</summary>
    public const int CurrentVersion = 1;

    /// <summary>格式版本</summary>
    [JsonProperty("v")]
    public int Version { get; init; } = CurrentVersion;

    /// <summary>轨迹 ID，上传时用来去重</summary>
    [JsonProperty("id")]
    public required string Id { get; init; }

    /// <summary>开始时间（ISO 8601，带时区），其余行的时间都相对于它</summary>
    [JsonProperty("start")]
    public required string Start { get; init; }

    /// <summary>BetterGI 版本</summary>
    [JsonProperty("app")]
    public string? AppVersion { get; init; }

    /// <summary>能否识别跳跃。为 false 时没有跳跃点不代表没跳过</summary>
    [JsonProperty("jump")]
    public required bool IsJumpSupported { get; init; }

    /// <summary>录制时用户是否已同意上传。上传功能实现前恒为 false</summary>
    [JsonProperty("share")]
    public bool IsShared { get; init; }
}

/// <summary>
/// 一段连续路线的开始，之后的点都属于它，直到下一段
/// </summary>
/// <param name="time">距文件开始的秒数</param>
/// <param name="map">地图名称</param>
/// <param name="reason">另起一段的原因</param>
public sealed class MapTrackSegmentLine(double time, string map, string reason) : MapTrackLine("seg")
{
    /// <summary>开始记录</summary>
    public const string ReasonStart = "start";

    /// <summary>中途打开过大地图。同时换了地图时也记为它</summary>
    public const string ReasonTeleport = "teleport";

    /// <summary>没有打开大地图就换了地图</summary>
    public const string ReasonMap = "map";

    /// <summary>中断过久，或位置突变但没有打开过大地图，例如复活、进出秘境</summary>
    public const string ReasonGap = "gap";

    /// <summary>距文件开始的秒数</summary>
    [JsonProperty("t")]
    public double Time { get; } = time;

    /// <summary>地图名称</summary>
    [JsonProperty("map")]
    public string Map { get; } = map;

    /// <summary>另起一段的原因</summary>
    [JsonProperty("why")]
    public string Reason { get; } = reason;
}

/// <summary>
/// 一个点
/// </summary>
/// <param name="time">距文件开始的秒数</param>
/// <param name="x">游戏坐标 X</param>
/// <param name="y">游戏坐标 Y</param>
/// <param name="state">动作，普通状态为 null</param>
/// <param name="layer">命中的地下分层，在地表时为 null</param>
public sealed class MapTrackPointLine(double time, double x, double y, string? state, string? layer) : MapTrackLine("p")
{
    /// <summary>距文件开始的秒数</summary>
    [JsonProperty("t")]
    public double Time { get; } = time;

    /// <summary>游戏坐标 X</summary>
    [JsonProperty("x")]
    public double X { get; } = x;

    /// <summary>游戏坐标 Y</summary>
    [JsonProperty("y")]
    public double Y { get; } = y;

    /// <summary>动作：jump、climb、fly，普通状态省略</summary>
    [JsonProperty("s")]
    public string? State { get; } = state;

    /// <summary>命中的地下分层，仅供参考</summary>
    [JsonProperty("layer")]
    public string? Layer { get; } = layer;
}
