using System.Reflection;
using System.Runtime.CompilerServices;
using BetterGenshinImpact.Core.Mask;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.GuideRoute.Pointer;
using BetterGenshinImpact.GuideRoute.Routes;
using BetterGenshinImpact.UnitTest.GameTaskTests.MapMaskTests;
using Microsoft.Extensions.Logging.Abstractions;
using OpenCvSharp;

namespace BetterGenshinImpact.UnitTest.GuideRouteTests;

/// <summary>屏幕指引入口：选择目标来源，与真实截图识别出的镜头朝向合并。</summary>
public sealed class VideoPointerServiceTests : IDisposable
{
    /// <summary>测试使用的视频标识。</summary>
    private const string VideoId = "v";

    /// <summary>截图中识别出的镜头朝向。</summary>
    private const double Camera = 317.5;

    /// <summary>只用来发出画面通知，不启动。</summary>
    private readonly TaskTriggerDispatcher _dispatcher = (TaskTriggerDispatcher)RuntimeHelpers.GetUninitializedObject(typeof(TaskTriggerDispatcher));

    /// <summary>视频小地图。</summary>
    private readonly VideoMiniMapStore _store = new();

    /// <summary>遮罩状态。</summary>
    private readonly VideoPointerState _state = new();

    /// <summary>主界面截图。</summary>
    private readonly Mat _screenshot = MapMaskTestImages.Load("minimap-city");

    /// <summary>被测服务，已启用。</summary>
    private readonly VideoPointerService _service;

    public VideoPointerServiceTests()
    {
        _store.Reset(VideoId);
        _service = new VideoPointerService(_dispatcher, _store, _state, NullLogger<VideoPointerService>.Instance) { IsActive = true };
    }

    /// <summary>模拟调度器发出一帧画面。</summary>
    private void SendFrame(Mat frame) => typeof(TaskTriggerDispatcher)
        .GetMethod("NotifyFrameCaptured", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(_dispatcher, [frame]);

    /// <summary>玩家位于提瓦特底图 (1000, 1000)。</summary>
    private static MaskMapViewport Player => new(MapTypes.Teyvat, new System.Windows.Rect(800, 800, 400, 400));

    /// <summary>视频人物的位置。</summary>
    private static RoutePosition At(MapTypes map, double x, double y) => new(map, new System.Windows.Point(x, y));

    [Fact]
    public void Update_BothLocated_PointsFromPlayerToVideo()
    {
        SendFrame(_screenshot);
        // 正右方 200 底图像素，提瓦特每 2 像素为 1 单位
        _service.Update(new VideoPointerInput(VideoId, 10, Player, At(MapTypes.Teyvat, 1200, 1000), null));
        Assert.True(_state.Current.IsVisible);
        Assert.Equal(100, _state.Current.Distance);
        Assert.InRange(_state.Current.Turn, 360 - Camera - 3, 360 - Camera + 3);
    }

    [Fact]
    public void Update_DifferentMaps_HidesImmediately()
    {
        SendFrame(_screenshot);
        _service.Update(new VideoPointerInput(VideoId, 10, Player, At(MapTypes.Teyvat, 1200, 1000), null));
        _service.Update(new VideoPointerInput(VideoId, 10, Player, At(MapTypes.Enkanomiya, 1200, 1000), null));
        Assert.False(_state.Current.IsVisible);
    }

    [Fact]
    public void Update_VideoPositionLostBriefly_KeepsPrevious()
    {
        SendFrame(_screenshot);
        _service.Update(new VideoPointerInput(VideoId, 10, Player, At(MapTypes.Teyvat, 1200, 1000), null));
        _service.Update(new VideoPointerInput(VideoId, 10, Player, null, null));
        Assert.True(_state.Current.IsVisible);
        // 拖动进度条后立即清空
        _service.Hide();
        Assert.False(_state.Current.IsVisible);
    }

    [Fact]
    public void Frame_LeavingMainUiOrDisabled_Hides()
    {
        var input = new VideoPointerInput(VideoId, 10, Player, At(MapTypes.Teyvat, 1200, 1000), null);
        SendFrame(_screenshot);
        _service.Update(input);
        using var menu = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.DarkGreen);
        SendFrame(menu);
        Assert.False(_state.Current.IsVisible);
        SendFrame(_screenshot);
        Assert.True(_state.Current.IsVisible);

        _service.IsActive = false;
        Assert.False(_state.Current.IsVisible);
        SendFrame(_screenshot);
        _service.Update(input);
        Assert.False(_state.Current.IsVisible);
        // 重新启用后，要等到新的镜头朝向才显示
        _service.IsActive = true;
        _service.Update(input);
        Assert.False(_state.Current.IsVisible);
        SendFrame(_screenshot);
        Assert.True(_state.Current.IsVisible);
    }

    /// <summary>两方都定位失败时，用保存的视频小地图匹配。没有比例，只显示方向。</summary>
    [Fact]
    public void Update_NotLocated_FallsBackToMiniMapPair()
    {
        // 视频人物在玩家右侧 30 像素：同样的地形在视频小地图中偏左
        using var source = new Mat(_screenshot, MapAssets.MimiMapRect1080P);
        using var matrix = Mat.FromArray(new double[,] { { 1, 0, -30 }, { 0, 1, 0 } });
        using var video = source.WarpAffine(matrix, source.Size());
        _store.Add(10, video);

        var end = Environment.TickCount64 + 10_000;
        while (!_state.Current.IsVisible && Environment.TickCount64 < end)
        {
            _service.Update(new VideoPointerInput(VideoId, 10.2, default, null, null));
            SendFrame(_screenshot);
            Thread.Sleep(50);
        }

        Assert.True(_state.Current.IsVisible);
        Assert.Null(_state.Current.Distance);
        Assert.InRange(_state.Current.Turn, 360 - Camera - 6, 360 - Camera + 6);
    }

    /// <summary>停止识别并释放截图。</summary>
    public void Dispose()
    {
        _service.Dispose();
        _screenshot.Dispose();
    }
}
