using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Input;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.AutoGeniusInvokation.Exception;
using BetterGenshinImpact.GameTask.AutoPathing.Model;
using BetterGenshinImpact.GameTask.AutoPathing.Model.Enum;
using BetterGenshinImpact.GameTask.AutoPathing.Unstuck;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Common.BgiVision;
using BetterGenshinImpact.GameTask.Common.Map.Maps;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using static BetterGenshinImpact.GameTask.Common.TaskControl;

namespace BetterGenshinImpact.GameTask.AutoPathing;

/// <summary>
/// 地图追踪的卡死监测与脱困接入，设计见 Docs/design/pathing-unstuck.md
/// </summary>
public partial class PathExecutor
{
    /// <summary>离路径点小于该距离算到达，单位为地图图像坐标</summary>
    internal const double ArriveDistance = 4;

    /// <summary>不含暂停时长的计时器，暂停时由 PathExecutorSuspend 停止</summary>
    private readonly Stopwatch _activeClock = Stopwatch.StartNew();

    /// <summary>当前路径段走过的轨迹</summary>
    private readonly MovementTrail _trail = new();

    /// <summary>本次路线中各路径点的卡点记录，键为路径段序号和路径点序号</summary>
    private readonly Dictionary<(int Segment, int Waypoint), StuckRecord> _stuckRecords = [];

    /// <summary>当前路径点的移动监测</summary>
    private MovementMonitor? _movementMonitor;

    /// <summary>
    /// 一个路径点的脱困次数统计
    /// </summary>
    private class UnstuckCounter
    {
        /// <summary>已脱困次数</summary>
        public int UnstuckTimes { get; set; }

        /// <summary>已处理异常界面的次数</summary>
        public int AbnormalUiTimes { get; set; }

        /// <summary>是否已按卡点记录提前绕行过，每次前往路径点只提前绕行一次</summary>
        public bool ProactiveUsed { get; set; }
    }

    /// <summary>暂停时停止计时</summary>
    internal void OnSuspended() => _activeClock.Stop();

    /// <summary>从暂停中恢复：继续计时，并清空监测历史</summary>
    internal void OnResumed()
    {
        _activeClock.Start();
        _movementMonitor?.Reset();
    }

    /// <summary>
    /// 把地图图像坐标换算成监测和脱困使用的坐标：单位为游戏坐标，各地图阈值一致；
    /// 坐标轴方向仍与图像一致，朝向可以直接使用。无效坐标返回 null
    /// </summary>
    /// <param name="waypoint">提供地图信息的路径点</param>
    /// <param name="imagePosition">地图图像坐标</param>
    private static Point2f? ToTrackPoint(WaypointForTrack waypoint, Point2f imagePosition)
    {
        var game = MapManager.GetMap(waypoint.MapName, waypoint.MapMatchMethod).ConvertImageCoordinatesToGenshinMapCoordinates(imagePosition);
        // 游戏坐标的两个轴都与图像相反，取负后方向一致
        return game is { } p ? new Point2f(-p.X, -p.Y) : null;
    }

    /// <summary>路径点在监测和脱困中使用的坐标</summary>
    private static Point2f ToTrackPoint(WaypointForTrack waypoint) => new((float)-waypoint.GameX, (float)-waypoint.GameY);

    /// <summary>这个卡点上次有有效的绕行方式，且当前已走到附近</summary>
    /// <param name="counter">次数统计</param>
    /// <param name="position">当前坐标</param>
    private bool ShouldDetourProactively(UnstuckCounter counter, Point2f position) =>
        !counter.ProactiveUsed
        && _stuckRecords.TryGetValue((CurWaypoints.Item1, CurWaypoint.Item1), out var record)
        && record.Winner != null
        && record.Position.DistanceTo(position) <= UnstuckOptions.ProactiveRange;

    /// <summary>
    /// 处理一次卡住。返回 true 表示已到达（或视为到达）路径点，false 表示继续追踪；无法脱困时抛出 RetryException
    /// </summary>
    /// <param name="waypoint">当前路径点</param>
    /// <param name="state">判定结果，提前绕行时为 Normal</param>
    /// <param name="stuckPosition">卡住的位置</param>
    /// <param name="counter">次数统计</param>
    private async Task<bool> HandleStuckAsync(WaypointForTrack waypoint, MovementState state, Point2f stuckPosition, UnstuckCounter counter)
    {
        var begin = _activeClock.Elapsed;
        var waypointNumber = CurWaypoint.Item1 + 1;
        var target = ToTrackPoint(waypoint);
        ReleaseMovementKeys();
        await _runtime.Delay(UnstuckOptions.SettleMs, ct);

        // 1. 排除弹窗、剧情等非地形原因，不计入脱困次数
        using (var screen = _runtime.CaptureToRectArea())
        {
            if (!Bv.IsInMainUi(screen))
            {
                if (++counter.AbnormalUiTimes > UnstuckOptions.MaxAbnormalUiTimes)
                {
                    throw new RetryException($"第 {waypointNumber} 个路径点多次出现异常界面，重试路线");
                }

                await ResolveAnomalies(screen);
                _movementMonitor?.Reset();
                return false;
            }
        }

        // 2. 取得卡点记录，位置相差较远说明是另一处障碍
        var key = (CurWaypoints.Item1, CurWaypoint.Item1);
        if (!_stuckRecords.TryGetValue(key, out var record) ||
            record.Position.DistanceTo(stuckPosition) > UnstuckOptions.SameStuckRange)
        {
            record = new StuckRecord(stuckPosition);
            _stuckRecords[key] = record;
        }

        if (state == MovementState.Normal)
        {
            counter.ProactiveUsed = true;
            Logger.LogInformation("到达第 {Number} 个路径点上次卡住的位置，直接按有效的方式绕行：{Name}", waypointNumber, record.Winner?.DisplayName);
        }
        else
        {
            // 日志分析按整句匹配这条日志来统计卡死次数，不要修改文字
            Logger.LogWarning("疑似卡死，尝试脱离...");
            Logger.LogInformation("卡在第 {Number} 个路径点，原因：{Reason}，离目标 {Distance:F1}", waypointNumber,
                GetStateName(state), stuckPosition.DistanceTo(target));
            Logger.LogDebug("卡死前的坐标：{Recent}", _movementMonitor?.DescribeRecent());
        }

        // 3. 脱困，超过次数时直接按失败处理
        var distance = stuckPosition.DistanceTo(target);
        var result = UnstuckResult.Failed;
        if (++counter.UnstuckTimes <= UnstuckOptions.MaxTimesPerWaypoint)
        {
            using var mover = new GameUnstuckMover(_runtime, _rotateTask, waypoint, _activeClock,
                p => ToTrackPoint(waypoint, p), SwimmingConfirm, EndJudgment, ct);
            var runner = new UnstuckRunner(mover, target, _trail, waypoint.MoveMode == MoveModeEnum.Climb.Code, Logger);
            result = await runner.RunAsync(stuckPosition, record);
            distance = runner.Distance;
        }

        // 4. 脱困用时不计入路径点超时
        moveToStartTime += _activeClock.Elapsed - begin;
        if (moveToStartTime > DateTime.UtcNow)
        {
            moveToStartTime = DateTime.UtcNow;
        }

        _movementMonitor?.Reset();
        if (result != UnstuckResult.Failed)
        {
            return result == UnstuckResult.Arrived;
        }

        // 5. 失败。没有动作的途经点不要求走得很近，足够近时继续下一个点
        if (waypoint.Type == WaypointType.Path.Code && string.IsNullOrEmpty(waypoint.Action) && distance <= UnstuckOptions.NearPassDistance)
        {
            Logger.LogInformation("脱困失败，但离第 {Number} 个路径点只有 {Distance:F1}，继续下一个点", waypointNumber, distance);
            return true;
        }

        throw new RetryException($"第 {waypointNumber} 个路径点脱困失败，离目标 {distance:F1}，重试或放弃此路线");
    }

    /// <summary>持续识别不到坐标时停下恢复定位，超时未恢复则抛出 RetryException</summary>
    /// <param name="waypoint">当前路径点</param>
    private async Task RecoverLostPositionAsync(WaypointForTrack waypoint)
    {
        Logger.LogWarning("持续识别不到位置，停下重新定位");
        ReleaseMovementKeys();
        await ResolveAnomalies();

        var begin = _activeClock.Elapsed;
        while (true)
        {
            using (var screen = _runtime.CaptureToRectArea())
            {
                EndJudgment(screen);
                var position = Navigation.GetPositionStable(screen, waypoint.MapName, waypoint.MapMatchMethod);
                if (position == default && waypoint.Misidentification.HandlingMode == "mapRecognition")
                {
                    // 路线指定了大地图识别，说明此处小地图不可靠，停下后再用大地图确认一次
                    position = await LocateByBigMapAsync(waypoint);
                }

                if (position != default)
                {
                    // 超距的坐标多为误匹配，不作为上次坐标
                    if (IsPositionWithinTrackRange(position, waypoint))
                    {
                        prePosition = position;
                    }

                    _bigMapRecognitionTimes = 0;
                    _movementMonitor?.Reset();
                    Logger.LogInformation("已重新定位");
                    return;
                }
            }

            if ((_activeClock.Elapsed - begin).TotalSeconds >= UnstuckOptions.PositionRecoverSeconds)
            {
                throw new RetryException($"第 {CurWaypoint.Item1 + 1} 个路径点持续识别不到位置，重试或放弃此路线");
            }

            await _runtime.Delay(1000, ct);
        }
    }

    /// <summary>松开前进和冲刺键</summary>
    private static void ReleaseMovementKeys()
    {
        InputHub.Foreground.SimulateAction(GIActions.MoveForward, KeyType.KeyUp);
        InputHub.Foreground.SimulateAction(GIActions.SprintMouse, KeyType.KeyUp);
    }

    /// <summary>判定结果在日志中的名称</summary>
    /// <param name="state">判定结果</param>
    private static string GetStateName(MovementState state) => state switch
    {
        MovementState.Blocked => "被挡住",
        MovementState.NoProgress => "没有靠近目标",
        MovementState.UnexpectedClimb => "意外攀爬",
        _ => state.ToString()
    };
}
