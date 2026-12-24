using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;

namespace BetterGenshinImpact.GuideRoute.Files;

/// <summary>
/// 路线文件的内容（见 Docs/design/guide-route.md 第 18 节）。所有内容都用视频时间（秒）定位。
/// 增加生成内容时：在顶层增加与 <see cref="Route"/> 并列的可空属性，不改动已有字段，并把 <see cref="CurrentGeneratorVersion"/> 加 1。
/// 读到 null 表示生成时还不支持，空列表表示识别过但视频里没有
/// </summary>
[JsonObject(NamingStrategyType = typeof(CamelCaseNamingStrategy))]
public sealed class VideoRouteFile
{
    /// <summary>
    /// 当前的文件格式版本。只在旧程序无法正确读取时加 1，例如字段改名、含义或单位改变；增加字段不算
    /// </summary>
    public const int CurrentFormatVersion = 1;

    /// <summary>
    /// 当前的生成内容版本。增加生成的内容，或识别规则的改动明显影响结果时加 1，并在这里补充一行：
    /// <list type="bullet">
    /// <item>1：路线，包括路段、停留、单独的位置</item>
    /// </list>
    /// </summary>
    public const int CurrentGeneratorVersion = 1;

    /// <summary>文件格式版本，决定能不能读取</summary>
    public int FormatVersion { get; set; }

    /// <summary>生成内容版本，低于当前版本时可以重新生成</summary>
    public int GeneratorVersion { get; set; }

    /// <summary>生成时的 BetterGI 版本，只供排查问题</summary>
    public string BgiVersion { get; set; } = string.Empty;

    /// <summary>生成时间</summary>
    public DateTimeOffset GeneratedAt { get; set; }

    /// <summary>对应的视频</summary>
    public VideoRouteFileVideo Video { get; set; } = new();

    /// <summary>识别情况</summary>
    public VideoRouteFileStatistics Statistics { get; set; } = new();

    /// <summary>路线</summary>
    public VideoRouteFileRoute Route { get; set; } = new();
}

/// <summary>
/// 路线文件对应的视频
/// </summary>
[JsonObject(NamingStrategyType = typeof(CamelCaseNamingStrategy))]
public sealed class VideoRouteFileVideo
{
    /// <summary>网站</summary>
    public string Site { get; set; } = "bilibili";

    /// <summary>BV 号</summary>
    public string Bvid { get; set; } = string.Empty;

    /// <summary>分 P，从 1 开始</summary>
    public int Page { get; set; }

    /// <summary>内容编号，与当前视频不同说明视频已被替换</summary>
    public long Cid { get; set; }

    /// <summary>标题</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>UP 主</summary>
    public string Author { get; set; } = string.Empty;

    /// <summary>时长（秒）</summary>
    public double Duration { get; set; }

    /// <summary>生成时使用的视频高度（像素）</summary>
    public int Height { get; set; }
}

/// <summary>
/// 识别情况
/// </summary>
[JsonObject(NamingStrategyType = typeof(CamelCaseNamingStrategy))]
public sealed class VideoRouteFileStatistics
{
    /// <summary>识别的画面数</summary>
    public int Samples { get; set; }

    /// <summary>定位成功的画面数</summary>
    public int Located { get; set; }
}

/// <summary>
/// 路线
/// </summary>
[JsonObject(NamingStrategyType = typeof(CamelCaseNamingStrategy))]
public sealed class VideoRouteFileRoute
{
    /// <summary>路段，按时间排列</summary>
    public List<VideoRouteFileSegment> Segments { get; set; } = [];

    /// <summary>还不足以形成路线的位置，按时间排列</summary>
    public List<VideoRouteFileSpot> Spots { get; set; } = [];
}

/// <summary>
/// 一段路线
/// </summary>
[JsonObject(NamingStrategyType = typeof(CamelCaseNamingStrategy))]
public sealed class VideoRouteFileSegment
{
    /// <summary>所属地图，MapTypes 的名称</summary>
    public string Map { get; set; } = string.Empty;

    /// <summary>按时间排列的点</summary>
    public List<VideoRouteFilePoint> Points { get; set; } = [];
}

/// <summary>
/// 路线上的一个点，坐标为游戏坐标，与地图追踪一致。不保存底图像素：底图随游戏版本扩展后原点会变
/// </summary>
[JsonObject(NamingStrategyType = typeof(CamelCaseNamingStrategy))]
public class VideoRouteFilePoint
{
    /// <summary>到达时间</summary>
    public double Time { get; set; }

    /// <summary>离开时间，与到达时间相同时省略</summary>
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public double? EndTime { get; set; }

    /// <summary>游戏坐标 X</summary>
    public double X { get; set; }

    /// <summary>游戏坐标 Y</summary>
    public double Y { get; set; }

    /// <summary>与上一个点之间有一段没有识别到，为 false 时省略</summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public bool Gap { get; set; }
}

/// <summary>
/// 单独的一个位置
/// </summary>
[JsonObject(NamingStrategyType = typeof(CamelCaseNamingStrategy))]
public sealed class VideoRouteFileSpot : VideoRouteFilePoint
{
    /// <summary>所属地图，MapTypes 的名称</summary>
    [JsonProperty(Order = -2)]
    public string Map { get; set; } = string.Empty;
}
