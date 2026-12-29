using System;
using BetterGenshinImpact.GameTask.Common.BgiVision;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.AutoPathing.Unstuck;

/// <summary>
/// 移动监测的判定结果
/// </summary>
public enum MovementState
{
    /// <summary>正常</summary>
    Normal,

    /// <summary>被挡住，几乎没动</summary>
    Blocked,

    /// <summary>在动，但没有靠近目标</summary>
    NoProgress,

    /// <summary>非攀爬路径点持续攀爬</summary>
    UnexpectedClimb,

    /// <summary>持续识别不到坐标</summary>
    PositionLost
}

/// <summary>
/// 移动监测的一次采样
/// </summary>
/// <param name="Time">采样时间，不含暂停时长</param>
/// <param name="Position">本次识别所得的坐标，沿用旧坐标或识别失败时为 null</param>
/// <param name="Distance">离目标的距离</param>
/// <param name="Motion">运动状态</param>
/// <param name="IsTurning">是否正在转向</param>
public readonly record struct MovementSample(TimeSpan Time, Point2f? Position, double Distance, MotionStatus Motion, bool IsTurning);

/// <summary>
/// 根据采样判断角色是否卡住。只做判断，不截图也不操作按键
/// </summary>
/// <param name="isClimbWaypoint">当前路径点的移动方式是否为攀爬</param>
public class MovementMonitor(bool isClimbWaypoint)
{
    /// <summary>用于判断“被挡住”的坐标窗口</summary>
    private readonly PositionWindow _window = new(UnstuckOptions.BlockedSeconds);

    /// <summary>上一次采样时间</summary>
    private TimeSpan? _lastTime;

    /// <summary>“被挡住”的累计秒数，转向期间不增加</summary>
    private double _blockedClock;

    /// <summary>“无进展”的累计秒数</summary>
    private double _progressClock;

    /// <summary>上一次有进展时的累计秒数</summary>
    private double _bestClock;

    /// <summary>上一次有进展时离目标的距离</summary>
    private double? _bestDistance;

    /// <summary>连续攀爬的秒数</summary>
    private double _climbSeconds;

    /// <summary>开始识别不到坐标的时间</summary>
    private TimeSpan? _lostSince;

    /// <summary>提交一次采样，返回当前判定结果</summary>
    /// <param name="sample">采样</param>
    public MovementState Observe(MovementSample sample)
    {
        // 间隔过长说明中间在切人、放技能或开地图，这段时间人本来就不前进，不计入等待
        var delta = (sample.Time - (_lastTime ?? sample.Time)).TotalSeconds;
        _lastTime = sample.Time;
        if (delta > UnstuckOptions.MaxSampleGapSeconds)
        {
            delta = 0;
        }

        // 1. 定位丢失。识别失败时单次耗时可能有数秒，因此使用实际经过的时间
        if (sample.Position is not { } position)
        {
            _lostSince ??= sample.Time;
            return (sample.Time - _lostSince.Value).TotalSeconds >= UnstuckOptions.PositionLostSeconds
                ? MovementState.PositionLost
                : MovementState.Normal;
        }

        _lostSince = null;

        // 2. 攀爬。垂直向上爬时平面坐标不变，攀爬路径点不能用位移判断
        if (sample.Motion == MotionStatus.Climb)
        {
            if (isClimbWaypoint)
            {
                ResetMovement();
                return MovementState.Normal;
            }

            _climbSeconds += delta;
            if (_climbSeconds >= UnstuckOptions.UnexpectedClimbSeconds)
            {
                return MovementState.UnexpectedClimb;
            }
        }
        else
        {
            _climbSeconds = 0;
        }

        // 3. 被挡住
        if (!sample.IsTurning)
        {
            _blockedClock += delta;
        }

        _window.Add(_blockedClock, position);
        if (_window.IsBlocked(UnstuckOptions.BlockedRange))
        {
            return MovementState.Blocked;
        }

        // 4. 无进展
        _progressClock += delta;
        if (_bestDistance is not { } best || sample.Distance <= best - UnstuckOptions.ProgressDistance)
        {
            _bestDistance = sample.Distance;
            _bestClock = _progressClock;
        }

        return _progressClock - _bestClock >= UnstuckOptions.NoProgressSeconds
            ? MovementState.NoProgress
            : MovementState.Normal;
    }

    /// <summary>清空全部历史，重新计时</summary>
    public void Reset()
    {
        ResetMovement();
        _lastTime = null;
        _lostSince = null;
        _climbSeconds = 0;
    }

    /// <summary>最近的坐标，用于调试日志</summary>
    public string DescribeRecent() => _window.ToString();

    /// <summary>清空与位移有关的历史</summary>
    private void ResetMovement()
    {
        _window.Clear();
        _blockedClock = 0;
        _progressClock = 0;
        _bestClock = 0;
        _bestDistance = null;
    }
}
