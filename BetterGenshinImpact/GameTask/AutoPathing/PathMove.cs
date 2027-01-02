using BetterGenshinImpact.GameTask.AutoFight.Model;
using BetterGenshinImpact.GameTask.AutoPathing.Model;
using BetterGenshinImpact.GameTask.AutoPathing.Model.Enum;
using System;

namespace BetterGenshinImpact.GameTask.AutoPathing;

/// <summary>只对同一路段正常到达的途经点衔接做优化。独立移动和重试使用默认值。</summary>
internal readonly record struct PathMove(bool ShareWait, bool PredictTurn, bool PredictWalking)
{
    /// <summary>切换成功后原有的等待时长。</summary>
    internal const int SwitchDelayMs = 100;

    /// <summary>切人等待只在两个无动作普通点之间合并。初转按实际进出两段的移动方式判断。</summary>
    internal static PathMove For(Waypoint? previous, Waypoint current)
    {
        static bool Ordinary(Waypoint p) => p.Type == WaypointType.Path.Code && string.IsNullOrEmpty(p.Action);
        static bool Running(Waypoint p) => p.MoveMode == MoveModeEnum.Run.Code || p.MoveMode == MoveModeEnum.Dash.Code;

        var walking = Running(current) || current.MoveMode == MoveModeEnum.Walk.Code;
        if (previous == null || !Ordinary(previous)) return new(false, false, walking);
        return new(Ordinary(current), Running(previous) && Running(current), walking);
    }

    /// <summary>普通切人已经等过 250 ms。仅补发后需先留出响应时间，再做截图定位。</summary>
    internal (int BeforeCaptureMs, bool Overlap) SwitchWait(bool success, Avatar.SwitchInput input)
    {
        if (!success) return (0, false);
        if (!ShareWait) return (SwitchDelayMs, false);
        return input switch
        {
            Avatar.SwitchInput.None => (0, false),
            Avatar.SwitchInput.Resent => (60, true),
            _ => (0, true)
        };
    }

    /// <summary>把截图、定位和补发后的响应时间都算入原来的切人等待。</summary>
    internal static int RemainingMs(double elapsedMs) => (int)Math.Ceiling(Math.Max(0, SwitchDelayMs - elapsedMs));
}
