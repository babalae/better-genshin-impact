using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.GameTask.MapMask;
using BetterGenshinImpact.GameTask.MapMask.Track;
using BetterGenshinImpact.Model.MaskMap;
using Microsoft.Extensions.Logging.Abstractions;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.MapMaskTests;

/// <summary>神瞳与宝箱的名称识别、位置记录和点位匹配。</summary>
public sealed class MapPickupTests : IDisposable
{
    /// <summary>测试账号目录。</summary>
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("MapPickupTests-");

    /// <summary>独立的测试配置。</summary>
    private readonly AllConfig _config = new();

    /// <summary>被测的拾取记录。</summary>
    private readonly MapPickupService _service = new();

    /// <summary>被测的识别与记录。</summary>
    private readonly MapPickupRecorder _recorder;

    /// <summary>绑定临时账号目录。</summary>
    public MapPickupTests()
    {
        _config.Account.DirectoryPath = _directory.FullName;
        _recorder = new MapPickupRecorder(_config, _service, NullLogger.Instance);
    }

    /// <inheritdoc />
    public void Dispose() => _directory.Delete(true);

    /// <summary>从获得列表中只识别神瞳，排除名称相近的物品和任务文字。</summary>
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

    /// <summary>从交互名中识别宝箱品质，其他交互不记录。</summary>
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

    /// <summary>酒馆按中文名匹配，官方地图按标签编号匹配，与显示语言无关。</summary>
    [Fact]
    public void Label_MatchesProvider()
    {
        Assert.Equal("精致的宝箱", MapPickupItem.FromLabel(new() { LabelId = "70", Name = "精致宝箱" }, MapPointApiProvider.KongyingTavern)?.Name);
        Assert.Equal("精致的宝箱", MapPickupItem.FromLabel(new() { LabelId = "44", Name = "Exquisite Chest" }, MapPointApiProvider.HoYoLab)?.Name);
        Assert.Null(MapPickupItem.FromLabel(new() { LabelId = "44", Name = "石珀" }, MapPointApiProvider.KongyingTavern));
    }

    /// <summary>飞行中拾取火神瞳，提示出现时角色已经飞离，保存经过的全部位置并匹配到最近的点位。坐标取自真实录像。</summary>
    [Theory]
    [InlineData("86001", 13910.4, 759.8, 13907.1, 752.0, 13902.9, 741.8)]
    [InlineData("86002", 13928.9, 657.5, 13935.3, 658.7, 13939.5, 659.2)]
    public void Oculus_MatchesPointPassedBeforeReward(string expectedId, double x1, double y1, double x2, double y2, double x3, double y3)
    {
        MaskMapPoint[] points =
        [
            new() { Id = "86001", PickupItem = "火神瞳", GameX = 13904.75, GameY = 760.25 },
            new() { Id = "86002", PickupItem = "火神瞳", GameX = 13925.375, GameY = 657.5 },
        ];
        ReportLocation(0, x1, y1);
        ReportLocation(0.7, x2, y2);
        ReportLocation(1.5, x3, y3);

        _recorder.Record(MapPickupItem.FromReward("散失的火神瞳", "zh-Hans")!, TimeSpan.FromSeconds(1.6));

        Assert.Equal([new(x1, y1), new(x2, y2), new(x3, y3)], Assert.Single(Load()).Positions);
        Assert.Equal(expectedId, Assert.Single(MapPickupService.Match(Load(), MapTypes.Teyvat, points)).Key);
    }

    /// <summary>切换地图、定位中断、传送和超过回看时间之后，不再使用之前的位置。</summary>
    [Theory]
    [InlineData(MapTypes.Enkanomiya, 0.5, 1)]
    [InlineData(MapTypes.Teyvat, 1.5, 1)]
    [InlineData(MapTypes.Teyvat, 0.5, 200)]
    public void Oculus_DiscardsDisconnectedPositions(MapTypes map, double seconds, double x)
    {
        ReportLocation(0, 0, 0);
        ReportLocation(seconds, x, 0, map);

        _recorder.Record(MapPickupItem.FromReward("散失的风神瞳", "zh-Hans")!, TimeSpan.FromSeconds(seconds));

        var record = Assert.Single(Load());
        Assert.Equal(map, record.Map);
        Assert.Equal(new MapPickupPosition(x, 0), Assert.Single(record.Positions));
    }

    /// <summary>同一条提示只记录一次；没有可用的位置时不记录，也不影响之后的识别。</summary>
    [Fact]
    public void Oculus_RecordsOnce_AfterPositionAvailable()
    {
        var item = MapPickupItem.FromReward("散失的风神瞳", "zh-Hans")!;
        _recorder.Record(item, TimeSpan.Zero);
        Assert.Empty(Load());

        ReportLocation(0.4, 3, 5);
        _recorder.Record(item, TimeSpan.FromSeconds(0.5));
        _recorder.Record(item, TimeSpan.FromSeconds(1));
        Assert.Single(Load());
    }

    /// <summary>只标记附近最近的同类点位，同一点位可以对应多条记录。</summary>
    [Fact]
    public void Match_FindsNearestPointOfSameItem()
    {
        MaskMapPoint[] points =
        [
            new() { Id = "other-item", PickupItem = "普通的宝箱", GameX = 2, GameY = 0 },
            new() { Id = "near", PickupItem = "精致的宝箱", GameX = 3, GameY = 0 },
            new() { Id = "next", PickupItem = "精致的宝箱", GameX = 7, GameY = 0 },
            new() { Id = "untracked", GameX = 1, GameY = 0 },
        ];
        MapPickupRecord[] records =
        [
            CreateRecord("精致的宝箱", 1),
            CreateRecord("精致的宝箱", 4),
            CreateRecord("精致的宝箱", 100),
            CreateRecord("精致的宝箱", 7, MapTypes.Enkanomiya),
        ];

        var match = Assert.Single(MapPickupService.Match(records, MapTypes.Teyvat, points));
        Assert.Equal("near", match.Key);
        Assert.Equal(records[..2], match.Value);
    }

    /// <summary>导出的记录可以导入其他账号，重复导入不增加；删除后重新读取仍然有效。</summary>
    [Fact]
    public void Records_ExportImportAndRemove()
    {
        _service.Add(_config.Account, CreateRecord("精致的宝箱", 1));
        _service.Add(_config.Account, CreateRecord("风神瞳", 2));
        var file = Path.Combine(_directory.FullName, "export.json");
        Assert.Equal(2, _service.Export(_config.Account, file));

        var other = new AccountConfig { DirectoryPath = Path.Combine(_directory.FullName, "other") };
        _service.Add(other, CreateRecord("岩神瞳", 3));
        Assert.Equal(2, _service.Import(other, file));
        Assert.Equal(0, _service.Import(other, file));

        _service.Remove(other, _service.Load(other).Where(x => x.Item == "精致的宝箱"));
        Assert.Equal(["岩神瞳", "风神瞳"], new MapPickupService().Load(other).Select(x => x.Item));
    }

    /// <summary>文件内容无效时报错，不覆盖原文件。</summary>
    [Fact]
    public void Records_InvalidFile_IsNotOverwritten()
    {
        var file = Path.Combine(_directory.FullName, "MapPickups.json");
        const string content = """[{"Item":"风神瞳"}]""";
        File.WriteAllText(file, content);

        Assert.Throws<InvalidDataException>(() => _service.Add(_config.Account, CreateRecord("风神瞳", 1)));
        Assert.Equal(content, File.ReadAllText(file));
    }

    /// <summary>上报一次定位。</summary>
    private void ReportLocation(double seconds, double x, double y, MapTypes map = MapTypes.Teyvat) =>
        _recorder.ReportLocation(new MapTrackSample(TimeSpan.FromSeconds(seconds), map, x, y, MapTrackMotion.Normal));

    /// <summary>读取测试账号的记录。</summary>
    private IReadOnlyList<MapPickupRecord> Load() => _service.Load(_config.Account);

    /// <summary>创建一条位于 X 轴上的记录。</summary>
    private static MapPickupRecord CreateRecord(string item, double x, MapTypes map = MapTypes.Teyvat) =>
        new(item, map, [new MapPickupPosition(x, 0)], DateTimeOffset.Now.AddSeconds(x));
}
