using System;
using System.Collections.Generic;

namespace BetterGenshinImpact.GameTask.AutoDomain;

/// <summary>
/// 自动秘境「走到石化古树处」阶段的状态机相位。
/// </summary>
internal enum PetrifiedTreeApproachPhase
{
    /// <summary>
    /// 闭环前进与行进间微调阶段。
    /// </summary>
    Approaching,

    /// <summary>
    /// 停步后原地闭环对准古树阶段。
    /// </summary>
    Realigning,

    /// <summary>
    /// 丢失古树后的有界视角扫视重寻阶段。
    /// </summary>
    Reacquiring,

    /// <summary>
    /// 重寻未见古树时的短距离后退，用于脱离贴近遮挡或贴障几何。
    /// </summary>
    ReacquiringBackstep,

    /// <summary>
    /// 失速受阻后的侧向横移绕行阶段。
    /// </summary>
    DodgingStrafe,

    /// <summary>
    /// 横移后的短距前移，用于越过障碍物平面。
    /// </summary>
    DodgingAdvance,

    /// <summary>
    /// 局部绕行或重寻耗尽后的降级直走分段（仅总超时到达时才触发七天神像传送重试）。
    /// </summary>
    FallbackDirectWalk,

    /// <summary>
    /// 累计总耗时达到 60 秒上限，需释放按键并走超时传送重试。
    /// </summary>
    TimedOut
}

/// <summary>
/// 侧向横移方向。
/// </summary>
internal enum StrafeDirection
{
    /// <summary>
    /// 无横移。
    /// </summary>
    None,

    /// <summary>
    /// 向左横移。
    /// </summary>
    Left,

    /// <summary>
    /// 向右横移。
    /// </summary>
    Right
}

/// <summary>
/// 纯坐标表示的古树检测框，避免纯逻辑决策层直接依赖原生图像对象。
/// </summary>
/// <param name="X">矩形左上角 X 坐标（像素）。</param>
/// <param name="Y">矩形左上角 Y 坐标（像素）。</param>
/// <param name="Width">矩形宽度（像素）。</param>
/// <param name="Height">矩形高度（像素）。</param>
internal readonly record struct TreeBounds(int X, int Y, int Width, int Height)
{
    /// <summary>
    /// 是否为有效检测框。
    /// </summary>
    public bool IsValid => Width > 0 && Height > 0;
}

/// <summary>
/// 期望的移动按键状态。保证前、后、左右横移三组按键互斥，并约束冲刺键的使用边界。
/// </summary>
internal readonly record struct MovementInputState
{
    /// <summary>
    /// 全释放的空闲输入状态。
    /// </summary>
    public static readonly MovementInputState Released = new(false, false, false, StrafeDirection.None);

    /// <summary>
    /// 是否按住前进键。
    /// </summary>
    public bool MoveForward { get; }

    /// <summary>
    /// 是否按住冲刺键。
    /// </summary>
    public bool Sprint { get; }

    /// <summary>
    /// 是否按住后退键。
    /// </summary>
    public bool MoveBackward { get; }

    /// <summary>
    /// 侧向横移方向。
    /// </summary>
    public StrafeDirection Strafe { get; }

    /// <summary>
    /// 创建并校验互斥约束后的移动输入状态。
    /// </summary>
    /// <param name="moveForward">是否按住前进键。</param>
    /// <param name="sprint">是否按住冲刺键。</param>
    /// <param name="moveBackward">是否按住后退键。</param>
    /// <param name="strafe">侧向横移方向。</param>
    public MovementInputState(bool moveForward, bool sprint, bool moveBackward, StrafeDirection strafe)
    {
        if (moveForward && moveBackward)
        {
            throw new ArgumentException("前进与后退不能同时处于按下状态。");
        }

        if ((moveForward || moveBackward) && strafe != StrafeDirection.None)
        {
            throw new ArgumentException("前后移动与左右横移不能同时处于按下状态。");
        }

        if (sprint && !moveForward)
        {
            throw new ArgumentException("冲刺键仅允许在向前移动时按下。");
        }

        MoveForward = moveForward;
        Sprint = sprint;
        MoveBackward = moveBackward;
        Strafe = strafe;
    }
}

/// <summary>
/// 单次绕行机动参数。
/// </summary>
/// <param name="StrafeMs">侧向横移持续时间（毫秒）。</param>
/// <param name="AdvanceMs">越障前移持续时间（毫秒）。</param>
internal readonly record struct DodgeStepPlan(int StrafeMs, int AdvanceMs);

/// <summary>
/// 石化古树接近决策器的可配置阈值与时序参数（均为首版待实测标定初值）。
/// </summary>
internal sealed record PetrifiedTreeApproachOptions
{
    /// <summary>
    /// 默认参数实例。
    /// </summary>
    public static readonly PetrifiedTreeApproachOptions Default = new();

    /// <summary>累计总超时上限（毫秒），仅此预算耗尽才触发传送重试。</summary>
    public int TotalTimeoutMs { get; init; } = 60_000;

    /// <summary>每帧优先检测交互键 F 的轮询间隔（毫秒）。</summary>
    public int InteractCheckIntervalMs { get; init; } = 100;

    /// <summary>前进阶段上次古树推理完成后的冷却间隔（毫秒）。</summary>
    public int DetectCooldownMs { get; init; } = 220;

    /// <summary>停步对准与丢树重寻阶段上次古树推理完成后的冷却间隔（毫秒），兼顾收敛速度与低配 CPU 占用。</summary>
    public int RealignDetectCooldownMs { get; init; } = 150;

    /// <summary>退出对准与停止行进微调的中心死区（占全屏宽比例）。</summary>
    public double CenterDeadzoneRatio { get; init; } = 0.05;

    /// <summary>行进中开启微调转向的偏移门槛（与 <see cref="CenterDeadzoneRatio"/> 构成迟滞）。</summary>
    public double InlineSteerEnterRatio { get; init; } = 0.07;

    /// <summary>离开前进态切入停步对准的偏移门槛（占全屏宽比例）。</summary>
    public double StopToRealignRatio { get; init; } = 0.18;

    /// <summary>画面边缘贴边裁切判定边距比例。</summary>
    public double EdgeMarginRatio { get; init; } = 0.003;

    /// <summary>自适应转向初始增益（每 1.0 全屏宽偏移对应的鼠标相对移动像素）。</summary>
    public double InitialSteerGainPx { get; init; } = 140.0;

    /// <summary>自适应增益下限。</summary>
    public double MinSteerGainPx { get; init; } = 20.0;

    /// <summary>自适应增益上限。</summary>
    public double MaxSteerGainPx { get; init; } = 2800.0;

    /// <summary>尚未完成首次有效标定前的单步鼠标位移上限（防止高灵敏度首次即甩出视野）。</summary>
    public int FirstStepMaxDeltaPx { get; init; } = 25;

    /// <summary>完成标定后的常规单步鼠标位移上限。</summary>
    public int MaxSteerDeltaPx { get; init; } = 180;

    /// <summary>用于判定误差有效改善或有效观测的最小归一化偏移变化量。</summary>
    public double MinEffectiveErrorChange { get; init; } = 0.015;

    /// <summary>停步对准时连续无有效改善的最大步数。</summary>
    public int MaxRealignStagnantSteps { get; init; } = 8;

    /// <summary>停步对准时连续无有效改善的最大时长（毫秒）。</summary>
    public int RealignStagnantTimeoutMs { get; init; } = 4_500;

    /// <summary>前进过程中允许的瞬时丢树宽限时长（毫秒）。</summary>
    public int LossGraceMs { get; init; } = 600;

    /// <summary>停步对准过程中允许的短暂丢树宽限时长（毫秒）。</summary>
    public int RealignLossGraceMs { get; init; } = 350;

    /// <summary>构建进展基线窗所需的最小时间跨度（毫秒）。</summary>
    public int BaselineWindowMs { get; init; } = 1_000;

    /// <summary>构建当前进展比较窗所需的最小时间跨度（毫秒）。</summary>
    public int CompareWindowMs { get; init; } = 900;

    /// <summary>基线窗和比较窗各自至少需要包含的有效直线样本数。</summary>
    public int MinWindowSamples { get; init; } = 2;

    /// <summary>比较窗面积中位数相对基线窗的最小增长倍率。</summary>
    public double MinProgressAreaGrowthRatio { get; init; } = 1.15;

    /// <summary>比较窗宽度中位数相对基线窗的最小增长倍率。</summary>
    public double MinProgressWidthGrowthRatio { get; init; } = 1.04;

    /// <summary>冲刺模式下建基线且完成首次比较后，有效直线无进展触发绕行的时长阈值（毫秒）。</summary>
    public int StallWindowSprintMs { get; init; } = 2_500;

    /// <summary>步行模式下建基线且完成首次比较后，有效直线无进展触发绕行的时长阈值（毫秒）。</summary>
    public int StallWindowWalkMs { get; init; } = 3_200;

    /// <summary>行进间连续同侧微调无有效进展触发绕行的累计时长阈值（毫秒）。</summary>
    public int MaxInlineSteerDurationMs { get; init; } = 2_200;

    /// <summary>行进间连续同侧微调无进展触发绕行的次数阈值。</summary>
    public int MaxSameSideSteers { get; init; } = 6;

    /// <summary>上沿裁切期间用于判定宽度进展的时间窗跨度（毫秒）。</summary>
    public int TopClippedWidthWindowMs { get; init; } = 700;

    /// <summary>树框上沿裁切且无宽度进展时触发绕行的时长阈值（毫秒）。</summary>
    public int CloseClippedStallMs { get; init; } = 2_500;

    /// <summary>前进过程中古树进入画面顶部该比例以内时提前主动抬头，避免树冠滑出顶部脱检。</summary>
    public double ApproachingPitchUpTopRatio { get; init; } = 0.10;

    /// <summary>前进过程中古树贴近画面上沿时，单步向上抬升视角的鼠标垂直位移（负值抬头）。</summary>
    public int PitchUpStepDeltaY { get; init; } = -120;

    /// <summary>连续两次向上抬升视角之间的冷却间隔（毫秒）。</summary>
    public int PitchUpCooldownMs { get; init; } = 200;

    /// <summary>单段上沿裁切过程中，触发裁切失速检查前允许连续抬升视角的最大次数。</summary>
    public int MaxPitchUpPerEpisode { get; init; } = 3;

    /// <summary>整轮接近过程中允许累计施加的最大净抬头像素基准预算（防止视角过仰朝向天花板；标定后按灵敏度比例缩放并硬截断）。</summary>
    public int MaxTotalPitchUpPx { get; init; } = 420;

    /// <summary>未完成首次水平标定前，单步向上抬升视角的保守位移上限（像素），防止高灵敏度首步抬过头。</summary>
    public int UncalibratedMaxPitchStepPx { get; init; } = 60;

    /// <summary>从抬头视角回正至水平时，单步允许施加的最大鼠标垂直位移（像素）。</summary>
    public int MaxPitchRestoreStepPx { get; init; } = 350;

    /// <summary>正前方近距或楼梯高位上沿暂失古树时的冲刺模式稳步滑行与重检宽限时长（毫秒）。</summary>
    public int CloseLossCoastMs { get; init; } = 1_800;

    /// <summary>步行模式（WalkToF=true）下近距或楼梯高位暂失古树的滑行宽限时长（毫秒），补偿慢速接近 F 触发距离。</summary>
    public int CloseLossCoastWalkMs { get; init; } = 2_600;

    /// <summary>接近阶段判定单帧可疑跳变误检框的最小水平偏移突变阈值（占全屏宽比例）。</summary>
    public double SpuriousJumpOffsetThreshold { get; init; } = 0.30;

    /// <summary>接近阶段判定单帧可疑跳变误检框的面积骤缩倍率上限（小于等于上次真框该比例时怀疑误检）。</summary>
    public double SpuriousJumpAreaShrinkRatio { get; init; } = 0.50;

    /// <summary>进入近距丢树滑行后触发主动抬头重检的起始延迟（毫秒）。</summary>
    public int CloseLossPitchTriggerMs { get; init; } = 250;

    /// <summary>重寻优先先抬头后横扫的上次见树上沿高度比例阈值。</summary>
    public double ReacquireHighTopThreshold { get; init; } = 0.18;

    /// <summary>重寻优先先抬头的最大上次见树水平偏移比例。</summary>
    public double ReacquireHighTopMaxOffsetRatio { get; init; } = 0.28;

    /// <summary>重寻先抬头阶段的单步鼠标垂直位移（负值抬头）。</summary>
    public int ReacquirePitchUpStepDeltaY { get; init; } = -130;

    /// <summary>重寻未在先抬头阶段抬过时，反向扫视回过中心前后补做抬头的鼠标垂直位移。</summary>
    public int ReacquirePostLocalPitchStepDeltaY { get; init; } = -130;

    /// <summary>单轮重寻先抬头阶段的最大步数。</summary>
    public int ReacquirePitchUpMaxSteps { get; init; } = 2;

    /// <summary>重寻未果即将移动前，对齐回进入重寻初始朝向的角度容差（度）。</summary>
    public double ReacquireReturnToEntryToleranceDeg { get; init; } = 25.0;

    /// <summary>重寻回正至初始朝向的最大修正步数上限。</summary>
    public int ReacquireReturnMaxSteps { get; init; } = 6;

    /// <summary>对准或恢复前进后连续丢失古树判定为前景遮挡并绕行的次数门槛。</summary>
    public int OcclusionPingPongLimit { get; init; } = 2;

    /// <summary>从重寻/对准恢复前进后尚未确认进展即再次丢树的遮挡判定时间窗（毫秒）。</summary>
    public int OcclusionQuickLossWindowMs { get; init; } = 2_500;

    /// <summary>丢树重寻时先向末次见树方向扫视的目标角度（度）。</summary>
    public double ReacquireLocalSweepDeg { get; init; } = 120.0;

    /// <summary>丢树重寻时反向扫视以覆盖完整圆周的目标角度（度）。</summary>
    public double ReacquireFullSweepDeg { get; init; } = 360.0;

    /// <summary>重寻每步期望旋转的角度（度）。</summary>
    public double ReacquireTargetStepDeg { get; init; } = 28.0;

    /// <summary>重寻首次有朝向反馈前的保守初始步长，避免高灵敏度首步扫过半圈。</summary>
    public int ReacquireInitialDeltaPx { get; init; } = 80;

    /// <summary>重寻单步鼠标位移下限。</summary>
    public int ReacquireMinDeltaPx { get; init; } = 40;

    /// <summary>重寻单步鼠标位移上限。</summary>
    public int ReacquireMaxDeltaPx { get; init; } = 400;

    /// <summary>尚无朝向变化样本时的默认重寻步长。</summary>
    public int ReacquireDefaultDeltaPx { get; init; } = 180;

    /// <summary>有朝向反馈时的局部扫视安全步数上限。</summary>
    public int ReacquireLocalMaxSteps { get; init; } = 20;

    /// <summary>有朝向反馈时的反向扫视安全步数上限。</summary>
    public int ReacquireOppositeMaxSteps { get; init; } = 45;

    /// <summary>无朝向反馈兜底模式下的局部扫视步数。</summary>
    public int ReacquireNoAngleLocalMaxSteps { get; init; } = 6;

    /// <summary>无朝向反馈兜底模式下的反向扫视步数。</summary>
    public int ReacquireNoAngleOppositeMaxSteps { get; init; } = 14;

    /// <summary>重寻短后退时长（毫秒）。</summary>
    public int ReacquireBackstepMs { get; init; } = 350;

    /// <summary>局部绕行或重寻耗尽后的降级直走分段时长（毫秒）。</summary>
    public int FallbackDirectWalkMs { get; init; } = 4_000;

    /// <summary>按键释放与新键按下之间、以及按 F 与停键之间的稳定间隔（毫秒）。</summary>
    public int KeyTransitionDelayMs { get; init; } = 30;

    /// <summary>检测到 F 并释放全部移动键后，按下交互键前的等待时长（毫秒）。</summary>
    public int PostReleaseBeforeInteractMs { get; init; } = 40;

    /// <summary>发送鼠标水平转向后的识图等待时长（毫秒）。</summary>
    public int PostMouseMoveSettleMs { get; init; } = 90;

    /// <summary>预设的 4 次绕行序列参数。</summary>
    public IReadOnlyList<DodgeStepPlan> DodgeSequence { get; init; } =
    [
        new DodgeStepPlan(700, 550),
        new DodgeStepPlan(1000, 600),
        new DodgeStepPlan(1200, 650),
        new DodgeStepPlan(1350, 700)
    ];
}

/// <summary>
/// 单步决策输出结果。
/// </summary>
/// <param name="Phase">当前所处相位。</param>
/// <param name="DesiredInput">期望的互斥移动键状态。</param>
/// <param name="MouseDeltaX">本步需要施加的鼠标水平相对移动量。</param>
/// <param name="IsTimedOut">是否已达总超时上限。</param>
/// <param name="TransitionMessage">仅在关键状态迁移时产生的诊断日志；常规帧为 null。</param>
/// <param name="MouseDeltaY">本步需要施加的鼠标垂直相对移动量（负值抬头，正值低头）。</param>
internal readonly record struct ApproachDecision(
    PetrifiedTreeApproachPhase Phase,
    MovementInputState DesiredInput,
    int MouseDeltaX,
    bool IsTimedOut,
    string? TransitionMessage,
    int MouseDeltaY = 0);

/// <summary>
/// 石化古树闭环接近纯逻辑决策器：不接触真实输入、截图、系统时钟或 ONNX 推理，
/// 仅依据外部传入的经过时间、古树框与小地图朝向给出下一步期望动作。
/// </summary>
internal sealed class PetrifiedTreeApproachPlanner
{
    private readonly record struct ProgressSample(TimeSpan Elapsed, double AreaRatio, double WidthRatio);

    private enum ReacquireSubPhase
    {
        PitchUp,
        LocalSweep,
        OppositeSweep,
        ReturnToEntry
    }

    private readonly bool _walkToF;
    private readonly PetrifiedTreeApproachOptions _options;

    private PetrifiedTreeApproachPhase _phase = PetrifiedTreeApproachPhase.Approaching;
    private TimeSpan _phaseStartElapsed = TimeSpan.Zero;
    private TimeSpan? _lastDetectCompletedAt;

    // 末次见树几何记忆、前景遮挡防乒乓与微调迟滞状态
    private bool _hasSeenTree;
    private TreeBounds _lastSeenBox;
    private double _lastSeenOffsetRatio;
    private double _lastSeenTopRatio = 1.0;
    private double _lastSeenAreaRatio;
    private double _lastSeenHeightRatio;
    private bool _lastSeenWasTopClipped;
    private bool _lastSeenWasHorizontalClipped;
    private bool _hasSuspectJump;
    private double _suspectJumpOffsetRatio;
    private double _suspectJumpAreaRatio;
    private bool _isInlineSteering;
    private bool _isBlindCoastSlowWalk;
    private int _occlusionPingPongCount;
    private TimeSpan? _lastRecoveredToApproachingAt;

    // 台阶高低差垂直俯仰调整与预算状态（统一以实际发送的鼠标垂直像素计账）
    private int _actualPitchUpAppliedPx;
    private bool _pendingPitchRestoreToHorizon;
    private int _pitchUpAttemptsInTopClipEpisode;
    private int _lastAppliedPitchDy;
    private TimeSpan? _lastPitchUpAt;

    // 自适应转向增益估算状态
    private double _estimatedGainPx;
    private bool _hasCalibratedGain;
    private int _probeStepCount;
    private bool _hasPendingSteerFeedback;
    private int _pendingSteerDx;
    private double _pendingSteerOffsetRatio;
    private int _lastAppliedDx;

    // Realigning 停步收敛与无改善统计
    private double _bestAbsOffsetInRealign;
    private int _realignStagnantSteps;
    private TimeSpan _realignStagnantDuration = TimeSpan.Zero;
    private TimeSpan? _lastRealignSampleAt;
    private TimeSpan? _realignLostSince;

    // Approaching 丢树与无污染进展/失速窗口状态
    private TimeSpan? _lostSince;
    private bool _closeCoastCandidateOnLoss;
    private int _closeCoastPitchCount;
    private bool _closeCoastLogged;
    private readonly List<ProgressSample> _baselineSamples = [];
    private readonly List<ProgressSample> _compareSamples = [];
    private bool _baselineReady;
    private bool _hasComparedWindow;
    private double _baselineMedianArea;
    private double _baselineMedianWidth;
    private TimeSpan _straightStallElapsed = TimeSpan.Zero;
    private TimeSpan? _lastStraightSampleAt;
    private TimeSpan _inlineSteerNoProgressElapsed = TimeSpan.Zero;
    private TimeSpan? _lastInlineSteerSampleAt;
    private double _bestAbsOffsetInInlineSteer;
    private bool _hasInlineSteerBaseline;
    private int _sameSideSteerCount;
    private int _lastSteerSign;
    private readonly List<ProgressSample> _topClippedWidthSamples = [];
    private bool _topClippedBaselineReady;
    private double _topClippedBaselineWidth;
    private TimeSpan _topClippedNoProgressElapsed = TimeSpan.Zero;
    private TimeSpan? _lastTopClippedSampleAt;

    // Reacquiring 角度覆盖与先抬头状态
    private ReacquireSubPhase _reacquireSubPhase;
    private int _reacquirePitchUpSteps;
    private int _reacquirePitchUpAppliedPxInCycle;
    private bool _reacquireOppositeCrossedPitchDone;
    private bool _reacquireSuppressBackstep;
    private float? _reacquireEntryAngleDeg;
    private int _reacquireReturnSteps;
    private bool _reacquireReturnFailedLogged;
    private int _reacquireSweepSign = 1;
    private double _reacquireLocalAccumDeg;
    private double _reacquireOppositeAccumDeg;
    private int _reacquireLocalSteps;
    private int _reacquireOppositeSteps;
    private float? _reacquireLastAngleDeg;
    private double? _reacquireDegPerPx;
    private int _reacquireLowAngleProbeCount;
    private int _reacquireLastAppliedDx;
    private bool _reacquireBackstepDoneInCycle;

    // 绕行状态
    private int _dodgeAttemptIndex;
    private StrafeDirection _firstDodgeDirection = StrafeDirection.Right;
    private StrafeDirection _activeDodgeDirection = StrafeDirection.Right;
    private DodgeStepPlan _activeDodgePlan;

    /// <summary>
    /// 初始化石化古树接近状态机。
    /// </summary>
    /// <param name="walkToF">是否步行接近（true 步行、false 冲刺）。</param>
    /// <param name="initialSteerGainOverridePx">可选的初始转向增益覆盖值（例如 WebSdk 按 DPI 放大后的初值）。</param>
    /// <param name="options">参数选项；为空时使用默认值。</param>
    public PetrifiedTreeApproachPlanner(
        bool walkToF,
        double? initialSteerGainOverridePx = null,
        PetrifiedTreeApproachOptions? options = null)
    {
        _walkToF = walkToF;
        _options = options ?? PetrifiedTreeApproachOptions.Default;
        var initialGain = initialSteerGainOverridePx ?? _options.InitialSteerGainPx;
        _estimatedGainPx = Math.Clamp(initialGain, _options.MinSteerGainPx, _options.MaxSteerGainPx);
    }

    /// <summary>
    /// 当前所处状态相位。
    /// </summary>
    public PetrifiedTreeApproachPhase Phase => _phase;

    /// <summary>
    /// 当前自适应转向增益估值（供诊断或单元测试观测）。
    /// </summary>
    internal double EstimatedSteerGainPx => _estimatedGainPx;

    /// <summary>
    /// 当前已启动过的绕行次数（供测试与状态观察）。
    /// </summary>
    internal int DodgeAttemptIndex => _dodgeAttemptIndex;

    /// <summary>
    /// 当前已累计施加的实际净抬头像素（供测试与诊断核验）。
    /// </summary>
    internal int ActualPitchUpAppliedPx => _actualPitchUpAppliedPx;

    /// <summary>
    /// 当前灵敏度状态下的最大实际净抬头像素硬上限（供测试与诊断核验）。
    /// </summary>
    internal int EffectiveMaxTotalPitchUpPx => GetEffectiveMaxTotalPitchUpPx();

    /// <summary>
    /// 计算本帧是否应执行耗时较高的古树推理检测。
    /// </summary>
    /// <param name="elapsed">自本轮接近启动以来的累计耗时。</param>
    public bool ShouldRunTreeDetection(TimeSpan elapsed)
    {
        if (elapsed.TotalMilliseconds >= _options.TotalTimeoutMs || _phase == PetrifiedTreeApproachPhase.TimedOut)
        {
            return false;
        }

        return _phase switch
        {
            PetrifiedTreeApproachPhase.Approaching =>
                _lastDetectCompletedAt == null ||
                (elapsed - _lastDetectCompletedAt.Value).TotalMilliseconds >= _options.DetectCooldownMs,
            PetrifiedTreeApproachPhase.Realigning or PetrifiedTreeApproachPhase.Reacquiring =>
                _lastDetectCompletedAt == null ||
                (elapsed - _lastDetectCompletedAt.Value).TotalMilliseconds >= _options.RealignDetectCooldownMs,
            PetrifiedTreeApproachPhase.FallbackDirectWalk =>
                (elapsed - _phaseStartElapsed).TotalMilliseconds >= _options.FallbackDirectWalkMs,
            _ => false
        };
    }

    /// <summary>
    /// 在处于重寻视角相位时判断是否需要采集小地图朝向。
    /// </summary>
    public bool ShouldReadCameraAngle() => _phase == PetrifiedTreeApproachPhase.Reacquiring;

    /// <summary>
    /// 在未执行古树推理的帧上推进定时状态（总超时、绕行分段、短后退与冷却直走）。
    /// 绝不将跳过推理误计为“丢树”。
    /// </summary>
    /// <param name="elapsed">当前累计耗时。</param>
    public ApproachDecision AdvanceWithoutDetection(TimeSpan elapsed)
    {
        if (CheckAndEnterTimeout(elapsed, out var timeoutDecision))
        {
            return timeoutDecision;
        }

        switch (_phase)
        {
            case PetrifiedTreeApproachPhase.DodgingStrafe:
                if ((elapsed - _phaseStartElapsed).TotalMilliseconds >= _activeDodgePlan.StrafeMs)
                {
                    SetPhase(PetrifiedTreeApproachPhase.DodgingAdvance, elapsed);
                }
                break;

            case PetrifiedTreeApproachPhase.DodgingAdvance:
                if ((elapsed - _phaseStartElapsed).TotalMilliseconds >= _activeDodgePlan.AdvanceMs)
                {
                    EnterRealigningFromRecovery(elapsed);
                    return BuildDecision(0, "自动秘境：绕行越障结束，重新检测并对齐古树");
                }
                break;

            case PetrifiedTreeApproachPhase.ReacquiringBackstep:
                if ((elapsed - _phaseStartElapsed).TotalMilliseconds >= _options.ReacquireBackstepMs)
                {
                    EnterReacquiringPostBackstep(elapsed);
                    return BuildDecision(0, null);
                }

                // 若上一轮回正未在一帧内归零，后退期间继续分步回正至水平
                var backstepRestoreDy = ContinuePitchRestoreIfPending();
                return BuildDecision(0, null, backstepRestoreDy);

            case PetrifiedTreeApproachPhase.FallbackDirectWalk:
                // 降级直走期间继续分步回正剩余抬头量，确保实际残差严格归零
                var fallbackRestoreDy = ContinuePitchRestoreIfPending();
                return BuildDecision(0, null, fallbackRestoreDy);
        }

        return BuildDecision(0, null);
    }

    /// <summary>
    /// 在实际执行过古树检测的帧上推进闭环状态机。
    /// </summary>
    /// <param name="elapsed">本帧古树推理完成时的累计耗时。</param>
    /// <param name="treeRect">检测到的古树框；未检测到传 null。</param>
    /// <param name="frameWidth">当前截图区域宽度。</param>
    /// <param name="frameHeight">当前截图区域高度。</param>
    /// <param name="cameraAngleDeg">可选的小地图相机朝向角度 [0, 360)。</param>
    public ApproachDecision AdvanceWithDetection(
        TimeSpan elapsed,
        TreeBounds? treeRect,
        int frameWidth,
        int frameHeight,
        float? cameraAngleDeg = null)
    {
        if (frameWidth <= 0 || frameHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(frameWidth), "画面尺寸必须为正整数。");
        }

        _lastDetectCompletedAt = elapsed;

        if (CheckAndEnterTimeout(elapsed, out var timeoutDecision))
        {
            return timeoutDecision;
        }

        var validTree = treeRect is { IsValid: true } box ? box : (TreeBounds?)null;

        return _phase switch
        {
            PetrifiedTreeApproachPhase.Approaching => HandleApproaching(elapsed, validTree, frameWidth, frameHeight),
            PetrifiedTreeApproachPhase.Realigning => HandleRealigning(elapsed, validTree, frameWidth, frameHeight),
            PetrifiedTreeApproachPhase.Reacquiring => HandleReacquiring(elapsed, validTree, frameWidth, frameHeight, cameraAngleDeg),
            PetrifiedTreeApproachPhase.FallbackDirectWalk => HandleFallbackDirectWalkEvaluation(elapsed, validTree, frameWidth, frameHeight, cameraAngleDeg),
            _ => AdvanceWithoutDetection(elapsed)
        };
    }

    private ApproachDecision HandleApproaching(TimeSpan elapsed, TreeBounds? tree, int frameWidth, int frameHeight)
    {
        if (tree is not { } box)
        {
            ClearSuspectJump();
            return HandleApproachingMissingTree(elapsed);
        }

        var geom = AnalyzeGeometry(box, frameWidth, frameHeight);
        // 防护近距正对古树时 YOLO 偶发闪出单帧边缘小假框：不立刻覆写记忆或急刹猛转，待连续两帧位置/面积一致再采信
        if (IsSpuriousJumpCandidate(in geom))
        {
            if (IsConsistentWithSuspectJump(in geom))
            {
                ClearSuspectJump();
            }
            else
            {
                _hasSuspectJump = true;
                _suspectJumpOffsetRatio = geom.OffsetRatio;
                _suspectJumpAreaRatio = geom.AreaRatio;
                var coastDecision = HandleApproachingMissingTree(elapsed);
                return coastDecision.TransitionMessage is null
                    ? coastDecision with
                    {
                        TransitionMessage = $"自动秘境：忽略单帧突变可疑古树框（候选=({box.X},{box.Y},{box.Width}x{box.Height}), 偏移={geom.OffsetRatio:+0.00;-0.00;0.00}, 面积={geom.AreaRatio:0.000}），沿原方向稳步重检"
                    }
                    : coastDecision;
            }
        }
        else
        {
            ClearSuspectJump();
        }

        _lostSince = null;
        _isBlindCoastSlowWalk = false;
        _closeCoastCandidateOnLoss = false;
        UpdateAdaptiveGainIfPending(geom.OffsetRatio, geom.IsHorizontalClipped);
        RecordLastSeenGeometry(box, in geom);

        // 1. 单侧左右贴边或超大幅偏移：先停步闭环对准，避免继续盲跑偏出视野
        if (geom.IsHorizontalClipped || Math.Abs(geom.OffsetRatio) > _options.StopToRealignRatio)
        {
            var effectiveOffset = ResolveEffectiveOffset(geom);
            EnterRealigning(elapsed, Math.Abs(geom.OffsetRatio));
            var dx = ComputeSteerDeltaX(effectiveOffset);
            RecordPendingSteer(dx, geom.OffsetRatio, geom.IsHorizontalClipped);
            return BuildDecision(dx, $"自动秘境：古树偏离中心或贴近边缘，停步重新对准（{FormatLastSeenSummary()}）");
        }

        // 2. 行进间微调迟滞判断（进入 0.07、退出 0.05）
        if (_isInlineSteering)
        {
            if (Math.Abs(geom.OffsetRatio) <= _options.CenterDeadzoneRatio)
            {
                _isInlineSteering = false;
                ClearInlineSteerProgress();
            }
        }
        else if (Math.Abs(geom.OffsetRatio) > _options.InlineSteerEnterRatio)
        {
            _isInlineSteering = true;
            ClearInlineSteerProgress();
        }

        if (_isInlineSteering)
        {
            // 转向帧严禁污染直线进展窗，也不重置直线失速计时
            _lastStraightSampleAt = null;
            ResetTopClippedWidthSamples();
            if (!geom.IsTopClipped && geom.TopRatio > _options.ApproachingPitchUpTopRatio)
            {
                _pitchUpAttemptsInTopClipEpisode = 0;
            }
            _compareSamples.Clear();

            var dx = ComputeSteerDeltaX(geom.OffsetRatio);
            var steerSign = Math.Sign(dx);
            var currentAbsOffset = Math.Abs(geom.OffsetRatio);

            // 以微调期间的历史最佳绝对偏移判断进展：累计改善达标即清零无进展计时与同侧计数，避免低灵敏度正常收敛误触发绕行
            if (!_hasInlineSteerBaseline ||
                currentAbsOffset <= _bestAbsOffsetInInlineSteer - _options.MinEffectiveErrorChange)
            {
                _hasInlineSteerBaseline = true;
                _bestAbsOffsetInInlineSteer = currentAbsOffset;
                _inlineSteerNoProgressElapsed = TimeSpan.Zero;
                _sameSideSteerCount = steerSign == 0 ? 0 : 1;
                _lastSteerSign = steerSign;
            }
            else
            {
                if (_lastInlineSteerSampleAt != null)
                {
                    _inlineSteerNoProgressElapsed += elapsed - _lastInlineSteerSampleAt.Value;
                }

                if (steerSign != 0 && steerSign == _lastSteerSign)
                {
                    _sameSideSteerCount++;
                }
                else
                {
                    _sameSideSteerCount = steerSign == 0 ? 0 : 1;
                    _lastSteerSign = steerSign;
                }
            }
            _lastInlineSteerSampleAt = elapsed;

            if (_inlineSteerNoProgressElapsed.TotalMilliseconds >= _options.MaxInlineSteerDurationMs ||
                _sameSideSteerCount >= _options.MaxSameSideSteers)
            {
                ClearPendingSteerFeedback();
                _lastAppliedDx = 0;
                _lastAppliedPitchDy = 0;
                return EnterNextDodgeOrFallback(elapsed);
            }

            // 行进微调期间若靠近上沿或裁切，同步轻幅抬头避免爬楼梯时树冠滑出画面顶部
            var inlineDy = 0;
            if ((geom.IsTopClipped || geom.TopRatio <= _options.ApproachingPitchUpTopRatio) &&
                !geom.IsHorizontalClipped &&
                _pitchUpAttemptsInTopClipEpisode < _options.MaxPitchUpPerEpisode &&
                CanApplyPitchUp() &&
                CanSatisfyPitchCooldown(elapsed))
            {
                inlineDy = ApplyPitchUpAndComputeDeltaY(elapsed, _options.PitchUpStepDeltaY);
                _pitchUpAttemptsInTopClipEpisode++;
            }

            _lastAppliedPitchDy = inlineDy;
            RecordPendingSteer(dx, geom.OffsetRatio, geom.IsHorizontalClipped);
            return BuildDecision(dx, null, inlineDy);
        }

        // 3. 直线前进（本帧无转向输入）
        var prevHadSteer = _lastAppliedDx != 0;
        var prevHadPitch = _lastAppliedPitchDy != 0;
        _lastAppliedDx = 0;
        _lastAppliedPitchDy = 0;
        _lastInlineSteerSampleAt = null;

        // 上一帧刚发过转向，本帧仍受转向投影变化影响，等待下一纯粹直线帧再采样
        if (prevHadSteer)
        {
            _lastStraightSampleAt = null;
            if (!geom.IsTopClipped && geom.TopRatio > _options.ApproachingPitchUpTopRatio)
            {
                ResetTopClippedTracking();
            }
            return BuildDecision(0, null);
        }

        // 仅上沿裁切（近距离或上楼梯台阶高低差导致树冠顶出上沿）：先边走边抬头将树冠压回画面，抬升用尽再看宽度进展
        if (geom.IsTopClipped && !geom.IsHorizontalClipped)
        {
            _lastStraightSampleAt = null;
            if (_pitchUpAttemptsInTopClipEpisode < _options.MaxPitchUpPerEpisode && CanApplyPitchUp())
            {
                if (CanSatisfyPitchCooldown(elapsed))
                {
                    var dy = ApplyPitchUpAndComputeDeltaY(elapsed, _options.PitchUpStepDeltaY);
                    _lastAppliedPitchDy = dy;
                    _pitchUpAttemptsInTopClipEpisode++;
                    return BuildDecision(
                        0,
                        _pitchUpAttemptsInTopClipEpisode == 1 ? $"自动秘境：古树贴近画面上沿，边走边向上调整视角（{FormatLastSeenSummary()}）" : null,
                        dy);
                }

                return BuildDecision(0, null);
            }

            if (!geom.IsLeftClipped && !geom.IsRightClipped)
            {
                if (EvaluateUnclippedWidthStall(elapsed, in geom))
                {
                    return EnterNextDodgeOrFallback(elapsed);
                }
            }
            else
            {
                // 树宽已铺满左右边缘，仅在迟迟不出 F 时按裁切上限脱困
                if (_lastTopClippedSampleAt != null)
                {
                    _topClippedNoProgressElapsed += elapsed - _lastTopClippedSampleAt.Value;
                }
                _lastTopClippedSampleAt = elapsed;

                if (_topClippedNoProgressElapsed.TotalMilliseconds >= _options.CloseClippedStallMs)
                {
                    return EnterNextDodgeOrFallback(elapsed);
                }
            }

            return BuildDecision(0, null);
        }

        // 未触及上沿硬裁切且非仅底边裁切时才重置宽度进展窗，避免清空仅底边贴边帧的宽度样本
        if (!geom.IsBottomClipped || geom.IsHorizontalClipped)
        {
            ResetTopClippedWidthSamples();
        }
        // 已进入画面顶部 10% 区域：提前主动抬头压回树冠，防楼梯爬升途中突然脱检
        if (geom.TopRatio <= _options.ApproachingPitchUpTopRatio &&
            !geom.IsHorizontalClipped &&
            _pitchUpAttemptsInTopClipEpisode < _options.MaxPitchUpPerEpisode &&
            CanApplyPitchUp() &&
            CanSatisfyPitchCooldown(elapsed))
        {
            _lastStraightSampleAt = null;
            var dy = ApplyPitchUpAndComputeDeltaY(elapsed, _options.PitchUpStepDeltaY);
            _lastAppliedPitchDy = dy;
            _pitchUpAttemptsInTopClipEpisode++;
            return BuildDecision(
                0,
                _pitchUpAttemptsInTopClipEpisode == 1 ? $"自动秘境：古树进入画面上部视野，提前边走边抬头稳住追踪（{FormatLastSeenSummary()}）" : null,
                dy);
        }

        if (geom.TopRatio > _options.ApproachingPitchUpTopRatio)
        {
            _pitchUpAttemptsInTopClipEpisode = 0;
        }

        if (prevHadPitch)
        {
            _lastStraightSampleAt = null;
            return BuildDecision(0, null);
        }

        // 仅底部贴边且未单侧水平贴边：面积受底边裁切不可靠，复用宽度进展窗检查失速（双侧满宽时亦作为兜底脱困）
        if (geom.IsBottomClipped && !geom.IsHorizontalClipped)
        {
            _lastStraightSampleAt = null;
            return EvaluateUnclippedWidthStall(elapsed, in geom)
                ? EnterNextDodgeOrFallback(elapsed)
                : BuildDecision(0, null);
        }

        // 其它边缘裁切帧不写入进展样本
        if (geom.IsAnyEdgeClipped)
        {
            _lastStraightSampleAt = null;
            return BuildDecision(0, null);
        }

        // 4. 无污染双滑动窗进展评估
        var sample = new ProgressSample(elapsed, geom.AreaRatio, geom.WidthRatio);
        if (!_baselineReady)
        {
            // 热身建基线期间绝不累计失速时间
            _baselineSamples.Add(sample);
            var spanMs = (_baselineSamples[^1].Elapsed - _baselineSamples[0].Elapsed).TotalMilliseconds;
            if (_baselineSamples.Count >= _options.MinWindowSamples && spanMs >= _options.BaselineWindowMs)
            {
                _baselineMedianArea = ComputeMedian(_baselineSamples, static s => s.AreaRatio);
                _baselineMedianWidth = ComputeMedian(_baselineSamples, static s => s.WidthRatio);
                _baselineReady = true;
                _straightStallElapsed = TimeSpan.Zero;
                _lastStraightSampleAt = elapsed;
            }

            return BuildDecision(0, null);
        }

        if (_lastStraightSampleAt != null)
        {
            _straightStallElapsed += elapsed - _lastStraightSampleAt.Value;
        }
        _lastStraightSampleAt = elapsed;

        _compareSamples.Add(sample);
        var compareSpanMs = (_compareSamples[^1].Elapsed - _compareSamples[0].Elapsed).TotalMilliseconds;
        if (_compareSamples.Count >= _options.MinWindowSamples && compareSpanMs >= _options.CompareWindowMs)
        {
            var currMedianArea = ComputeMedian(_compareSamples, static s => s.AreaRatio);
            var currMedianWidth = ComputeMedian(_compareSamples, static s => s.WidthRatio);
            _hasComparedWindow = true;

            if (currMedianArea >= _baselineMedianArea * _options.MinProgressAreaGrowthRatio &&
                currMedianWidth >= _baselineMedianWidth * _options.MinProgressWidthGrowthRatio)
            {
                // 确认真实前进进展：向前滚动基线并清零全部无进展与遮挡乒乓计时
                _baselineMedianArea = currMedianArea;
                _baselineMedianWidth = currMedianWidth;
                _straightStallElapsed = TimeSpan.Zero;
                _inlineSteerNoProgressElapsed = TimeSpan.Zero;
                _sameSideSteerCount = 0;
                _lastSteerSign = 0;
                _occlusionPingPongCount = 0;
                _lastRecoveredToApproachingAt = null;
                ResetTopClippedTracking();
            }

            _compareSamples.Clear();
        }

        var stallLimitMs = _walkToF ? _options.StallWindowWalkMs : _options.StallWindowSprintMs;
        if (_hasComparedWindow && _straightStallElapsed.TotalMilliseconds >= stallLimitMs)
        {
            return EnterNextDodgeOrFallback(elapsed);
        }

        return BuildDecision(0, null);
    }

    private ApproachDecision HandleRealigning(TimeSpan elapsed, TreeBounds? tree, int frameWidth, int frameHeight)
    {
        if (tree is not { } box)
        {
            ClearPendingSteerFeedback();
            _lastAppliedDx = 0;
            _lastRealignSampleAt = null;
            _realignLostSince ??= elapsed;

            if ((elapsed - _realignLostSince.Value).TotalMilliseconds >= _options.RealignLossGraceMs)
            {
                // 停步对准期间反复丢树，通常是钥匙柱/实体前景遮挡视线，直接侧向绕行避免原地旋转乒乓
                _occlusionPingPongCount++;
                if (_occlusionPingPongCount >= _options.OcclusionPingPongLimit)
                {
                    return EnterNextDodgeOrFallback(elapsed, "古树在对准过程中反复丢失（疑似前景遮挡）");
                }

                EnterReacquiring(elapsed, cameraAngleDeg: null, suppressBackstep: IsCloseOrElevatedCoastCandidate());
                return BuildDecision(0, $"自动秘境：对准过程中丢失古树，开始有界重寻视角（{FormatLastSeenSummary()}）");
            }

            return BuildDecision(0, null);
        }

        _realignLostSince = null;
        var geom = AnalyzeGeometry(box, frameWidth, frameHeight);
        UpdateAdaptiveGainIfPending(geom.OffsetRatio, geom.IsHorizontalClipped);
        RecordLastSeenGeometry(box, in geom);
        if (!geom.IsTopClipped && geom.TopRatio > _options.ApproachingPitchUpTopRatio)
        {
            _pitchUpAttemptsInTopClipEpisode = 0;
        }

        // 仅当未左右贴边且已落入中心死区时，才切回 Approaching 并重置进展窗
        if (!geom.IsHorizontalClipped && Math.Abs(geom.OffsetRatio) <= _options.CenterDeadzoneRatio)
        {
            ClearPendingSteerFeedback();
            _lastAppliedDx = 0;
            EnterApproachingFreshSegment(elapsed, fromRecovery: true);
            return BuildDecision(0, $"自动秘境：已重新对准石化古树，继续前往（{FormatLastSeenSummary()}）");
        }

        // 统计连续无改善步数与无改善时长（只要改善 >= 0.015 即同时清零，不因总时长熔断低灵敏度正常收敛）
        var currentAbsOffset = geom.IsHorizontalClipped ? 0.5 : Math.Abs(geom.OffsetRatio);
        if (currentAbsOffset <= _bestAbsOffsetInRealign - _options.MinEffectiveErrorChange)
        {
            _bestAbsOffsetInRealign = currentAbsOffset;
            _realignStagnantSteps = 0;
            _realignStagnantDuration = TimeSpan.Zero;
        }
        else
        {
            _realignStagnantSteps++;
            if (_lastRealignSampleAt != null)
            {
                _realignStagnantDuration += elapsed - _lastRealignSampleAt.Value;
            }
        }
        _lastRealignSampleAt = elapsed;

        if (_realignStagnantSteps >= _options.MaxRealignStagnantSteps ||
            _realignStagnantDuration.TotalMilliseconds >= _options.RealignStagnantTimeoutMs)
        {
            ClearPendingSteerFeedback();
            _lastAppliedDx = 0;
            return EnterNextDodgeOrFallback(elapsed);
        }

        var effectiveOffset = ResolveEffectiveOffset(geom);
        var dx = ComputeSteerDeltaX(effectiveOffset);
        var realignDy = 0;
        if ((geom.IsTopClipped || geom.TopRatio <= _options.ApproachingPitchUpTopRatio) &&
            !geom.IsHorizontalClipped &&
            Math.Abs(geom.OffsetRatio) <= 0.35 &&
            _pitchUpAttemptsInTopClipEpisode < _options.MaxPitchUpPerEpisode &&
            CanApplyPitchUp() &&
            CanSatisfyPitchCooldown(elapsed))
        {
            realignDy = ApplyPitchUpAndComputeDeltaY(elapsed, _options.PitchUpStepDeltaY);
            _pitchUpAttemptsInTopClipEpisode++;
        }

        RecordPendingSteer(dx, geom.OffsetRatio, geom.IsHorizontalClipped);
        return BuildDecision(dx, null, realignDy);
    }

    private ApproachDecision HandleReacquiring(
        TimeSpan elapsed,
        TreeBounds? tree,
        int frameWidth,
        int frameHeight,
        float? cameraAngleDeg)
    {
        // 找回古树：取消尚未完成的俯仰回正，保留真实已施加抬头账目以免后续失真
        if (tree is { } box)
        {
            _pendingPitchRestoreToHorizon = false;
            var geom = AnalyzeGeometry(box, frameWidth, frameHeight);
            RecordLastSeenGeometry(box, in geom);
            ClearPendingSteerFeedback();
            _lastAppliedDx = 0;

            // 明确跳转规则：未左右贴边且在中心死区内直接 Approaching，否则进 Realigning
            if (!geom.IsHorizontalClipped && Math.Abs(geom.OffsetRatio) <= _options.CenterDeadzoneRatio)
            {
                EnterApproachingFreshSegment(elapsed, fromRecovery: true);
                return BuildDecision(0, $"自动秘境：重寻已找到石化古树并居中，继续前往（{FormatLastSeenSummary()}）");
            }

            EnterRealigning(elapsed, geom.IsHorizontalClipped ? 0.5 : Math.Abs(geom.OffsetRatio));
            var realignDx = ComputeSteerDeltaX(ResolveEffectiveOffset(geom));
            RecordPendingSteer(realignDx, geom.OffsetRatio, geom.IsHorizontalClipped);
            return BuildDecision(realignDx, $"自动秘境：重寻已找到石化古树，停步精确对准（{FormatLastSeenSummary()}）");
        }

        // 若上一轮降级/回正尚有剩余抬头量未归零，先在本帧无水平动作时清零，避免新旧俯仰账目叠加
        var pendingRestoreDy = ContinuePitchRestoreIfPending();
        if (pendingRestoreDy > 0)
        {
            _reacquireLastAppliedDx = 0;
            if (cameraAngleDeg is { } restoreAngle)
            {
                _reacquireEntryAngleDeg ??= restoreAngle;
                _reacquireLastAngleDeg = restoreAngle;
            }

            return BuildDecision(0, null, pendingRestoreDy);
        }

        // 优先处理贴近上沿丢失的台阶高低差场景：先向上抬升视角，避免在树冠下方空转 360 度
        if (_reacquireSubPhase == ReacquireSubPhase.PitchUp)
        {
            if (cameraAngleDeg is { } angleBeforeSweep)
            {
                _reacquireEntryAngleDeg ??= angleBeforeSweep;
                _reacquireLastAngleDeg = angleBeforeSweep;
            }

            if (_reacquirePitchUpSteps < _options.ReacquirePitchUpMaxSteps && CanApplyPitchUp())
            {
                var dy = ApplyPitchUpAndComputeDeltaY(elapsed, _options.ReacquirePitchUpStepDeltaY);
                _reacquirePitchUpSteps++;
                _reacquirePitchUpAppliedPxInCycle += Math.Abs(dy);
                _reacquireLastAppliedDx = 0;
                return BuildDecision(
                    0,
                    _reacquirePitchUpSteps == 1 ? $"自动秘境：古树靠近画面上沿后丢失，先向上抬升视角重寻（{FormatLastSeenSummary()}）" : null,
                    dy);
            }

            _reacquireSubPhase = ReacquireSubPhase.LocalSweep;
            _reacquireLastAppliedDx = 0;
        }

        // 未找到古树：累计本轮小地图朝向已覆盖角度，并动态估算每像素转向角度
        if (cameraAngleDeg is { } currAngle)
        {
            _reacquireEntryAngleDeg ??= currAngle;
            if (_reacquireLastAngleDeg is { } prevAngle && _reacquireLastAppliedDx != 0)
            {
                var signedDelta = NormalizeAngleDelta(currAngle - prevAngle);
                var expectedSign = Math.Sign(_reacquireLastAppliedDx);
                var progressDeg = Math.Max(0.0, signedDelta * expectedSign);

                if (_reacquireSubPhase == ReacquireSubPhase.LocalSweep)
                {
                    _reacquireLocalAccumDeg += progressDeg;
                }
                else if (_reacquireSubPhase == ReacquireSubPhase.OppositeSweep)
                {
                    _reacquireOppositeAccumDeg += progressDeg;
                }

                var absDelta = Math.Abs(signedDelta);
                if (absDelta >= 2.0)
                {
                    var sampleDegPerPx = absDelta / Math.Abs(_reacquireLastAppliedDx);
                    _reacquireDegPerPx = _reacquireDegPerPx is { } prevRate
                        ? 0.5 * sampleDegPerPx + 0.5 * prevRate
                        : sampleDegPerPx;
                    _reacquireLowAngleProbeCount = 0;
                }
                else
                {
                    _reacquireLowAngleProbeCount++;
                }
            }

            _reacquireLastAngleDeg = currAngle;
        }

        var hasAngle = _reacquireLastAngleDeg.HasValue;
        if (_reacquireSubPhase == ReacquireSubPhase.LocalSweep)
        {
            var localStepLimit = hasAngle ? _options.ReacquireLocalMaxSteps : _options.ReacquireNoAngleLocalMaxSteps;
            var localDone = (hasAngle && _reacquireLocalAccumDeg >= _options.ReacquireLocalSweepDeg) ||
                            _reacquireLocalSteps >= localStepLimit;

            if (localDone)
            {
                _reacquireSubPhase = ReacquireSubPhase.OppositeSweep;
                _reacquireOppositeAccumDeg = 0;
                _reacquireOppositeSteps = 0;
                _reacquireOppositeCrossedPitchDone = _reacquirePitchUpSteps > 0;
            }
            else
            {
                var dx = _reacquireSweepSign * ComputeReacquireStepDeltaPx(hasAngle);
                _reacquireLocalSteps++;
                _reacquireLastAppliedDx = dx;
                return BuildDecision(dx, null);
            }
        }

        var oppositeStepLimit = hasAngle ? _options.ReacquireOppositeMaxSteps : _options.ReacquireNoAngleOppositeMaxSteps;
        if (_reacquireSubPhase == ReacquireSubPhase.OppositeSweep)
        {
            // 若进入重寻时未事先抬头，则在反向扫视回到正前方附近时补做一次抬头，兼顾中低仰角进楼梯丢树
            var crossedCenterFront = hasAngle
                ? _reacquireOppositeAccumDeg >= _options.ReacquireLocalSweepDeg * 0.8
                : _reacquireOppositeSteps >= Math.Max(2, oppositeStepLimit / 3);
            if (!_reacquireOppositeCrossedPitchDone && crossedCenterFront && CanApplyPitchUp())
            {
                _reacquireOppositeCrossedPitchDone = true;
                var postLocalDy = ApplyPitchUpAndComputeDeltaY(elapsed, _options.ReacquirePostLocalPitchStepDeltaY);
                _reacquirePitchUpAppliedPxInCycle += Math.Abs(postLocalDy);
                _reacquireLastAppliedDx = 0;
                return BuildDecision(0, "自动秘境：水平前向扫视未见古树，补做抬升视角并继续扫视", postLocalDy);
            }

            var oppositeDone = (hasAngle && _reacquireOppositeAccumDeg >= _options.ReacquireFullSweepDeg) ||
                               _reacquireOppositeSteps >= oppositeStepLimit;

            if (!oppositeDone)
            {
                var dx = -_reacquireSweepSign * ComputeReacquireStepDeltaPx(hasAngle);
                _reacquireOppositeSteps++;
                _reacquireLastAppliedDx = dx;
                return BuildDecision(dx, null);
            }

            _reacquireSubPhase = ReacquireSubPhase.ReturnToEntry;
            _reacquireReturnSteps = 0;
            _reacquireReturnFailedLogged = false;
            _reacquireLastAppliedDx = 0;
        }

        // 在任何后退/降级前先转回进入重寻时的初始树向（防止结束扫视后在楼梯侧面偏转 120° 掉下去）
        if (_reacquireSubPhase == ReacquireSubPhase.ReturnToEntry)
        {
            if (cameraAngleDeg is { } returnCurr && _reacquireEntryAngleDeg is { } returnEntry)
            {
                var diffToEntry = NormalizeAngleDelta(returnEntry - returnCurr);
                if (Math.Abs(diffToEntry) > _options.ReacquireReturnToEntryToleranceDeg)
                {
                    if (_reacquireReturnSteps < _options.ReacquireReturnMaxSteps)
                    {
                        var rawMag = _reacquireDegPerPx is { } dpp && dpp > 0.01
                            ? (int)Math.Round(Math.Abs(diffToEntry) / dpp)
                            : _options.ReacquireDefaultDeltaPx;
                        var mag = Math.Clamp(rawMag, _options.ReacquireMinDeltaPx, _options.ReacquireMaxDeltaPx);
                        var returnDx = Math.Sign(diffToEntry) * mag;
                        _reacquireReturnSteps++;
                        _reacquireLastAppliedDx = returnDx;
                        return BuildDecision(
                            returnDx,
                            _reacquireReturnSteps == 1 ? "自动秘境：重寻扫视未果，先将视角转回初始古树朝向" : null);
                    }

                    // 步数耗尽仍未回到容差内：严禁按偏斜朝向盲目后退（S）或降级直走（W 冲刺），原地停步释放按键并等待重检或总超时
                    _reacquireLastAppliedDx = 0;
                    var holdRestoreDy = BeginOrContinuePitchRestore();
                    string? holdMsg = null;
                    if (!_reacquireReturnFailedLogged)
                    {
                        _reacquireReturnFailedLogged = true;
                        holdMsg = $"自动秘境：重寻后未能在限定步数内回正初始朝向（残差={diffToEntry:+0.0;-0.0;0.0}°），原地停步等待重检或总超时";
                    }

                    return BuildDecision(0, holdMsg, holdRestoreDy);
                }
            }
            else if (_reacquireEntryAngleDeg.HasValue && !cameraAngleDeg.HasValue)
            {
                // 进入重寻时已有朝向基准但当前缺失反馈，无法确认是否已回正，保守原地停步释放等待重检
                _reacquireLastAppliedDx = 0;
                var holdRestoreDy = BeginOrContinuePitchRestore();
                return BuildDecision(0, null, holdRestoreDy);
            }
        }

        // 近距/台阶上下文禁止盲目按 S 后退（避免掉出楼梯侧缘）；仅远距空地兜底一次 350ms 后退
        if (!_reacquireBackstepDoneInCycle && !_reacquireSuppressBackstep)
        {
            _reacquireBackstepDoneInCycle = true;
            _reacquireLastAppliedDx = 0;
            var restoreDy = _reacquirePitchUpAppliedPxInCycle > 0 ? BeginOrContinuePitchRestore() : 0;
            _reacquirePitchUpAppliedPxInCycle = 0;
            SetPhase(PetrifiedTreeApproachPhase.ReacquiringBackstep, elapsed);
            return BuildDecision(0, "自动秘境：扫视未见古树，转回前向后短距后退并再次重寻", restoreDy);
        }

        _reacquireLastAppliedDx = 0;
        var fallbackRestoreDy = BeginOrContinuePitchRestore();
        _reacquirePitchUpAppliedPxInCycle = 0;
        EnterFallbackDirectWalk(elapsed);
        return BuildDecision(0, "自动秘境：重寻未见古树且已回正初始朝向，切换降级直走等待交互提示", fallbackRestoreDy);
    }

    private ApproachDecision HandleFallbackDirectWalkEvaluation(
        TimeSpan elapsed,
        TreeBounds? tree,
        int frameWidth,
        int frameHeight,
        float? cameraAngleDeg)
    {
        // 4 秒降级直走分段结束后，重新重置局部计数，按实时检测决定恢复跟踪或再次重寻
        _dodgeAttemptIndex = 0;
        _occlusionPingPongCount = 0;
        if (tree is { } box)
        {
            var geom = AnalyzeGeometry(box, frameWidth, frameHeight);
            RecordLastSeenGeometry(box, in geom);
            if (!geom.IsHorizontalClipped && Math.Abs(geom.OffsetRatio) <= _options.CenterDeadzoneRatio)
            {
                EnterApproachingFreshSegment(elapsed, fromRecovery: true);
                return BuildDecision(0, $"自动秘境：降级直走后检测到正前方古树，恢复闭环接近（{FormatLastSeenSummary()}）");
            }

            EnterRealigning(elapsed, geom.IsHorizontalClipped ? 0.5 : Math.Abs(geom.OffsetRatio));
            var dx = ComputeSteerDeltaX(ResolveEffectiveOffset(geom));
            RecordPendingSteer(dx, geom.OffsetRatio, geom.IsHorizontalClipped);
            return BuildDecision(dx, $"自动秘境：降级直走后重新发现古树，停步对准（{FormatLastSeenSummary()}）");
        }

        EnterReacquiring(elapsed, cameraAngleDeg, suppressBackstep: _reacquireSuppressBackstep);
        return BuildDecision(0, "自动秘境：降级直走未见古树，重新开始视角重寻");
    }

    private ApproachDecision EnterNextDodgeOrFallback(TimeSpan elapsed, string? reasonPrefix = null)
    {
        _lostSince = null;
        _realignLostSince = null;
        _isInlineSteering = false;
        _isBlindCoastSlowWalk = false;
        _closeCoastCandidateOnLoss = false;
        _lastAppliedPitchDy = 0;
        _occlusionPingPongCount = 0;
        _lastRecoveredToApproachingAt = null;
        ClearPendingSteerFeedback();
        ClearSuspectJump();
        _lastAppliedDx = 0;
        ResetProgressTracking();

        if (_dodgeAttemptIndex >= _options.DodgeSequence.Count)
        {
            var restoreDy = BeginOrContinuePitchRestore();
            EnterFallbackDirectWalk(elapsed);
            return BuildDecision(0, "自动秘境：多次绕行后仍未抵达古树，切换降级直走策略", restoreDy);
        }

        if (_dodgeAttemptIndex == 0)
        {
            _firstDodgeDirection = _lastSeenOffsetRatio < -0.02
                ? StrafeDirection.Left
                : StrafeDirection.Right;
        }

        _activeDodgeDirection = _dodgeAttemptIndex % 2 == 0
            ? _firstDodgeDirection
            : (_firstDodgeDirection == StrafeDirection.Left ? StrafeDirection.Right : StrafeDirection.Left);

        _activeDodgePlan = _options.DodgeSequence[_dodgeAttemptIndex];
        _dodgeAttemptIndex++;

        SetPhase(PetrifiedTreeApproachPhase.DodgingStrafe, elapsed);

        var dirText = _activeDodgeDirection == StrafeDirection.Left ? "左" : "右";
        var reason = string.IsNullOrEmpty(reasonPrefix) ? "接近古树受阻无进展" : reasonPrefix;
        return BuildDecision(0, $"自动秘境：{reason}，向{dirText}侧绕行（第 {_dodgeAttemptIndex} 次）");
    }

    private ApproachDecision HandleApproachingMissingTree(TimeSpan elapsed)
    {
        ClearPendingSteerFeedback();
        _lastAppliedDx = 0;
        _lastAppliedPitchDy = 0;
        _lastStraightSampleAt = null;
        _lastInlineSteerSampleAt = null;
        ResetTopClippedTracking();

        if (_lostSince is null)
        {
            _lostSince = elapsed;
            _closeCoastCandidateOnLoss = IsCloseOrElevatedCoastCandidate();
            _closeCoastPitchCount = 0;
            _closeCoastLogged = false;
        }

        var lostDurationMs = (elapsed - _lostSince.Value).TotalMilliseconds;
        var closeCoastMs = _walkToF ? _options.CloseLossCoastWalkMs : _options.CloseLossCoastMs;
        var requiredGraceMs = _closeCoastCandidateOnLoss
            ? closeCoastMs
            : _options.LossGraceMs;

        // 正前方近距或台阶上沿暂失古树时，放慢冲刺稳步直行并微抬视角等待重检或 F，不在楼梯边缘急刹乱转
        if (_closeCoastCandidateOnLoss && lostDurationMs < requiredGraceMs)
        {
            if (lostDurationMs >= _options.LossGraceMs)
            {
                _isBlindCoastSlowWalk = true;
            }

            var coastPitchDy = 0;
            if (_closeCoastPitchCount < 2 &&
                lostDurationMs >= _options.CloseLossPitchTriggerMs &&
                CanApplyPitchUp() &&
                CanSatisfyPitchCooldown(elapsed))
            {
                coastPitchDy = ApplyPitchUpAndComputeDeltaY(elapsed, _options.PitchUpStepDeltaY);
                _closeCoastPitchCount++;
            }

            string? coastMsg = null;
            if (!_closeCoastLogged && lostDurationMs >= _options.CloseLossPitchTriggerMs)
            {
                _closeCoastLogged = true;
                coastMsg = $"自动秘境：近距或台阶上沿暂失古树，稳步直行并微抬视角重检（{FormatLastSeenSummary()}）";
            }

            return BuildDecision(0, coastMsg, coastPitchDy);
        }

        if (lostDurationMs >= requiredGraceMs)
        {
            _isBlindCoastSlowWalk = false;
            var suppressBackstep = _closeCoastCandidateOnLoss;

            // 若非贴近上沿的高低差丢失，且刚从重寻/对准恢复不久仍未取得进展即再次丢失，计为前景遮挡乒乓
            var isLikelyElevationTopLoss = ShouldPrioritizePitchUpReacquire();
            if (!isLikelyElevationTopLoss &&
                !suppressBackstep &&
                _lastRecoveredToApproachingAt is { } recoveredAt &&
                (elapsed - recoveredAt).TotalMilliseconds <= _options.OcclusionQuickLossWindowMs)
            {
                _occlusionPingPongCount++;
                if (_occlusionPingPongCount >= _options.OcclusionPingPongLimit)
                {
                    return EnterNextDodgeOrFallback(elapsed, "古树重寻恢复后仍反复被前景遮挡");
                }
            }

            EnterReacquiring(elapsed, cameraAngleDeg: null, suppressBackstep: suppressBackstep);
            return BuildDecision(0, $"自动秘境：暂未检测到石化古树，停步并有界重寻视角（{FormatLastSeenSummary()}）");
        }

        return BuildDecision(0, null);
    }

    private bool IsSpuriousJumpCandidate(in BoxGeometry geom) =>
        _hasSeenTree &&
        !_lastSeenWasHorizontalClipped &&
        _lastSeenAreaRatio > 0 &&
        Math.Abs(geom.OffsetRatio - _lastSeenOffsetRatio) >= _options.SpuriousJumpOffsetThreshold &&
        geom.AreaRatio <= _lastSeenAreaRatio * _options.SpuriousJumpAreaShrinkRatio;

    private bool IsConsistentWithSuspectJump(in BoxGeometry geom)
    {
        if (!_hasSuspectJump || _suspectJumpAreaRatio <= 0)
        {
            return false;
        }

        var areaRatio = geom.AreaRatio / _suspectJumpAreaRatio;
        return Math.Abs(geom.OffsetRatio - _suspectJumpOffsetRatio) <= 0.15 &&
               areaRatio >= 0.5 &&
               areaRatio <= 2.0;
    }

    private void ClearSuspectJump()
    {
        _hasSuspectJump = false;
        _suspectJumpOffsetRatio = 0;
        _suspectJumpAreaRatio = 0;
    }

    private void EnterApproachingFreshSegment(TimeSpan elapsed, bool fromRecovery = false)
    {
        _lostSince = null;
        _isInlineSteering = false;
        _isBlindCoastSlowWalk = false;
        _closeCoastCandidateOnLoss = false;
        _pendingPitchRestoreToHorizon = false;
        _lastAppliedPitchDy = 0;
        _lastRecoveredToApproachingAt = fromRecovery ? elapsed : null;
        ClearSuspectJump();
        ResetProgressTracking();
        SetPhase(PetrifiedTreeApproachPhase.Approaching, elapsed);
    }

    private void EnterRealigningFromRecovery(TimeSpan elapsed)
    {
        ClearPendingSteerFeedback();
        _lastAppliedDx = 0;
        EnterRealigning(elapsed, 0.5);
    }

    private void EnterRealigning(TimeSpan elapsed, double initialAbsOffset)
    {
        _lostSince = null;
        _realignLostSince = null;
        _isInlineSteering = false;
        _isBlindCoastSlowWalk = false;
        _closeCoastCandidateOnLoss = false;
        _pendingPitchRestoreToHorizon = false;
        _lastAppliedPitchDy = 0;
        ClearSuspectJump();
        ResetProgressTracking();
        _bestAbsOffsetInRealign = initialAbsOffset;
        _realignStagnantSteps = 0;
        _realignStagnantDuration = TimeSpan.Zero;
        _lastRealignSampleAt = elapsed;
        SetPhase(PetrifiedTreeApproachPhase.Realigning, elapsed);
    }

    private void EnterReacquiring(TimeSpan elapsed, float? cameraAngleDeg, bool suppressBackstep = false)
    {
        _lostSince = null;
        _realignLostSince = null;
        _isInlineSteering = false;
        _isBlindCoastSlowWalk = false;
        _closeCoastCandidateOnLoss = false;
        _lastAppliedPitchDy = 0;
        ClearPendingSteerFeedback();
        ClearSuspectJump();
        _lastAppliedDx = 0;
        ResetProgressTracking();

        _reacquireSubPhase = ShouldPrioritizePitchUpReacquire()
            ? ReacquireSubPhase.PitchUp
            : ReacquireSubPhase.LocalSweep;
        _reacquirePitchUpSteps = 0;
        _reacquirePitchUpAppliedPxInCycle = 0;
        _reacquireOppositeCrossedPitchDone = _reacquireSubPhase == ReacquireSubPhase.PitchUp;
        _reacquireSuppressBackstep = suppressBackstep;
        _reacquireEntryAngleDeg = cameraAngleDeg;
        _reacquireReturnSteps = 0;
        _reacquireReturnFailedLogged = false;
        _reacquireSweepSign = _lastSeenOffsetRatio < 0 ? -1 : 1;
        _reacquireLocalAccumDeg = 0;
        _reacquireOppositeAccumDeg = 0;
        _reacquireLocalSteps = 0;
        _reacquireOppositeSteps = 0;
        _reacquireLastAngleDeg = cameraAngleDeg;
        _reacquireLowAngleProbeCount = 0;
        _reacquireLastAppliedDx = 0;
        _reacquireBackstepDoneInCycle = false;

        SetPhase(PetrifiedTreeApproachPhase.Reacquiring, elapsed);
    }

    private void EnterReacquiringPostBackstep(TimeSpan elapsed)
    {
        _reacquireSubPhase = ReacquireSubPhase.LocalSweep;
        _reacquirePitchUpSteps = 0;
        _reacquirePitchUpAppliedPxInCycle = 0;
        _reacquireOppositeCrossedPitchDone = false;
        _reacquireReturnSteps = 0;
        _reacquireReturnFailedLogged = false;
        _reacquireLocalAccumDeg = 0;
        _reacquireOppositeAccumDeg = 0;
        _reacquireLocalSteps = 0;
        _reacquireOppositeSteps = 0;
        _reacquireLastAngleDeg = null;
        _reacquireLowAngleProbeCount = 0;
        _reacquireLastAppliedDx = 0;
        SetPhase(PetrifiedTreeApproachPhase.Reacquiring, elapsed);
    }

    private void EnterFallbackDirectWalk(TimeSpan elapsed)
    {
        _lostSince = null;
        _realignLostSince = null;
        _isInlineSteering = false;
        ClearPendingSteerFeedback();
        ClearSuspectJump();
        _lastAppliedDx = 0;
        ResetProgressTracking();
        SetPhase(PetrifiedTreeApproachPhase.FallbackDirectWalk, elapsed);
    }

    private void SetPhase(PetrifiedTreeApproachPhase phase, TimeSpan elapsed)
    {
        _phase = phase;
        _phaseStartElapsed = elapsed;
    }

    private bool CheckAndEnterTimeout(TimeSpan elapsed, out ApproachDecision decision)
    {
        if (elapsed.TotalMilliseconds >= _options.TotalTimeoutMs || _phase == PetrifiedTreeApproachPhase.TimedOut)
        {
            ClearPendingSteerFeedback();
            _lastAppliedDx = 0;
            _phase = PetrifiedTreeApproachPhase.TimedOut;
            decision = new ApproachDecision(
                PetrifiedTreeApproachPhase.TimedOut,
                MovementInputState.Released,
                0,
                true,
                null);
            return true;
        }

        decision = default;
        return false;
    }

    private void ResetProgressTracking()
    {
        _baselineSamples.Clear();
        _compareSamples.Clear();
        _baselineReady = false;
        _hasComparedWindow = false;
        _baselineMedianArea = 0;
        _baselineMedianWidth = 0;
        _straightStallElapsed = TimeSpan.Zero;
        _lastStraightSampleAt = null;
        ClearInlineSteerProgress();
        ResetTopClippedTracking();
    }

    private void ClearInlineSteerProgress()
    {
        _inlineSteerNoProgressElapsed = TimeSpan.Zero;
        _lastInlineSteerSampleAt = null;
        _bestAbsOffsetInInlineSteer = 0;
        _hasInlineSteerBaseline = false;
        _sameSideSteerCount = 0;
        _lastSteerSign = 0;
    }

    private void ResetTopClippedTracking()
    {
        ResetTopClippedWidthSamples();
        _pitchUpAttemptsInTopClipEpisode = 0;
    }

    private void ResetTopClippedWidthSamples()
    {
        _topClippedWidthSamples.Clear();
        _topClippedBaselineReady = false;
        _topClippedBaselineWidth = 0;
        _topClippedNoProgressElapsed = TimeSpan.Zero;
        _lastTopClippedSampleAt = null;
    }

    /// <summary>
    /// 评估未水平裁切帧（仅上沿抬头用尽后或仅底部贴边）的宽度进展；连续无宽度增长达裁切失速阈值时返回 true。
    /// </summary>
    private bool EvaluateUnclippedWidthStall(TimeSpan elapsed, in BoxGeometry geom)
    {
        var widthSample = new ProgressSample(elapsed, geom.AreaRatio, geom.WidthRatio);
        _topClippedWidthSamples.Add(widthSample);
        var widthSpanMs = (_topClippedWidthSamples[^1].Elapsed - _topClippedWidthSamples[0].Elapsed).TotalMilliseconds;

        if (!_topClippedBaselineReady)
        {
            if (_topClippedWidthSamples.Count >= _options.MinWindowSamples && widthSpanMs >= _options.TopClippedWidthWindowMs)
            {
                _topClippedBaselineWidth = ComputeMedian(_topClippedWidthSamples, static s => s.WidthRatio);
                _topClippedBaselineReady = true;
                _topClippedNoProgressElapsed = TimeSpan.Zero;
                _lastTopClippedSampleAt = elapsed;
                _topClippedWidthSamples.Clear();
            }

            return false;
        }

        if (_lastTopClippedSampleAt != null)
        {
            _topClippedNoProgressElapsed += elapsed - _lastTopClippedSampleAt.Value;
        }
        _lastTopClippedSampleAt = elapsed;

        if (_topClippedWidthSamples.Count >= _options.MinWindowSamples && widthSpanMs >= _options.TopClippedWidthWindowMs)
        {
            var currMedianWidth = ComputeMedian(_topClippedWidthSamples, static s => s.WidthRatio);
            if (currMedianWidth >= _topClippedBaselineWidth * _options.MinProgressWidthGrowthRatio)
            {
                _topClippedBaselineWidth = currMedianWidth;
                _topClippedNoProgressElapsed = TimeSpan.Zero;
            }

            _topClippedWidthSamples.Clear();
        }

        return _topClippedNoProgressElapsed.TotalMilliseconds >= _options.CloseClippedStallMs;
    }

    private void RecordLastSeenGeometry(TreeBounds box, in BoxGeometry geom)
    {
        _hasSeenTree = true;
        _lastSeenBox = box;
        _lastSeenOffsetRatio = geom.OffsetRatio;
        _lastSeenTopRatio = geom.TopRatio;
        _lastSeenAreaRatio = geom.AreaRatio;
        _lastSeenHeightRatio = geom.HeightRatio;
        _lastSeenWasTopClipped = geom.IsTopClipped;
        _lastSeenWasHorizontalClipped = geom.IsHorizontalClipped;
    }

    private bool IsCloseOrElevatedCoastCandidate() =>
        _hasSeenTree &&
        !_lastSeenWasHorizontalClipped &&
        Math.Abs(_lastSeenOffsetRatio) <= 0.14 &&
        (_lastSeenWasTopClipped ||
         _lastSeenTopRatio <= 0.20 ||
         _lastSeenAreaRatio >= 0.028 ||
         _lastSeenHeightRatio >= 0.28);

    private string FormatLastSeenSummary() =>
        _hasSeenTree
            ? $"末次框=({_lastSeenBox.X},{_lastSeenBox.Y},{_lastSeenBox.Width}x{_lastSeenBox.Height}), 偏移={_lastSeenOffsetRatio:+0.00;-0.00;0.00}, 顶比={_lastSeenTopRatio:0.00}, 面积={_lastSeenAreaRatio:0.000}"
            : "尚未检出古树框";

    private bool ShouldPrioritizePitchUpReacquire() =>
        _hasSeenTree &&
        (_lastSeenWasTopClipped || _lastSeenTopRatio <= _options.ReacquireHighTopThreshold) &&
        Math.Abs(_lastSeenOffsetRatio) <= _options.ReacquireHighTopMaxOffsetRatio &&
        CanApplyPitchUp();

    private int GetEffectiveMaxTotalPitchUpPx()
    {
        if (!_hasCalibratedGain)
        {
            return Math.Max(0, _options.MaxTotalPitchUpPx);
        }

        // 标定后与单步抬头采用同一缩放系数，使高/低灵敏度下的净物理抬头角度上限保持一致
        var scale = Math.Clamp(_estimatedGainPx / 220.0, 0.05, 1.8);
        return Math.Max(1, (int)Math.Round(_options.MaxTotalPitchUpPx * scale));
    }

    private bool CanApplyPitchUp() =>
        !_pendingPitchRestoreToHorizon &&
        _actualPitchUpAppliedPx < GetEffectiveMaxTotalPitchUpPx();

    private bool CanSatisfyPitchCooldown(TimeSpan elapsed) =>
        _lastPitchUpAt is null ||
        (elapsed - _lastPitchUpAt.Value).TotalMilliseconds >= _options.PitchUpCooldownMs;

    private int ApplyPitchUpAndComputeDeltaY(TimeSpan elapsed, int nominalDeltaY)
    {
        var remainingBudget = GetEffectiveMaxTotalPitchUpPx() - _actualPitchUpAppliedPx;
        if (remainingBudget <= 0 || nominalDeltaY == 0)
        {
            return 0;
        }

        var absNominal = Math.Abs(nominalDeltaY);
        int absStep;
        if (_hasCalibratedGain)
        {
            // 按水平自适应增益等比例缩放（放开过高的下限），兼顾极高灵敏度防一脚抬飞与低灵敏度收敛
            var scale = Math.Clamp(_estimatedGainPx / 220.0, 0.05, 1.8);
            absStep = Math.Clamp((int)Math.Round(absNominal * scale), 1, 260);
        }
        else
        {
            // 未标定前限制保守首步幅度，降低高灵敏度下首次抬头过冲风险
            absStep = Math.Min(absNominal, Math.Max(1, _options.UncalibratedMaxPitchStepPx));
        }

        // 硬截断到剩余预算内，确保实际累计绝不超过上限
        var clampedAbsStep = Math.Min(absStep, remainingBudget);
        _lastPitchUpAt = elapsed;
        _actualPitchUpAppliedPx += clampedAbsStep;
        return -clampedAbsStep;
    }

    private int BeginOrContinuePitchRestore()
    {
        if (_actualPitchUpAppliedPx <= 0)
        {
            _pendingPitchRestoreToHorizon = false;
            return 0;
        }

        _pendingPitchRestoreToHorizon = true;
        return ConsumePitchRestoreDeltaYForHorizon();
    }

    private int ContinuePitchRestoreIfPending() =>
        _pendingPitchRestoreToHorizon ? ConsumePitchRestoreDeltaYForHorizon() : 0;

    private int ConsumePitchRestoreDeltaYForHorizon()
    {
        if (_actualPitchUpAppliedPx <= 0)
        {
            _pendingPitchRestoreToHorizon = false;
            return 0;
        }

        var maxStep = Math.Max(1, _options.MaxPitchRestoreStepPx);
        var restoreDy = Math.Min(maxStep, _actualPitchUpAppliedPx);
        _actualPitchUpAppliedPx -= restoreDy;
        if (_actualPitchUpAppliedPx == 0)
        {
            _pendingPitchRestoreToHorizon = false;
        }

        return restoreDy;
    }

    private void ClearPendingSteerFeedback()
    {
        _hasPendingSteerFeedback = false;
        _pendingSteerDx = 0;
        _pendingSteerOffsetRatio = 0;
    }

    private void RecordPendingSteer(int dx, double offsetBeforeSteer, bool isHorizontalClipped)
    {
        _lastAppliedDx = dx;
        if (dx != 0 && !isHorizontalClipped)
        {
            _hasPendingSteerFeedback = true;
            _pendingSteerDx = dx;
            _pendingSteerOffsetRatio = offsetBeforeSteer;
        }
        else
        {
            ClearPendingSteerFeedback();
        }
    }

    private void UpdateAdaptiveGainIfPending(double currentOffsetRatio, bool currentHorizontalClipped)
    {
        if (!_hasPendingSteerFeedback || _pendingSteerDx == 0)
        {
            ClearPendingSteerFeedback();
            return;
        }

        // 左右贴边帧框中心被画面边界截断，不用于比例标定
        if (currentHorizontalClipped)
        {
            ClearPendingSteerFeedback();
            return;
        }

        var actualCorrection = _pendingSteerOffsetRatio - currentOffsetRatio;
        var expectedSign = Math.Sign(_pendingSteerDx);

        // 反号过冲出死区：高灵敏度场景下立即半衰增益，防止左右震荡或甩出屏幕
        var crossedCenter = Math.Sign(currentOffsetRatio) != 0 &&
                            Math.Sign(currentOffsetRatio) != Math.Sign(_pendingSteerOffsetRatio) &&
                            Math.Abs(currentOffsetRatio) > _options.CenterDeadzoneRatio;

        if (crossedCenter && Math.Abs(actualCorrection) >= _options.MinEffectiveErrorChange)
        {
            var measured = Math.Clamp(
                Math.Abs(_pendingSteerDx) / Math.Abs(actualCorrection),
                _options.MinSteerGainPx,
                _options.MaxSteerGainPx);
            _estimatedGainPx = Math.Clamp(
                Math.Min(_estimatedGainPx * 0.5, measured),
                _options.MinSteerGainPx,
                _options.MaxSteerGainPx);
            _hasCalibratedGain = true;
            _probeStepCount = 0;
        }
        else if (actualCorrection * expectedSign > 0)
        {
            if (Math.Abs(actualCorrection) >= _options.MinEffectiveErrorChange)
            {
                var measured = Math.Clamp(
                    Math.Abs(_pendingSteerDx) / Math.Abs(actualCorrection),
                    _options.MinSteerGainPx,
                    _options.MaxSteerGainPx);
                // 未首次标定前允许较快向实测倍率靠拢；已标定后限幅平滑更新
                var maxFactor = _hasCalibratedGain ? 2.0 : 2.5;
                var minFactor = _hasCalibratedGain ? 0.5 : 0.3;
                var clampedMeasured = Math.Clamp(measured, _estimatedGainPx * minFactor, _estimatedGainPx * maxFactor);
                _estimatedGainPx = Math.Clamp(
                    0.5 * clampedMeasured + 0.5 * _estimatedGainPx,
                    _options.MinSteerGainPx,
                    _options.MaxSteerGainPx);
                _hasCalibratedGain = true;
                _probeStepCount = 0;
            }
            else if (Math.Sign(currentOffsetRatio) == Math.Sign(_pendingSteerOffsetRatio))
            {
                // 同侧变化微弱（低灵敏度响应不足）：放大增益并逐级解锁步长上限，避免永远被首步 25px 卡死
                _probeStepCount++;
                _estimatedGainPx = Math.Clamp(_estimatedGainPx * 1.8, _options.MinSteerGainPx, _options.MaxSteerGainPx);
                if (_probeStepCount >= 2)
                {
                    _hasCalibratedGain = true;
                }
            }
        }
        else if (Math.Sign(currentOffsetRatio) == Math.Sign(_pendingSteerOffsetRatio) &&
                 actualCorrection * expectedSign >= -0.005)
        {
            // 极低灵敏度或亚像素舍入导致变化接近 0 时，同样允许逐步放大增益与解锁步长
            _probeStepCount++;
            _estimatedGainPx = Math.Clamp(_estimatedGainPx * 1.8, _options.MinSteerGainPx, _options.MaxSteerGainPx);
            if (_probeStepCount >= 2)
            {
                _hasCalibratedGain = true;
            }
        }

        ClearPendingSteerFeedback();
    }

    private int ComputeSteerDeltaX(double effectiveOffsetRatio)
    {
        if (Math.Abs(effectiveOffsetRatio) < 1e-6)
        {
            return 0;
        }

        var maxStep = _hasCalibratedGain
            ? _options.MaxSteerDeltaPx
            : _probeStepCount switch
            {
                0 => _options.FirstStepMaxDeltaPx,
                1 => Math.Min(_options.MaxSteerDeltaPx, Math.Max(_options.FirstStepMaxDeltaPx * 2, 60)),
                _ => _options.MaxSteerDeltaPx
            };
        var magnitude = (int)Math.Round(Math.Abs(effectiveOffsetRatio) * _estimatedGainPx);
        magnitude = Math.Clamp(magnitude, 1, maxStep);
        return Math.Sign(effectiveOffsetRatio) * magnitude;
    }

    private int ComputeReacquireStepDeltaPx(bool hasAngle)
    {
        if (_reacquireDegPerPx is { } degPerPx && degPerPx > 0.01)
        {
            var estimated = (int)Math.Round(_options.ReacquireTargetStepDeg / degPerPx);
            return Math.Clamp(estimated, _options.ReacquireMinDeltaPx, _options.ReacquireMaxDeltaPx);
        }

        if (!hasAngle)
        {
            return _options.ReacquireDefaultDeltaPx;
        }

        // 有朝向角反馈但尚未测出 degPerPx：首步用保守 80px 避免高灵敏度扫过半圈，若转动太微弱再逐步放大
        var scaled = _reacquireLowAngleProbeCount switch
        {
            0 => _options.ReacquireInitialDeltaPx,
            1 => Math.Max(_options.ReacquireInitialDeltaPx * 2, _options.ReacquireDefaultDeltaPx),
            _ => _options.ReacquireMaxDeltaPx
        };
        return Math.Clamp(scaled, _options.ReacquireMinDeltaPx, _options.ReacquireMaxDeltaPx);
    }

    private double ResolveEffectiveOffset(in BoxGeometry geom)
    {
        if (geom.IsLeftClipped && !geom.IsRightClipped)
        {
            return Math.Min(geom.OffsetRatio, -_options.StopToRealignRatio - 0.02);
        }

        if (geom.IsRightClipped && !geom.IsLeftClipped)
        {
            return Math.Max(geom.OffsetRatio, _options.StopToRealignRatio + 0.02);
        }

        return geom.OffsetRatio;
    }

    private ApproachDecision BuildDecision(int mouseDeltaX, string? transitionMessage, int mouseDeltaY = 0)
    {
        var inputState = _phase switch
        {
            PetrifiedTreeApproachPhase.Approaching => new MovementInputState(true, !_walkToF && !_isBlindCoastSlowWalk, false, StrafeDirection.None),
            PetrifiedTreeApproachPhase.FallbackDirectWalk => new MovementInputState(true, !_walkToF, false, StrafeDirection.None),
            PetrifiedTreeApproachPhase.DodgingStrafe => new MovementInputState(false, false, false, _activeDodgeDirection),
            PetrifiedTreeApproachPhase.DodgingAdvance => new MovementInputState(true, false, false, StrafeDirection.None),
            PetrifiedTreeApproachPhase.ReacquiringBackstep => new MovementInputState(false, false, true, StrafeDirection.None),
            _ => MovementInputState.Released
        };

        return new ApproachDecision(_phase, inputState, mouseDeltaX, _phase == PetrifiedTreeApproachPhase.TimedOut, transitionMessage, mouseDeltaY);
    }

    private BoxGeometry AnalyzeGeometry(TreeBounds box, int frameWidth, int frameHeight)
    {
        var marginPx = Math.Max(2, (int)Math.Round(frameWidth * _options.EdgeMarginRatio));

        var clampedLeft = Math.Clamp((double)box.X, 0.0, frameWidth);
        var clampedRight = Math.Clamp((double)(box.X + box.Width), 0.0, frameWidth);
        var boxCenterX = (clampedLeft + clampedRight) / 2.0;
        var offsetRatio = (boxCenterX - frameWidth / 2.0) / frameWidth;

        var isLeftClipped = box.X <= marginPx;
        var isRightClipped = box.X + box.Width >= frameWidth - marginPx;
        var isTopClipped = box.Y <= marginPx;
        var isBottomClipped = box.Y + box.Height >= frameHeight - marginPx;

        var frameArea = (double)frameWidth * frameHeight;
        var areaRatio = (double)box.Width * box.Height / frameArea;
        var widthRatio = (double)box.Width / frameWidth;
        var heightRatio = (double)box.Height / frameHeight;
        var topRatio = Math.Clamp((double)box.Y / frameHeight, 0.0, 1.0);

        return new BoxGeometry(
            offsetRatio,
            areaRatio,
            widthRatio,
            heightRatio,
            topRatio,
            isLeftClipped,
            isRightClipped,
            isTopClipped,
            isBottomClipped);
    }

    private static double ComputeMedian(List<ProgressSample> samples, Func<ProgressSample, double> selector)
    {
        Span<double> values = samples.Count <= 64
            ? stackalloc double[samples.Count]
            : new double[samples.Count];

        for (var i = 0; i < samples.Count; i++)
        {
            values[i] = selector(samples[i]);
        }

        values.Sort();
        var mid = values.Length / 2;
        return values.Length % 2 == 0
            ? (values[mid - 1] + values[mid]) / 2.0
            : values[mid];
    }

    private static double NormalizeAngleDelta(float rawDelta)
    {
        var delta = (rawDelta + 540.0) % 360.0 - 180.0;
        return delta < -180.0 ? delta + 360.0 : delta;
    }

    private readonly record struct BoxGeometry(
        double OffsetRatio,
        double AreaRatio,
        double WidthRatio,
        double HeightRatio,
        double TopRatio,
        bool IsLeftClipped,
        bool IsRightClipped,
        bool IsTopClipped,
        bool IsBottomClipped)
    {
        public bool IsHorizontalClipped => IsLeftClipped ^ IsRightClipped;
        public bool IsAnyEdgeClipped => IsLeftClipped || IsRightClipped || IsTopClipped || IsBottomClipped;
    }
}
