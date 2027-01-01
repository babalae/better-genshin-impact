using System.Diagnostics;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask;
using BetterGenshinImpact.GameTask.Common.Map.Maps;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.GameTask.MapMask;
using BetterGenshinImpact.GameTask.MapMask.Track;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;
using OpenCvSharp;
using Vanara.PInvoke;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.MapMaskTests;

/// <summary>用真实截图验证地图遮罩触发器到轨迹文件的完整流程。</summary>
public sealed class MapTrackTriggerTests : IDisposable
{
    /// <summary>本用例的轨迹目录。</summary>
    private readonly string _directory = Path.Combine(AppContext.BaseDirectory, $"MapTrackTests-{Guid.NewGuid():N}");

    /// <summary>删除轨迹目录。</summary>
    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, true);
        }
    }

    /// <summary>只开启记录、不开启小地图遮罩时也能记录正确的游戏坐标；触发器停用（自动任务开始）后不再写入。</summary>
    [Fact]
    public void OnCapture_RecordsGamePosition_UntilDisabled()
    {
        var config = new AllConfig();
        config.MapMaskConfig.Enabled = true;
        config.MapMaskConfig.MiniMapMaskEnabled = false;
        config.MapMaskConfig.PathAutoRecordEnabled = true;
        config.PathingConditionConfig.MapMatchingMethod = "TemplateMatch";
        using var recorder = new MapTrackRecorder(config, _directory, TimeProvider.System, NullLogger<MapTrackRecorder>.Instance);
        var systemInfo = new FakeSystemInfo(new RECT(0, 0, 1920, 1080), 1);
        using var runtime = TestGameRuntime.Create(systemInfo);
        var trigger = new MapMaskTrigger(runtime, config, recorder, new MapPickupService());
        using var image = MapMaskTestImages.Load("minimap-city");

        // 重复同一帧，直到确认第一段路线
        trigger.OnEnabled(null);
        var watch = Stopwatch.StartNew();
        while (!Directory.Exists(_directory) && watch.Elapsed < TimeSpan.FromSeconds(40))
        {
            Capture();
        }

        trigger.OnDisabled();
        Thread.Sleep(500);
        var file = Assert.Single(Directory.GetFiles(_directory));
        var length = new FileInfo(file).Length;

        // 停用后，即使还有已经算完的结果也不写入
        Thread.Sleep(500);
        Assert.Equal(length, new FileInfo(file).Length);

        recorder.Stop();
        var lines = File.ReadAllLines(file).Select(JObject.Parse).ToList();
        Assert.Equal(["head", "seg", "p"], lines.Take(3).Select(line => line.Value<string>("k")));
        Assert.Equal("Teyvat", lines[1].Value<string>("map"));
        Assert.All(lines.Skip(2), line => Assert.Null(line["s"]));

        // 该截图的底图坐标约为 (24356.2, 4730.1)，见 MiniMapViewportTests
        var expected = MapManager.GetMap(MapTypes.Teyvat, "TemplateMatch")
            .ConvertImageCoordinatesToGenshinMapCoordinates(new Point2f(24356.2f, 4730.1f))!.Value;
        Assert.InRange(lines[2].Value<double>("x"), expected.X - 3, expected.X + 3);
        Assert.InRange(lines[2].Value<double>("y"), expected.Y - 3, expected.Y + 3);

        void Capture()
        {
            using var content = new CaptureContent(image.Clone(), 0, 50, systemInfo);
            trigger.OnCapture(content);
            Thread.Sleep(60);
        }
    }
}
