using BetterGenshinImpact.GameTask.AutoDomain;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.AutoDomainTests;

/// <summary>
/// 石化古树闭环接近纯逻辑决策器单元测试（不依赖游戏截图、输入设备与 Assets 资源）。
/// </summary>
public class PetrifiedTreeApproachPlannerTests
{
    /// <summary>
    /// 在 720p、1080p 与 4K 16:9 尺寸下，中心死区内保持直线前进，并按 WalkToF 决定是否冲刺。
    /// </summary>
    [Theory]
    [InlineData(1280, 720, false)]
    [InlineData(1920, 1080, false)]
    [InlineData(1920, 1080, true)]
    [InlineData(3840, 2160, true)]
    public void Approaching_InsideDeadzoneAcrossResolutions_MovesForwardWithoutSteer(
        int width,
        int height,
        bool walkToF)
    {
        var planner = new PetrifiedTreeApproachPlanner(walkToF);
        // 树框中心偏移约 +4% 全屏宽（落入 5% 死区内）
        var boxWidth = (int)(width * 0.12);
        var boxHeight = (int)(height * 0.30);
        var centerX = (int)(width * 0.54);
        var box = new TreeBounds(centerX - boxWidth / 2, (int)(height * 0.25), boxWidth, boxHeight);

        var decision = planner.AdvanceWithDetection(TimeSpan.FromMilliseconds(100), box, width, height);

        Assert.Equal(PetrifiedTreeApproachPhase.Approaching, decision.Phase);
        Assert.True(decision.DesiredInput.MoveForward);
        Assert.Equal(!walkToF, decision.DesiredInput.Sprint);
        Assert.False(decision.DesiredInput.MoveBackward);
        Assert.Equal(StrafeDirection.None, decision.DesiredInput.Strafe);
        Assert.Equal(0, decision.MouseDeltaX);
        Assert.False(decision.IsTimedOut);
    }

    /// <summary>
    /// 验证 0.05 / 0.07 / 0.18 迟滞边界：未达 7% 不触发微调，进入微调后须回到 5% 以内才停止，超过 18% 停步对准。
    /// </summary>
    [Fact]
    public void Approaching_HysteresisThresholds_PreventsBoundaryChatter()
    {
        var planner = new PetrifiedTreeApproachPlanner(walkToF: true);
        const int w = 1920;
        const int h = 1080;

        static TreeBounds MakeBoxAtRatio(double offsetRatio)
        {
            const int bw = 200;
            const int bh = 300;
            var cx = (int)Math.Round(w * (0.5 + offsetRatio));
            return new TreeBounds(cx - bw / 2, 200, bw, bh);
        }

        // +6.0%：位于 5%~7% 迟滞带内，初始未开启微调时保持直走
        var d1 = planner.AdvanceWithDetection(TimeSpan.FromMilliseconds(0), MakeBoxAtRatio(0.06), w, h);
        Assert.Equal(PetrifiedTreeApproachPhase.Approaching, d1.Phase);
        Assert.Equal(0, d1.MouseDeltaX);

        // +8.0%：超过 7% 门槛开启行进间微调
        var d2 = planner.AdvanceWithDetection(TimeSpan.FromMilliseconds(250), MakeBoxAtRatio(0.08), w, h);
        Assert.Equal(PetrifiedTreeApproachPhase.Approaching, d2.Phase);
        Assert.True(d2.DesiredInput.MoveForward);
        Assert.True(d2.MouseDeltaX > 0);

        // 回落到 +6.0%：尚未进入 5% 死区，仍继续微调
        var d3 = planner.AdvanceWithDetection(TimeSpan.FromMilliseconds(500), MakeBoxAtRatio(0.06), w, h);
        Assert.Equal(PetrifiedTreeApproachPhase.Approaching, d3.Phase);
        Assert.True(d3.MouseDeltaX > 0);

        // 回落到 +4.5%：进入 5% 死区，停止转向
        var d4 = planner.AdvanceWithDetection(TimeSpan.FromMilliseconds(750), MakeBoxAtRatio(0.045), w, h);
        Assert.Equal(PetrifiedTreeApproachPhase.Approaching, d4.Phase);
        Assert.Equal(0, d4.MouseDeltaX);

        // 突发大偏移 +22%：停步切入 Realigning
        var d5 = planner.AdvanceWithDetection(TimeSpan.FromMilliseconds(1000), MakeBoxAtRatio(0.22), w, h);
        Assert.Equal(PetrifiedTreeApproachPhase.Realigning, d5.Phase);
        Assert.False(d5.DesiredInput.MoveForward);
        Assert.False(d5.DesiredInput.Sprint);
        Assert.True(d5.MouseDeltaX > 0);
    }

    /// <summary>
    /// 单侧左右贴边裁切时即使原始中心接近中间，也不得判为对准死区，必须强制转向脱离边缘。
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Approaching_HorizontalEdgeClipped_ForcesRealignAwayFromEdge(bool leftEdge)
    {
        var planner = new PetrifiedTreeApproachPlanner(walkToF: false);
        const int w = 1920;
        const int h = 1080;
        // 极端贴边宽框（中心仅略偏，但一侧已经紧贴画面边缘）
        var box = leftEdge
            ? new TreeBounds(0, 200, 1680, 400)
            : new TreeBounds(240, 200, 1680, 400);

        var decision = planner.AdvanceWithDetection(TimeSpan.FromMilliseconds(200), box, w, h);

        Assert.Equal(PetrifiedTreeApproachPhase.Realigning, decision.Phase);
        Assert.False(decision.DesiredInput.MoveForward);
        Assert.False(decision.DesiredInput.Sprint);
        Assert.True(leftEdge ? decision.MouseDeltaX < 0 : decision.MouseDeltaX > 0);
    }

    /// <summary>
    /// 在 0.05x～5x 灵敏度响应下，自适应转向均可解锁步长上限并闭环收敛到 5% 死区，高灵敏度不震荡也不甩出屏幕。
    /// </summary>
    [Theory]
    [InlineData(0.05, 0.14)]
    [InlineData(0.10, 0.28)]
    [InlineData(0.2, 0.28)]
    [InlineData(1.0, 0.28)]
    [InlineData(5.0, 0.28)]
    [InlineData(5.0, -0.35)]
    public void AdaptiveSteer_VaryingMouseSensitivity_ConvergesToDeadzone(double sensitivityMultiplier, double initialOffset)
    {
        var planner = new PetrifiedTreeApproachPlanner(walkToF: false);
        const int w = 1920;
        const int h = 1080;
        // 模拟游戏内 1x 基准响应为 280px/屏宽（高于决策器保守初值 140，用以检验上下双向自标定与步长解锁）
        const double simulatedBasePxPerFullWidth = 280.0;
        var realPxPerFullWidth = simulatedBasePxPerFullWidth / sensitivityMultiplier;

        var currentOffset = initialOffset;
        var elapsed = TimeSpan.Zero;
        var converged = false;
        var maxObservedDelta = 0;

        for (var step = 0; step < 30; step++)
        {
            var cx = (int)Math.Round(w * (0.5 + currentOffset));
            var box = new TreeBounds(cx - 100, 250, 200, 320);

            var decision = planner.AdvanceWithDetection(elapsed, box, w, h);
            maxObservedDelta = Math.Max(maxObservedDelta, Math.Abs(decision.MouseDeltaX));
            // 正常收敛途中严禁误判受阻并切入侧向绕行（防止绕行掩盖行进微调无进展缺陷）
            Assert.NotEqual(PetrifiedTreeApproachPhase.DodgingStrafe, decision.Phase);
            Assert.NotEqual(PetrifiedTreeApproachPhase.DodgingAdvance, decision.Phase);
            if (decision.Phase == PetrifiedTreeApproachPhase.Approaching && Math.Abs(currentOffset) <= 0.05)
            {
                converged = true;
                break;
            }

            // 验证树始终未因单步过大被甩出画面（[-0.48, 0.48] 内）
            currentOffset -= decision.MouseDeltaX / realPxPerFullWidth;
            Assert.InRange(currentOffset, -0.48, 0.48);
            elapsed += TimeSpan.FromMilliseconds(100);
        }

        Assert.True(converged, $"灵敏度 {sensitivityMultiplier}x 下未能在有限步内收敛。");
        if (sensitivityMultiplier <= 0.1)
        {
            // 验证极低灵敏度下已成功解锁 25px 首步上限
            Assert.True(maxObservedDelta > 25);
        }
    }

    /// <summary>
    /// 低灵敏度下只要误差持续改善（每次累计改善 >= 0.015），即使对准总耗时超过 4.5s 也不得误熔断进入绕行。
    /// </summary>
    [Fact]
    public void Realigning_ContinuousImprovementOver4500ms_DoesNotTripDurationTimeout()
    {
        var planner = new PetrifiedTreeApproachPlanner(walkToF: true);
        const int w = 1920;
        const int h = 1080;

        var offset = 0.30;
        var elapsed = TimeSpan.Zero;
        for (var i = 0; i < 18; i++)
        {
            // 每 400ms 持续改善 0.016（第 17 步到达 0.044 <= 0.05，共约 6.4s > 4500ms），每次改善均应清零无改善计时
            var cx = (int)Math.Round(w * (0.5 + offset));
            var box = new TreeBounds(cx - 90, 250, 180, 300);
            var decision = planner.AdvanceWithDetection(elapsed, box, w, h);

            Assert.NotEqual(PetrifiedTreeApproachPhase.DodgingStrafe, decision.Phase);
            if (decision.Phase == PetrifiedTreeApproachPhase.Approaching)
            {
                break;
            }

            offset -= 0.016;
            elapsed += TimeSpan.FromMilliseconds(400);
        }

        Assert.Equal(PetrifiedTreeApproachPhase.Approaching, planner.Phase);
    }

    /// <summary>
    /// 停步对准连续无改善达到 8 步时，应判定受阻并切入侧向绕行。
    /// </summary>
    [Fact]
    public void Realigning_StagnantFor8Steps_TransitionsToDodgingStrafe()
    {
        var planner = new PetrifiedTreeApproachPlanner(walkToF: true);
        const int w = 1920;
        const int h = 1080;
        var fixedOffCenterBox = new TreeBounds((int)(w * 0.72) - 80, 250, 160, 280);

        var elapsed = TimeSpan.Zero;
        ApproachDecision last = default;
        for (var i = 0; i < 10; i++)
        {
            last = planner.AdvanceWithDetection(elapsed, fixedOffCenterBox, w, h);
            if (last.Phase == PetrifiedTreeApproachPhase.DodgingStrafe)
            {
                break;
            }

            elapsed += TimeSpan.FromMilliseconds(100);
        }

        Assert.Equal(PetrifiedTreeApproachPhase.DodgingStrafe, last.Phase);
        Assert.NotEqual(StrafeDirection.None, last.DesiredInput.Strafe);
        Assert.False(last.DesiredInput.Sprint);
    }

    /// <summary>
    /// 丢树宽限内不误切重寻；超过 600ms 进入 Reacquiring，基于 CameraOrientation 覆盖 120°+360° 后执行 350ms 后退再扫视。
    /// </summary>
    [Fact]
    public void Reacquiring_UsesCameraAngleCoverageAndBackstep_ThenRecoversProperly()
    {
        var planner = new PetrifiedTreeApproachPlanner(walkToF: false);
        const int w = 1920;
        const int h = 1080;
        var elapsed = TimeSpan.Zero;

        // 先向左偏移后丢失（因此优先向左扫视，即负角度方向）
        planner.AdvanceWithDetection(elapsed, new TreeBounds((int)(w * 0.35) - 80, 260, 160, 280), w, h);
        elapsed += TimeSpan.FromMilliseconds(250);

        // 丢树 500ms (< 600ms 宽限)：仍在 Approaching 前进
        var dGrace = planner.AdvanceWithDetection(elapsed, null, w, h);
        Assert.Equal(PetrifiedTreeApproachPhase.Approaching, dGrace.Phase);
        Assert.True(dGrace.DesiredInput.MoveForward);

        elapsed += TimeSpan.FromMilliseconds(650);
        var angle = 10.0f;
        var dReacquire = planner.AdvanceWithDetection(elapsed, null, w, h, angle);
        Assert.Equal(PetrifiedTreeApproachPhase.Reacquiring, dReacquire.Phase);
        Assert.False(dReacquire.DesiredInput.MoveForward);

        // 停步后的首轮重寻帧向末次见树方向（左，负值）开始扫视
        elapsed += TimeSpan.FromMilliseconds(100);
        dReacquire = planner.AdvanceWithDetection(elapsed, null, w, h, angle);
        Assert.Equal(PetrifiedTreeApproachPhase.Reacquiring, dReacquire.Phase);
        Assert.True(dReacquire.MouseDeltaX < 0);

        // 模拟每像素旋转 0.2°，推动完成 120° 局部扫视 + 360° 反向全圈扫视后应进入 350ms 后退
        var enteredBackstep = false;
        for (var i = 0; i < 60; i++)
        {
            elapsed += TimeSpan.FromMilliseconds(100);
            angle = (float)((angle + dReacquire.MouseDeltaX * 0.2 + 360.0) % 360.0);
            dReacquire = planner.AdvanceWithDetection(elapsed, null, w, h, angle);
            if (dReacquire.Phase == PetrifiedTreeApproachPhase.ReacquiringBackstep)
            {
                enteredBackstep = true;
                break;
            }
        }

        Assert.True(enteredBackstep);
        Assert.True(dReacquire.DesiredInput.MoveBackward);
        Assert.False(dReacquire.DesiredInput.Sprint);

        // 后退 350ms 后恢复 Reacquiring，在死区内找回古树应直接回 Approaching
        elapsed += TimeSpan.FromMilliseconds(400);
        var afterBackstep = planner.AdvanceWithoutDetection(elapsed);
        Assert.Equal(PetrifiedTreeApproachPhase.Reacquiring, afterBackstep.Phase);

        elapsed += TimeSpan.FromMilliseconds(100);
        var centerBox = new TreeBounds(w / 2 - 90, 250, 180, 300);
        var recovered = planner.AdvanceWithDetection(elapsed, centerBox, w, h, angle);
        Assert.Equal(PetrifiedTreeApproachPhase.Approaching, recovered.Phase);
    }

    /// <summary>
    /// 找回古树若在死区外或贴边，必须转入 Realigning 而不是直接 Approaching。
    /// </summary>
    [Fact]
    public void Reacquiring_FoundOffCenterTree_TransitionsToRealigning()
    {
        var planner = new PetrifiedTreeApproachPlanner(walkToF: true);
        const int w = 1920;
        const int h = 1080;

        planner.AdvanceWithDetection(TimeSpan.FromMilliseconds(0), null, w, h);
        var dReacquire = planner.AdvanceWithDetection(TimeSpan.FromMilliseconds(650), null, w, h, 0f);
        Assert.Equal(PetrifiedTreeApproachPhase.Reacquiring, dReacquire.Phase);

        var offCenter = new TreeBounds((int)(w * 0.70) - 80, 260, 160, 280);
        var found = planner.AdvanceWithDetection(TimeSpan.FromMilliseconds(750), offCenter, w, h, 20f);
        Assert.Equal(PetrifiedTreeApproachPhase.Realigning, found.Phase);
        Assert.True(found.MouseDeltaX > 0);
    }

    /// <summary>
    /// 热身期、转向帧与贴边帧均不计入失速时钟；转向导致的大小变化不刷新进展；慢速真实前进不误判失速。
    /// </summary>
    [Fact]
    public void StallDetection_IsolatesWarmupAndSteering_AndDetectsRealStallVsSlowWalk()
    {
        const int w = 1920;
        const int h = 1080;

        // 1. 慢速但真实前进（WalkToF=true，每 250ms 面积稳步放大）：全程 5.5 秒不得误触发绕行
        var slowWalker = new PetrifiedTreeApproachPlanner(walkToF: true);
        for (var i = 0; i <= 22; i++)
        {
            var scale = 1.0 + i * 0.04;
            var bw = (int)Math.Round(120 * scale);
            var bh = (int)Math.Round(180 * scale);
            var box = new TreeBounds(w / 2 - bw / 2, 300, bw, bh);
            var decision = slowWalker.AdvanceWithDetection(TimeSpan.FromMilliseconds(i * 250), box, w, h);
            Assert.Equal(PetrifiedTreeApproachPhase.Approaching, decision.Phase);
        }

        // 2. 热身 1s + 转向放大抖动：转向帧不计进展也不累计 straightStallElapsed，需在建基线并有足够直线无进展后才绕行
        var blockedWalker = new PetrifiedTreeApproachPlanner(walkToF: false);
        var t = 0;
        var baseBox = new TreeBounds(w / 2 - 80, 300, 160, 240);

        // 先给 1.0s 基线样本（此时尚未触发失速）
        for (; t <= 1000; t += 250)
        {
            var d = blockedWalker.AdvanceWithDetection(TimeSpan.FromMilliseconds(t), baseBox, w, h);
            Assert.Equal(PetrifiedTreeApproachPhase.Approaching, d.Phase);
        }

        // 1250ms~2000ms 插入转向微调与投影变大帧（但转向后回到相同 baseBox），不刷新基线也不耗尽直线失速
        var steeredJitterBox = new TreeBounds((int)(w * 0.60) - 100, 280, 200, 290);
        t = 1250;
        blockedWalker.AdvanceWithDetection(TimeSpan.FromMilliseconds(t), steeredJitterBox, w, h);
        t = 1500;
        blockedWalker.AdvanceWithDetection(TimeSpan.FromMilliseconds(t), baseBox, w, h);

        // 之后在直线被顶住状态下继续推进约 2.8s（总耗时约 4.3s，纯直线无进展累计满 2.5s），应触发 DodgingStrafe
        var triggeredDodge = false;
        for (t = 1750; t <= 5500; t += 250)
        {
            var d = blockedWalker.AdvanceWithDetection(TimeSpan.FromMilliseconds(t), baseBox, w, h);
            if (d.Phase == PetrifiedTreeApproachPhase.DodgingStrafe)
            {
                triggeredDodge = true;
                break;
            }
        }

        Assert.True(triggeredDodge);
    }

    /// <summary>
    /// 树框上沿裁切时：先边走边向上抬升视角，抬升机会耗尽且宽度持续放大则正常推进；
    /// 脱离裁切立即清零累计，仅抬升用尽且持续无宽度进展才绕行。
    /// </summary>
    [Fact]
    public void CloseTopClipped_RequiresNoWidthProgressAndResetsWhenUnclipped()
    {
        const int w = 1920;
        const int h = 1080;

        // 1. 上沿裁切时先触发最多 3 次边走边抬头（MouseDeltaY < 0 且保持 MoveForward），用尽后 700ms 建宽度基线，满 2500ms 无增长才绕行
        var stalledPlanner = new PetrifiedTreeApproachPlanner(walkToF: true);
        var topClippedBox = new TreeBounds(w / 2 - 180, 2, 360, 620);

        for (var i = 0; i < 3; i++)
        {
            var pitchDecision = stalledPlanner.AdvanceWithDetection(TimeSpan.FromMilliseconds(i * 250), topClippedBox, w, h);
            Assert.Equal(PetrifiedTreeApproachPhase.Approaching, pitchDecision.Phase);
            Assert.True(pitchDecision.DesiredInput.MoveForward);
            Assert.True(pitchDecision.MouseDeltaY < 0);
        }

        Assert.Equal(PetrifiedTreeApproachPhase.Approaching, stalledPlanner.AdvanceWithDetection(TimeSpan.FromMilliseconds(750), topClippedBox, w, h).Phase);
        Assert.Equal(PetrifiedTreeApproachPhase.Approaching, stalledPlanner.AdvanceWithDetection(TimeSpan.FromMilliseconds(1500), topClippedBox, w, h).Phase);
        Assert.Equal(PetrifiedTreeApproachPhase.Approaching, stalledPlanner.AdvanceWithDetection(TimeSpan.FromMilliseconds(3750), topClippedBox, w, h).Phase);
        Assert.Equal(PetrifiedTreeApproachPhase.DodgingStrafe, stalledPlanner.AdvanceWithDetection(TimeSpan.FromMilliseconds(4050), topClippedBox, w, h).Phase);

        // 2. 上沿裁切期间宽度持续增长（>= 1.04x）：属于真实前进，5 秒不得误触发绕行
        var growingPlanner = new PetrifiedTreeApproachPlanner(walkToF: true);
        for (var i = 0; i <= 20; i++)
        {
            var bw = (int)Math.Round(300 * (1.0 + i * 0.03));
            var growingTopClipped = new TreeBounds(w / 2 - bw / 2, 2, bw, 620);
            Assert.Equal(PetrifiedTreeApproachPhase.Approaching, growingPlanner.AdvanceWithDetection(TimeSpan.FromMilliseconds(i * 250), growingTopClipped, w, h).Phase);
        }

        // 3. 离开上沿裁切再重新进入时：累计裁切时长必须清零，不得叠加前后两段
        var interleavedPlanner = new PetrifiedTreeApproachPlanner(walkToF: true);
        var unclippedBox = new TreeBounds(w / 2 - 140, 120, 280, 480);
        for (var i = 0; i < 3; i++)
        {
            interleavedPlanner.AdvanceWithDetection(TimeSpan.FromMilliseconds(i * 250), topClippedBox, w, h);
        }
        interleavedPlanner.AdvanceWithDetection(TimeSpan.FromMilliseconds(750), topClippedBox, w, h);
        interleavedPlanner.AdvanceWithDetection(TimeSpan.FromMilliseconds(1500), topClippedBox, w, h); // 建立宽度基线
        interleavedPlanner.AdvanceWithDetection(TimeSpan.FromMilliseconds(3000), topClippedBox, w, h); // 已累计 1500ms
        Assert.Equal(PetrifiedTreeApproachPhase.Approaching, interleavedPlanner.AdvanceWithDetection(TimeSpan.FromMilliseconds(3250), unclippedBox, w, h).Phase); // 脱离裁切 -> 清零
        interleavedPlanner.AdvanceWithDetection(TimeSpan.FromMilliseconds(3500), topClippedBox, w, h);
        interleavedPlanner.AdvanceWithDetection(TimeSpan.FromMilliseconds(4000), topClippedBox, w, h);
        interleavedPlanner.AdvanceWithDetection(TimeSpan.FromMilliseconds(4750), topClippedBox, w, h);
        Assert.Equal(PetrifiedTreeApproachPhase.Approaching, interleavedPlanner.AdvanceWithDetection(TimeSpan.FromMilliseconds(5800), topClippedBox, w, h).Phase);
    }

    /// <summary>
    /// 验证 4 次绕行方向交替、时长序列（700/550 → 1000/600 → 1200/650 → 1350/700）与禁冲刺，
    /// 以及第 4 次耗尽后切入 FallbackDirectWalk（按 !WalkToF 冲刺）而非提前 TimedOut。
    /// </summary>
    [Fact]
    public void DodgeSequenceAndLocalFallback_MatchesMatrixAndOnlyTimesOutAt60Seconds()
    {
        var planner = new PetrifiedTreeApproachPlanner(walkToF: false);
        const int w = 1920;
        const int h = 1080;
        var elapsed = TimeSpan.Zero;

        // 第 1~4 次触发每轮绕行，验证完整 4 次方向交替与时长序列
        var expectedDirs = new[] { StrafeDirection.Left, StrafeDirection.Right, StrafeDirection.Left, StrafeDirection.Right };
        var expectedStrafeMs = new[] { 700, 1000, 1200, 1350 };
        var expectedAdvanceMs = new[] { 550, 600, 650, 700 };

        for (var attempt = 0; attempt < 4; attempt++)
        {
            // 保持轻微左偏（-4%，位于死区内但 < -2%）并触碰上沿裁切，以稳定触发从 Left 起步的 4 次交替绕行
            var topClipped = new TreeBounds((int)(w * 0.46) - 180, 2, 360, 600);
            ApproachDecision dodgeDecision = default;
            for (var i = 0; i < 20; i++)
            {
                dodgeDecision = planner.AdvanceWithDetection(elapsed, topClipped, w, h);
                if (dodgeDecision.Phase == PetrifiedTreeApproachPhase.DodgingStrafe)
                {
                    break;
                }
                elapsed += TimeSpan.FromMilliseconds(250);
            }

            Assert.Equal(PetrifiedTreeApproachPhase.DodgingStrafe, dodgeDecision.Phase);
            Assert.Equal(expectedDirs[attempt], dodgeDecision.DesiredInput.Strafe);
            Assert.False(dodgeDecision.DesiredInput.Sprint);

            // 横移未满期望时长前保持 DodgingStrafe
            elapsed += TimeSpan.FromMilliseconds(expectedStrafeMs[attempt] - 100);
            var stillStrafing = planner.AdvanceWithoutDetection(elapsed);
            Assert.Equal(PetrifiedTreeApproachPhase.DodgingStrafe, stillStrafing.Phase);

            // 横移期满进入 DodgingAdvance（禁止冲刺）
            elapsed += TimeSpan.FromMilliseconds(150);
            var advance = planner.AdvanceWithoutDetection(elapsed);
            Assert.Equal(PetrifiedTreeApproachPhase.DodgingAdvance, advance.Phase);
            Assert.True(advance.DesiredInput.MoveForward);
            Assert.False(advance.DesiredInput.Sprint);

            // 前移期满进入 Realigning，接着居中回到 Approaching 以进入下一轮绕行测试
            elapsed += TimeSpan.FromMilliseconds(expectedAdvanceMs[attempt]);
            var afterAdvance = planner.AdvanceWithoutDetection(elapsed);
            Assert.Equal(PetrifiedTreeApproachPhase.Realigning, afterAdvance.Phase);

            elapsed += TimeSpan.FromMilliseconds(100);
            var centerBox = new TreeBounds(w / 2 - 80, 280, 160, 240);
            var backToApproach = planner.AdvanceWithDetection(elapsed, centerBox, w, h);
            Assert.Equal(PetrifiedTreeApproachPhase.Approaching, backToApproach.Phase);
            elapsed += TimeSpan.FromMilliseconds(250);
        }

        // 第 4 次结束后再次受阻：必须降级进入 FallbackDirectWalk（按 !walkToF 冲刺），绝不提前 TimedOut
        var topClippedFinal = new TreeBounds(w / 2 - 180, 2, 360, 600);
        ApproachDecision fallback = default;
        for (var i = 0; i < 20; i++)
        {
            fallback = planner.AdvanceWithDetection(elapsed, topClippedFinal, w, h);
            if (fallback.Phase == PetrifiedTreeApproachPhase.FallbackDirectWalk)
            {
                break;
            }
            elapsed += TimeSpan.FromMilliseconds(250);
        }

        Assert.Equal(PetrifiedTreeApproachPhase.FallbackDirectWalk, fallback.Phase);
        Assert.True(fallback.DesiredInput.MoveForward);
        Assert.True(fallback.DesiredInput.Sprint);
        Assert.False(fallback.IsTimedOut);

        // 在 4000ms 段结束时应触发一次检测并按结果转移
        Assert.False(planner.ShouldRunTreeDetection(elapsed + TimeSpan.FromMilliseconds(3900)));
        Assert.True(planner.ShouldRunTreeDetection(elapsed + TimeSpan.FromMilliseconds(4000)));
        var evalToReacquire = planner.AdvanceWithDetection(elapsed + TimeSpan.FromMilliseconds(4000), null, w, h, 0f);
        Assert.Equal(PetrifiedTreeApproachPhase.Reacquiring, evalToReacquire.Phase);

        // 仅累计到 60_000ms 时才进 TimedOut 并释放全部按键
        var timeoutDecision = planner.AdvanceWithoutDetection(TimeSpan.FromMilliseconds(60_000));
        Assert.Equal(PetrifiedTreeApproachPhase.TimedOut, timeoutDecision.Phase);
        Assert.True(timeoutDecision.IsTimedOut);
        Assert.Equal(MovementInputState.Released, timeoutDecision.DesiredInput);
    }

    /// <summary>
    /// 验证 ShouldRunTreeDetection 节流周期（220ms）与跳过推理时 AdvanceWithoutDetection 不污染丢树计时。
    /// </summary>
    [Fact]
    public void ShouldRunTreeDetection_Respects220msCooldown_AndSkippedTicksDoNotTriggerLoss()
    {
        var planner = new PetrifiedTreeApproachPlanner(walkToF: true);
        const int w = 1920;
        const int h = 1080;

        Assert.True(planner.ShouldRunTreeDetection(TimeSpan.Zero));
        planner.AdvanceWithDetection(TimeSpan.Zero, new TreeBounds(860, 260, 200, 300), w, h);

        Assert.False(planner.ShouldRunTreeDetection(TimeSpan.FromMilliseconds(100)));
        var skipped = planner.AdvanceWithoutDetection(TimeSpan.FromMilliseconds(100));
        Assert.Equal(PetrifiedTreeApproachPhase.Approaching, skipped.Phase);

        Assert.False(planner.ShouldRunTreeDetection(TimeSpan.FromMilliseconds(219)));
        Assert.True(planner.ShouldRunTreeDetection(TimeSpan.FromMilliseconds(220)));

        // 即使连续跳过 1000ms（非真实检测失败），只要一直调用 AdvanceWithoutDetection 也不会触发丢树重寻
        var skippedLong = planner.AdvanceWithoutDetection(TimeSpan.FromMilliseconds(1200));
        Assert.Equal(PetrifiedTreeApproachPhase.Approaching, skippedLong.Phase);
    }

    /// <summary>
    /// 行进间连续同侧微调达 6 次（擦边沿障碍滑动无进展），应提前触发侧向绕行。
    /// </summary>
    [Fact]
    public void Approaching_SameSideInlineSteer6TimesWithoutProgress_TriggersDodge()
    {
        var planner = new PetrifiedTreeApproachPlanner(walkToF: true);
        const int w = 1920;
        const int h = 1080;
        // 偏移 +10%：处于 7%~18% 行进间微调区，固定不改善模拟擦边阻挡
        var sideBox = new TreeBounds((int)(w * 0.60) - 90, 280, 180, 260);

        ApproachDecision last = default;
        for (var i = 0; i < 6; i++)
        {
            last = planner.AdvanceWithDetection(TimeSpan.FromMilliseconds(i * 250), sideBox, w, h);
            if (last.Phase == PetrifiedTreeApproachPhase.DodgingStrafe)
            {
                break;
            }
        }

        Assert.Equal(PetrifiedTreeApproachPhase.DodgingStrafe, last.Phase);
        Assert.Equal(StrafeDirection.Right, last.DesiredInput.Strafe);
        Assert.False(last.DesiredInput.Sprint);
    }

    /// <summary>
    /// 行进间连续同侧微调若逐步累积改善达到有效阈值（即使单步小于 0.015 且超过 6 步），也不得误触发侧向绕行。
    /// </summary>
    [Fact]
    public void Approaching_InlineSteerSteadyImprovement_DoesNotTriggerDodge()
    {
        var planner = new PetrifiedTreeApproachPlanner(walkToF: true);
        const int w = 1920;
        const int h = 1080;

        // 从 +0.16 每次仅收窄 0.008（单步小于 0.015，两步累计 0.016 达标），连续 12 帧持续向右微调
        var offset = 0.16;
        for (var i = 0; i < 12; i++)
        {
            var cx = (int)Math.Round(w * (0.5 + offset));
            var box = new TreeBounds(cx - 90, 280, 180, 260);
            var decision = planner.AdvanceWithDetection(TimeSpan.FromMilliseconds(i * 250), box, w, h);
            Assert.Equal(PetrifiedTreeApproachPhase.Approaching, decision.Phase);
            offset = Math.Max(0.06, offset - 0.008);
        }
    }

    /// <summary>
    /// 完整一轮重寻（120°+360°+后退+360°）仍未找到古树时，应局部降级为 FallbackDirectWalk，不提前 TimedOut。
    /// </summary>
    [Fact]
    public void Reacquiring_ExhaustedCycle_DegradesToFallbackDirectWalkAndCanRecoverToApproaching()
    {
        var planner = new PetrifiedTreeApproachPlanner(walkToF: false);
        const int w = 1920;
        const int h = 1080;
        var elapsed = TimeSpan.Zero;

        planner.AdvanceWithDetection(elapsed, null, w, h, 0f);
        elapsed += TimeSpan.FromMilliseconds(650);
        var decision = planner.AdvanceWithDetection(elapsed, null, w, h, 0f);
        Assert.Equal(PetrifiedTreeApproachPhase.Reacquiring, decision.Phase);

        var angle = 0f;
        var enteredBackstep = false;
        var enteredFallback = false;

        for (var i = 0; i < 120; i++)
        {
            elapsed += TimeSpan.FromMilliseconds(100);
            if (planner.Phase == PetrifiedTreeApproachPhase.ReacquiringBackstep)
            {
                elapsed += TimeSpan.FromMilliseconds(400);
                decision = planner.AdvanceWithoutDetection(elapsed);
                continue;
            }

            angle = (float)((angle + decision.MouseDeltaX * 0.2 + 360.0) % 360.0);
            decision = planner.AdvanceWithDetection(elapsed, null, w, h, angle);
            if (decision.Phase == PetrifiedTreeApproachPhase.ReacquiringBackstep)
            {
                enteredBackstep = true;
            }
            else if (decision.Phase == PetrifiedTreeApproachPhase.FallbackDirectWalk)
            {
                enteredFallback = true;
                break;
            }
        }

        Assert.True(enteredBackstep);
        Assert.True(enteredFallback);
        Assert.True(decision.DesiredInput.MoveForward);
        Assert.True(decision.DesiredInput.Sprint);
        Assert.False(decision.IsTimedOut);

        // 4 秒降级直走结束时在死区内重新看到古树，恢复 Approaching
        elapsed += TimeSpan.FromMilliseconds(4000);
        Assert.True(planner.ShouldRunTreeDetection(elapsed));
        var recovered = planner.AdvanceWithDetection(elapsed, new TreeBounds(w / 2 - 90, 260, 180, 280), w, h, angle);
        Assert.Equal(PetrifiedTreeApproachPhase.Approaching, recovered.Phase);
    }

    /// <summary>
    /// 验证停步对准（Realigning）和丢树重寻（Reacquiring）同样遵循 150ms 推理冷却间隔，避免无节流全速推理。
    /// </summary>
    [Fact]
    public void ShouldRunTreeDetection_Enforces150msCooldownInRealigningAndReacquiring()
    {
        const int w = 1920;
        const int h = 1080;

        var planner = new PetrifiedTreeApproachPlanner(walkToF: true);
        var farBox = new TreeBounds((int)(w * 0.78) - 80, 260, 160, 280);
        planner.AdvanceWithDetection(TimeSpan.FromMilliseconds(100), farBox, w, h);
        Assert.Equal(PetrifiedTreeApproachPhase.Realigning, planner.Phase);

        Assert.False(planner.ShouldRunTreeDetection(TimeSpan.FromMilliseconds(249)));
        Assert.True(planner.ShouldRunTreeDetection(TimeSpan.FromMilliseconds(250)));

        // 进入 Reacquiring 后同样受 150ms 冷却约束
        planner.AdvanceWithDetection(TimeSpan.FromMilliseconds(250), null, w, h);
        planner.AdvanceWithDetection(TimeSpan.FromMilliseconds(600), null, w, h, 0f);
        Assert.Equal(PetrifiedTreeApproachPhase.Reacquiring, planner.Phase);

        Assert.False(planner.ShouldRunTreeDetection(TimeSpan.FromMilliseconds(749)));
        Assert.True(planner.ShouldRunTreeDetection(TimeSpan.FromMilliseconds(750)));
    }

    /// <summary>
    /// 验证 Reacquiring 有朝向角反馈时首步使用保守 80px 步长，防止高灵敏度（5x）首步扫过半圈并可自标定收敛。
    /// </summary>
    [Fact]
    public void Reacquiring_FirstStepUses80PxConservativeDelta_AndAdaptsOnHighSensitivity()
    {
        var planner = new PetrifiedTreeApproachPlanner(walkToF: false);
        const int w = 1920;
        const int h = 1080;

        planner.AdvanceWithDetection(TimeSpan.Zero, null, w, h, 0f);
        planner.AdvanceWithDetection(TimeSpan.FromMilliseconds(650), null, w, h, 0f);
        Assert.Equal(PetrifiedTreeApproachPhase.Reacquiring, planner.Phase);

        // 首步扫视应为 80px（而非 180px），5x 灵敏度下（0.8°/px）旋转仅 ~64°（远小于 180°）
        var step1 = planner.AdvanceWithDetection(TimeSpan.FromMilliseconds(800), null, w, h, 0f);
        Assert.Equal(80, Math.Abs(step1.MouseDeltaX));

        // 模拟 0.8°/px 旋转反馈后，第 2 步立即自适应下调至最小下限 40px 附近
        var nextAngle = (float)((step1.MouseDeltaX * 0.8 + 360.0) % 360.0);
        var step2 = planner.AdvanceWithDetection(TimeSpan.FromMilliseconds(950), null, w, h, nextAngle);
        Assert.Equal(40, Math.Abs(step2.MouseDeltaX));
    }

    /// <summary>
    /// 前景钥匙柱等遮挡物导致 Realigning <-> Reacquiring 或 Approaching <-> Reacquiring 快速反复丢树时，
    /// 必须及时判定为前景遮挡并切入侧向绕行（DodgingStrafe），避免原地无限乒乓旋转。
    /// </summary>
    [Fact]
    public void OcclusionPingPong_RepeatedRealignOrQuickApproachLoss_TriggersDodgingStrafe()
    {
        const int w = 1920;
        const int h = 1080;

        // 场景 A：Realigning <-> Reacquiring 反复乒乓（对照无妄引咎密宫中心钥匙柱遮挡实机日志）
        var realignPingPong = new PetrifiedTreeApproachPlanner(walkToF: false);
        var peekRight = new TreeBounds((int)(w * 0.72) - 80, 220, 160, 280);
        var elapsed = TimeSpan.Zero;

        // 首次进入 Realigning 后丢失 -> 第 1 次进 Reacquiring
        Assert.Equal(PetrifiedTreeApproachPhase.Realigning, realignPingPong.AdvanceWithDetection(elapsed, peekRight, w, h).Phase);
        elapsed += TimeSpan.FromMilliseconds(200);
        realignPingPong.AdvanceWithDetection(elapsed, null, w, h);
        elapsed += TimeSpan.FromMilliseconds(400);
        Assert.Equal(PetrifiedTreeApproachPhase.Reacquiring, realignPingPong.AdvanceWithDetection(elapsed, null, w, h, 0f).Phase);

        // 重寻在柱侧瞥见古树回到 Realigning，随后对准柱子再次丢失 -> 第 2 次直接绕行，不再回 Reacquiring 死循环
        elapsed += TimeSpan.FromMilliseconds(200);
        Assert.Equal(PetrifiedTreeApproachPhase.Realigning, realignPingPong.AdvanceWithDetection(elapsed, peekRight, w, h, 12f).Phase);
        elapsed += TimeSpan.FromMilliseconds(200);
        realignPingPong.AdvanceWithDetection(elapsed, null, w, h);
        elapsed += TimeSpan.FromMilliseconds(400);
        var dodge = realignPingPong.AdvanceWithDetection(elapsed, null, w, h, 0f);

        Assert.Equal(PetrifiedTreeApproachPhase.DodgingStrafe, dodge.Phase);
        Assert.NotEqual(StrafeDirection.None, dodge.DesiredInput.Strafe);

        // 场景 B：Approaching <-> Reacquiring 快速遮挡乒乓（重寻回到中心后未及推进即在 2.5s 内再次被挡丢失）
        var approachPingPong = new PetrifiedTreeApproachPlanner(walkToF: false);
        var centerBox = new TreeBounds(w / 2 - 90, 260, 180, 280); // TopRatio ~0.24 > 0.18，非台阶上沿丢失
        var t = TimeSpan.Zero;

        approachPingPong.AdvanceWithDetection(t, centerBox, w, h);
        t += TimeSpan.FromMilliseconds(250);
        approachPingPong.AdvanceWithDetection(t, null, w, h);
        t += TimeSpan.FromMilliseconds(650);
        Assert.Equal(PetrifiedTreeApproachPhase.Reacquiring, approachPingPong.AdvanceWithDetection(t, null, w, h, 0f).Phase);

        // 第 1 次从重寻回到 Approaching 后 1.1s 再次丢失，尚允许再寻一次；第 2 次快速丢失立即侧向绕行
        t += TimeSpan.FromMilliseconds(200);
        Assert.Equal(PetrifiedTreeApproachPhase.Approaching, approachPingPong.AdvanceWithDetection(t, centerBox, w, h, 5f).Phase);
        t += TimeSpan.FromMilliseconds(400);
        approachPingPong.AdvanceWithDetection(t, null, w, h);
        t += TimeSpan.FromMilliseconds(700);
        Assert.Equal(PetrifiedTreeApproachPhase.Reacquiring, approachPingPong.AdvanceWithDetection(t, null, w, h, 5f).Phase);

        t += TimeSpan.FromMilliseconds(200);
        Assert.Equal(PetrifiedTreeApproachPhase.Approaching, approachPingPong.AdvanceWithDetection(t, centerBox, w, h, 8f).Phase);
        t += TimeSpan.FromMilliseconds(400);
        approachPingPong.AdvanceWithDetection(t, null, w, h);
        t += TimeSpan.FromMilliseconds(700);
        var approachDodge = approachPingPong.AdvanceWithDetection(t, null, w, h, 8f);

        Assert.Equal(PetrifiedTreeApproachPhase.DodgingStrafe, approachDodge.Phase);
        Assert.NotEqual(StrafeDirection.None, approachDodge.DesiredInput.Strafe);
    }

    /// <summary>
    /// 台阶高低差与近距楼梯应对：Approaching 提前在顶部 10% 区域抬头；近距/高位丢树进入 1.8s 稳步滑行并微抬视角；
    /// 若滑行后仍进 Reacquiring，先垂直抬头再扫视，扫完回正初始朝向并跳过 S 后退（直接 FallbackDirectWalk），防止从楼梯侧边掉下。
    /// </summary>
    [Fact]
    public void StairsElevation_ProactivePitchCloseCoastAndNoBackstepOnStairs_PreventsCliffFall()
    {
        const int w = 1920;
        const int h = 1080;

        // 1. Approaching 阶段进入顶部 10%（尚未触及 y<=6 裁切）及上沿裁切时，均边走边发负 MouseDeltaY 抬头，且未标定受保守单步上限约束
        var climbing = new PetrifiedTreeApproachPlanner(walkToF: false);
        var highNearTop = new TreeBounds(w / 2 - 120, 95, 240, 280); // TopRatio ~0.088 <= 0.10
        var proactivePitch = climbing.AdvanceWithDetection(TimeSpan.FromMilliseconds(0), highNearTop, w, h);
        Assert.Equal(PetrifiedTreeApproachPhase.Approaching, proactivePitch.Phase);
        Assert.True(proactivePitch.DesiredInput.MoveForward);
        Assert.True(proactivePitch.DesiredInput.Sprint);
        Assert.InRange(proactivePitch.MouseDeltaY, -60, -1);

        // 抬头后树冠压回画面中部，恢复零垂直位移稳定接近
        var recoveredCrown = new TreeBounds(w / 2 - 130, 220, 260, 340);
        var steady = climbing.AdvanceWithDetection(TimeSpan.FromMilliseconds(220), recoveredCrown, w, h);
        Assert.Equal(PetrifiedTreeApproachPhase.Approaching, steady.Phase);
        Assert.Equal(0, steady.MouseDeltaY);

        // 2. 高位居中丢树（y=40，符合近距/楼梯滑行条件）：先滑行 1.8s（降速直行 W+取消冲刺+主动抬头），1.8s 后再进 Reacquiring
        var lostHigh = new PetrifiedTreeApproachPlanner(walkToF: false);
        var pitchLevel = 0;
        var highCenteredBox = new TreeBounds(w / 2 - 110, 40, 220, 260); // TopRatio ~0.037 <= 0.20, Offset=0
        pitchLevel -= lostHigh.AdvanceWithDetection(TimeSpan.FromMilliseconds(0), highCenteredBox, w, h).MouseDeltaY;
        pitchLevel -= lostHigh.AdvanceWithDetection(TimeSpan.FromMilliseconds(250), null, w, h).MouseDeltaY;

        // 丢失 650ms（>= 600ms 原宽限，但 < 1800ms 近距滑行窗）：仍维持 Approaching 前进并降冲刺、尝试抬头，绝不急刹乱转
        var coastSlow = lostHigh.AdvanceWithDetection(TimeSpan.FromMilliseconds(900), null, w, h);
        pitchLevel -= coastSlow.MouseDeltaY;
        Assert.Equal(PetrifiedTreeApproachPhase.Approaching, coastSlow.Phase);
        Assert.True(coastSlow.DesiredInput.MoveForward);
        Assert.False(coastSlow.DesiredInput.Sprint);
        Assert.InRange(coastSlow.MouseDeltaY, -60, -1);
        Assert.Equal(pitchLevel, lostHigh.ActualPitchUpAppliedPx);
        Assert.InRange(lostHigh.ActualPitchUpAppliedPx, 0, lostHigh.EffectiveMaxTotalPitchUpPx);

        // 超过 1800ms 后进 Reacquiring，且优先垂直抬头（dx=0, dy<0）
        var enterReacquire = lostHigh.AdvanceWithDetection(TimeSpan.FromMilliseconds(2050), null, w, h, 0f);
        pitchLevel -= enterReacquire.MouseDeltaY;
        Assert.Equal(PetrifiedTreeApproachPhase.Reacquiring, enterReacquire.Phase);

        var pitchStep1 = lostHigh.AdvanceWithDetection(TimeSpan.FromMilliseconds(2200), null, w, h, 0f);
        pitchLevel -= pitchStep1.MouseDeltaY;
        Assert.Equal(PetrifiedTreeApproachPhase.Reacquiring, pitchStep1.Phase);
        Assert.Equal(0, pitchStep1.MouseDeltaX);
        Assert.InRange(pitchStep1.MouseDeltaY, -60, -1);
        Assert.Equal(pitchLevel, lostHigh.ActualPitchUpAppliedPx);
        Assert.InRange(lostHigh.ActualPitchUpAppliedPx, 0, lostHigh.EffectiveMaxTotalPitchUpPx);

        // 3. 即使整轮扫视仍未见树，在回正初始朝向后必须跳过 ReacquiringBackstep（禁止楼梯边按 S 后退），直接回正进入 FallbackDirectWalk
        var angle = 0.0f;
        var sawReturnToEntryLog = false;
        var sawBackstep = false;
        ApproachDecision fallback = default;
        var t = 2350;
        for (var i = 0; i < 70; i++)
        {
            var d = lostHigh.AdvanceWithDetection(TimeSpan.FromMilliseconds(t), null, w, h, angle);
            pitchLevel -= d.MouseDeltaY;
            Assert.Equal(pitchLevel, lostHigh.ActualPitchUpAppliedPx);
            Assert.InRange(lostHigh.ActualPitchUpAppliedPx, 0, lostHigh.EffectiveMaxTotalPitchUpPx);
            if (d.TransitionMessage?.Contains("转回初始古树朝向") == true)
            {
                sawReturnToEntryLog = true;
            }
            if (d.Phase == PetrifiedTreeApproachPhase.ReacquiringBackstep)
            {
                sawBackstep = true;
            }
            if (d.Phase == PetrifiedTreeApproachPhase.FallbackDirectWalk)
            {
                fallback = d;
                break;
            }
            angle = (float)((angle + d.MouseDeltaX * 0.25 + 360.0) % 360.0);
            t += 150;
        }

        Assert.True(sawReturnToEntryLog);
        Assert.False(sawBackstep);
        Assert.Equal(PetrifiedTreeApproachPhase.FallbackDirectWalk, fallback.Phase);
        Assert.True(fallback.DesiredInput.MoveForward);
        Assert.True(fallback.MouseDeltaY > 0); // 进入降级前开始恢复水平俯仰

        // 4. 在 FallbackDirectWalk 后续帧中必须分步把剩余抬头量完全归零（不得留下残差）
        for (var i = 0; i < 10 && lostHigh.ActualPitchUpAppliedPx > 0; i++)
        {
            t += 100;
            var settle = lostHigh.AdvanceWithoutDetection(TimeSpan.FromMilliseconds(t));
            pitchLevel -= settle.MouseDeltaY;
            Assert.Equal(pitchLevel, lostHigh.ActualPitchUpAppliedPx);
        }

        Assert.Equal(0, lostHigh.ActualPitchUpAppliedPx);
        Assert.Equal(0, pitchLevel);
    }

    /// <summary>
    /// 标定后覆盖极高/高/中/低/极低灵敏度，在连续多轮高位脱检→重寻失败→降级直至 60s 超时期间：
    /// 实际净抬头量必须严格受硬上限截断，每轮回正后残差必须归零，绝不出现棘轮飙升。
    /// </summary>
    [Theory]
    [InlineData(20.0, 0.08)]
    [InlineData(56.0, 0.08)]
    [InlineData(140.0, 0.08)]
    [InlineData(400.0, 0.08)]
    [InlineData(1120.0, 0.08)]
    [InlineData(2800.0, 0.08)]
    public void PitchBudget_CalibratedMultiCycleReacquire_NeverRatchetsAndRestoresToZero(
        double realPxPerFullWidth,
        double initialOffset)
    {
        const int w = 1920;
        const int h = 1080;
        var planner = new PetrifiedTreeApproachPlanner(walkToF: false);
        var elapsed = TimeSpan.Zero;
        var currentOffset = initialOffset;
        var pitchLevel = 0;
        var angle = 0f;
        var dpp = 90.0 / realPxPerFullWidth;
        var peakPitch = 0;

        // 先通过水平微调完成实际增益标定（触发 _hasCalibratedGain = true）
        for (var i = 0; i < 8; i++)
        {
            var cx = (int)Math.Round(w * (0.5 + currentOffset));
            var calibBox = new TreeBounds(cx - 100, 260, 200, 280);
            var d = planner.AdvanceWithDetection(elapsed, calibBox, w, h, angle);
            pitchLevel -= d.MouseDeltaY;
            currentOffset -= d.MouseDeltaX / realPxPerFullWidth;
            elapsed += TimeSpan.FromMilliseconds(220);
            if (Math.Abs(currentOffset) <= 0.05)
            {
                break;
            }
        }

        // 高位居中连续触发 3 次提前抬头后模拟彻底脱检，运行满 60s
        var highBox = new TreeBounds(w / 2 - 110, 40, 220, 260);
        for (var i = 0; i < 3; i++)
        {
            var d = planner.AdvanceWithDetection(elapsed, highBox, w, h, angle);
            pitchLevel -= d.MouseDeltaY;
            peakPitch = Math.Max(peakPitch, pitchLevel);
            Assert.Equal(pitchLevel, planner.ActualPitchUpAppliedPx);
            Assert.InRange(planner.ActualPitchUpAppliedPx, 0, planner.EffectiveMaxTotalPitchUpPx);
            elapsed += TimeSpan.FromMilliseconds(250);
        }

        while (elapsed.TotalMilliseconds <= 60_500)
        {
            ApproachDecision d;
            if (planner.ShouldRunTreeDetection(elapsed))
            {
                float? cam = planner.ShouldReadCameraAngle() ? angle : null;
                d = planner.AdvanceWithDetection(elapsed, null, w, h, cam);
            }
            else
            {
                d = planner.AdvanceWithoutDetection(elapsed);
            }

            pitchLevel -= d.MouseDeltaY;
            peakPitch = Math.Max(peakPitch, pitchLevel);
            Assert.Equal(pitchLevel, planner.ActualPitchUpAppliedPx);
            Assert.InRange(planner.ActualPitchUpAppliedPx, 0, planner.EffectiveMaxTotalPitchUpPx);

            // 验证每轮进入 FallbackDirectWalk 后连续几帧内必能完全清零俯仰残差
            if (d.Phase == PetrifiedTreeApproachPhase.FallbackDirectWalk && d.MouseDeltaY == 0 && planner.ActualPitchUpAppliedPx > 0)
            {
                Assert.Fail($"t={elapsed.TotalMilliseconds}ms 降级直走已停止回正但仍残留 {planner.ActualPitchUpAppliedPx}px。");
            }

            if (d.IsTimedOut)
            {
                break;
            }

            if (d.MouseDeltaX != 0)
            {
                angle = (float)((angle + d.MouseDeltaX * dpp + 360.0) % 360.0);
            }

            elapsed += TimeSpan.FromMilliseconds(d.MouseDeltaX != 0 || d.MouseDeltaY != 0 ? 90 : 100);
        }

        Assert.InRange(peakPitch, 1, planner.EffectiveMaxTotalPitchUpPx);
    }

    /// <summary>
    /// 高灵敏度（5x 及更高）标定后，俯仰单步必须突破旧 45px 下限按比例缩小，避免一次抬头过冲。
    /// </summary>
    [Theory]
    [InlineData(56.0, 0.25)]
    [InlineData(20.0, 0.08)]
    public void PitchUp_HighSensitivityCalibrated_ScalesBelowOld45PxFloor(double realPxPerFullWidth, double initialOffset)
    {
        const int w = 1920;
        const int h = 1080;
        var planner = new PetrifiedTreeApproachPlanner(walkToF: false);
        var elapsed = TimeSpan.Zero;
        var offset = initialOffset;

        // 完成高灵敏度水平标定并稳定在死区内（使用较窄框体避免 20px 极端高灵敏度首步触发贴边丢弃反馈的独立边界）
        for (var i = 0; i < 8; i++)
        {
            var cx = (int)Math.Round(w * (0.5 + offset));
            var d = planner.AdvanceWithDetection(elapsed, new TreeBounds(cx - 40, 260, 80, 280), w, h);
            offset -= d.MouseDeltaX / realPxPerFullWidth;
            elapsed += TimeSpan.FromMilliseconds(220);
            if (planner.EstimatedSteerGainPx < 100 && Math.Abs(offset) <= 0.05 && d.MouseDeltaX == 0)
            {
                break;
            }
        }

        Assert.True(planner.EstimatedSteerGainPx < 100, $"实际增益={planner.EstimatedSteerGainPx}");

        // 传入高位树框（若前一帧刚转向则多推一帧纯直线帧以脱离 prevHadSteer 过滤）
        var pitchDecision = planner.AdvanceWithDetection(elapsed, new TreeBounds(w / 2 - 110, 40, 220, 260), w, h);
        if (pitchDecision.MouseDeltaY == 0)
        {
            elapsed += TimeSpan.FromMilliseconds(220);
            pitchDecision = planner.AdvanceWithDetection(elapsed, new TreeBounds(w / 2 - 110, 40, 220, 260), w, h);
        }

        Assert.InRange(Math.Abs(pitchDecision.MouseDeltaY), 1, 44);
        Assert.InRange(planner.ActualPitchUpAppliedPx, 1, planner.EffectiveMaxTotalPitchUpPx);
    }

    /// <summary>
    /// 重寻回正必须使用 ReacquireMaxDeltaPx=400 并在步数条件之外校验最终角差：
    /// 0.05°/px 可在 6 步内回正到 25° 内才继续；0.04°/px（残差仍超 25°）与 0.02°/px 未回正时必须原地停步释放，严禁盲目后退或直走。
    /// </summary>
    [Theory]
    [InlineData(0.05, false, true)]
    [InlineData(0.05, true, true)]
    [InlineData(0.04, false, false)]
    [InlineData(0.04, true, false)]
    [InlineData(0.02, false, false)]
    [InlineData(0.02, true, false)]
    public void Reacquiring_ReturnToEntry_UsesMax400AndHoldsWhenNotAligned(
        double dpp,
        bool suppressBackstep,
        bool shouldCompleteReturn)
    {
        const int w = 1920;
        const int h = 1080;
        var planner = new PetrifiedTreeApproachPlanner(walkToF: false);
        var elapsed = TimeSpan.Zero;
        var angle = 0f;

        // 构造普通中低位框（或楼梯高位框）：先首帧记录丢树起点，再跨过宽限期进入重寻
        var initialBox = suppressBackstep
            ? new TreeBounds(w / 2 - 110, 40, 220, 260)
            : new TreeBounds(w / 2 - 100, 300, 200, 260);
        planner.AdvanceWithDetection(elapsed, initialBox, w, h, angle);
        elapsed += TimeSpan.FromMilliseconds(220);
        planner.AdvanceWithDetection(elapsed, null, w, h, angle);
        elapsed += TimeSpan.FromMilliseconds(2050);

        var enteredReacquire = planner.AdvanceWithDetection(elapsed, null, w, h, angle);
        Assert.Equal(PetrifiedTreeApproachPhase.Reacquiring, enteredReacquire.Phase);

        var maxReturnDx = 0;
        var sawReturnLog = false;
        var sawBackstepOrFallback = false;
        var sawHoldLog = false;
        var sawAlignedLog = false;
        double finalResidualDeg = double.NaN;

        for (var i = 0; i < 120; i++)
        {
            elapsed += TimeSpan.FromMilliseconds(150);
            var d = planner.AdvanceWithDetection(elapsed, null, w, h, angle);

            if (d.TransitionMessage?.Contains("先将视角转回初始古树朝向") == true)
            {
                sawReturnLog = true;
            }

            if (sawReturnLog && d.MouseDeltaX != 0)
            {
                maxReturnDx = Math.Max(maxReturnDx, Math.Abs(d.MouseDeltaX));
            }

            if (d.TransitionMessage?.Contains("未能在限定步数内回正初始朝向") == true)
            {
                sawHoldLog = true;
            }

            if (d.TransitionMessage?.Contains("已回正初始朝向") == true)
            {
                sawAlignedLog = true;
            }

            if (d.Phase is PetrifiedTreeApproachPhase.ReacquiringBackstep or PetrifiedTreeApproachPhase.FallbackDirectWalk)
            {
                sawBackstepOrFallback = true;
                finalResidualDeg = Math.Abs(((0.0 - angle + 540.0) % 360.0) - 180.0);
                break;
            }

            if (sawHoldLog)
            {
                Assert.Equal(PetrifiedTreeApproachPhase.Reacquiring, d.Phase);
                Assert.Equal(MovementInputState.Released, d.DesiredInput);
                Assert.Equal(0, d.MouseDeltaX);
                if (i > 100 && planner.ActualPitchUpAppliedPx == 0)
                {
                    break;
                }
            }

            angle = (float)((angle + d.MouseDeltaX * dpp + 360.0) % 360.0);
        }

        Assert.True(sawReturnLog);
        Assert.Equal(400, maxReturnDx);

        if (shouldCompleteReturn)
        {
            Assert.True(sawBackstepOrFallback);
            Assert.InRange(finalResidualDeg, 0.0, 25.0);
            Assert.False(sawHoldLog);
        }
        else
        {
            Assert.False(sawBackstepOrFallback);
            Assert.True(sawHoldLog);
            Assert.False(sawAlignedLog);
            Assert.Equal(0, planner.ActualPitchUpAppliedPx);
        }
    }

    /// <summary>
    /// 进入重寻时已有初始朝向基准，但回正阶段突然缺失朝向反馈时，不得跳过残差校验进入后退或直走。
    /// </summary>
    [Fact]
    public void Reacquiring_ReturnToEntry_MissingCameraAngleHoldsSafely()
    {
        const int w = 1920;
        const int h = 1080;
        var planner = new PetrifiedTreeApproachPlanner(walkToF: false);
        var elapsed = TimeSpan.Zero;
        var angle = 0f;

        planner.AdvanceWithDetection(elapsed, new TreeBounds(w / 2 - 100, 300, 200, 260), w, h, angle);
        elapsed += TimeSpan.FromMilliseconds(700);
        planner.AdvanceWithDetection(elapsed, null, w, h, angle);

        var enteredReturn = false;
        for (var i = 0; i < 80; i++)
        {
            elapsed += TimeSpan.FromMilliseconds(150);
            var d = planner.AdvanceWithDetection(elapsed, null, w, h, angle);
            if (d.TransitionMessage?.Contains("先将视角转回初始古树朝向") == true)
            {
                enteredReturn = true;
                angle = (float)((angle + d.MouseDeltaX * 0.25 + 360.0) % 360.0);
                break;
            }

            angle = (float)((angle + d.MouseDeltaX * 0.25 + 360.0) % 360.0);
        }

        Assert.True(enteredReturn);

        // 突然丢失朝向反馈后，必须停步保持释放，不得盲目进入后退或降级直走
        for (var i = 0; i < 5; i++)
        {
            elapsed += TimeSpan.FromMilliseconds(150);
            var hold = planner.AdvanceWithDetection(elapsed, null, w, h, cameraAngleDeg: null);
            Assert.Equal(PetrifiedTreeApproachPhase.Reacquiring, hold.Phase);
            Assert.Equal(MovementInputState.Released, hold.DesiredInput);
            Assert.Equal(0, hold.MouseDeltaX);
        }
    }

    /// <summary>
    /// 复现 2026-12-19 步行模式实机日志：近距正中大框后闪出单帧右边缘小假框时，
    /// 必须忽略该突变假框并保留近距/楼梯保护（不急刹右转、不覆盖末次真框记忆、步行滑行 2600ms、重寻不按 S 后退）。
    /// </summary>
    [Fact]
    public void WalkMode_SingleFrameSpuriousEdgeJump_PreservesCloseCoastAndNoBackstep()
    {
        const int w = 1920;
        const int h = 1080;
        var planner = new PetrifiedTreeApproachPlanner(walkToF: true);
        var closeTrueBox = new TreeBounds(822, 6, 241, 420);     // 偏移≈-0.01，顶比≈0.01，面积≈0.049
        var spuriousRightBox = new TreeBounds(1787, 172, 127, 215); // 偏移≈+0.46，面积≈0.013（贴右边假框）

        var start = planner.AdvanceWithDetection(TimeSpan.FromMilliseconds(0), closeTrueBox, w, h);
        Assert.Equal(PetrifiedTreeApproachPhase.Approaching, start.Phase);
        Assert.True(start.DesiredInput.MoveForward);
        Assert.False(start.DesiredInput.Sprint);

        // 0.628s 后闪出 1 帧边缘小假框：不得急刹切 Realigning、不得转向或误发俯仰
        var spurious = planner.AdvanceWithDetection(TimeSpan.FromMilliseconds(628), spuriousRightBox, w, h);
        Assert.Equal(PetrifiedTreeApproachPhase.Approaching, spurious.Phase);
        Assert.True(spurious.DesiredInput.MoveForward);
        Assert.Equal(0, spurious.MouseDeltaX);
        Assert.Equal(0, spurious.MouseDeltaY);

        // 随后假框消失：步行模式在 2400ms（< 2600ms 步行近距滑行宽限）仍稳步直行；满 2600ms 才进 Reacquiring
        var stillCoasting = planner.AdvanceWithDetection(TimeSpan.FromMilliseconds(3028), null, w, h);
        Assert.Equal(PetrifiedTreeApproachPhase.Approaching, stillCoasting.Phase);
        Assert.True(stillCoasting.DesiredInput.MoveForward);

        var enteredReacquire = planner.AdvanceWithDetection(TimeSpan.FromMilliseconds(3228), null, w, h, 0f);
        Assert.Equal(PetrifiedTreeApproachPhase.Reacquiring, enteredReacquire.Phase);
        // 确认未丢失原近距真框记忆（日志中仍为原正前方框，而非右边假框）
        Assert.Contains("822,6,241x420", enteredReacquire.TransitionMessage);

        // 扫视未果回正后仍须跳过 S 后退（楼梯保护未因假框丢失）
        var angle = 0f;
        var t = 3378;
        var sawBackstep = false;
        var sawFallback = false;
        for (var i = 0; i < 80; i++)
        {
            var d = planner.AdvanceWithDetection(TimeSpan.FromMilliseconds(t), null, w, h, angle);
            if (d.Phase == PetrifiedTreeApproachPhase.ReacquiringBackstep)
            {
                sawBackstep = true;
            }
            if (d.Phase == PetrifiedTreeApproachPhase.FallbackDirectWalk)
            {
                sawFallback = true;
                break;
            }
            angle = (float)((angle + d.MouseDeltaX * 0.25 + 360.0) % 360.0);
            t += 150;
        }

        Assert.False(sawBackstep);
        Assert.True(sawFallback);
    }

    /// <summary>
    /// 若连续两帧出现位置与面积一致的跳变框（而非单帧误检），第 2 帧必须正常采信并进入 Realigning 对准。
    /// </summary>
    [Fact]
    public void Approaching_TwoConsistentJumpFrames_AcceptsNewTargetOnSecondFrame()
    {
        const int w = 1920;
        const int h = 1080;
        var planner = new PetrifiedTreeApproachPlanner(walkToF: true);
        var closeTrueBox = new TreeBounds(822, 6, 241, 420);
        var shiftedBox = new TreeBounds(1600, 200, 120, 200);

        planner.AdvanceWithDetection(TimeSpan.FromMilliseconds(0), closeTrueBox, w, h);
        var first = planner.AdvanceWithDetection(TimeSpan.FromMilliseconds(300), shiftedBox, w, h);
        Assert.Equal(PetrifiedTreeApproachPhase.Approaching, first.Phase);
        Assert.Equal(0, first.MouseDeltaX);

        var second = planner.AdvanceWithDetection(TimeSpan.FromMilliseconds(550), shiftedBox, w, h);
        Assert.Equal(PetrifiedTreeApproachPhase.Realigning, second.Phase);
        Assert.True(second.MouseDeltaX > 0);
    }

    /// <summary>
    /// 复现 R2-A 滑行中后段单帧假框突破：无论步行（1300/1500/2500ms）还是冲刺（1300/1500ms），
    /// 只要仍处于丢失/近距滑行期，单帧边缘小假框均须被过滤，不得覆盖近距真框记忆或丢失楼梯防后退保护。
    /// </summary>
    [Theory]
    [InlineData(true, 250, 1300)]
    [InlineData(true, 250, 1500)]
    [InlineData(true, 250, 2500)]
    [InlineData(true, 500, 3050)]
    [InlineData(false, 250, 1300)]
    [InlineData(false, 250, 1500)]
    public void CloseCoastLateStage_SingleFrameSpuriousJump_RemainsFilteredAndKeepsNoBackstep(
        bool walkToF,
        int lossStartMs,
        int fakeFrameMs)
    {
        const int w = 1920;
        const int h = 1080;
        var planner = new PetrifiedTreeApproachPlanner(walkToF);
        var closeTrueBox = new TreeBounds(822, 6, 241, 420);
        var spuriousRightBox = new TreeBounds(1787, 172, 127, 215);

        planner.AdvanceWithDetection(TimeSpan.Zero, closeTrueBox, w, h);
        // 丢树推进到指定滑行时刻（全部处于对应 CloseLossCoast 宽限内）
        for (var t = lossStartMs; t < fakeFrameMs; t += 250)
        {
            var missing = planner.AdvanceWithDetection(TimeSpan.FromMilliseconds(t), null, w, h);
            Assert.Equal(PetrifiedTreeApproachPhase.Approaching, missing.Phase);
        }

        // 在滑行中后段注入同款单帧右边缘假框：仍须过滤并保持前进，不得急刹右转
        var filtered = planner.AdvanceWithDetection(TimeSpan.FromMilliseconds(fakeFrameMs), spuriousRightBox, w, h);
        Assert.Equal(PetrifiedTreeApproachPhase.Approaching, filtered.Phase);
        Assert.True(filtered.DesiredInput.MoveForward);
        Assert.Equal(0, filtered.MouseDeltaX);

        // 随后恢复 null 直至超过对应近距滑行宽限，进入 Reacquiring 且仍保留原真框记忆与楼梯不后退保护
        var coastLimitMs = walkToF ? 2600 : 1800;
        var reacquireAtMs = lossStartMs + coastLimitMs;
        ApproachDecision entered = default;
        for (var t = fakeFrameMs + 250; t <= reacquireAtMs + 250; t += 250)
        {
            entered = planner.AdvanceWithDetection(TimeSpan.FromMilliseconds(t), null, w, h, 0f);
            if (entered.Phase == PetrifiedTreeApproachPhase.Reacquiring)
            {
                break;
            }
        }

        Assert.Equal(PetrifiedTreeApproachPhase.Reacquiring, entered.Phase);
        Assert.Contains("822,6,241x420", entered.TransitionMessage);

        var angle = 0f;
        var simT = reacquireAtMs + 400;
        var sawBackstep = false;
        var sawFallback = false;
        for (var i = 0; i < 80; i++)
        {
            var d = planner.AdvanceWithDetection(TimeSpan.FromMilliseconds(simT), null, w, h, angle);
            if (d.Phase == PetrifiedTreeApproachPhase.ReacquiringBackstep)
            {
                sawBackstep = true;
            }

            if (d.Phase == PetrifiedTreeApproachPhase.FallbackDirectWalk)
            {
                sawFallback = true;
                break;
            }

            angle = (float)((angle + d.MouseDeltaX * 0.25 + 360.0) % 360.0);
            simT += 150;
        }

        Assert.False(sawBackstep);
        Assert.True(sawFallback);
    }

    /// <summary>
    /// 慢推理/卡顿场景：t=0 见近距真框后无任何前置 null 空检测，直到 t=1500ms 才首次检出右边缘小假框时，
    /// 仍须按“两帧一致才采信”过滤首帧假框并保留真框记忆；若下一帧确实仍在同位置且面积相近，则第 2 帧正常采信。
    /// </summary>
    [Fact]
    public void Approaching_LateFirstFrameSpuriousJumpWithoutPriorNull_FilteredThenAcceptedIfConsistent()
    {
        const int w = 1920;
        const int h = 1080;
        var planner = new PetrifiedTreeApproachPlanner(walkToF: true);
        var closeTrueBox = new TreeBounds(822, 6, 241, 420);
        var spuriousRightBox = new TreeBounds(1787, 172, 127, 215);

        planner.AdvanceWithDetection(TimeSpan.Zero, closeTrueBox, w, h);

        // 模拟单帧推理卡顿 1500ms（期间无 null 检测），首帧即遇到右边缘小假框
        var lateFirst = planner.AdvanceWithDetection(TimeSpan.FromMilliseconds(1500), spuriousRightBox, w, h);
        Assert.Equal(PetrifiedTreeApproachPhase.Approaching, lateFirst.Phase);
        Assert.True(lateFirst.DesiredInput.MoveForward);
        Assert.Equal(0, lateFirst.MouseDeltaX);
        Assert.Equal(0, lateFirst.MouseDeltaY);

        // 下一帧若同样位于该位置且面积一致（非单帧误检），第 2 帧正常采信进入 Realigning
        var consistentSecond = planner.AdvanceWithDetection(TimeSpan.FromMilliseconds(1720), spuriousRightBox, w, h);
        Assert.Equal(PetrifiedTreeApproachPhase.Realigning, consistentSecond.Phase);
        Assert.True(consistentSecond.MouseDeltaX > 0);
    }

    /// <summary>
    /// 居中且仅底部贴边的古树框（如 1080p 下 (760,250,400,830)）不得跳过失速检测：
    /// 宽度无增长达裁切失速阈值时应触发侧向绕行；宽度持续增长时不误触发绕行。
    /// </summary>
    [Fact]
    public void BottomClippedOnly_StalledWithoutWidthGrowth_TriggersDodge_WhileGrowingDoesNot()
    {
        const int w = 1920;
        const int h = 1080;

        // 1. 宽度恒定受阻：建基线(700ms) + 无宽度增长(2500ms) 后触发绕行
        var stalledPlanner = new PetrifiedTreeApproachPlanner(walkToF: false);
        var fixedBottomBox = new TreeBounds(760, 250, 400, 830);
        ApproachDecision last = default;
        for (var t = 0; t <= 4_500; t += 250)
        {
            last = stalledPlanner.AdvanceWithDetection(TimeSpan.FromMilliseconds(t), fixedBottomBox, w, h);
            if (last.Phase == PetrifiedTreeApproachPhase.DodgingStrafe)
            {
                break;
            }
        }

        Assert.Equal(PetrifiedTreeApproachPhase.DodgingStrafe, last.Phase);
        Assert.False(last.DesiredInput.Sprint);

        // 2. 宽度持续增长 >= 4%：保持 Approaching，不误绕行
        var growingPlanner = new PetrifiedTreeApproachPlanner(walkToF: false);
        var boxWidth = 320;
        for (var t = 0; t <= 4_500; t += 250)
        {
            var growingBox = new TreeBounds(w / 2 - boxWidth / 2, 250, boxWidth, 830);
            var d = growingPlanner.AdvanceWithDetection(TimeSpan.FromMilliseconds(t), growingBox, w, h);
            Assert.Equal(PetrifiedTreeApproachPhase.Approaching, d.Phase);
            boxWidth += 16;
        }
    }
}
