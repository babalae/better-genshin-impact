using BetterGenshinImpact.GameTask.Common.Map.Maps;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.GuideRoute;
using BetterGenshinImpact.GuideRoute.Capture;
using BetterGenshinImpact.GuideRoute.Files;
using BetterGenshinImpact.GuideRoute.Locating;
using BetterGenshinImpact.GuideRoute.Pointer;
using BetterGenshinImpact.GuideRoute.Routes;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;
using OpenCvSharp;
using WindowsPoint = System.Windows.Point;

namespace BetterGenshinImpact.UnitTest.GuideRouteTests;

/// <summary>路线文件的读写、版本检查，以及离线生成的开始、取消和保存。</summary>
public sealed class VideoRouteFileTests : IDisposable
{
    /// <summary>测试用的视频。</summary>
    private static readonly GuideVideoInfo Video = new("a:1", "BV1d54y1y7fG", 13, 764038150, "标题", "UP 主", 463);

    /// <summary>临时目录，测试结束后删除。</summary>
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"bgi-route-{Guid.NewGuid():N}");

    /// <summary>被测的文件读写。</summary>
    private readonly VideoRouteFileStore _store;

    public VideoRouteFileTests() => _store = new VideoRouteFileStore(NullLogger<VideoRouteFileStore>.Instance, _directory);

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, true);
        }
    }

    /// <summary>包含停留、空缺、单独位置和多张地图的路线。</summary>
    private static VideoRoute CreateRoute() => new(Video.VideoId,
        [new RouteSample(1, null), new RouteSample(2, new RoutePosition(MapTypes.Teyvat, new WindowsPoint(20000, 9000)))],
        [
            new RouteSegment(MapTypes.Teyvat,
            [
                new RoutePoint(12, 15.5, new WindowsPoint(20000.37, 9000.81), false),
                new RoutePoint(24.5, 24.5, new WindowsPoint(20050.12, 9013.4), true),
            ]),
            new RouteSegment(MapTypes.SeaOfBygoneEras, [new RoutePoint(60, 60, new WindowsPoint(1500.25, 1200.75), false)]),
        ],
        [new RouteSpot(80, 92, new RoutePosition(MapTypes.Enkanomiya, new WindowsPoint(1000, 1100)))]);

    /// <summary>保存后修改文件内容。</summary>
    private void SaveAndEdit(Action<JObject> edit)
    {
        _store.Save(Video, CreateRoute(), 1080);
        var path = _store.GetPath(Video);
        var json = JObject.Parse(File.ReadAllText(path));
        edit(json);
        File.WriteAllText(path, json.ToString());
    }

    [Fact]
    public void SaveThenLoad_KeepsRoute()
    {
        var expected = CreateRoute();
        _store.Save(Video, expected, 1080);

        var result = _store.Load(Video);

        Assert.Equal(VideoRouteFileStatus.Current, result.Status);
        var actual = result.Route!;
        Assert.Equal(Video.VideoId, actual.VideoId);
        Assert.Equal(expected.Segments.Count, actual.Segments.Count);
        for (var i = 0; i < expected.Segments.Count; i++)
        {
            Assert.Equal(expected.Segments[i].MapType, actual.Segments[i].MapType);
            foreach (var (a, b) in expected.Segments[i].Points.Zip(actual.Segments[i].Points, (a, b) => (a, b)))
            {
                Assert.Equal((a.Time, a.EndTime, a.IsGap), (b.Time, b.EndTime, b.IsGap));
                Assert.InRange(RouteMath.Distance(expected.Segments[i].MapType, a.Position, b.Position), 0, 0.01);
            }
        }

        var spot = Assert.Single(actual.Spots);
        Assert.Equal((80d, 92d, MapTypes.Enkanomiya), (spot.Time, spot.EndTime, spot.Position.MapType));
    }

    /// <summary>文件中是游戏坐标，与地图自带的换算一致；没有停留和空缺时省略字段。</summary>
    [Fact]
    public void Save_WritesGameCoordinatesAndOmitsDefaults()
    {
        _store.Save(Video, CreateRoute(), 1080);
        var json = JObject.Parse(File.ReadAllText(_store.GetPath(Video)));
        var points = json["route"]!["segments"]![0]!["points"]!;
        var map = (SceneBaseMap)MapManager.GetMap(MapTypes.Teyvat, "SIFT");
        var expected = map.ConvertImageCoordinatesToGenshinMapCoordinates(new Point2f(20000.37f, 9000.81f))!.Value;

        Assert.Equal(expected.X, points[0]!.Value<double>("x"), 0.02);
        Assert.Equal(expected.Y, points[0]!.Value<double>("y"), 0.02);
        Assert.Null(points[0]!["gap"]);
        Assert.Null(points[1]!["endTime"]);
        Assert.True(points[1]!.Value<bool>("gap"));
        Assert.Equal((1, 1), (json.Value<int>("formatVersion"), json.Value<int>("generatorVersion")));
        Assert.Equal((2, 1), (json["statistics"]!.Value<int>("samples"), json["statistics"]!.Value<int>("located")));
    }

    [Theory]
    [InlineData("generatorVersion", 0, VideoRouteFileStatus.Outdated, true)]
    [InlineData("generatorVersion", 2, VideoRouteFileStatus.Newer, true)]
    [InlineData("formatVersion", 2, VideoRouteFileStatus.Unsupported, false)]
    [InlineData("formatVersion", 0, VideoRouteFileStatus.Broken, false)]
    public void Load_ChecksVersions(string name, int version, VideoRouteFileStatus status, bool isUsable)
    {
        SaveAndEdit(json => json[name] = version);
        var result = _store.Load(Video);
        Assert.Equal(status, result.Status);
        Assert.Equal(isUsable, result.Route != null);
    }

    /// <summary>以后增加的内容、不认识的地图都忽略，其余照常使用。</summary>
    [Fact]
    public void Load_IgnoresUnknownContent()
    {
        SaveAndEdit(json =>
        {
            json["actions"] = new JArray(new JObject { ["time"] = 1, ["type"] = "jump" });
            json["route"]!["segments"]![1]!["map"] = "FutureMap";
        });
        var result = _store.Load(Video);
        Assert.Equal(VideoRouteFileStatus.Current, result.Status);
        Assert.Single(result.Route!.Segments);
    }

    [Fact]
    public void Load_MissingReplacedOrBroken()
    {
        Assert.Equal(VideoRouteFileStatus.None, _store.Load(Video).Status);

        _store.Save(Video, CreateRoute(), 1080);
        Assert.Equal(VideoRouteFileStatus.Replaced, _store.Load(Video with { Cid = 1 }).Status);
        Assert.Equal(VideoRouteFileStatus.None, _store.Load(Video with { Page = 2 }).Status);

        File.WriteAllText(_store.GetPath(Video), "{ \"formatVersion\": 1,");
        Assert.Equal(VideoRouteFileStatus.Broken, _store.Load(Video).Status);
    }

    [Theory]
    [InlineData("bvid", "../../config")]
    [InlineData("bvid", "BV1d54y1y7fG\n")]
    [InlineData("bvid", null)]
    [InlineData("page", 0)]
    [InlineData("cid", 0)]
    [InlineData("cid", "1")]
    [InlineData("duration", -1)]
    public void ParseVideo_RejectsInvalid(string name, object? value)
    {
        var message = JObject.FromObject(new { videoId = "a:1", bvid = "BV1d54y1y7fG", page = 13, cid = 764038150L, title = "标题", author = "UP 主", duration = 463d });
        Assert.Equal(Video, GuideVideoInfo.Parse(message));
        message[name] = value == null ? JValue.CreateNull() : JToken.FromObject(value);
        Assert.Null(GuideVideoInfo.Parse(message));
    }

    /// <summary>记录开始和停止次数的画面来源。</summary>
    private sealed class FakeSource : IGuideFrameSource
    {
        /// <summary>开始和停止的次数。</summary>
        public int Started, Stopped;

        /// <inheritdoc />
        public bool IsTracking { get; set; }

        /// <inheritdoc />
        public bool IsCapturing { get; set; }

        /// <inheritdoc />
        public GuideVideoInfo? Video => VideoRouteFileTests.Video;

#pragma warning disable CS0067 // 生成过程不使用这些事件
        /// <inheritdoc />
        public event Action<GuideVideoFrame>? FrameArrived;

        /// <inheritdoc />
        public event Action<GuidePlayhead>? PlayheadChanged;

        /// <inheritdoc />
        public event Action<GuideAvatar>? AvatarReceived;

        /// <inheritdoc />
        public event Action<string>? Failed;

        /// <inheritdoc />
        public event Action? VideoChanged;
#pragma warning restore CS0067

        /// <inheritdoc />
        public event Action<GuideGenerateProgress>? GenerateProgressed;

        /// <inheritdoc />
        public void StartGenerating(string videoId) => Started++;

        /// <inheritdoc />
        public void StopGenerating() => Stopped++;

        /// <summary>模拟页面报告进度。</summary>
        public void Report(GuideGenerateState state, int finished) =>
            GenerateProgressed?.Invoke(new GuideGenerateProgress(VideoRouteFileTests.Video.VideoId, state, finished, 10, 1080, false, string.Empty));
    }

    /// <summary>始终检测不到小地图。</summary>
    private sealed class NoMiniMapDetector : IVideoMiniMapDetector
    {
        /// <inheritdoc />
        public bool IsAvailable => true;

        /// <inheritdoc />
        public Rect? Detect(Mat frame) => null;
    }

    /// <summary>创建生成器，画面中没有小地图。</summary>
    private VideoRouteGenerator CreateGenerator(out VideoRouteRecognizer recognizer)
    {
        recognizer = new VideoRouteRecognizer(
            new VideoMiniMapLocator(new NoMiniMapDetector(), new VideoMiniMapStore()),
            NullLogger<VideoRouteRecognizer>.Instance);
        return new VideoRouteGenerator(recognizer, _store, NullLogger<VideoRouteGenerator>.Instance);
    }

    /// <summary>取消、失败和没有识别到路线时，原有文件都不变。</summary>
    [Fact]
    public async Task Generate_WithoutResult_KeepsExistingFile()
    {
        _store.Save(Video, CreateRoute(), 1080);
        var before = File.ReadAllText(_store.GetPath(Video));
        var generator = CreateGenerator(out var recognizer);
        using var _ = recognizer;
        var source = new FakeSource();

        // 取消后不再响应进度
        generator.Start(source, Video, false);
        source.Report(GuideGenerateState.Running, 3);
        Assert.Equal(30, generator.Percent);
        generator.Cancel();
        source.Report(GuideGenerateState.Completed, 10);
        Assert.False(generator.IsRunning);
        Assert.Equal((1, 1), (source.Started, source.Stopped));

        generator.Start(source, Video, false);
        source.Report(GuideGenerateState.Failed, 3);
        Assert.False(generator.IsRunning);

        var notice = new TaskCompletionSource<string>();
        generator.NoticeRaised += text => notice.TrySetResult(text);
        generator.Start(source, Video, false);
        source.Report(GuideGenerateState.Completed, 10);
        Assert.Contains("没有识别到路线", await notice.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.False(generator.IsRunning);
        Assert.Equal(before, File.ReadAllText(_store.GetPath(Video)));
    }

    /// <summary>执行任务时暂停，结束后继续。</summary>
    [Fact]
    public void Generate_PausesDuringTask()
    {
        var generator = CreateGenerator(out var recognizer);
        using var _ = recognizer;
        var source = new FakeSource();
        generator.Start(source, Video, true);
        Assert.True(generator.IsPaused);
        Assert.Equal(0, source.Started);

        generator.SetPaused(false);
        generator.SetPaused(false);
        generator.SetPaused(true);
        Assert.True(generator.IsRunning);
        Assert.Equal((1, 1), (source.Started, source.Stopped));
    }

    /// <summary>等待时，之前加入的画面都已识别完。</summary>
    [Fact]
    public async Task Flush_WaitsForQueuedFrames()
    {
        CreateGenerator(out var recognizer);
        using var _ = recognizer;
        using var image = new Mat(90, 160, MatType.CV_8UC4, Scalar.Black);
        for (var i = 0; i < 4; i++)
        {
            recognizer.Enqueue(new GuideVideoFrame(Video.VideoId, i, image.Width, image.Height, image.Data, () => { }));
        }

        var route = await recognizer.FlushAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(4, route.Samples.Count);
    }
}
