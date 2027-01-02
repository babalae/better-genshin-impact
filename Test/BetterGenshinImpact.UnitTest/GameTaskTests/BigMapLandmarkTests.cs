using System.Text.Json;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Mask;
using BetterGenshinImpact.Core.Recognition.OpenCv.FeatureMatch;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using WpfRect = System.Windows.Rect;
using BetterGenshinImpact.GameTask.Model.Area;
using BetterGenshinImpact.Service;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.AutoGeniusInvokation.Exception;
using BetterGenshinImpact.GameTask.AutoTrackPath;
using BetterGenshinImpact.GameTask.AutoTrackPath.Model;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GameTask.Common.Map.Maps;
using BetterGenshinImpact.GameTask.MapMask;
using OpenCvSharp;

namespace BetterGenshinImpact.UnitTest.GameTaskTests;

// 验证大地图定位策略、地标检测、坐标拟合和遮罩视口转换。
public class BigMapLandmarkTests
{
    // 模拟一座神像和三个锚点，坐标顺序与 tp.json 一致。
    private static readonly GiTpPosition[] Landmarks =
    [
        new() { Id = "A", Type = "Goddess", Position = [2000, 0, -1300] },
        new() { Id = "B", Type = "TeleportWaypoint", Position = [2300, 0, -1100] },
        new() { Id = "C", Type = "TeleportWaypoint", Position = [2200, 0, -1600] },
        new() { Id = "D", Type = "TeleportWaypoint", Position = [1900, 0, -1600] }
    ];

    // 以每个世界单位对应一个像素的比例，生成指定偏移下的地标投影。
    private static List<MapLandmark> Icons(int shiftX, int shiftY) =>
        Landmarks.Select(p => new MapLandmark(p.Type == "Goddess" ? LandmarkKind.Statue : LandmarkKind.Waypoint,
            (int)(shiftX - p.X), (int)(shiftY - p.Y))).ToList();

    // 使用完整账号配置及生产序列化器，确认嵌套配置变更能触发保存通知。
    [Theory]
    [InlineData(BigMapPositioningMode.OriginalOnly)]
    [InlineData(BigMapPositioningMode.OriginalFirst)]
    [InlineData(BigMapPositioningMode.LandmarkFirst)]
    public void SerializePositioningModeWithProductionOptions(BigMapPositioningMode mode)
    {
        var config = new AllConfig();
        bool changed = false;
        new ConfigChangeTracker(_ => changed = true).Track(config.Account);
        config.TpConfig.BigMapPositioningMode = mode;
        Assert.True(changed);
        var json = JsonSerializer.Serialize(config.Account, ConfigService.JsonOptions);
        Assert.DoesNotContain("preferBigMapLandmarks", json);
        Assert.Equal(mode, JsonSerializer.Deserialize<AccountConfig>(json, ConfigService.JsonOptions)!.TpConfig.BigMapPositioningMode);
    }

    // 真实提瓦特 2242、2241、2240 与一个误命中，不能跳到 2052、1923、2034 附近。
    [Theory]
    [InlineData(0)]
    [InlineData(-780)]
    [InlineData(-800)]
    [InlineData(-820)]
    [InlineData(-850)]
    [InlineData(-910)]
    [InlineData(800)]
    [InlineData(820)]
    [InlineData(850)]
    [InlineData(878)]
    public void RejectConflictingRealTeyvatSolutionsWithOneExtraHit(int shift)
    {
        List<MapLandmark> icons =
        [
            new(LandmarkKind.Waypoint, 960 + shift, 440.15), new(LandmarkKind.Waypoint, 959 + shift, 606.15),
            new(LandmarkKind.Waypoint, 1028 + shift, 538.15), new(LandmarkKind.Waypoint, 927 + shift, 857.15)
        ];
        var locator = LandmarkLocator.ForMap("Teyvat");
        Assert.Null(locator.EstimateGrid(icons, 1920, 4, 2.361, out var fitted));
        Assert.InRange(fitted!.Value, .590, .591);

        // 滑块中心 Y=559，误命中上移一像素。三点解略超 4%，仍需否决刚好在门槛内的四点解。
        const double zoom = 1 + 5 * (559 - 468) / 144d;
        icons[3] = icons[3] with { Y = 856.15 };
        Assert.Null(locator.EstimateGrid(icons, 1920, zoom, 2.361, out var four));
        Assert.InRange(four!.Value * zoom / 2.361, 1.03, 1.04);
        icons.RemoveAt(3);
        Assert.Null(locator.EstimateGrid(icons, 1920, zoom, 2.361, out var three));
        Assert.InRange(three!.Value * zoom / 2.361, 1.04, 1.06);
    }

    // 两个额外干扰使真实三点解仅占一半，仍需否决支持率达标但位置冲突的四点解。
    [Fact]
    public void RejectConflictingTeyvatSolutionWithLowSupportCompetitor()
    {
        List<MapLandmark> icons =
        [
            new(LandmarkKind.Waypoint, 960, 440.15), new(LandmarkKind.Waypoint, 959, 606.15),
            new(LandmarkKind.Waypoint, 1028, 538.15), new(LandmarkKind.Waypoint, 927, 857.15),
            new(LandmarkKind.Waypoint, 350, 300.15), new(LandmarkKind.Waypoint, 1600, 750.15)
        ];
        const double zoom = 1 + 5 * (554 - 468) / 144d;
        var locator = LandmarkLocator.ForMap("Teyvat");
        Assert.Null(locator.EstimateGrid(icons, 1920, zoom, 2.361, out var fitted));
        Assert.InRange(fitted!.Value, .590, .591);
    }

    // 两处一像素扰动使三点和四点解的残差比不足两倍，仍不能采信远处的四点解。
    [Theory]
    [InlineData(4)]
    [InlineData(1 + 5 * (554 - 468) / 144d)]
    public void RejectConflictingTeyvatSolutionsWithPixelRounding(double zoom)
    {
        List<MapLandmark> icons =
        [
            new(LandmarkKind.Waypoint, 960, 440.15), new(LandmarkKind.Waypoint, 959, 607.15),
            new(LandmarkKind.Waypoint, 1027, 538.15), new(LandmarkKind.Waypoint, 927, 857.15)
        ];
        var locator = LandmarkLocator.ForMap("Teyvat");
        Assert.Null(locator.EstimateGrid(icons, 1920, zoom, 2.361, out var fitted));
        Assert.InRange(fitted!.Value, .590, .591);
    }

    // 真实提瓦特地标构造的长边：1173、1337、1325 满足验收，8、10、950 仅有消歧资格。
    [Fact]
    public void LongSeedPairsKeepCompetitorNearLowerScaleBound()
    {
        List<MapLandmark> icons =
        [
            new(LandmarkKind.Waypoint, 1454, 555.15), new(LandmarkKind.Waypoint, 1364, 526.15),
            new(LandmarkKind.Waypoint, 465, 537.15)
        ];
        var points = MapLazyAssets.Get().ScenesDic["Teyvat"].Points;
        var competitor = new LandmarkLocator(points.Where(p => p.Id is "8" or "10" or "950"));
        Assert.Null(competitor.EstimateGrid(icons, 1920, 6, 2.361, out var scale));
        Assert.InRange(scale!.Value * 6 / 2.361, .941, .942);

        Assert.Null(LandmarkLocator.ForMap("Teyvat").EstimateGrid(icons, 1920, 6, 2.361, out var best));
        Assert.InRange(best!.Value * 6 / 2.361, 1.020, 1.021);
    }

    // 两组点在首个图标处重合，比例差异导致视口远端分离。
    [Fact]
    public void AmbiguityCheckIsIndependentOfIconOrder()
    {
        var icons = Icons(-400, 2700);
        var origin = Landmarks[0];
        var other = Landmarks.Skip(1).Select(p => new GiTpPosition
        {
            Id = p.Id + "2", Type = p.Type,
            Position = [origin.Position[0] + (p.Position[0] - origin.Position[0]) / 1.03m, 0,
                        origin.Position[2] + (p.Position[2] - origin.Position[2]) / 1.03m]
        });
        var locator = new LandmarkLocator(Landmarks.Concat(other));
        for (int i = 0; i < icons.Count; i++)
        {
            Assert.Null(locator.EstimateGrid(icons, 1920, 2, 2, out _));
            icons.Add(icons[0]);
            icons.RemoveAt(0);
        }
    }

    // 渊下宫 14、17、20 仅有约一像素检测偏差，同一布局移至视口中心仍可可靠定位。
    [Fact]
    public void RejectUnreliableExtrapolationAtMapEdge()
    {
        var locator = LandmarkLocator.ForMap("Enkanomiya");
        List<MapLandmark> icons =
        [
            new(LandmarkKind.Waypoint, 156, 181.15), new(LandmarkKind.Waypoint, 264, 290.15),
            new(LandmarkKind.Waypoint, 235, 201.15)
        ];
        Assert.Null(locator.EstimateGrid(icons, 1920, 5, 2.361, out _));
        var centered = icons.Select(p => p with { X = p.X + 740, Y = p.Y + 316 }).ToList();
        var grid = locator.EstimateGrid(centered, 1920, 5, 2.361, out _);
        Assert.NotNull(grid);
        Assert.Equal(3, grid.LandmarkCount);
        Assert.InRange(grid.ErrorPx, .4, .6);
    }

    // 原定位单轴越界或宽高比异常时，检查实际遮罩分支调用网络并使用恢复的矩形。
    [Theory]
    [InlineData(4000, 200)]
    [InlineData(20, 500)]
    [InlineData(600, 5)]
    [InlineData(601, 204)]
    public void FallbackAfterInvalidViewport(int width, int height)
    {
        var policy = new BigMapPositioning(new TpConfig { BigMapPositioningMode = BigMapPositioningMode.OriginalFirst });
        var recovered = new MaskMapViewport(MapTypes.Enkanomiya, new WpfRect(400, 320, 1280, 720));
        int attempts = 0;
        var result = policy.Resolve<MaskMapViewport>(() => CheckTeyvatViewport(width, height),
            () => { attempts++; return recovered; });
        Assert.Equal(1, attempts);
        Assert.Equal(recovered, result);
    }

    // 将提瓦特 256 级特征尺寸转到底图，走遮罩实际使用的校验。
    private static MaskMapViewport? CheckTeyvatViewport(int width, int height)
    {
        var map = (SceneBaseMap)MapManager.GetMap(MapTypes.Teyvat, "SIFT");
        return BigMapSceneLocator.CheckViewport(map, 2000, 1000, width * 8, height * 8, new Size(1920, 1080)) is { } valid
            ? new MaskMapViewport(map.Type, valid) : null;
    }

    // 优先模式下背景高度异常且网络失败，零视口必须覆盖已发布的可点击区域。
    [Theory]
    [InlineData(BigMapPositioningMode.OriginalFirst)]
    [InlineData(BigMapPositioningMode.LandmarkFirst)]
    public void FailedMapMaskFallbackClearsPreviousViewport(BigMapPositioningMode mode)
    {
        var policy = new BigMapPositioning(new TpConfig { BigMapPositioningMode = mode });
        var state = new MaskWindowMapState();
        var previous = new MaskMapViewport(MapTypes.Enkanomiya, new WpfRect(400, 320, 1280, 720));
        state.Update(isInBigMap: true, bigMapViewport: previous);

        var result = policy.Resolve<MaskMapViewport>(() => CheckTeyvatViewport(60, 34), () => null);
        state.Update(bigMapViewport: result ?? default(MaskMapViewport));

        Assert.Null(result);
        Assert.False(state.Current.ActiveViewport.HasArea);
        Assert.True(state.Current.IsInBigMap);
    }

    // 归一后的滑块中心直接使用基准坐标，同步定位和遮罩读数应一致。
    [Theory]
    [InlineData(468, 1)]
    [InlineData(540, 3.5)]
    [InlineData(612, 6)]
    public void ReadZoomOnNormalizedFrame(int y, double expected)
    {
        var policy = new BigMapPositioning(new TpConfig { BigMapPositioningMode = BigMapPositioningMode.LandmarkFirst });
        using var frame = new ImageRegion(new Mat(1080, 1920, MatType.CV_8UC3, Scalar.All(30)), 0, 0);
        using var slider = GameTaskManager.LoadAssetImage("QuickTeleport", "MapScaleButton.png", 1920, 1080);
        using var target = new Mat(frame.SrcMat, new Rect(40, y - slider.Height / 2, slider.Width, slider.Height));
        slider.CopyTo(target);
        Assert.True(policy.CheckMap(frame, out var zoom));
        Assert.Equal(expected, zoom!.Value, 5);
        Assert.Equal(zoom, policy.ReadZoom(frame.CacheGreyMat));
    }

    // 构造带真实滑块和四个渊下宫锚点的整帧，覆盖高分辨率归一与超宽屏视口中心换算。
    [Theory]
    [InlineData(1920, 1080)]
    [InlineData(2560, 1440)]
    [InlineData(3840, 2160)]
    [InlineData(2560, 1080)]
    [InlineData(3440, 1440, 2.661)]
    public void LandmarkDetectionUsesNormalizedFrame(int width, int height, double dragFactor = 2.361)
    {
        var policy = new BigMapPositioning(new TpConfig { BigMapPositioningMode = BigMapPositioningMode.LandmarkFirst, MapScaleFactor = dragFactor });
        using var reference = new Mat(1080, width * 1080 / height, MatType.CV_8UC3, Scalar.All(30));
        using var slider = GameTaskManager.LoadAssetImage("QuickTeleport", "MapScaleButton.png", 1920, 1080);
        using var icon = GameTaskManager.LoadAssetImage("AutoTrackPath", "MapWaypointCore.png", 1920, 1080);
        using (var target = new Mat(reference, new Rect(40, 528, slider.Width, slider.Height)))
            slider.CopyTo(target);
        const double scale = 2.361 / 2.5; // 渊下宫滑块读数 3.5 对应网络档位 2.5。
        foreach (var point in MapLazyAssets.Get().ScenesDic["Enkanomiya"].Points.Where(p => p.Id is "1" or "2" or "3" or "4"))
        {
            int x = (int)Math.Round(reference.Width / 2 + (1200 - point.X) * scale);
            int y = (int)Math.Round(540 - point.Y * scale);
            using var target = new Mat(reference, new Rect(x - 12, y - 18, icon.Width, icon.Height));
            icon.CopyTo(target);
        }
        var raw = reference.Resize(new Size(width, height));
        using var frame = new GameCaptureRegion(raw, 0, 0).DeriveTo1080P();
        Assert.True(policy.CheckMap(frame, out var zoom));
        var grid = policy.GetGrid(frame.CacheGreyMat, "Enkanomiya", zoom);
        Assert.NotNull(grid);
        Assert.Equal(4, grid.LandmarkCount);
        var center = grid.WorldCenter(frame.Width, frame.Height);
        Assert.InRange(Math.Abs(center.X - 1200), 0, 2);
        Assert.InRange(Math.Abs(center.Y), 0, 2);
    }

    // 用旧日之海实测的首、中、末档比例投影真实锚点。末档实机隐藏锚点，比例由背景特征估算。
    [Theory]
    [InlineData(1, 2.33827, 1.1)]
    [InlineData(3.5, .93182, 3.33)]
    [InlineData(6, .58468, 5.75)]
    public void SeaOfBygoneErasUsesFourLevelZoomPrior(double slider, double pixelsPerUnit, double wrongSlider)
    {
        const string map = "SeaOfBygoneEras";
        var policy = new BigMapPositioning(new TpConfig { BigMapPositioningMode = BigMapPositioningMode.LandmarkFirst });
        using var frame = new Mat(1080, 1920, MatType.CV_8UC1, Scalar.All(30));
        using var icon = GameTaskManager.LoadAssetImage("AutoTrackPath", "MapWaypointCore.png", 1920, 1080, ImreadModes.Grayscale);
        int count = 0;
        foreach (var p in MapLazyAssets.Get().ScenesDic[map].Points.Where(p => p.Id is "12" or "13" or "16" or "17"))
        {
            int x = (int)Math.Round(960 + (3770 - p.X) * pixelsPerUnit);
            int y = (int)Math.Round(540 + (1470 - p.Y) * pixelsPerUnit);
            using var target = new Mat(frame, new Rect(x - 12, y - 18, icon.Width, icon.Height));
            icon.CopyTo(target);
            if (++count == 2) Assert.Null(policy.GetGrid(frame, map, slider));
        }

        var grid = policy.GetGrid(frame, map, slider);
        Assert.NotNull(grid);
        Assert.Equal(4, grid.LandmarkCount);
        var center = grid.WorldCenter(1920, 1080);
        Assert.InRange(Math.Abs(center.X - 3770), 0, 2);
        Assert.InRange(Math.Abs(center.Y - 1470), 0, 2);
        // 错误读数对应的比例偏差在 4%～6% 之间，仍应被最终验收拒绝。
        Assert.Null(policy.GetGrid(frame, map, wrongSlider));
        Assert.Null(new BigMapPositioning(new TpConfig()).GetGrid(frame, map, slider));
    }

    // 旧配置仍用于拖图。用提瓦特整帧验证网络按实际投影验收，拒绝仅符合旧倍率的滑块读数。
    [Theory]
    [InlineData(2.661, BigMapPositioningMode.LandmarkFirst)]
    [InlineData(2.66, BigMapPositioningMode.OriginalFirst)]
    public void LandmarkScaleIsIndependentOfSavedDragFactor(double dragFactor, BigMapPositioningMode mode)
    {
        var config = JsonSerializer.Deserialize<TpConfig>(
            JsonSerializer.Serialize(new { mapScaleFactor = dragFactor }, ConfigService.JsonOptions), ConfigService.JsonOptions)!;
        config.BigMapPositioningMode = mode;
        var policy = new BigMapPositioning(config);
        using var frame = new Mat(1080, 1920, MatType.CV_8UC1, Scalar.All(30));
        using var icon = GameTaskManager.LoadAssetImage("AutoTrackPath", "MapWaypointCore.png", 1920, 1080, ImreadModes.Grayscale);
        const double zoom = 4;
        const double scale = 2.361 / zoom;
        foreach (var p in MapLazyAssets.Get().ScenesDic["Teyvat"].Points.Where(p => p.Id is "2175" or "2232" or "2242" or "2243"))
        {
            int x = (int)Math.Round(960 + (4164 - p.X) * scale);
            int y = (int)Math.Round(540 + (10706 - p.Y) * scale);
            using var target = new Mat(frame, new Rect(x - 12, y - 18, icon.Width, icon.Height));
            icon.CopyTo(target);
        }

        var grid = policy.GetGrid(frame, "Teyvat", zoom);
        Assert.NotNull(grid);
        var center = grid.WorldCenter(1920, 1080);
        Assert.InRange(Math.Abs(center.X - 4164), 0, 2);
        Assert.InRange(Math.Abs(center.Y - 10706), 0, 2);
        AssertMaskProjection(frame, policy, zoom, MapTypes.Teyvat, grid);
        Assert.Null(policy.GetGrid(frame, "Teyvat", dragFactor / scale));
        Assert.Equal(dragFactor, config.MapScaleFactor);
    }

    // 默认配置应跳过网络定位和额外的原定位校验。
    [Fact]
    public void NetworkPositioningIsDisabledByDefault()
    {
        var config = new TpConfig();
        Assert.Equal(BigMapPositioningMode.OriginalOnly, config.BigMapPositioningMode);
        var positioning = new BigMapPositioning(config);
        Assert.Null(positioning.ErrorLimit("Teyvat"));
        using var frame = new Mat();
        Assert.Null(positioning.GetGrid(frame, "Teyvat", 2));
    }

    // 新旧字段同时存在时优先使用新值，保存后只保留新字段。
    [Theory]
    [InlineData("{}", BigMapPositioningMode.OriginalOnly)]
    [InlineData("{\"preferBigMapLandmarks\":false}", BigMapPositioningMode.OriginalOnly)]
    [InlineData("{\"preferBigMapLandmarks\":true}", BigMapPositioningMode.LandmarkFirst)]
    [InlineData("{\"preferBigMapLandmarks\":true,\"bigMapPositioningMode\":0}", BigMapPositioningMode.OriginalOnly)]
    [InlineData("{\"bigMapPositioningMode\":0,\"preferBigMapLandmarks\":true}", BigMapPositioningMode.OriginalOnly)]
    [InlineData("{\"bigMapPositioningMode\":1}", BigMapPositioningMode.OriginalFirst)]
    [InlineData("{\"bigMapPositioningMode\":2}", BigMapPositioningMode.LandmarkFirst)]
    [InlineData("{\"bigMapPositioningMode\":3}", BigMapPositioningMode.OriginalOnly)]
    public void PositioningModeMigratesOldSwitch(string json, BigMapPositioningMode expected)
    {
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        var config = JsonSerializer.Deserialize<TpConfig>(json, options)!;
        Assert.Equal(expected, config.BigMapPositioningMode);
        var saved = JsonSerializer.Serialize(config, options);
        Assert.DoesNotContain("preferBigMapLandmarks", saved);
        Assert.Equal(expected, JsonSerializer.Deserialize<TpConfig>(saved, options)!.BigMapPositioningMode);
    }

    // 一帧内沿用创建时的策略，首选方法返回有效值时跳过备用方法。
    [Theory]
    [InlineData(BigMapPositioningMode.OriginalOnly, true, true, "O", 0)]
    [InlineData(BigMapPositioningMode.OriginalOnly, false, true, "O", null)]
    [InlineData(BigMapPositioningMode.OriginalFirst, true, true, "O", 0)]
    [InlineData(BigMapPositioningMode.OriginalFirst, false, true, "OL", 1)]
    [InlineData(BigMapPositioningMode.OriginalFirst, false, false, "OL", null)]
    [InlineData(BigMapPositioningMode.LandmarkFirst, true, true, "L", 1)]
    [InlineData(BigMapPositioningMode.LandmarkFirst, true, false, "LO", 0)]
    [InlineData(BigMapPositioningMode.LandmarkFirst, false, false, "LO", null)]
    public void OnlyTryFallbackAfterFailure(BigMapPositioningMode mode, bool original, bool landmark, string order, int? expected)
    {
        var config = new TpConfig { BigMapPositioningMode = mode };
        var positioning = new BigMapPositioning(config);
        config.BigMapPositioningMode = BigMapPositioningMode.OriginalOnly;
        string calls = "";
        var value = positioning.Resolve<int>(
            () => { calls += "O"; return original ? 0 : null; },
            () => { calls += "L"; return landmark ? 1 : null; });
        Assert.Equal(order, calls);
        Assert.Equal(expected, value);
    }

    // 识别失败时允许切换方法，任务停止时须传播异常。
    [Fact]
    public void RecognitionErrorAllowsFallbackButCancellationDoesNot()
    {
        var policy = new BigMapPositioning(new TpConfig { BigMapPositioningMode = BigMapPositioningMode.OriginalFirst });
        Assert.Equal("Teyvat", policy.NormalizeMapName("teyvat"));
        Assert.Equal(5d, policy.ErrorLimit("Teyvat"));
        Assert.Equal(20d, policy.ErrorLimit("Enkanomiya"));
        var origin = policy.Resolve<Point2f>(() => throw new MapPositionNotRecognizedException("识别失败"), () => new Point2f());
        Assert.Equal(new Point2f(), origin);
        Assert.Throws<OperationCanceledException>(() => policy.Resolve<int>(() => throw new OperationCanceledException(), () => 1));
    }

    // 正常结束信号和主动取消都应中断定位，不能继续执行备用方法。
    [Theory]
    [InlineData(BigMapPositioningMode.OriginalFirst)]
    [InlineData(BigMapPositioningMode.LandmarkFirst)]
    public void NormalEndSkipsFallback(BigMapPositioningMode mode)
    {
        var positioning = new BigMapPositioning(new TpConfig { BigMapPositioningMode = mode });
        var stop = new NormalEndException("任务已正常结束");
        int calls = 0;
        int? Stop()
        {
            calls++;
            throw stop;
        }
        Assert.Same(stop, Assert.Throws<NormalEndException>(() => positioning.Resolve<int>(Stop, Stop)));
        Assert.Equal(1, calls);
    }

    // 缩放无效或场景未知时，网络定位应返回空值供原方法接替。
    [Fact]
    public void MissingSliderOrUnknownMapAllowsBackgroundFallback()
    {
        var positioning = new BigMapPositioning(new TpConfig { BigMapPositioningMode = BigMapPositioningMode.LandmarkFirst });
        using var frame = new Mat();
        Assert.Null(positioning.GetGrid(frame, "Teyvat", null));
        Assert.Null(positioning.GetGrid(frame, "Teyvat", double.NaN));
        Assert.Null(positioning.GetGrid(frame, "Unknown", 2));
    }

    // 在不同平移量下，使用神像和锚点还原地图中心与范围。
    [Theory]
    [InlineData(-400, 2700)]
    [InlineData(-800, 2450)]
    public void FitUsesStatuesAndWaypointsRegardlessOfPlayerPosition(int dx, int dy)
    {
        var locator = new LandmarkLocator(Landmarks);
        var grid = locator.EstimateGrid(Icons(dx, dy), 1920, 2, 2.06, out var network);
        Assert.NotNull(grid);
        Assert.Equal(1d, network);
        Assert.Equal(Landmarks.Length, grid.LandmarkCount);
        Assert.Equal(new Point2f(dx - 960, dy - 540), grid.WorldCenter(1920, 1080));
        Assert.Equal(new Rect(dx - 1920, dy - 1080, 1920, 1080), grid.WorldRect(1920, 1080));
    }

    // 锚点被遮挡或底图尚未收录新增锚点时，已知地标仍能确定中心。
    [Theory]
    [InlineData(1, 0)]
    [InlineData(0, 1)]
    [InlineData(1, 2)]
    [InlineData(0, 2)]
    public void MissingAndNewWaypointsDoNotMoveTheCenter(int missing, int added)
    {
        var icons = Icons(-400, 2700);
        icons.RemoveRange(icons.Count - missing, missing);
        for (int i = 0; i < added; i++)
            icons.Add(new MapLandmark(LandmarkKind.Waypoint, 70 + 1700 * i, 100));

        var grid = new LandmarkLocator(Landmarks).EstimateGrid(icons, 1920, 2, 2, out _);
        Assert.NotNull(grid);
        Assert.Equal(Landmarks.Length - missing, grid.LandmarkCount);
        Assert.Equal(new Point2f(-1360, 2160), grid.WorldCenter(1920, 1080));
    }

    // 验证边缘的陌生锚点不会挤占全部候选点对。
    [Fact]
    public void NewWaypointsAtEdgesDoNotCrowdOutKnownPairs()
    {
        // 三个新增锚点与中心区域的八个已知锚点之间的距离，均大于已知锚点之间的距离。
        Point[] pixels = [new(810, 490), new(900, 380), new(1000, 451), new(1100, 410),
                          new(832, 600), new(980, 570), new(1040, 621), new(1150, 510)];
        var points = pixels.Select((p, i) => new GiTpPosition
        {
            Id = i.ToString(), Type = "TeleportWaypoint", Position = [2700 - p.Y, 0, -400 - p.X]
        });
        var icons = pixels.Select(p => new MapLandmark(LandmarkKind.Waypoint, p.X, p.Y)).ToList();
        icons.Add(new MapLandmark(LandmarkKind.Waypoint, 40, 55));
        icons.Add(new MapLandmark(LandmarkKind.Waypoint, 1850, 60));
        icons.Add(new MapLandmark(LandmarkKind.Waypoint, 1820, 1000));

        var grid = new LandmarkLocator(points).EstimateGrid(icons, 1920, 2, 2, out _);
        Assert.NotNull(grid);
        Assert.Equal(pixels.Length, grid.LandmarkCount);
        Assert.Equal(new Point2f(-1360, 2160), grid.WorldCenter(1920, 1080));
    }

    // 即使有三个内点，匹配比例不足也应拒绝定位。
    [Fact]
    public void RejectWhenTooFewVisibleLandmarksAgree()
    {
        var icons = Icons(-400, 2700);
        icons.RemoveAt(3);
        for (int i = 0; i < 3; i++)
            icons.Add(new MapLandmark(LandmarkKind.Waypoint, 70 + 840 * i, 100));
        Assert.Null(new LandmarkLocator(Landmarks).EstimateGrid(icons, 1920, 2, 2, out _));
    }

    // 非连续奇数尺寸截图中，四角贴边与不同采样相位的图标均应还原到原图位置。
    [Fact]
    public void RefineWindowsOnStridedFramePreservesEdgesAndPixelPhases()
    {
        using var canvas = new Mat(130, 220, MatType.CV_8UC1, Scalar.All(96));
        using var frame = new Mat(canvas, new Rect(5, 9, 193, 111));
        Assert.False(frame.IsContinuous());
        using var icon = GameTaskManager.LoadAssetImage("AutoTrackPath", "MapWaypointCore.png", 1920, 1080, ImreadModes.Grayscale);
        using var core = new Mat(icon, new Rect(2, 3, 21, 15));
        Point[] positions = [new(0, 0), new(172, 0), new(0, 96), new(172, 96), new(31, 31), new(62, 51), new(101, 60)];
        foreach (var p in positions)
        {
            using var target = new Mat(frame, new Rect(p, core.Size()));
            core.CopyTo(target);
        }

        var hits = MapLandmarkDetector.Detect(frame);
        Assert.Equal(positions.Length, hits.Count);
        foreach (var p in positions)
            Assert.Contains(new MapLandmark(LandmarkKind.Waypoint, p.X + 10, p.Y + 15.15), hits);
    }

    // 叠加固定的块状亮度扰动。奇数起点会改变半图采样相位，原图仍满足锚点精验条件。
    [Fact]
    public void WaypointAtOddOffsetSurvivesBlockNoise()
    {
        using var icon = GameTaskManager.LoadAssetImage("AutoTrackPath", "MapWaypointCore.png", 1920, 1080, ImreadModes.Grayscale);
        using var core = new Mat(icon, new Rect(2, 3, 21, 15));
        using var frame = new Mat(32, 40, MatType.CV_8UC1, Scalar.All(96));
        var random = new Random(112);
        for (int y = 0; y < core.Height; y += 4)
        for (int x = 0; x < core.Width; x += 4)
        {
            int delta = random.Next(-68, 69);
            for (int v = y; v < Math.Min(y + 4, core.Height); v++)
            for (int u = x; u < Math.Min(x + 4, core.Width); u++)
                frame.Set(v + 9, u + 9, (byte)Math.Clamp(core.At<byte>(v, u) + delta, 0, 255));
        }
        Assert.Contains(new MapLandmark(LandmarkKind.Waypoint, 19, 24.15), MapLandmarkDetector.Detect(frame));
    }

    // 粗筛无法区分 2×2 块内的高频纹理，原分辨率精验必须剔除这类候选。
    [Fact]
    public void CoarsePeakAloneCannotPassFullResolutionThreshold()
    {
        using var icon = GameTaskManager.LoadAssetImage("AutoTrackPath", "MapWaypointCore.png", 1920, 1080, ImreadModes.Grayscale);
        using var core = new Mat(icon, new Rect(2, 3, 20, 14));
        using var half = core.Resize(new Size(10, 7), 0, 0, InterpolationFlags.Area);
        using var frame = new Mat(90, 120, MatType.CV_8UC1, Scalar.All(96));
        for (int y = 0; y < 14; y++)
        for (int x = 0; x < 20; x++)
        {
            int mean = 64 + half.At<byte>(y / 2, x / 2) / 2;
            frame.Set(30 + y, 40 + x, (byte)(mean + ((x + y) % 2 == 0 ? 64 : -64)));
        }
        Assert.Empty(MapLandmarkDetector.Detect(frame));
    }

    // 精验窗口放不下时直接匹配整图，小于模板时跳过。
    [Fact]
    public void SmallTemplateAndInvalidFrameSizesAreHandled()
    {
        using var icon = GameTaskManager.LoadAssetImage("AutoTrackPath", "MapWaypointCore.png", 1920, 1080, ImreadModes.Grayscale);
        using var core = new Mat(icon, new Rect(2, 3, 21, 15));
        Assert.Equal(new MapLandmark(LandmarkKind.Waypoint, 10, 15.15), Assert.Single(MapLandmarkDetector.Detect(core)));
        using var tiny = new Mat(1, 1, MatType.CV_8UC1, Scalar.Black);
        Assert.Empty(MapLandmarkDetector.Detect(tiny));
    }

    // 人工密铺超出配对预算时不能截取部分图标拟合。
    [Fact]
    public void ExcessiveLandmarkDensityRejectsWholeFrame()
    {
        using var icon = GameTaskManager.LoadAssetImage("AutoTrackPath", "MapWaypointCore.png", 1920, 1080, ImreadModes.Grayscale);
        using var core = new Mat(icon, new Rect(2, 3, 21, 15));
        using var frame = new Mat();
        Cv2.Repeat(core, 33, 33, frame);
        Assert.Empty(MapLandmarkDetector.Detect(frame));
    }

    // 加入右下角层级标识后，锚点中心应保持不变。
    [Fact]
    public void UpperHalfMatchingIgnoresLayerBadge()
    {
        using var frame = new Mat(240, 1920, MatType.CV_8UC1, Scalar.All(25));
        using var icon = GameTaskManager.LoadAssetImage(
            "AutoTrackPath", "MapWaypointCore.png", 1920, 1080, ImreadModes.Grayscale);
        using var target = new Mat(frame, new Rect(600, 80, icon.Width, icon.Height));
        icon.CopyTo(target);
        var expected = new MapLandmark(LandmarkKind.Waypoint, 612, 98.15);
        Assert.Contains(expected, MapLandmarkDetector.Detect(frame));
        Cv2.Circle(frame, new Point(623, 110), 11, Scalar.Black, -1);
        Assert.Contains(expected, MapLandmarkDetector.Detect(frame));
    }

    // 验证两种神像裁片各自的中心偏移，保留半像素精度。
    [Theory]
    [InlineData("AutoTrackPath", "MapStatueCore.png", 11, 26)]
    [InlineData("QuickTeleport", "StatueOfTheSeven.png", 11.5, 22)]
    public void StatueCentersUseCalibratedTemplateOffsets(string folder, string name, double x, double y)
    {
        using var frame = new Mat(240, 1920, MatType.CV_8UC1, Scalar.All(25));
        using var icon = GameTaskManager.LoadAssetImage(
            folder, name, 1920, 1080, ImreadModes.Grayscale);
        using var target = new Mat(frame, new Rect(600, 80, icon.Width, icon.Height));
        icon.CopyTo(target);
        Assert.Contains(new MapLandmark(LandmarkKind.Statue, 600 + x, 80 + y), MapLandmarkDetector.Detect(frame));
    }

    // 拒绝缩放冲突、地标不足及滑块读数无效的结果。
    [Fact]
    public void RejectConflictingZoomAndInsufficientLandmarks()
    {
        var locator = new LandmarkLocator(Landmarks);
        var icons = Icons(-400, 2700);
        Assert.Null(locator.EstimateGrid(icons, 1920, 2, 2.1, out var scale));
        Assert.Equal(1d, scale);
        Assert.Null(locator.EstimateGrid(icons.Take(2).ToList(), 1920, 2, 2, out _));
        Assert.Null(locator.EstimateGrid(icons, 1920, double.NaN, 2, out _));
    }

    // 同一组图标可对应两处不同地点时应拒绝定位。
    [Fact]
    public void RejectAmbiguousLandmarkNetworks()
    {
        // 同一组图标对应两处不同地点，不能依据遍历顺序选取其中一处。
        var duplicates = Landmarks.Select(p => new GiTpPosition
        {
            Id = p.Id + "2", Type = p.Type, Position = [p.Position[0], 0, p.Position[2] + 3000]
        });
        var locator = new LandmarkLocator(Landmarks.Concat(duplicates));
        Assert.Null(locator.EstimateGrid(Icons(-400, 2700), 1920, 2, 2, out _));
    }

    // 遮罩不知道地图名，自动识别后的底图视口应与已知地图的世界坐标转换一致。
    private static void AssertMaskProjection(Mat frame, BigMapPositioning policy, double zoom, MapTypes mapType, LandmarkGrid grid)
    {
        var result = BigMapSceneLocator.LocateLandmarks(frame, policy, zoom);
        Assert.NotNull(result);
        Assert.Equal(mapType, result.Value.MapType);
        var map = MapManager.GetMap(mapType, "SIFT");
        var rect = map.ConvertGenshinMapCoordinatesToImageCoordinates(grid.WorldRect(frame.Width, frame.Height));
        Assert.Equal(new WpfRect(rect.X, rect.Y, rect.Width, rect.Height), result.Value.Rect);
    }

    // 渊下宫 1、2、3 能唯一确定地图。加入一个无关图标后，仅未知场景要求背景确认。
    [Fact]
    public void MapMaskAcceptsOnlyFullySupportedThreePointScene()
    {
        var policy = new BigMapPositioning(new TpConfig { BigMapPositioningMode = BigMapPositioningMode.LandmarkFirst });
        using var frame = new Mat(1080, 1920, MatType.CV_8UC1, Scalar.All(30));
        using var icon = GameTaskManager.LoadAssetImage("AutoTrackPath", "MapWaypointCore.png", 1920, 1080, ImreadModes.Grayscale);
        foreach (var (x, y) in new[] { (766, 977), (602, 647), (1027, 411) })
        {
            using var target = new Mat(frame, new Rect(x - 12, y - 18, icon.Width, icon.Height));
            icon.CopyTo(target);
        }

        Assert.Equal(MapTypes.Enkanomiya, policy.GetSceneGrid(frame, 3.5)?.Map);
        // 唯一候选也不能凭 4%～6% 的比例偏差输出。
        Assert.Null(policy.GetSceneGrid(frame, 1 + 5 * (546 - 468) / 144d));
        using var extra = new Mat(frame, new Rect(1738, 182, icon.Width, icon.Height));
        icon.CopyTo(extra);
        Assert.NotNull(policy.GetGrid(frame, "Enkanomiya", 3.5));
        Assert.Null(policy.GetSceneGrid(frame, 3.5));
    }

    // 渊下宫 1、2、3、4 加两个干扰图标，唯一的四点解仍可定位。
    [Fact]
    public void MapMaskAcceptsUniqueFourPointSceneWithTwoExtraIcons()
    {
        var policy = new BigMapPositioning(new TpConfig { BigMapPositioningMode = BigMapPositioningMode.LandmarkFirst });
        using var frame = new Mat(1080, 1920, MatType.CV_8UC1, Scalar.All(30));
        using var icon = GameTaskManager.LoadAssetImage("AutoTrackPath", "MapWaypointCore.png", 1920, 1080, ImreadModes.Grayscale);
        foreach (var (x, y) in new[] { (766, 977), (602, 647), (1027, 411), (1292, 222), (1750, 200), (1550, 850) })
        {
            using var target = new Mat(frame, new Rect(x - 12, y - 18, icon.Width, icon.Height));
            icon.CopyTo(target);
        }
        Assert.Equal(6, MapLandmarkDetector.Detect(frame).Count);
        var match = policy.GetSceneGrid(frame, 3.5);
        Assert.Equal(MapTypes.Enkanomiya, match?.Map);
        Assert.Equal(4, match?.Grid.LandmarkCount);
    }

    // 三角形同时匹配提瓦特 1063、926、884 和渊下宫 17、22、31。另加两图各自的 841 和 14 后两边均有四个内点。
    [Theory]
    [InlineData(540, 885, 638)]
    [InlineData(544, 885, 638)]
    [InlineData(545, 885, 638)]
    [InlineData(540, 884, 639)]
    [InlineData(544, 884, 639)]
    [InlineData(545, 884, 639)]
    [InlineData(544, 884, 639, 5)]
    [InlineData(545, 884, 639, 5)]
    [InlineData(544, 884, 639, 6)]
    [InlineData(545, 884, 639, 6)]
    public void MapMaskRejectsCrossSceneTriangle(int sliderY, int secondX, int thirdX, int count = 3)
    {
        var policy = new BigMapPositioning(new TpConfig { BigMapPositioningMode = BigMapPositioningMode.LandmarkFirst });
        using var frame = new Mat(1080, 1920, MatType.CV_8UC1, Scalar.All(30));
        using var icon = GameTaskManager.LoadAssetImage("AutoTrackPath", "MapWaypointCore.png", 1920, 1080, ImreadModes.Grayscale);
        var positions = new[] { (1260, 430), (secondX, 741), (thirdX, 388), (425, 274), (1040, 208), (1550, 850) };
        foreach (var (x, y) in positions.Take(count))
        {
            using var target = new Mat(frame, new Rect(x - 12, y - 18, icon.Width, icon.Height));
            icon.CopyTo(target);
        }
        Assert.Equal(count, MapLandmarkDetector.Detect(frame).Count);
        double zoom = 1 + 5 * (sliderY - 468) / 144d;
        // 544、545 时提瓦特比例偏差超过 4%，仍在 6% 搜索范围内；渊下宫始终通过单图验收。
        var teyvat = policy.GetGrid(frame, "Teyvat", zoom);
        if (sliderY == 540) Assert.NotNull(teyvat);
        else Assert.Null(teyvat);
        Assert.Equal(count == 3 ? 3 : 4, policy.GetGrid(frame, "Enkanomiya", zoom)?.LandmarkCount);
        Assert.Null(BigMapSceneLocator.LocateLandmarks(frame, policy, zoom));
    }

    // 中央内点的横纵缩放差仍在上游 10% 容差内，四角已明显偏离等比变换。
    [Fact]
    public void IndexedBackgroundChecksCornersOnlyInPriorityModes()
    {
        var points = (from x in new[] { 225, 235, 245, 255 }
                      from y in new[] { 125, 135, 145 }
                      select new KeyPoint(x, y, 1)).ToArray();
        using var descriptors = new Mat(points.Length, 128, MatType.CV_32FC1, Scalar.All(0));
        for (int i = 0; i < points.Length; i++) descriptors.Set(i, i, 1f);
        using var query = new QueryFeatures(points, descriptors.Clone(), new Size(480, 270));
        var distorted = points.Select(p => new KeyPoint(500 + (p.Pt.X - 240) * 1.04f,
            500 + (p.Pt.Y - 135) * .96f, 1)).ToArray();
        var index = new IndexedTrainFeatures(distorted, descriptors);
        var raw = Feature2DExtensions.KnnMatchTransform(query, index);
        Assert.True(raw.HasValue && raw.Value.IsUniformScale(.1f));
        Assert.Null(Feature2DExtensions.KnnMatchTransform(query, index, 5));
        Assert.NotNull(Feature2DExtensions.KnnMatchTransform(query, new IndexedTrainFeatures(points, descriptors), 5));
    }

    // 不同分辨率与比例下，整数矩形中心应与浮点中心一致，允许取整误差。
    [Theory]
    [InlineData(1920, 1080, 1.25)]
    [InlineData(1280, 720, .8)]
    [InlineData(2560, 1080, 1.075)]
    public void NetworkRectMatchesCenterAtDifferentScales(int width, int height, double scale)
    {
        var grid = new LandmarkGrid(-400, 2700, scale, .6, 3);
        var center = grid.WorldCenter(width, height);
        var rect = grid.WorldRect(width, height);
        Assert.Equal((int)Math.Round(width / scale), rect.Width);
        Assert.Equal((int)Math.Round(height / scale), rect.Height);
        Assert.InRange(Math.Abs(center.X - rect.X - rect.Width / 2d), 0, 1);
        Assert.InRange(Math.Abs(center.Y - rect.Y - rect.Height / 2d), 0, 1);
    }

    // 用真实锚点投影到无背景地图，验证独立地图的滑块中点。霜月高档位仅作合成边界验证。
    [Theory]
    [InlineData("TheChasm", 3.5, 2.5)]
    [InlineData("Enkanomiya", 3.5, 2.5)]
    [InlineData("SeaOfBygoneEras", 3.5, 2.5)]
    [InlineData("AncientSacredMountain", 3.5, 2.5)]
    [InlineData("TempleOfSpace", 3.5, 2.5)]
    [InlineData("MoonCanon", 3.5, 5)]
    [InlineData("MoonCanon", 6, 9)]
    public void IndependentMapUsesItsOwnWaypointsWithoutStatues(string name, double slider, double networkZoom)
    {
        // 用本场景 tp.json 中锚点最密集的视野模拟无背景大地图。
        var anchors = MapLazyAssets.Get().ScenesDic[name].Points.Where(p => p.Type == "TeleportWaypoint").ToArray();
        double scale = 2.361 / networkZoom;
        // 按模拟视口的半宽和半高判断锚点是否可见。
        bool InView(GiTpPosition a, GiTpPosition b) =>
            Math.Abs(a.X - b.X) * scale < 850 && Math.Abs(a.Y - b.Y) * scale < 420;
        var center = anchors.MaxBy(a => anchors.Count(b => InView(a, b)))!;
        using var frame = new Mat(1080, 1920, MatType.CV_8UC1, Scalar.All(30));
        using var icon = GameTaskManager.LoadAssetImage("AutoTrackPath", "MapWaypointCore.png", 1920, 1080, ImreadModes.Grayscale);
        foreach (var p in anchors.Where(p => InView(center, p)))
        {
            int x = 960 + (int)Math.Round((center.X - p.X) * scale);
            int y = 540 + (int)Math.Round((center.Y - p.Y) * scale);
            using var target = new Mat(frame, new Rect(x - 12, y - 18, icon.Width, icon.Height));
            icon.CopyTo(target);
        }

        var policy = new BigMapPositioning(new TpConfig { BigMapPositioningMode = BigMapPositioningMode.LandmarkFirst });
        var grid = policy.GetGrid(frame, name, slider);
        Assert.NotNull(grid);
        AssertMaskProjection(frame, policy, slider, Enum.Parse<MapTypes>(name), grid);
        Assert.Null(policy.GetGrid(frame, name, slider - 1));
        if (slider == 6) Assert.Null(policy.GetGrid(frame, name, 6.06));
        var position = grid.WorldCenter(1920, 1080);
        Assert.InRange(Math.Abs(center.X - position.X), 0, 1);
        Assert.InRange(Math.Abs(center.Y - position.Y), 0, 1);
    }
}
