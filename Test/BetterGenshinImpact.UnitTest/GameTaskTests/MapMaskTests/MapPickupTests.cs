using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Recognition.OCR;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.GameTask.MapMask;
using BetterGenshinImpact.Model.MaskMap;
using BetterGenshinImpact.Service.Interface;
using BetterGenshinImpact.ViewModel;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json;
using OpenCvSharp;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.MapMaskTests;

/// <summary>拾取识别、最近点匹配与本地进度的回归测试。</summary>
public sealed class MapPickupTests
{
    /// <summary>游戏提示精确映射到地图类型，排除其他奖励和任务文本。</summary>
    [Theory]
    [InlineData("散失的月神瞳 × 1", "694")]
    [InlineData("散失的 风神瞳x1", "5")]
    [InlineData("散失的月神瞳1", "694")]
    [InlineData("风神瞳共鸣石 × 1", null)]
    [InlineData("冒险阅历 × 60", null)]
    [InlineData("寻找散失的月神瞳", null)]
    public void Reward_RecognizesOculusOnly(string text, string? labelId)
    {
        Assert.Equal(labelId, MapPickupItem.FromReward(text, "zh-Hans")?.LabelId);
    }

    /// <summary>交互名保留宝箱品质，其他交互不参与点位匹配。</summary>
    [Theory]
    [InlineData("开启精致的宝箱", "44")]
    [InlineData("华丽的宝箱", "46")]
    [InlineData("打开奇馈宝箱", "269")]
    [InlineData("被束缚的宝箱", null)]
    [InlineData("调查", null)]
    public void Interaction_RecognizesExactQuality(string text, string? labelId)
    {
        Assert.Equal(labelId, MapPickupItem.FromInteraction(text, "zh-Hans")?.LabelId);
    }

    /// <summary>酒馆按合并名称识别，海外官方地图使用与界面语言无关的编号。</summary>
    [Fact]
    public void Label_MatchesProvider()
    {
        var item = MapPickupItem.FromInteraction("精致的宝箱", "zh-Hans")!;
        Assert.True(item.Matches(new() { Name = "精致宝箱", LabelIds = ["70", "80"] }, MapPointApiProvider.KongyingTavern));
        Assert.True(item.Matches(new() { Name = "Exquisite Chest", LabelId = "44" }, MapPointApiProvider.HoYoLab));
        Assert.False(item.Matches(new() { Name = "普通的宝箱", LabelId = "17" }, MapPointApiProvider.MihoyoMap));
    }

    /// <summary>相邻同品质点只记最近一个，重复、过远和过期的结果不能推进下一个点位。</summary>
    [Fact]
    public async Task Record_PersistsClosestOnce_AndIsolatesProgress()
    {
        var directory = Directory.CreateTempSubdirectory("MapPickupTests-");
        try
        {
            var service = new MapPickupService(new TestPoints(), null!, NullLogger<MapPickupService>.Instance);
            var account = new AccountConfig { DirectoryPath = directory.FullName };
            var source = account.MapMaskConfig.GetDataSourceKey();
            var item = MapPickupItem.FromInteraction("开启精致的宝箱", "zh-Hans")!;
            var session = new MapPickupSession(service, null!, account, source, "zh-Hans", NullLogger.Instance, new());
            var changes = 0;
            service.Changed += () => changes++;
            Task Record(float x, bool active = true) =>
                session.RecordAsync(MapTypes.Teyvat, [new Point2f(x, 5)], item, TimeSpan.Zero, () => active);

            await Record(100);
            await Record(7, false);
            Assert.Equal(0, changes);
            await Task.WhenAll(Record(2), Record(2));
            Assert.Equal(1, changes);

            var reloaded = new MapPickupService(new TestPoints(), null!, NullLogger<MapPickupService>.Instance);
            var record = Assert.Single(reloaded.GetRecords(account, MapTypes.Teyvat, source)).Value;
            Assert.Equal("near", record.PointId);
            Assert.Equal(3, record.GameX);
            Assert.Equal("精致的宝箱", record.Item);
            Assert.True(record.IsChest);
            Assert.Empty(reloaded.GetRecords(account, MapTypes.Enkanomiya, source));
            Assert.Empty(reloaded.GetRecords(new AccountConfig { DirectoryPath = Path.Combine(directory.FullName, "other") }, MapTypes.Teyvat, source));
            account.MapMaskConfig.MapPointApiProvider = MapPointApiProvider.KongyingTavern;
            var otherSource = account.MapMaskConfig.GetDataSourceKey();
            Assert.Empty(reloaded.GetRecords(account, MapTypes.Teyvat, otherSource));
            // 新账号来源已有同 ID 记录时，旧来源点位仍不能套用。
            account.MapMaskConfig.MapPointApiProvider = MapPointApiProvider.MihoyoMap;
            Assert.Empty(reloaded.GetRecords(account, MapTypes.Teyvat, otherSource));

            var export = Path.Combine(directory.FullName, "export.json");
            Assert.Equal(1, reloaded.Export(account, export));
            Assert.Equal(record, Assert.Single(JsonConvert.DeserializeObject<MapPickupRecord[]>(File.ReadAllText(export))!));
        }
        finally
        {
            directory.Delete(true);
        }
    }

    /// <summary>换对象但点位编号相同，弹窗应切到新对象并同步标题。取消勾选后关闭。</summary>
    [Fact]
    public void Popup_ReloadRebindsById_AndClosesWhenRemoved()
    {
        var popup = new MaskMapPointInfoPopupViewModel { CurrentPoint = new() { Id = "7" }, IsOpen = true };
        var replacement = new MaskMapPoint { Id = "7", PickupStatus = "已开启", IsHidden = true };
        popup.SyncPoint([new() { Id = "8" }, replacement], p => $"宝箱 · {p.PickupStatus}");
        Assert.Same(replacement, popup.CurrentPoint);
        Assert.Equal("宝箱 · 已开启", popup.Title);
        Assert.True(popup.IsCurrentPointHidden);
        popup.SyncPoint([], _ => string.Empty);
        Assert.False(popup.IsOpen);
        Assert.Null(popup.CurrentPoint);
    }

    /// <summary>同步退出应等待定位及其派生的 OCR，关闭入口后拒绝继续投递。</summary>
    [Fact]
    public async Task Shutdown_DrainsBothWorkers_AndRejectsLateWork()
    {
        var workers = new MapInferenceWorkers();
        using var releaseMap = new ManualResetEventSlim();
        using var releaseOcr = new ManualResetEventSlim();
        var nested = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var timeout = TimeSpan.FromSeconds(10);
        Assert.True(workers.TryRun(() =>
        {
            nested.SetResult(workers.TryRun(() => releaseOcr.Wait(timeout)));
            releaseMap.Wait(timeout);
        }));

        try
        {
            Assert.True(await nested.Task.WaitAsync(timeout));
            var drain = Task.Run(workers.StopAndWait);
            Assert.True(SpinWait.SpinUntil(() => workers.IsStopping, timeout));
            Assert.False(workers.TryRun(() => { }));
            Assert.False(drain.IsCompleted);
            releaseMap.Set();
            Assert.False(drain.IsCompleted);
            releaseOcr.Set();
            await drain.WaitAsync(timeout);
            workers.StopAndWait();
        }
        finally
        {
            releaseMap.Set();
            releaseOcr.Set();
        }
    }

    /// <summary>让真实的定位回调投递裁剪图，OCR 阻塞时退出不能返回，返回后裁剪图必须已经释放。</summary>
    [Fact]
    public async Task Shutdown_WaitsForLocatedOcr_AndDisposesCrop()
    {
        var workers = new MapInferenceWorkers();
        var timeout = TimeSpan.FromSeconds(10);
        using var release = new ManualResetEventSlim();
        var ocr = new BlockingOcr(release);
        var service = new MapPickupService(new TestPoints(), ocr, NullLogger<MapPickupService>.Instance);
        var account = new AccountConfig();
        var session = new MapPickupSession(service, ocr, account, account.MapMaskConfig.GetDataSourceKey(),
            "zh-Hans", NullLogger.Instance, workers);
        using (var frame = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.Black))
        {
            session.OnLocated(frame, MapTypes.Teyvat, default, TimeSpan.Zero, () => !workers.IsStopping);
        }

        var crop = await ocr.Started.Task.WaitAsync(timeout);
        var drain = Task.Run(workers.StopAndWait);
        try
        {
            Assert.True(SpinWait.SpinUntil(() => workers.IsStopping, timeout));
            Assert.False(drain.IsCompleted);
            Assert.False(crop.IsDisposed);
            Assert.Equal((260, 280), (crop.Width, crop.Height));
        }
        finally
        {
            release.Set();
            await drain.WaitAsync(timeout);
        }

        Assert.True(crop.IsDisposed);
    }

    /// <summary>以可控的等待模拟仍在使用图像的神瞳推理，测试不依赖显卡或模型文件。</summary>
    private sealed class BlockingOcr(ManualResetEventSlim release, string? text = null) : IOcrService
    {
        /// <summary>通知测试已进入 OCR，同时交出图像引用以便断言释放顺序。</summary>
        internal TaskCompletionSource<Mat> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <inheritdoc />
        public OcrResult OcrResult(Mat mat)
        {
            Started.SetResult(mat);
            release.Wait(TimeSpan.FromSeconds(15));
            return new OcrResult(text == null ? [] : [new OcrResultRegion(default, text, 0.98f)]);
        }

        /// <inheritdoc />
        public string Ocr(Mat mat) => throw new NotSupportedException();
        /// <inheritdoc />
        public string OcrWithoutDetector(Mat mat) => throw new NotSupportedException();
        /// <inheritdoc />
        public OcrRecognizerResult OcrResultWithoutDetector(Mat mat) => throw new NotSupportedException();
        /// <inheritdoc />
        public OcrRecognizerResult[] OcrResultLinesWithoutDetector(Mat[] lines) => throw new NotSupportedException();
    }

    /// <summary>回放两段飞行中延迟显示的火神瞳提示。提示帧已超出 12 单位，先前采样仍可匹配。</summary>
    [Theory]
    [InlineData("86001", 13910.4f, 759.8f, 13907.1f, 752.0f, 13902.9f, 741.8f)]
    [InlineData("86002", 13928.9f, 657.5f, 13935.3f, 658.7f, 13939.5f, 659.2f)]
    public async Task Oculus_FlightBeforeReward_IsMatchedEvenAfterPlayerMoves(string expectedId,
        float x1, float y1, float x2, float y2, float x3, float y3)
    {
        var directory = Directory.CreateTempSubdirectory("MapPickupTests-");
        using var release = new ManualResetEventSlim();
        var workers = new MapInferenceWorkers();
        var ocr = new BlockingOcr(release, "散失的火神瞳 × 1");
        var service = new MapPickupService(new TestPoints(), ocr, NullLogger<MapPickupService>.Instance);
        var account = new AccountConfig { DirectoryPath = directory.FullName };
        var source = account.MapMaskConfig.GetDataSourceKey();
        var session = new MapPickupSession(service, ocr, account, source, "zh-Hans", NullLogger.Instance, workers);
        var saved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        service.Changed += () => saved.TrySetResult();
        var timeout = TimeSpan.FromSeconds(10);
        try
        {
            session.AddLocation(MapTypes.Teyvat, new(x1, y1), TimeSpan.Zero);
            session.AddLocation(MapTypes.Teyvat, new(x2, y2), TimeSpan.FromMilliseconds(700));
            using var frame = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.Black);
            session.OnLocated(frame, MapTypes.Teyvat, new(x3, y3), TimeSpan.FromSeconds(1.5), () => true);
            await ocr.Started.Task.WaitAsync(timeout);
            // 在 OCR 完成前发生传送，已提交的截图仍然使用采样时的轨迹。
            session.AddLocation(MapTypes.Teyvat, new(0, 0), TimeSpan.FromSeconds(2));
            release.Set();
            await saved.Task.WaitAsync(timeout);
            var record = Assert.Single(service.GetRecords(account, MapTypes.Teyvat, source)).Value;
            Assert.Equal(expectedId, record.PointId);
            Assert.Equal("626", record.LabelId);
        }
        finally
        {
            release.Set();
            workers.StopAndWait();
            directory.Delete(true);
        }
    }

    /// <summary>切图、定位中断和传送都要截断回看窗口。</summary>
    [Theory]
    [InlineData(MapTypes.Enkanomiya, 0.5, 1)]
    [InlineData(MapTypes.Teyvat, 1.5, 1)]
    [InlineData(MapTypes.Teyvat, 0.5, 200)]
    public void Oculus_Discontinuity_DiscardsPreviousPosition(MapTypes map, double seconds, float x)
    {
        using var context = new PickupContext();
        var session = context.Session;
        session.AddLocation(MapTypes.Teyvat, new(0, 0), TimeSpan.Zero);
        session.AddLocation(map, new(x, 0), TimeSpan.FromSeconds(seconds));
        Assert.Equal(x, Assert.Single(session.SnapshotLocations()).X);
    }

    /// <summary>连续移动也只能保留最近 2.5 秒，不能扩展 12 单位的匹配半径。</summary>
    [Fact]
    public void Oculus_ExpiredPosition_CannotMatchDistantPoint()
    {
        using var context = new PickupContext();
        var session = context.Session;
        for (var i = 0; i <= 6; i++)
        {
            session.AddLocation(MapTypes.Teyvat, new(i * 15, 0), TimeSpan.FromSeconds(i * 0.5));
        }

        var positions = session.SnapshotLocations();
        Assert.Equal(6, positions.Length);
        Assert.Null(MapPickupService.FindNearest([new() { Id = "old", GameX = 0, GameY = 0 }], positions, out var distance));
        Assert.Equal(15d, distance);
    }

    /// <summary>标签树、点位列表依次失败后自动恢复，只写入一次，成功后才开始神瞳去重。</summary>
    [Fact]
    public async Task Oculus_RetriesBothQueries_AndDeduplicatesOnlyAfterSave()
    {
        using var context = new PickupContext();
        context.Points.LabelFailures = 1;
        context.Points.PointFailures = 1;
        var item = MapPickupItem.FromReward("散失的风神瞳", "zh-Hans")!;
        await context.RecordAsync(3, 0, item);
        Assert.Equal(3, context.Points.LabelCalls);
        Assert.Equal(2, context.Points.PointCalls);
        Assert.Equal("oculus", Assert.Single(context.Records).Key);
        await context.RecordAsync(3, 1, item);
        Assert.Equal(2, context.Points.PointCalls);
    }

    /// <summary>确认没有附近候选时停止重试，不应提前把神瞳判为已记录。</summary>
    [Fact]
    public async Task Oculus_NoCandidate_DoesNotSuppressAnotherFrame()
    {
        using var context = new PickupContext();
        var item = MapPickupItem.FromReward("散失的风神瞳", "zh-Hans")!;
        await context.RecordAsync(100, 0, item);
        Assert.Empty(context.Records);
        Assert.Equal(1, context.Points.PointCalls);
        await context.RecordAsync(3, 1, item);
        Assert.Single(context.Records);
        Assert.Equal(2, context.Points.PointCalls);
    }

    /// <summary>三次失败后停止主动请求。下一次同类点位成功时，按两次原始坐标分别补记。</summary>
    [Fact]
    public async Task Chest_RetryLimit_PreservesOriginalPositionUntilRecovery()
    {
        using var context = new PickupContext();
        context.Points.PointFailures = 3;
        var chest = MapPickupItem.FromInteraction("精致的宝箱", "zh-Hans")!;
        await context.RecordAsync(3, 0, chest);
        Assert.Equal(3, context.Points.PointCalls);
        Assert.Empty(context.Records);
        await context.RecordAsync(7, 5, chest);
        Assert.Equal(4, context.Points.PointCalls);
        Assert.Equal(["far", "near"], context.Records.Keys.Order());
    }

    /// <summary>失败后切换会话时，不能再请求点位或写入原账号。</summary>
    [Fact]
    public async Task Retry_StopsWhenSessionExpires()
    {
        using var context = new PickupContext();
        context.Points.PointFailures = 1;
        var chest = MapPickupItem.FromInteraction("精致的宝箱", "zh-Hans")!;
        await context.RecordAsync(3, 0, chest, () => context.Points.PointCalls == 0);
        Assert.Equal(1, context.Points.LabelCalls);
        Assert.Empty(context.Records);
    }

    /// <summary>每个拾取场景独立使用临时账号和离线接口。</summary>
    private sealed class PickupContext : IDisposable
    {
        /// <summary>测试账号目录。</summary>
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("MapPickupTests-");

        /// <summary>独立测试配置。</summary>
        private readonly AllConfig _config = new();

        /// <summary>供测试注入临时故障的接口。</summary>
        internal TestPoints Points { get; } = new();

        /// <summary>当前测试的记录服务。</summary>
        private readonly MapPickupService _service;

        /// <summary>跨多次识别保留会话状态。</summary>
        internal MapPickupSession Session { get; }

        /// <summary>绑定临时目录。</summary>
        internal PickupContext()
        {
            _config.Account.DirectoryPath = _directory.FullName;
            _service = new MapPickupService(Points, null!, NullLogger<MapPickupService>.Instance);
            Session = _service.CreateSession(_config);
        }

        /// <summary>读取当前地图的落盘结果。</summary>
        internal Dictionary<string, MapPickupRecord> Records =>
            _service.GetRecords(_config.Account, MapTypes.Teyvat, _config.MapMaskConfig.GetDataSourceKey());

        /// <summary>模拟一次带角色坐标的识别。</summary>
        internal Task RecordAsync(float x, int seconds, MapPickupItem item, Func<bool>? isCurrent = null) =>
            Session.RecordAsync(MapTypes.Teyvat, [new(x, 5)], item, TimeSpan.FromSeconds(seconds), isCurrent ?? (() => true));

        /// <inheritdoc />
        public void Dispose() => _directory.Delete(true);
    }

    /// <summary>两个品质的宝箱和不同种类的神瞳，其中普通宝箱比精致宝箱更近。</summary>
    private sealed class TestPoints : IMaskMapPointService
    {
        /// <summary>标签请求失败次数。</summary>
        internal int LabelFailures { get; set; }
        /// <summary>点位请求失败次数。</summary>
        internal int PointFailures { get; set; }
        /// <summary>已发起的标签查询数。</summary>
        internal int LabelCalls { get; private set; }
        /// <summary>已发起的点位查询数。</summary>
        internal int PointCalls { get; private set; }

        /// <inheritdoc />
        public Task<IReadOnlyList<MaskMapPointLabel>> GetLabelCategoriesAsync(CancellationToken ct = default)
        {
            if (++LabelCalls <= LabelFailures) throw new IOException("标签树暂时不可用");
            return Task.FromResult<IReadOnlyList<MaskMapPointLabel>>(
                [new() { Children = [new() { LabelId = "17" }, new() { LabelId = "44" }, new() { LabelId = "5" }, new() { LabelId = "626" }] }]);
        }

        /// <inheritdoc />
        public Task<MaskMapPointsResult> GetPointsAsync(MapTypes mapType, IReadOnlyList<MaskMapPointLabel> selectedItems,
            CancellationToken ct = default)
        {
            if (++PointCalls <= PointFailures) throw new IOException("点位暂时不可用");
            MaskMapPoint[] candidates =
            [
                new() { Id = "86001", LabelId = "626", GameX = 13904.75, GameY = 760.25 },
                new() { Id = "86002", LabelId = "626", GameX = 13925.375, GameY = 657.5 },
                new() { Id = "oculus", LabelId = "5", GameX = 3, GameY = 5 },
                new() { Id = "wrong", LabelId = "17", GameX = 2, GameY = 5 },
                new() { Id = "far", LabelId = "44", GameX = 7, GameY = 5 },
                new() { Id = "near", LabelId = "44", GameX = 3, GameY = 5 }
            ];
            return Task.FromResult(new MaskMapPointsResult
            {
                Points = candidates.Where(p => selectedItems.Any(label => label.LabelId == p.LabelId)).ToArray()
            });
        }

        /// <inheritdoc />
        public Task<IReadOnlyDictionary<string, int>> GetPointCountsAsync(MapTypes mapType, CancellationToken ct = default)
            => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<MaskMapPointInfo> GetPointInfoAsync(MaskMapPoint point, CancellationToken ct = default)
            => throw new NotSupportedException();
    }
}
