using System;
using System.Collections.Generic;

namespace BetterGenshinImpact.GameTask.MapMask.Track;

/// <summary>
/// 从连续的定位结果中挑出要写入的点，并在传送、换地图处分段，写入前去掉误识别
/// （见 Docs/design/map-track.md 第 5 节）。一个实例对应一个文件；不读时钟和文件，不支持并发
/// </summary>
internal sealed class MapTrackSampler
{
    /// <summary>移动时两个点的最短间隔</summary>
    private static readonly TimeSpan MoveInterval = TimeSpan.FromSeconds(0.5);

    /// <summary>移动超过多少游戏单位才写入新的点</summary>
    private const double MoveDistance = 1;

    /// <summary>停在原地时的写入间隔</summary>
    private static readonly TimeSpan StayInterval = TimeSpan.FromSeconds(10);

    /// <summary>按下跳跃键后多久内算作跳跃</summary>
    private static readonly TimeSpan JumpDuration = TimeSpan.FromSeconds(0.8);

    /// <summary>连续识别时允许的最大移动速度（游戏单位/秒）</summary>
    private const double MaxSpeed = 50;

    /// <summary>中断后允许的最大移动速度。传送也会造成中断，因此按正常跑动的速度判断</summary>
    private const double MaxGapSpeed = 15;

    /// <summary>距离判断的余量（游戏单位），容纳定位误差</summary>
    private const double DistanceTolerance = 5;

    /// <summary>两次定位间隔多久算作中断</summary>
    private static readonly TimeSpan GapInterval = TimeSpan.FromSeconds(2);

    /// <summary>中断多久后另起一段</summary>
    private static readonly TimeSpan MaxGapInterval = TimeSpan.FromSeconds(30);

    /// <summary>确认新的一段至少需要的样本数</summary>
    private const int ConfirmSamples = 3;

    /// <summary>
    /// 确认新的一段至少需要持续的时间。定位以上一次的结果为起点搜索，误识别可能连续出现几帧，只看样本数不够
    /// </summary>
    private static readonly TimeSpan ConfirmDuration = TimeSpan.FromSeconds(1);

    /// <summary>暂存的样本，确认是新的一段后才写入</summary>
    private readonly List<MapTrackSample> _pending = [];

    /// <summary>当前这一段最近的样本，不一定写入了文件</summary>
    private MapTrackSample? _last;

    /// <summary>最近写入文件的样本</summary>
    private MapTrackSample? _written;

    /// <summary>最近写入文件的动作</summary>
    private MapTrackMotion _writtenMotion;

    /// <summary>画面识别到的动作，连续两次相同才更新</summary>
    private MapTrackMotion _motion;

    /// <summary>上一个样本的原始动作，用来确认动作变化</summary>
    private MapTrackMotion _previousMotion;

    /// <summary>最近一次按下跳跃键的时间</summary>
    private TimeSpan? _jumpTime;

    /// <summary>最近一次处于大地图界面的时间</summary>
    private TimeSpan? _bigMapTime;

    /// <summary>
    /// 第一个写入的点的时间，文件中的时间都相对于它。还没有确认第一段时为 null
    /// </summary>
    public TimeSpan? Origin { get; private set; }

    /// <summary>
    /// 处于大地图界面，之后的位置突变视为传送
    /// </summary>
    public void OnBigMap(TimeSpan time) => _bigMapTime = time;

    /// <summary>
    /// 按下了跳跃键。攀爬、飞行时该键是其他作用，不算跳跃
    /// </summary>
    public void OnJumpKey(TimeSpan time)
    {
        if (_motion == MapTrackMotion.Normal)
        {
            _jumpTime = time;
        }
    }

    /// <summary>
    /// 加入一个样本，返回要写入的行，通常为空
    /// </summary>
    public List<MapTrackLine> Add(MapTrackSample sample)
    {
        var lines = new List<MapTrackLine>();

        // 能从上一个样本走到：属于当前这一段，暂存的样本是误识别
        if (_last is { } last && CanConnect(last, sample))
        {
            _pending.Clear();
            Accept(sample, lines);
            return lines;
        }

        // 走不到：先暂存，互相连得上并持续一段时间后才另起一段
        if (_pending.Count > 0 && !CanConnect(_pending[^1], sample))
        {
            _pending.Clear();
        }

        _pending.Add(sample);
        if (_pending.Count >= ConfirmSamples && sample.Time - _pending[0].Time >= ConfirmDuration)
        {
            StartSegment(lines);
        }

        return lines;
    }

    /// <summary>
    /// 当前这一段结束，返回还没写入的最后一个点，使停留时间完整
    /// </summary>
    public List<MapTrackLine> Finish()
    {
        var lines = new List<MapTrackLine>();
        WriteLast(lines);
        return lines;
    }

    /// <summary>
    /// 用暂存的样本开始新的一段
    /// </summary>
    private void StartSegment(List<MapTrackLine> lines)
    {
        WriteLast(lines);

        var first = _pending[0];
        var reason = GetReason(first);
        Origin ??= first.Time;
        lines.Add(new MapTrackSegmentLine(ToSeconds(first.Time), first.MapType.ToString(), reason));

        _written = null;
        foreach (var sample in _pending)
        {
            Accept(sample, lines);
        }

        _pending.Clear();
    }

    /// <summary>
    /// 判断另起一段的原因
    /// </summary>
    private string GetReason(MapTrackSample first)
    {
        if (_last is not { } last)
        {
            return MapTrackSegmentLine.ReasonStart;
        }

        if (_bigMapTime > last.Time)
        {
            return MapTrackSegmentLine.ReasonTeleport;
        }

        return first.MapType != last.MapType ? MapTrackSegmentLine.ReasonMap : MapTrackSegmentLine.ReasonGap;
    }

    /// <summary>
    /// 样本属于当前这一段：更新动作，需要时写入
    /// </summary>
    private void Accept(MapTrackSample sample, List<MapTrackLine> lines)
    {
        if (sample.Motion == _previousMotion)
        {
            _motion = sample.Motion;
        }

        _previousMotion = sample.Motion;
        _last = sample;

        // 段内第一个点、动作变化、移动、停留过久时写入
        var motion = GetMotion(sample.Time);
        if (_written is not { } written || motion != _writtenMotion)
        {
            Write(sample, motion, lines);
            return;
        }

        var elapsed = sample.Time - written.Time;
        if (elapsed >= StayInterval || (elapsed >= MoveInterval && GetDistance(written, sample) > MoveDistance))
        {
            Write(sample, motion, lines);
        }
    }

    /// <summary>
    /// 写入当前这一段的最后一个样本
    /// </summary>
    private void WriteLast(List<MapTrackLine> lines)
    {
        if (_last is { } last && last != _written)
        {
            Write(last, GetMotion(last.Time), lines);
        }
    }

    /// <summary>
    /// 写入一个点
    /// </summary>
    private void Write(MapTrackSample sample, MapTrackMotion motion, List<MapTrackLine> lines)
    {
        _written = sample;
        _writtenMotion = motion;
        lines.Add(new MapTrackPointLine(ToSeconds(sample.Time), Math.Round(sample.X, 1), Math.Round(sample.Y, 1), ToState(motion), sample.Layer));
    }

    /// <summary>
    /// 某个时间的动作。画面识别到攀爬、飞行时以画面为准
    /// </summary>
    private MapTrackMotion GetMotion(TimeSpan time) =>
        _motion == MapTrackMotion.Normal && _jumpTime is { } jumpTime && time >= jumpTime && time - jumpTime < JumpDuration
            ? MapTrackMotion.Jump
            : _motion;

    /// <summary>
    /// 距第一个点的秒数，保留两位小数
    /// </summary>
    private double ToSeconds(TimeSpan time) => Math.Round((time - Origin!.Value).TotalSeconds, 2);

    /// <summary>
    /// 动作在文件中的写法，普通状态为 null
    /// </summary>
    private static string? ToState(MapTrackMotion motion) => motion switch
    {
        MapTrackMotion.Jump => "jump",
        MapTrackMotion.Climb => "climb",
        MapTrackMotion.Fly => "fly",
        _ => null,
    };

    /// <summary>
    /// 两个样本能否属于同一段
    /// </summary>
    internal static bool CanConnect(MapTrackSample from, MapTrackSample to)
    {
        var elapsed = to.Time - from.Time;
        if (from.MapType != to.MapType || elapsed > MaxGapInterval)
        {
            return false;
        }

        var speed = elapsed > GapInterval ? MaxGapSpeed : MaxSpeed;
        return GetDistance(from, to) <= speed * elapsed.TotalSeconds + DistanceTolerance;
    }

    /// <summary>
    /// 两个样本的距离（游戏单位）
    /// </summary>
    private static double GetDistance(MapTrackSample a, MapTrackSample b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));
}
