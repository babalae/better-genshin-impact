using BetterGenshinImpact.Core.Recognition.OpenCv.TemplateMatch;
using BetterGenshinImpact.GameTask.AutoPathing.Model.Enum;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using System;
using System.Collections.Generic;
using System.Linq;
using static BetterGenshinImpact.GameTask.AutoPathing.MapMarker.MapTargetDetector;

namespace BetterGenshinImpact.GameTask.AutoPathing.MapMarker;

// 惯性期限按最近实测时刻计算，位移预算按本节点累计的实际前进按键时间计算。
internal readonly record struct ForwardLimit(long Until, long HeldUntil)
{
    internal long Remaining(long now, long held) => Math.Min(Until - now, HeldUntil - held);
}

// 一帧导航决策，微调与持续移动互斥。
internal sealed record NodeCommand(string State, string? Kind, double? Distance, double? Bearing,
    double? AngleError = null, bool HoldW = false, int MouseDx = 0, bool Finished = false,
    char? TapKey = null, double? TapDistance = null)
{
    // 上轮实测 150 毫秒平均靠近 0.84 像素。150 + 0.7 × x × 150 / 0.84 = 150 + 125 × x。
    // 普通途径点沿前进轴微调的实测时长估计。
    internal int? ForwardTapMs { get; init; }
    public int TapMs => ForwardTapMs ?? (TapDistance is double x ? (int)Math.Round(150 + 125 * x, MidpointRounding.AwayFromZero) : 0);
    public char? AlignKey { get; init; } // 本圈选定的单轴方向键
    public double? AlignError { get; init; } // 转向后剩余角误差
    public bool Arrived { get; init; } // 只有有效波纹居中才算到达
    internal ForwardLimit Limit { get; init; }
    internal MapTarget? BoundaryBull { get; init; } // 松键成功后才可交给检测器续接下一帧
    public bool HoldSprint { get; init; } // 按住疾跑
    public bool Dash { get; init; } // 本帧触发冲刺
    public bool Jump { get; init; } // 本帧触发跳跃或开翼
}

// 每段路线只跟踪一个目标。方向以屏幕向右为 0°，顺时针为正，距离按 1080P 小地图像素计算。
internal sealed class SingleNodeNavigator(long started, MarkerMovement leg)
{
    private const double AdjustDistance = 8; // 进入微调的小地图像素距离
    private const double OcclusionDistance = 25; // 允许箭头遮挡的最大距离
    private const int InertiaMs = 2500; // 从最近有效观测起算
    private const int RecoveryMs = 6000; // 从停车等待起算
    private const double WalkPixelsPerSecond = 3.5; // 地表普通前进的估计速度，按 1080P 小地图计
    private const int NodeTimeoutSeconds = 240; // 仅累计主界面的有效移动时间
    private long _nextDash; // 下次允许冲刺时间
    private long _nextJump; // 下次允许跳跃时间
    private bool _scaleChecked; // 每段仅在起步时判断一次图层
    public int LayerScale { get; private set; } = 1; // 小地图图层倍率
    private long? _mainSince; // 本次进入主界面的时间
    private long? _hiddenSince; // 本次主界面消失的时间
    private long _activeBeforePause; // 主界面消失前累计有效时间
    private long? _lostSince; // 连续丢失目标的起始时间
    private long? _badCameraSince; // 镜头方向失效的起始时间
    private long? _alignedAt; // 方位点第一次确认对准的时刻
    private long _previousFrameAt;
    private long _forwardMs; // 本节点累计前进按键时间
    private ForwardLimit _limit;
    private long _confirmedAt; // 最近一次波纹确认时间
    private MapTarget? _last; // 最近实际观测的位置，惯性不会更新它
    private MapTarget? _waveBull; // 最近一次由同心波纹确认的牛头，图标续跟不能替换它
    private long _waveHeld; // 波纹确认时累计按住前进键的时间
    private long _observedHeld; // 最近一次实测时累计按住前进键的时间
    private double _progressDistance; // 最近一次波纹或有效接近时的距离，静止图标不能反复续期
    private MapTarget? _boundaryBull; // 停车后的配对候选，不能替代停车前的可信位置
    private bool _walking; // 是否已经对准目标开始前进
    private long? _adjustSince; // 进入微调、最近有效波纹或短按结束的时间
    private bool _tapInProgress; // 下一帧确认短按结束后重新计时
    private bool _awaitingTapWave; // 同圈去重会更新观测时间，但不结束松键后的等待
    private long? _lastWaveAt; // 最后一次近距离波纹时间
    private bool _tapped; // 当前波纹是否已经触发微调
    private char? _alignKey; // 同一波纹内保持选定方向

    // 速度只在本节点内学习。连续 W 不包含起步，末端 W 包含按下后的起步过程。
    private bool AdaptiveW => leg.IsPath && !leg.Precise && !leg.FacingOnly && leg.Map == MapTypes.Teyvat &&
        LayerScale == 1 && leg.MoveMode is "walk" or "run" or "dash";
    // 连续按住前进键时的估计速度，单位为小地图像素每秒。
    internal double ForwardSpeed { get; private set; } = WalkPixelsPerSecond;
    // 含起步过程的短按速度，独立于连续前进。
    internal double TapSpeed { get; private set; } = 3.3;
    // 同一次连续按键内的首个有效波纹。
    private (Ripple Wave, float Heading, long Held, long Since)? _forwardSample;
    // 执行短按前的波纹与朝向。
    private (Ripple Wave, float Heading)? _tapSample;
    // 短按实际持续毫秒数，取消时不采样。
    private long? _tapHeld;

    // 小地图使用归一化距离和角度，前后两圈都投影到按下 W 时的前进轴。
    private static double? SampleSpeed(Ripple from, Ripple to, float heading, long ms, bool tap)
    {
        if (from.Distance is not double d0 || from.Angle is not double a0 ||
            to.Distance is not double d1 || to.Angle is not double a1 || ms < (tap ? 300 : 700)) return null;
        double start = (a0 - heading) * Math.PI / 180;
        double end = (a1 - heading) * Math.PI / 180;
        double remaining = d1 * Math.Cos(end);
        double lateral = d0 * Math.Sin(start) - d1 * Math.Sin(end);
        double speed = (d0 * Math.Cos(start) - remaining) * 1000 / ms;
        // 过冲、横移、受阻及异常跳点不参与学习。
        if (remaining < 0 || Math.Abs(lateral) > 1.5 || speed is not (>= 1.5 and <= 6)) return null;
        return speed;
    }

    // 仅用同一次纯前进期间的可信波纹更新连续速度。
    private void ObserveForward(long now, long? since, long? held, MapTarget? target, float? camera, float? confidence)
    {
        if (!AdaptiveW || since is not long down || held is not long current || now - down < 300 ||
            now < _nextDash || !CanCheckNear(camera, confidence) || camera is not float heading ||
            (_forwardSample is { } prior && Math.Abs(Math.IEEERemainder(heading - prior.Heading, 360)) > 12))
        {
            _forwardSample = null;
            return;
        }
        if (target?.Wave is not { Distance: > AdjustDistance and <= OcclusionDistance, Angle: double angle } wave ||
            target.AlignmentOnly || target.RecoveryOnly || target.Edge ||
            Math.Abs(AngleError(angle, heading)) > 15) return;

        if (_forwardSample is { } previous && previous.Since == down)
        {
            long duration = current - previous.Held;
            if (duration < 700) return; // 同一圈的短帧保留起始样本
            if (duration <= InertiaMs && SampleSpeed(previous.Wave, wave, previous.Heading, duration, false) is double speed)
                ForwardSpeed = Math.Clamp(ForwardSpeed * .65 + speed * .35, 2.5, 5);
        }
        _forwardSample = (wave, heading, current, down);
    }

    // 仅用松键后首次可信波纹学习起步速度。
    private void ObserveTap(MapTarget pulse, float? camera, float? confidence)
    {
        if (_tapSample is not { } start || _tapHeld is not long duration) return;
        _tapSample = null;
        _tapHeld = null;
        if (!pulse.AlignmentOnly && !pulse.RecoveryOnly && pulse.Wave is { } wave &&
            CanCheckNear(camera, confidence) && camera is float heading &&
            Math.Abs(Math.IEEERemainder(heading - start.Heading, 360)) <= 12 &&
            duration <= 2200 && SampleSpeed(start.Wave, wave, start.Heading, duration, true) is double speed)
            TapSpeed = Math.Clamp(TapSpeed * .65 + speed * .35, 2.5, 4.5);
    }

    // 小地图像素先转换为世界坐标差，再按当前场景的图块尺寸换算到地图追踪的图像坐标。
    private const double WorldPerPixel = (double)MiniMapMatchConfig.ExactSize * MiniMapMatchConfig.ExactZoom /
                                         MiniMapMatchConfig.OriginalSize;
    // 将小地图像素换算为路线图像距离。
    public double ToMapDistance(double pixels) => pixels * WorldPerPixel / LayerScale * leg.ImageScale;

    // 利用已知段长消歧小地图倍率。
    private void CheckStartScale(MapTarget target)
    {
        // 黑图不能依赖背景返回的图层。只在起步前用本段长度检验一次，贴边、近身或不确定时沿用地表倍率。
        if (_scaleChecked) return;
        _scaleChecked = true;
        if (target.Kind == StandaloneRipple || target.Edge || target.Distance is not double pixels ||
            pixels <= OcclusionDistance || leg.WorldLength <= 0) return;
        double ratio = pixels * WorldPerPixel / leg.WorldLength;
        int scale = (int)Math.Round(ratio);
        if (scale is 2 or 3 && Math.Abs(ratio / scale - 1) <= .1) LayerScale = scale;
    }

    // 停止输入并保留最近一次观测。
    public NodeCommand Stop(string reason) => new(reason, _last?.Kind, _last?.Distance, _last?.Angle, Finished: true);

    // 微调已有有效观测时，独立环必须外扩。短按结束后重新等待新位置。
    internal bool RequireExpansion => _hiddenSince == null && _adjustSince != null && _lastWaveAt >= _adjustSince;

    // 只续接已锁定近处牛头的同一圈波纹，暂停或按键后必须重新观察。
    internal Ripple? AligningWave(long now) =>
        RequireExpansion && _alignKey != null && !_tapped && !_tapInProgress &&
        _lastWaveAt is long at && now - at is >= 80 and <= 320 &&
        _last is { Kind: Bull, Wave.Distance: <= AdjustDistance } ? _last.Wave : null;

    // 延续期结束且已经停车，才允许复核最后一个有波纹的近处牛头。无波纹续跟图标不能作为依据。
    internal MapTarget? StoppedBull(long now) =>
        !leg.FacingOnly && _hiddenSince == null && _adjustSince == null && !_tapInProgress && _boundaryBull == null &&
        _lostSince is long lost && now - lost < RecoveryMs && now - _confirmedAt >= InertiaMs &&
        _last is { Kind: Bull, Tracking: true, RecoveryOnly: false, Wave: not null, Distance: > AdjustDistance and <= OcclusionDistance }
            ? _last : null;

    internal static bool CanCheckNear(float? camera, float? confidence) =>
        camera is float heading && float.IsFinite(heading) && confidence is >= .2f and <= 1;

    // 只在实际停车或短按结束后重新找近环。停车恢复过的牛头也可观察，但不能据此恢复普通行走。
    internal MapTarget? NearSearch(long now)
    {
        var bull = _boundaryBull ?? _last;
        if (leg.FacingOnly || _hiddenSince != null || _tapInProgress ||
            bull is not { Kind: Bull, Tracking: true, Wave: not null, Distance: <= 12 }) return null;
        if (_adjustSince is long start)
            return _awaitingTapWave && now - start < 5000 ? _last : null;
        return !_walking && _lostSince is long lost && now - lost < RecoveryMs ? bull : null;
    }

    // 即使短按期间没有采样，也要在下一次识图前开始等待。保留同圈去重记录。
    internal void TapReleased(long now, long? heldMs = null)
    {
        _tapHeld = heldMs;
        _tapInProgress = false;
        _awaitingTapWave = true;
        _adjustSince = now;
    }

    // 根据当前场景、目标和镜头生成本帧操作。
    public NodeCommand Step(long now, string scene, IReadOnlyList<MapTarget> targets, float? camera, float? confidence, double dpi,
        bool tapInProgress = false, bool flying = false, long? heldMs = null, long? expiredAt = null, long? plainSince = null)
    {
        if (scene != "主界面")
        {
            _hiddenSince ??= _mainSince == null ? started : now;
            if (now - _hiddenSince >= 30000) return Stop("等待主界面恢复超时");
            _walking = false;
            return new(_mainSince == null ? "等待关图" : "等待主界面恢复", null, null, null);
        }
        if (_hiddenSince != null)
        {
            // 任务剧情可能改变角色位置。恢复后只接受新检测，旧的目标和微调计时均失效。
            if (_mainSince is long since) _activeBeforePause += _hiddenSince.Value - since;
            _mainSince = _alignedAt = null;
            _hiddenSince = _lostSince = _adjustSince = _lastWaveAt = _badCameraSince = null;
            _last = _boundaryBull = _waveBull = null;
            _forwardSample = null;
            _tapSample = null;
            _tapHeld = null;
            ForwardSpeed = WalkPixelsPerSecond;
            TapSpeed = 3.3;
            _alignKey = null;
            _tapped = false;
            _tapInProgress = false;
            _awaitingTapWave = false;
        }
        _mainSince ??= now;
        if (_activeBeforePause + now - _mainSince >= NodeTimeoutSeconds * 1000L)
            return Stop($"单节点执行超时（{NodeTimeoutSeconds} 秒）");

        // 关图动画的首帧可能已经显示派蒙，但图标和朝向仍在跳动。先等小地图稳定再锁定。
        if (now - _mainSince < 250) return new("等待小地图稳定", null, null, null);

        if (tapInProgress)
        {
            // 按键期间继续采样，等松键后再用新画面定位，避免跨波纹叠按。
            if (_tapSample is { } tap && camera is float currentHeading &&
                Math.Abs(Math.IEEERemainder(currentHeading - tap.Heading, 360)) > 12)
                _tapSample = null;
            _tapInProgress = true;
            return new("微调按键中", _last?.Kind, _last?.Distance, _last?.Angle);
        }
        if (_tapInProgress) TapReleased(now);

        if (targets.Any(t => t.Tracking && t.Kind == Statue))
            return Stop("追踪目标类型不符");

        var pulse = targets.FirstOrDefault(t => t.Tracking && t.Wave != null);
        // 同一次边界停车始终以原牛头为准。异心环既不能接续，也不能绕回普通前进重置期限。
        if (_boundaryBull != null && pulse?.Kind == StandaloneRipple && _last != null && Offset(pulse, _last) > 4)
            pulse = null;
        bool validCamera = CanCheckNear(camera, confidence);
        // 停车期间仍要贴近最后实测位置。松键后只看新圆心，两帧对是否到达也必须一致。
        if (pulse?.PreviousRingDistance is double before &&
            (!validCamera || pulse.Kind != StandaloneRipple || NearSearch(now) is not { } observed ||
             pulse.Wave?.Distance is not double current ||
             current > AdjustDistance + .5 || before > AdjustDistance + .5 ||
             (_adjustSince == null && Offset(pulse, observed) > 4) ||
             (ToMapDistance(before) < leg.ArrivalDistance) != (ToMapDistance(current) < leg.ArrivalDistance)))
            pulse = null;
        if (pulse?.RecoveryOnly == true && (StoppedBull(now) == null || pulse.Wave?.Distance is not > AdjustDistance))
            pulse = null;
        // 方位点在任何到达、微调和移动判断之前分流，绝不沿用旧方位发出移动指令。
        if (leg.FacingOnly) return FaceBull(now, pulse, camera, confidence, dpi);

        // 独立强环只能延续已锁定且位置连续的牛头。首次进入和恢复后必须重新锁定。
        if (_adjustSince != null)
        {
            if (pulse?.Kind == StandaloneRipple && (_last?.Kind != Bull || Offset(pulse, _last) > 20))
                pulse = null;
            return Adjust(now, pulse, camera, confidence, dpi);
        }

        // 识图阻塞时按键可能已经到期，等待恢复从实际松键算起。
        if (expiredAt is long stopped && stopped > _confirmedAt && _last != null &&
            _limit.Remaining(stopped, heldMs ?? _forwardMs) <= 0) _lostSince ??= stopped;
        if (now - _lostSince >= RecoveryMs) return Stop("追踪目标丢失");
        var active = pulse?.Kind == Bull ? pulse : null;
        if (active != null && _last != null && !Nearby(active)) return Stop("追踪目标变化");

        // 箭头挡住图标时，只有确认过且位置连续的近处波纹能更新距离。远处独立波纹不能启动导航。
        if (active == null && pulse?.Wave is { Distance: <= OcclusionDistance } wave &&
            _last is { Kind: Bull } && Offset(pulse, _last) <= 20)
        {
            active = _last with
            {
                X = wave.X, Y = wave.Y, Distance = wave.Distance, Angle = wave.Angle, Wave = wave,
                RecoveryOnly = pulse.RecoveryOnly, Tracking = true
            };
        }

        // 实机使用截图时的按键累计值，离屏没有输入通道时才按前一帧的指令估算。
        _forwardMs = heldMs ?? (_forwardMs + (_walking ? now - _previousFrameAt : 0));
        _previousFrameAt = now;
        // 半像素内的前进预算往往不足一帧。单帧强环只停车，不刷新移动预算或丢失期限。
        // 位移超过停车复核范围时沿用正常接近逻辑，不能一直保留远处的旧位置。
        if (active != null && _last is { Kind: Bull, Tracking: true } && Offset(active, _last) <= 4 &&
            pulse is { Kind: StandaloneRipple, RecoveryOnly: false, PreviousRingDistance: null,
                Wave: { Distance: > AdjustDistance and <= AdjustDistance + .5, Coverage: >= .83, Spread: >= .80 } })
        {
            _walking = false;
            _lostSince ??= now;
            bool canLink = validCamera && !_last.RecoveryOnly;
            _boundaryBull = canLink ? active : _last;
            return new NodeCommand("停车等待目标恢复", Bull, active.Distance, active.Angle)
                { BoundaryBull = canLink ? active : null };
        }
        bool visible = false;
        if (active != null)
        {
            _boundaryBull = null;
            CheckStartScale(active);
            _confirmedAt = now;
            _waveBull = pulse?.Kind == Bull ? pulse : null;
            _waveHeld = _forwardMs;
        }
        else if (pulse == null && _lostSince == null && _limit.Remaining(now, _forwardMs) > 0)
        {
            active = FollowVisibleBull(targets);
            visible = active != null;
        }
        ObserveForward(now, plainSince, heldMs, active, camera, confidence);
        if (active != null) _observedHeld = _forwardMs;
        // 无波纹时仍按本帧图标转向和移动，但只有累计靠近至少一像素才刷新预算。贴边图标仅提供方向。
        if (active != null && (!visible || !active.Edge && active.Distance <= _progressDistance - 1))
        {
            _progressDistance = active.Distance ?? 0;
            // 贴边距离仅作下界。三倍图层在 2.5 秒内可走出 20 像素的防止误跟其他牛头的窗口，预留 2 像素余量。
            double pixels = Math.Clamp(_progressDistance - AdjustDistance, 0, 18);
            // 只调整近身纯 W 的持键预算，8 像素入口、失联上限和实际到达判断仍由原流程控制。
            bool pure = AdaptiveW && active.Distance <= OcclusionDistance && !active.RecoveryOnly &&
                        (leg.MoveMode == "walk" || pulse?.Kind == StandaloneRipple) && now >= _nextDash;
            double speed = pure ? ForwardSpeed : WalkPixelsPerSecond;
            _limit = new(now + InertiaMs, _forwardMs + (long)(pixels * 1000 / (speed * LayerScale)));
        }
        // 圆心取整可能使边界处的两帧跨过 8 像素，只允许进入微调，不重新按住前进键。
        if (active?.Wave != null && (active.Distance <= AdjustDistance || pulse?.PreviousRingDistance != null))
        {
            _last = active;
            _adjustSince = now;
            _badCameraSince = null;
            return Adjust(now, pulse, camera, confidence, dpi);
        }

        // 图标丢失或无法消歧时沿最近实测方向短暂前进，不刷新实测位置或按键预算。
        bool continuing = active == null && pulse == null && _lostSince == null && _last != null &&
                          _limit.Remaining(now, _forwardMs) > 0;
        if (continuing) active = _last;
        if (active == null)
        {
            _walking = false;
            if (_last == null)
                return now - _mainSince >= 5000 ? Stop("未识别到追踪目标") : new("等待追踪波纹", null, null, null);

            _lostSince ??= now;
            return new("停车等待目标恢复", _last.Kind, _last.Distance, _last.Angle);
        }

        _last = active;
        _lostSince = null;
        if (camera is not float heading || !float.IsFinite(heading) || !(confidence >= .2f) || active.Angle is not double bearing)
        {
            _walking = false;
            _badCameraSince ??= now;
            return now - _badCameraSince >= 2500
                ? Stop("无法确认摄像机方向")
                : new("停车等待方向恢复", active.Kind, active.Distance, active.Angle);
        }
        _badCameraSince = null;

        double error = AngleError(bearing, heading);
        double magnitude = Math.Abs(error);
        // 先对准再前进，移动中允许小角度修正。沿用 CameraRotateTask 的转向比例。
        _walking = magnitude <= (_walking ? 30 : 12);
        double gain = magnitude > 90 ? 4 : magnitude > 30 ? 3 : 2;
        int dx = magnitude <= 5 ? 0 : (int)Math.Round(error * gain * dpi);
        var state = continuing ? (_walking ? "沿最近方向接近" : "惯性转向")
            : visible ? (_walking ? "图标续跟" : "图标转向")
            : pulse?.Kind == StandaloneRipple ? (_walking ? "遮挡恢复" : "遮挡转向")
            : _walking ? "波纹前进" : "波纹转向";
        var command = new NodeCommand(state, active.Kind, active.Distance, bearing, error, _walking, dx) { Limit = _limit };
        if (!_walking || active.Distance is not double distance) return command;

        // 只有实测牛头可以加速。惯性和独立波纹恢复仍只允许普通前进。
        if ((!visible && pulse?.Kind != Bull) || active.RecoveryOnly) return command;
        var mode = leg.MoveMode;
        // swim 与 walk 均持续前进，入水后游戏自动切换为游泳。
        if (mode == MoveModeEnum.Swim.Code || mode == MoveModeEnum.Walk.Code) return command;
        if (mode == MoveModeEnum.Run.Code)
            return command with { HoldSprint = ToMapDistance(distance) > 20 };
        if (mode == MoveModeEnum.Dash.Code && ToMapDistance(distance) > 20 && now >= _nextDash)
        {
            _nextDash = now + 1000;
            _forwardSample = null;
            return command with { Dash = true };
        }
        if (now >= _nextJump && (mode == MoveModeEnum.Jump.Code || mode == MoveModeEnum.Fly.Code && !flying))
        {
            _nextJump = now + (mode == MoveModeEnum.Fly.Code ? 300 : 200);
            return command with { Jump = true };
        }
        return command;
    }

    // 波纹间隙只接续唯一可达的图标。进入箭头遮挡区域后，仍由真实波纹判断位置。
    private MapTarget? FollowVisibleBull(IReadOnlyList<MapTarget> targets)
    {
        if (_waveBull is not { Distance: > OcclusionDistance, Angle: double bearing } anchor ||
            _last is not { Distance: > OcclusionDistance, RecoveryOnly: false } last ||
            targets.Any(t => t.Wave != null)) return null;

        // 遮挡和候选位移统一按每秒 10 像素估计。额外的 2 像素只用于图标中心取整误差。
        double Travel(long held) => (_forwardMs - held) * .01 * LayerScale;
        double travel = Travel(_observedHeld);
        // 漏检后真目标可能已越过连续性窗口，不能先排除它再把窗口内的旧点当成唯一候选。
        if (travel > 20 || last.Distance - travel <= OcclusionDistance) return null;

        MapTarget? found = null;
        foreach (var item in targets)
        {
            if (item is not { Kind: Bull, Tracking: false, Distance: > OcclusionDistance, Angle: double angle } ||
                (!last.Edge && item.Distance > last.Distance + 1) || (!anchor.Edge && item.Distance > anchor.Distance + 1) ||
                Offset(item, last) > Math.Min(20, 2 + travel) || Offset(item, anchor) > 2 + Travel(_waveHeld))
                continue;

            // 同时相对波纹原点检查横向偏移，防止逐帧小步漂移到另一枚牛头。贴边仅沿方向续跟。
            double turn = Math.Abs(Math.IEEERemainder(angle - bearing, 360));
            if (turn > 12 || item.Distance * Math.Sin(turn * Math.PI / 180) > 4) continue;
            if (found != null) return null;
            found = item;
        }
        return found;
    }

    // 只在当前帧牛头关联到波纹时转动。图标消失、独立环或旧方向均不能确认朝向。
    private NodeCommand FaceBull(long now, MapTarget? pulse, float? camera, float? confidence, double dpi)
    {
        if (_last != null && now - _confirmedAt >= 2500) return Stop("追踪目标丢失");
        if (pulse is not { Kind: Bull, Angle: double bearing, Distance: > 0 } || !double.IsFinite(bearing))
        {
            // 波纹间歇不计入确认次数。出现竞争波纹、视角失效或转离目标则重新确认。
            if (pulse != null || _last?.Angle is not double previous || camera is not float current ||
                !float.IsFinite(current) || confidence is not (>= .2f and <= 1) ||
                Math.Abs(Math.IEEERemainder(previous + leg.FacingCorrection - current, 360)) > MarkerMovement.FacingTolerance)
                _alignedAt = null;
            if (_last == null && now - _mainSince >= 5000) return Stop("未识别到追踪目标");
            return new("等待追踪波纹", null, null, null);
        }

        if (_last != null && !Nearby(pulse)) return Stop("追踪目标变化");
        _last = pulse;
        _confirmedAt = now;
        if (camera is not float heading || !float.IsFinite(heading) || confidence is not (>= .2f and <= 1))
        {
            _alignedAt = null;
            _badCameraSince ??= now;
            return now - _badCameraSince >= 2500
                ? Stop("无法确认摄像机方向")
                : new("等待方向恢复", Bull, pulse.Distance, bearing);
        }

        _badCameraSince = null;
        bearing += leg.FacingCorrection;
        double error = Math.IEEERemainder(bearing - heading, 360);
        if (Math.Abs(error) <= MarkerMovement.FacingTolerance)
        {
            // 两帧都需看见追踪牛头且视角可信，避免转动途中瞬间经过目标方向。
            if (_alignedAt is long first && now - first >= 80)
                return Stop("已对准方位点") with { Arrived = true };
            _alignedAt ??= now;
            return new("确认方位点朝向", Bull, pulse.Distance, bearing, error);
        }

        _alignedAt = null;
        double gain = Math.Abs(error) > 90 ? 4 : Math.Abs(error) > 30 ? 3 : 2;
        return new("原地转向", Bull, pulse.Distance, bearing, error, MouseDx: (int)Math.Round(error * gain * dpi));
    }

    // 末端根据波纹圆心对齐最近的单轴方向。
    private NodeCommand Adjust(long now, MapTarget? pulse, float? camera, float? confidence, double dpi)
    {
        if (_lastWaveAt == null || now - _lastWaveAt >= 900)
        {
            _tapped = false;
            _alignKey = null;
        }

        bool timedOut = now - _adjustSince >= 5000;
        // 先处理本帧近处且位置连续的波纹。缓存圆心只用于短时对齐，不能延长定位等待。
        if (pulse?.Wave is { Distance: double measured } wave && measured >= 0 && measured <= OcclusionDistance + 5 &&
            _last is { Kind: Bull } && (pulse.Kind is Bull or StandaloneRipple) && Offset(pulse, _last) <= 20)
        {
            // 已按键的同圈波纹只参与去重，不能延长等待下一次定位的时间。
            _lastWaveAt = now;
            if (_tapped)
                return timedOut ? Stop("微调波纹定位超时") : new("微调等待下一圈", _last?.Kind, measured, wave.Angle);
            if (_awaitingTapWave) ObserveTap(pulse, camera, confidence);
            _awaitingTapWave = false;
            _adjustSince = now;

            // 只有本圈确认的圆心能判定到达。对齐期间若圆心更新，采用更新后的距离和方位。
            _last = pulse with
            {
                Kind = pulse.Kind == StandaloneRipple ? _last?.Kind ?? pulse.Kind : pulse.Kind,
                X = wave.X, Y = wave.Y, Distance = measured, Angle = wave.Angle
            };
            if (!pulse.AlignmentOnly && ToMapDistance(measured) < leg.ArrivalDistance)
                return Stop("已到达（波纹居中）") with { Arrived = true };
        }
        else if (timedOut)
        {
            return Stop("微调波纹定位超时");
        }
        else if (_alignKey == null || pulse != null)
        {
            return new("微调等待波纹", _last?.Kind, _last?.Distance, _last?.Angle);
        }

        // 波纹持续时间很短。松键转向期间可短暂保留本圈圆心，每帧仍须使用新识别的镜头朝向。
        if (camera is not float heading || !float.IsFinite(heading) || !(confidence >= .2f) ||
            _last?.Angle is not double bearing || _last.Distance is not double distance)
        {
            _badCameraSince ??= now;
            return now - _badCameraSince >= 2500
                ? Stop("无法确认摄像机方向")
                : new("微调等待方向恢复", _last?.Kind, _last?.Distance, _last?.Angle);
        }

        _badCameraSince = null;
        double error = AngleError(bearing, heading);
        // 同一圈固定最近的方向键，避免在 45° 分界附近来回换键。S 的两侧需处理 ±180° 环绕。
        char key = _alignKey ?? (Math.Abs(error) <= 45 ? 'W' : Math.Abs(error) >= 135 ? 'S' : error > 0 ? 'D' : 'A');
        double residual = key switch
        {
            'D' => error - 90,
            'A' => error + 90,
            'S' => error - Math.CopySign(180, error),
            _ => error
        };
        if (Math.Abs(residual) > 3)
        {
            _alignKey = key;
            int dx = (int)Math.Round(Math.Clamp(residual * 2, -60, 60) * dpi);
            return new NodeCommand("微调对齐视角", _last.Kind, distance, bearing, error, MouseDx: dx)
                { AlignKey = key, AlignError = residual };
        }

        _alignKey = null;
        _tapped = true;
        double axisDistance = Math.Round(distance * Math.Cos(residual * Math.PI / 180), 1);
        int? forwardTap = null;
        if (AdaptiveW && key == 'W' && distance <= AdjustDistance + .5 && _last.Wave is { } origin && !_last.RecoveryOnly && !_last.AlignmentOnly)
        {
            // 短按先验已含起步。保留 1.2 像素余量，单次最多按住 2 秒。
            forwardTap = (int)Math.Clamp(Math.Round((axisDistance - 1.2) * 1000 / TapSpeed), 150, 2000);
            _tapSample = (origin, heading);
            _tapHeld = null;
        }
        return new NodeCommand("波纹微调", _last.Kind, distance, bearing, error, TapKey: key, TapDistance: axisDistance)
            { AlignKey = key, AlignError = residual, ForwardTapMs = forwardTap };
    }

    // 把角度差归一到正负半圈。
    private static double AngleError(double bearing, float heading) => Math.Round((bearing - heading + 540) % 360 - 180, 1);

    // 仅允许同类且位置连续的目标延续追踪。
    private bool Nearby(MapTarget t) => _last != null && (_last.Kind == StandaloneRipple || t.Kind == _last.Kind) &&
                                        Offset(t, _last) <= 20;

    // 已确认目标沿用原有的最大轴向偏移限制。
    private static double Offset(MapTarget a, MapTarget b)
    {
        // 图标宽度随分辨率变化，按图标宽度将相邻帧位移还原到 1080P。
        var icon = b.Width > 0 ? b : a;
        var scale = icon.Width > 0 ? icon.Width / (icon.Kind == Bull ? 20d : 22d) : 1d;
        double dx = a.X - b.X, dy = a.Y - b.Y;
        return Math.Max(Math.Abs(dx), Math.Abs(dy)) / scale;
    }
}
