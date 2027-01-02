using System;

namespace BetterGenshinImpact.GameTask.AutoPathing;

/// <summary>一次路线初转或一段连续行进转向的历史，两者不共享输入。</summary>
internal sealed class PathRotation(Func<bool> canSend, bool walking = false)
{
    /// <summary>行进使用循环已有的帧，换点则由等待转向的循环取帧。</summary>
    internal bool Walking { get; } = walking;

    /// <summary>确认识别期间没有暂停、失焦或取消。</summary>
    internal bool CanSend() => canSend();

    /// <summary>本地鼠标在 100% 缩放下的首步估算值，单位为度/输入单位。</summary>
    private const double DegreesPerUnit = 0.096;

    /// <summary>首步输入上限，行进时不对超出该上限的角度使用大步。</summary>
    private const int FirstMoveLimit = 1200;

    /// <summary>本次转向的有效帧数，零输入也占一帧。</summary>
    private int _frames;

    /// <summary>首帧角差，用于限定方向及起步总量。</summary>
    private float _initialDifference;

    /// <summary>最近两帧发出的输入量，已去除 DPI 缩放。</summary>
    private double _previousMove, _earlierMove;

    /// <summary>中断后沿用普通步长，直到重新对准。</summary>
    private bool _interrupted;

    /// <summary>行进转向起始目标，用于识别目标跳变。</summary>
    private float _startTarget;

    /// <summary>上一次行进转向作出决定的时刻，单位毫秒。</summary>
    private double? _lastDecision;

    /// <summary>取得最短有符号角差，跨 0° 时仍沿较短方向转动。</summary>
    internal static float Difference(float camera, float target)
    {
        var diff = (camera - target + 180) % 360 - 180;
        return diff < -180 ? diff + 360 : diff;
    }

    /// <summary>不使用低置信度的备用读数或在定位、等待期间过期的画面预测。</summary>
    internal static bool IsReliable(float difference, float confidence, double ageMs)
        => float.IsFinite(difference) && float.IsFinite(confidence) && confidence >= 0.2f &&
           ageMs is >= 0 and <= 100;

    /// <summary>技能、脱困、暂停或位置异常后，丢弃本次转向的预测资格。</summary>
    internal void Interrupt() => _interrupted = true;

    /// <summary>只在第一帧估算整次输入。后续根据还未反映在画面上的两笔输入修正。</summary>
    internal int Next(float difference, double dpi, int ordinary)
    {
        var angle = Math.Abs(difference);
        if (angle < 5) return 0;
        if (_interrupted || _frames >= 12 || !double.IsFinite(dpi) || dpi <= 0) return ordinary;

        if (++_frames == 1)
        {
            _initialDifference = difference;
            if (dpi == 1 && angle is >= 20 and <= 160)
            {
                var amount = angle / DegreesPerUnit;
                if (!Walking || amount <= FirstMoveLimit)
                {
                    _previousMove = Math.Min(Math.Round(amount), FirstMoveLimit);
                    return -Math.Sign(difference) * (int)_previousMove;
                }
            }
        }

        // 越过目标后不再按旧方向的输入历史预测。
        if (_initialDifference * difference <= 0)
        {
            Interrupt();
            return ordinary;
        }

        var pending = 0.070 * _previousMove + 0.022 * _earlierMove;
        var limit = Math.Abs(_initialDifference) >= 90 ? 400 : 250;
        var request = Math.Clamp(8 * (angle - 1.0 - pending), 0, limit);
        if (_frames <= 3)
        {
            // 首步也计入前三帧的总量，避免在首步尚未生效时再次发足。
            request = Math.Min(request, Math.Max(0, 10.0 * Math.Abs(_initialDifference) - _previousMove - _earlierMove));
        }

        var dx = (int)Math.Round(Math.CopySign(request, -difference) * dpi);
        (_earlierMove, _previousMove) = (_previousMove, Math.Abs((double)dx) / dpi);
        return dx;
    }

    /// <summary>复用行进循环已有的画面。过早的帧不追加输入，也不重置首步资格。</summary>
    internal int NextWalking(float target, float difference, double dpi, int ordinary, double frameMs, double nowMs)
    {
        if (_lastDecision is { } sent && frameMs - sent < 50) return 0;
        if (Math.Abs(difference) < 5)
        {
            _frames = 0;
            _previousMove = _earlierMove = 0;
            _interrupted = false;
            _lastDecision = null;
            return 0;
        }

        if (_lastDecision is { } last)
        {
            if (frameMs - last > 350 || Math.Abs(Difference(target, _startTarget)) >= 20)
                Interrupt();
        }
        else
        {
            _startTarget = target;
        }

        _lastDecision = nowMs;
        return Next(difference, dpi, ordinary);
    }
}
