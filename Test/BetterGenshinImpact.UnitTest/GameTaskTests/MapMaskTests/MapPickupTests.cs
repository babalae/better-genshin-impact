using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.GameTask.MapMask;
using BetterGenshinImpact.Model.MaskMap;
using BetterGenshinImpact.Service.Interface;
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
            var changes = 0;
            service.Changed += () => changes++;
            Task Record(float x, bool active = true) =>
                service.RecordAsync(account, source, MapTypes.Teyvat, new Point2f(x, 5), item, () => active);

            await Record(100);
            await Record(7, false);
            Assert.Equal(0, changes);
            await Task.WhenAll(Record(2), Record(2));
            Assert.Equal(1, changes);

            var reloaded = new MapPickupService(new TestPoints(), null!, NullLogger<MapPickupService>.Instance);
            var record = Assert.Single(reloaded.GetRecords(account, MapTypes.Teyvat)).Value;
            Assert.Equal("near", record.PointId);
            Assert.Equal(3, record.GameX);
            Assert.Equal("精致的宝箱", record.Item);
            Assert.True(record.IsChest);
            Assert.Empty(reloaded.GetRecords(account, MapTypes.Enkanomiya));
            Assert.Empty(reloaded.GetRecords(new AccountConfig { DirectoryPath = Path.Combine(directory.FullName, "other") }, MapTypes.Teyvat));
            account.MapMaskConfig.MapPointApiProvider = MapPointApiProvider.KongyingTavern;
            Assert.Empty(reloaded.GetRecords(account, MapTypes.Teyvat));

            var export = Path.Combine(directory.FullName, "export.json");
            Assert.Equal(1, reloaded.Export(account, export));
            Assert.Equal(record, Assert.Single(JsonConvert.DeserializeObject<MapPickupRecord[]>(File.ReadAllText(export))!));
        }
        finally
        {
            directory.Delete(true);
        }
    }

    /// <summary>两个品质的点位，其中普通宝箱比精致宝箱更近。</summary>
    private sealed class TestPoints : IMaskMapPointService
    {
        /// <inheritdoc />
        public Task<IReadOnlyList<MaskMapPointLabel>> GetLabelCategoriesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<MaskMapPointLabel>>(
                [new() { Children = [new() { LabelId = "17" }, new() { LabelId = "44" }] }]);

        /// <inheritdoc />
        public Task<MaskMapPointsResult> GetPointsAsync(MapTypes mapType, IReadOnlyList<MaskMapPointLabel> selectedItems,
            CancellationToken ct = default)
        {
            MaskMapPoint[] candidates =
            [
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
