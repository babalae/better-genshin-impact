using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.GameTask.MapMask.Track;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.MapMaskTests;

/// <summary>验证移动轨迹的采样、动作判断、分段和误识别剔除。</summary>
public sealed class MapTrackSamplerTests
{
    /// <summary>被测对象。</summary>
    private readonly MapTrackSampler _sampler = new();

    /// <summary>已输出的行。</summary>
    private readonly List<MapTrackLine> _lines = [];

    /// <summary>已输出的点。</summary>
    private List<MapTrackPointLine> Points => _lines.OfType<MapTrackPointLine>().ToList();

    /// <summary>已输出的分段。</summary>
    private List<MapTrackSegmentLine> Segments => _lines.OfType<MapTrackSegmentLine>().ToList();

    /// <summary>样本不足时不输出，确认后从第一个样本开始。</summary>
    [Fact]
    public void Add_FirstSegment_WaitsForConfirmation()
    {
        Add(100, 0);
        Add(100.25, 0);
        Add(100.5, 0);
        Assert.Empty(_lines);
        Assert.Null(_sampler.Origin);

        Add(101, 0);
        Assert.Equal(TimeSpan.FromSeconds(100), _sampler.Origin);
        var segment = Assert.IsType<MapTrackSegmentLine>(_lines[0]);
        Assert.Equal((0, "Teyvat", "start"), (segment.Time, segment.Map, segment.Reason));
        Assert.Equal(0, Points[0].Time);
    }

    /// <summary>移动时最多每 0.5 秒一个点。</summary>
    [Fact]
    public void Add_Moving_WritesEveryHalfSecond()
    {
        Walk(0, 10);
        var gaps = Points.Zip(Points.Skip(1), (a, b) => b.Time - a.Time).ToList();
        Assert.Equal(21, Points.Count);
        Assert.All(gaps, gap => Assert.Equal(0.5, gap, 3));
    }

    /// <summary>停住时每 10 秒一个点，小幅定位抖动不算移动。</summary>
    [Fact]
    public void Add_Staying_WritesEveryTenSeconds()
    {
        for (var i = 0; i <= 100; i++)
        {
            Add(i * 0.25, i % 2 * 0.4);
        }

        Assert.Equal([0, 10, 20], Points.Select(point => point.Time));
        // 结束时补上最后的位置，停留时间才完整
        _lines.AddRange(_sampler.Finish());
        Assert.Equal(25, Points[^1].Time);
        Assert.Empty(_sampler.Finish());
    }

    /// <summary>动作连续两次相同才算变化，并立即写入。</summary>
    [Fact]
    public void Add_MotionChange_IsDebouncedAndWrittenImmediately()
    {
        for (var i = 0; i <= 8; i++)
        {
            Add(i * 0.25, 0);
        }

        Add(2.25, 0, MapTrackMotion.Climb);
        Add(2.5, 0);
        Assert.Single(Points);

        Add(2.75, 0, MapTrackMotion.Climb);
        Add(3, 0, MapTrackMotion.Climb);
        Add(3.25, 0, MapTrackMotion.Fly);
        Add(3.5, 0, MapTrackMotion.Fly);
        Add(3.75, 0);
        Add(4, 0);
        Assert.Equal([(0, null), (3, "climb"), (3.5, "fly"), (4, null)], Points.Select(point => (point.Time, point.State)));
    }

    /// <summary>按下跳跃键后 0.8 秒内为跳跃，之后恢复普通。</summary>
    [Fact]
    public void OnJumpKey_Normal_MarksJumpThenRestores()
    {
        for (var i = 0; i <= 8; i++)
        {
            Add(i * 0.25, 0);
        }

        _sampler.OnJumpKey(TimeSpan.FromSeconds(2.1));
        for (var i = 9; i <= 16; i++)
        {
            Add(i * 0.25, 0);
        }

        Assert.Equal([(0, null), (2.25, "jump"), (3, null)], Points.Select(point => (point.Time, point.State)));
    }

    /// <summary>飞行时的跳跃键是下落，不算跳跃；起跳后打开翅膀以飞行为准。</summary>
    [Fact]
    public void OnJumpKey_Flying_IsIgnored()
    {
        Walk(0, 2);
        _sampler.OnJumpKey(TimeSpan.FromSeconds(2.1));
        Add(2.25, 11);
        Add(2.5, 12, MapTrackMotion.Fly);
        Add(2.75, 13, MapTrackMotion.Fly);
        Assert.Equal("fly", Points[^1].State);

        _sampler.OnJumpKey(TimeSpan.FromSeconds(2.8));
        Add(3, 14);
        Add(3.25, 15);
        Assert.Null(Points[^1].State);
    }

    /// <summary>短暂的错误定位被丢弃，路线不分段。</summary>
    [Fact]
    public void Add_ShortSpike_IsDropped()
    {
        Walk(0, 3);
        Add(3.25, 500);
        Add(3.45, 501);
        Add(3.65, 502);
        Walk(4, 6);

        Assert.Single(Segments);
        Assert.All(Points, point => Assert.True(point.X < 100));
    }

    /// <summary>打开大地图后位置突变为传送；上一段补上最后的位置，新的一段从暂存的第一个点开始。</summary>
    [Fact]
    public void Add_JumpAfterBigMap_StartsTeleportSegment()
    {
        Walk(0, 3);
        Add(3.25, 13);
        _sampler.OnBigMap(TimeSpan.FromSeconds(4));
        Walk(10, 12, 1000);

        Assert.Equal(2, Segments.Count);
        Assert.Equal((10, "teleport"), (Segments[1].Time, Segments[1].Reason));
        var index = _lines.IndexOf(Segments[1]);
        Assert.Equal(3.25, Assert.IsType<MapTrackPointLine>(_lines[index - 1]).Time);
        Assert.Equal(10, Assert.IsType<MapTrackPointLine>(_lines[index + 1]).Time);
    }

    /// <summary>打开大地图但没有传送时接着原来的一段。</summary>
    [Fact]
    public void Add_BigMapWithoutTeleport_KeepsSegment()
    {
        Walk(0, 3);
        _sampler.OnBigMap(TimeSpan.FromSeconds(4));
        Walk(15, 17, 12);
        Assert.Single(Segments);
    }

    /// <summary>没有打开大地图的位置突变、长时间中断和换地图分别记录原因。</summary>
    [Fact]
    public void Add_OtherBreaks_RecordReason()
    {
        Walk(0, 3);
        Walk(4, 6, 1000);
        Walk(60, 62, 1008);
        Walk(63, 65, 1016, MapTypes.Enkanomiya);
        Assert.Equal(["start", "gap", "gap", "map"], Segments.Select(segment => segment.Reason));
        Assert.Equal("Enkanomiya", Segments[^1].Map);
    }

    /// <summary>加入一个样本并收集输出。</summary>
    private void Add(double seconds, double x, MapTrackMotion motion = MapTrackMotion.Normal, MapTypes map = MapTypes.Teyvat) =>
        _lines.AddRange(_sampler.Add(new MapTrackSample(TimeSpan.FromSeconds(seconds), map, x, 0, motion)));

    /// <summary>以每秒 4 个游戏单位向前走，每 0.25 秒一个样本。</summary>
    private void Walk(double from, double to, double startX = 0, MapTypes map = MapTypes.Teyvat)
    {
        for (var time = from; time <= to; time += 0.25)
        {
            Add(time, startX + (time - from) * 4, map: map);
        }
    }
}
