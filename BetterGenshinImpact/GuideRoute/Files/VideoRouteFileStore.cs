using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.Common.Map.Maps;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.GuideRoute.Capture;
using BetterGenshinImpact.GuideRoute.Routes;
using BetterGenshinImpact.Infrastructure.Storage;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using WindowsPoint = System.Windows.Point;

namespace BetterGenshinImpact.GuideRoute.Files;

/// <summary>
/// 查找路线文件的结果
/// </summary>
public enum VideoRouteFileStatus
{
    /// <summary>没有文件</summary>
    None,

    /// <summary>可以使用，内容最新</summary>
    Current,

    /// <summary>可以使用，重新生成能得到更多或更准的内容</summary>
    Outdated,

    /// <summary>可以使用，由更新版本的 BetterGI 生成，其中可能有不认识的内容</summary>
    Newer,

    /// <summary>不能使用，格式比当前程序支持的新</summary>
    Unsupported,

    /// <summary>不能使用，UP 主已经替换了视频</summary>
    Replaced,

    /// <summary>不能使用，文件损坏</summary>
    Broken,
}

/// <summary>
/// 路线文件的读取结果
/// </summary>
/// <param name="Status">状态</param>
/// <param name="Route">全程路线，不能使用时为 null</param>
public sealed record VideoRouteFileResult(VideoRouteFileStatus Status, VideoRoute? Route = null);

/// <summary>
/// 读写路线文件：检查版本，并在底图坐标与游戏坐标之间换算。每个分 P 一个文件，保存在 User/GuideWindow/Routes 下
/// </summary>
/// <param name="logger">日志</param>
/// <param name="directory">保存目录，默认使用用户目录</param>
public sealed class VideoRouteFileStore(ILogger<VideoRouteFileStore> logger, string? directory = null)
{
    /// <summary>坐标和时间保留的小数位数</summary>
    private const int Digits = 2;

    /// <summary>保存目录</summary>
    private readonly string _directory = directory ?? Global.Absolute(Path.Combine("User", "GuideWindow", "Routes"));

    /// <summary>
    /// 视频对应的文件路径
    /// </summary>
    public string GetPath(GuideVideoInfo video) => Path.Combine(_directory, $"{video.Bvid}_p{video.Page}.json");

    /// <summary>
    /// 读取视频的全程路线，出错时只记录日志
    /// </summary>
    public VideoRouteFileResult Load(GuideVideoInfo video)
    {
        var path = GetPath(video);
        if (!File.Exists(path))
        {
            return new VideoRouteFileResult(VideoRouteFileStatus.None);
        }

        try
        {
            // 先只看格式版本，更新的格式可能连结构都不同
            var json = JObject.Parse(File.ReadAllText(path));
            var formatVersion = json.Value<int?>("formatVersion") ?? 0;
            if (formatVersion > VideoRouteFile.CurrentFormatVersion)
            {
                return new VideoRouteFileResult(VideoRouteFileStatus.Unsupported);
            }

            // 目前只有一种格式。以后格式版本加 1 时，在这里把旧格式的 json 转换成当前格式
            var file = formatVersion > 0 ? json.ToObject<VideoRouteFile>() : null;
            if (file == null)
            {
                throw new JsonException("缺少格式版本");
            }

            if (file.Video.Cid != video.Cid)
            {
                return new VideoRouteFileResult(VideoRouteFileStatus.Replaced);
            }

            var status = file.GeneratorVersion.CompareTo(VideoRouteFile.CurrentGeneratorVersion) switch
            {
                < 0 => VideoRouteFileStatus.Outdated,
                > 0 => VideoRouteFileStatus.Newer,
                _ => VideoRouteFileStatus.Current,
            };
            return new VideoRouteFileResult(status, ToRoute(video.VideoId, file.Route));
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "视频跟跑：读取路线文件失败：{Path}", path);
            return new VideoRouteFileResult(VideoRouteFileStatus.Broken);
        }
    }

    /// <summary>
    /// 保存全程路线，替换原有文件。失败时抛出异常，原有文件不变
    /// </summary>
    /// <param name="video">视频</param>
    /// <param name="route">全程路线</param>
    /// <param name="height">生成时使用的视频高度</param>
    public void Save(GuideVideoInfo video, VideoRoute route, int height)
    {
        var file = new VideoRouteFile
        {
            FormatVersion = VideoRouteFile.CurrentFormatVersion,
            GeneratorVersion = VideoRouteFile.CurrentGeneratorVersion,
            BgiVersion = Global.Version,
            GeneratedAt = DateTimeOffset.Now,
            Video = new VideoRouteFileVideo
            {
                Bvid = video.Bvid,
                Page = video.Page,
                Cid = video.Cid,
                Title = video.Title,
                Author = video.Author,
                Duration = Round(video.Duration),
                Height = height,
            },
            Statistics = new VideoRouteFileStatistics
            {
                Samples = route.Samples.Count,
                Located = route.Samples.Count(sample => sample.Position != null),
            },
            Route = new VideoRouteFileRoute
            {
                Segments = route.Segments.Select(segment => new VideoRouteFileSegment
                {
                    Map = segment.MapType.ToString(),
                    Points = segment.Points.Select(point =>
                        Fill(new VideoRouteFilePoint { Gap = point.IsGap }, segment.MapType, point.Position, point.Time, point.EndTime)).ToList(),
                }).ToList(),
                Spots = route.Spots.Select(spot =>
                    Fill(new VideoRouteFileSpot { Map = spot.Position.MapType.ToString() }, spot.Position.MapType, spot.Position.Point,
                        spot.Time, spot.EndTime)).ToList(),
            },
        };
        AtomicFile.WriteAllText(GetPath(video), JsonConvert.SerializeObject(file, Formatting.Indented));
    }

    /// <summary>
    /// 填写点的时间和游戏坐标
    /// </summary>
    private static T Fill<T>(T target, MapTypes mapType, WindowsPoint image, double time, double endTime) where T : VideoRouteFilePoint
    {
        var map = GetMap(mapType);
        var scale = RouteMath.PixelsPerUnit(mapType);
        target.Time = Round(time);
        target.EndTime = Round(endTime) > target.Time ? Round(endTime) : null;
        // 游戏坐标的两个轴都与底图相反
        target.X = Round((map.MapOriginInImageCoordinate.X - image.X) / scale);
        target.Y = Round((map.MapOriginInImageCoordinate.Y - image.Y) / scale);
        return target;
    }

    /// <summary>
    /// 换算回底图坐标
    /// </summary>
    private static WindowsPoint ToImage(MapTypes mapType, VideoRouteFilePoint point)
    {
        var map = GetMap(mapType);
        var scale = RouteMath.PixelsPerUnit(mapType);
        return new WindowsPoint(map.MapOriginInImageCoordinate.X - point.X * scale, map.MapOriginInImageCoordinate.Y - point.Y * scale);
    }

    /// <summary>
    /// 由文件内容生成路线，跳过当前程序没有的地图
    /// </summary>
    private static VideoRoute ToRoute(string videoId, VideoRouteFileRoute route)
    {
        var segments = new List<RouteSegment>();
        foreach (var segment in route.Segments.Where(segment => segment.Points.Count > 0))
        {
            if (ParseMap(segment.Map) is { } mapType)
            {
                segments.Add(new RouteSegment(mapType, segment.Points.OrderBy(point => point.Time)
                    .Select(point => new RoutePoint(point.Time, Math.Max(point.Time, point.EndTime ?? point.Time), ToImage(mapType, point), point.Gap))
                    .ToList()));
            }
        }

        var spots = new List<RouteSpot>();
        foreach (var spot in route.Spots)
        {
            if (ParseMap(spot.Map) is { } mapType)
            {
                spots.Add(new RouteSpot(spot.Time, Math.Max(spot.Time, spot.EndTime ?? spot.Time), new RoutePosition(mapType, ToImage(mapType, spot))));
            }
        }

        return new VideoRoute(videoId, [], segments.OrderBy(segment => segment.StartTime).ToList(), spots.OrderBy(spot => spot.Time).ToList());
    }

    /// <summary>
    /// 解析地图名称，不认识时返回 null
    /// </summary>
    private static MapTypes? ParseMap(string name) =>
        Enum.TryParse<MapTypes>(name, out var mapType) && Enum.IsDefined(mapType) ? mapType : null;

    /// <summary>
    /// 取得底图参数，不会加载地图特征
    /// </summary>
    private static SceneBaseMap GetMap(MapTypes mapType) => (SceneBaseMap)MapManager.GetMap(mapType, "SIFT");

    /// <summary>
    /// 保留两位小数
    /// </summary>
    private static double Round(double value) => Math.Round(value, Digits);
}
