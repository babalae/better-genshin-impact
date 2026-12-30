using BetterGenshinImpact.GameTask.AutoPick.Assets;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Input;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Recognition.ONNX;
using BetterGenshinImpact.Core.Simulator.Extensions;
using BetterGenshinImpact.GameTask.Model.Area;
using BetterGenshinImpact.GameTask.Runtime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using Vanara.PInvoke;
using static BetterGenshinImpact.GameTask.Common.TaskControl;

namespace BetterGenshinImpact.GameTask.Common.Job;

/// <summary>
/// 扫描拾取任务
/// 请在安全地区使用
/// </summary>
public class ScanPickTask
{
    /// <summary>
    /// 本次运行使用的运行环境
    /// </summary>
    private readonly GameRuntime _runtime;

    /// <summary>
    /// 配置根
    /// </summary>
    private readonly AllConfig _config;

    /// <summary>
    /// 构造时的输入坐标缩放比例快照
    /// </summary>
    private readonly double _dpi;

    /// <summary>
    /// 构造时的捕获窗口区域快照
    /// </summary>
    private readonly RECT _realCaptureRect;

    /// <summary>
    /// 创建扫描拾取任务
    /// </summary>
    /// <param name="runtime">本次运行使用的运行环境</param>
    /// <param name="config">配置根</param>
    public ScanPickTask(GameRuntime runtime, AllConfig config)
    {
        _runtime = runtime;
        _config = config;
        _dpi = runtime.SystemInfo.DpiScale;
        _realCaptureRect = runtime.SystemInfo.CaptureAreaRect;
    }

    public async Task Start(CancellationToken ct, int? seconds = null)
    {
        try
        {
            await DoOnce(ct, seconds);
        }
        catch (Exception e)
        {
            Logger.LogDebug(e, "拾取周边物品异常");
            Logger.LogError("拾取周边物品异常: {Msg}", e.Message);
        }
        finally
        {
            _runtime.MaskWindowDrawingBoard.ClearAll();
        }
    }

    public async Task DoOnce(CancellationToken ct, int? seconds = null)
    {
        // 每次扫描独立持有模型，结束或取消时释放，允许同一任务实例再次扫描。
        using var predictor = App.ServiceProvider.GetRequiredService<BgiOnnxFactory>().CreateYoloPredictor(BgiOnnxModel.BgiWorld);
        var sec = seconds ?? _config.AutoFightConfig.PickDropsAfterFightSeconds;
        Stopwatch timeoutStopwatch = Stopwatch.StartNew();
        TimeSpan finishTime = TimeSpan.FromSeconds(sec);

        InputHub.Foreground.SimulateAction(GIActions.Drop);
        await ResetCamera(ct);

        Logger.LogInformation("拾取跟踪 v7，常规扫描 {Seconds} 秒", sec);
        Rect? previous = null;
        var promptFrames = 0;
        var stillFrames = 0;
        var stalledFrames = 0;
        Rect? stallAnchor = null;
        var tail = new PickupTail();
        var scale = _realCaptureRect.Width / 1920.0;
        var lastSide = 0;
        var pendingSide = 0;
        while (sec > 0 && !ct.IsCancellationRequested)
        {
            var (hasItems, pickItems, prompt) = DetectPickableItems(predictor);
            // 到时只处理当前视野内的物品，停步给按键、动画和截图留出时间。
            var overtime = timeoutStopwatch.Elapsed - finishTime;
            if (overtime >= TimeSpan.Zero)
            {
                var wasActive = tail.Active;
                if (!tail.Continue(overtime, hasItems, prompt))
                {
                    Logger.LogInformation("拾取结束当前视野候选={Count} 交互提示={Visible} 收尾={Tail} 超出常规时长={Ms}ms",
                        pickItems.Count, prompt, tail.Active, (int)overtime.TotalMilliseconds);
                    if (hasItems)
                    {
                        var lastTarget = SelectTarget(pickItems, previous, scale);
                        Logger.LogInformation("拾取末帧候选位置 dx={Dx} bottom={Bottom}",
                            CenterX(lastTarget) / scale - 960, lastTarget.Bottom / scale);
                    }
                    break;
                }
                if (!wasActive)
                    Logger.LogInformation("拾取收尾开始 视野候选={Count} 交互提示={Visible}", pickItems.Count, prompt);
                if (!wasActive || prompt || !hasItems)
                {
                    previous = null;
                    await _runtime.Delay(wasActive ? 180 : 350, ct);
                    continue;
                }
                // 定位只依据复查后的光柱，不在收尾阶段转动镜头搜索新目标。
            }
            if (!hasItems || prompt) lastSide = pendingSide = 0;
            // 给原有白名单拾取器留出识别和连续拾取时间，不直接按交互键。
            if (prompt && ++promptFrames <= 6)
            {
                previous = null;
                Logger.LogDebug("拾取提示可见，停步等待自动拾取");
                await _runtime.Delay(180, ct);
                continue;
            }
            if (!prompt) promptFrames = 0;
            // Logger.LogInformation("存在可拾取物品: {0}", hasItems);
            if (!hasItems)
            {
                previous = null;
                InputHub.ReleaseAll();
                await ResetCamera(ct);
                for (var i = 0; i < 10 && timeoutStopwatch.Elapsed < finishTime; i++)
                {
                    InputHub.Foreground.Mouse.MoveMouseBy(400, 0);
                    if (i > 5) //前期不考虑移动扫描
                        await WalkByDirection(ct, GIActions.MoveForward, 100);
                    InputHub.Foreground.SimulateAction(GIActions.Drop);
                    await _runtime.Delay(300, ct);
                    (hasItems, pickItems, prompt) = DetectPickableItems(predictor);
                    if (prompt || hasItems) break;
                }
            }

            // 一整圈都没有发现物品时，不要提前结束扫描，继续按配置时长扫描
            if (!hasItems || (prompt && promptFrames == 0))
            {
                continue;
            }

            // 扫圈中命中物品时相机已转到物品方向，保持当前视角直接移动；
            // 检测坐标只在当前视角下有效，回正相机会让物品移出视野、坐标失效

            // 按光柱底部中心选点。同一目标小幅位移时优先续跟，避免多个掉落物抢占方向。

            var target = SelectTarget(pickItems, previous, scale);
            var dx = (CenterX(target) - _realCaptureRect.Width / 2.0) / scale;
            var bottom = target.Bottom / scale;
            var dy = 830 - bottom;
            var near = Math.Abs(dx) <= 85 && Math.Abs(dy) <= 70;
            stillFrames = near && previous.HasValue ? stillFrames + 1 : 0;
            // 连续短按后光柱几乎不动，多为地形遮挡或远景误识别。换轴绕开障碍后重新观察。
            // 比较整段位移，避免把连续缓慢靠近误判为停滞。
            if (near || previous == null || stalledFrames == 0) stallAnchor = previous;
            stalledFrames = !near && stallAnchor is { } last &&
                            Math.Abs(CenterX(last) - CenterX(target)) < 14 * scale &&
                            Math.Abs(last.Bottom - target.Bottom) < 18 * scale
                ? stalledFrames + 1 : 0;
            if (stalledFrames >= 4)
            {
                var (direction, duration) = GetDetour(dx, dy);
                Logger.LogDebug("拾取目标位置停滞，换轴重测 {Direction}", direction);
                previous = null;
                stalledFrames = 0;
                lastSide = direction == GIActions.MoveLeft ? -1 : direction == GIActions.MoveRight ? 1 : 0;
                pendingSide = 0;
                await WalkByDirection(ct, direction, duration);
                await _runtime.Delay(250, ct);
                continue;
            }
            // 近处光柱被角色遮住时，另一侧的候选可能持续出现，单纯等两帧仍会来回横移。
            // 先沿原目标的纵向补一步，再用下一帧决定是否真的需要反向。
            if (!prompt && previous is { } prior && lastSide != 0)
            {
                var oldDx = (CenterX(prior) - _realCaptureRect.Width / 2.0) / scale;
                var oldDy = 830 - prior.Bottom / scale;
                if (ShouldProbeBeforeReversal(lastSide, oldDx, oldDy, dx, dy))
                {
                    Logger.LogDebug("拾取近处目标切换，纵向探测后复查");
                    previous = null;
                    stalledFrames = stillFrames = 0;
                    pendingSide = -lastSide;
                    await WalkByDirection(ct, oldDy < -70 ? GIActions.MoveBackward : GIActions.MoveForward, 200);
                    await _runtime.Delay(230, ct);
                    continue;
                }
            }
            previous = target;
            Logger.LogDebug("拾取跟踪 dx={Dx} bottom={Bottom} 候选={Count}", dx, bottom, pickItems.Count);

            // 进入拾取范围先静止，若一直无提示再小步向前探测。
            if (near) pendingSide = 0;
            if (!near || stillFrames >= 2)
            {
                // 左右方向突然反转时先停一步，连续两帧确认后才允许反向。
                var side = ShouldStrafe(dx, dy) ? Math.Sign(dx) : 0;
                if (side != 0 && lastSide == -side && pendingSide != side)
                {
                    pendingSide = side;
                    Logger.LogDebug("拾取反向待确认，停步复测");
                    await _runtime.Delay(180, ct);
                    continue;
                }
                pendingSide = 0;
                if (side != 0) lastSide = side;
                await MoveTowardsItem(dx, dy, near, side != 0, ct);
                stillFrames = 0;
            }
            await _runtime.Delay(230, ct);
        }
        InputHub.ReleaseAll();
        InputHub.Foreground.SimulateAction(GIActions.Drop);
    }

    /// <summary>仅在失去近处目标并跳到另一侧光柱时补步，保留同一光柱的正常微调。</summary>
    internal static bool ShouldProbeBeforeReversal(int lastSide, double oldDx, double oldDy, double dx, double dy) =>
        Math.Sign(oldDx) == lastSide && Math.Sign(dx) == -lastSide &&
        Math.Abs(oldDx) <= 320 && Math.Abs(oldDy) <= 180 &&
        Math.Abs(dx - oldDx) >= 240 && ShouldStrafe(dx, dy);

    /// <summary>正常移动和脱困共用同一横移判定，避免脱困继续撞向障碍。</summary>
    private static bool ShouldStrafe(double dx, double dy) =>
        Math.Abs(dx) > 85 && Math.Abs(dx) >= 1.4 * Math.Abs(dy);

    /// <summary>横移受阻时，近处后撤留出绕行空间，远处向前靠近。纵向受阻时沿用侧移。</summary>
    internal static (GIActions Direction, int Duration) GetDetour(double dx, double dy)
    {
        if (ShouldStrafe(dx, dy))
            return (dy > 70 ? GIActions.MoveForward : GIActions.MoveBackward, 300);
        return (dx < 0 ? GIActions.MoveLeft : GIActions.MoveRight, 130);
    }

    /// <summary>光柱水平中心，避免宽框左边缘产生偏差。</summary>
    private static double CenterX(Rect r) => r.X + r.Width / 2.0;

    /// <summary>保留接近上次位置的候选，丢失后重新选择离角色最近的光柱。</summary>
    private static Rect SelectTarget(List<Rect> items, Rect? previous, double scale)
    {
        if (previous is { } last)
        {
            var match = items.MinBy(r => Math.Pow(CenterX(r) - CenterX(last), 2) +
                                         4 * Math.Pow(r.Bottom - last.Bottom, 2));
            if (Math.Abs(CenterX(match) - CenterX(last)) < 240 * scale &&
                Math.Abs(match.Bottom - last.Bottom) < 130 * scale)
                return match;
        }

        return items.MinBy(r => Math.Pow(CenterX(r) - 960 * scale, 2) +
                                4 * Math.Pow(r.Bottom - 830 * scale, 2));
    }

    /// <summary>单轴短按后释放。左右转向不受底边限制，避免对向键同时按下或推理期间持续移动。</summary>
    private async Task MoveTowardsItem(double dx, double dy, bool probe, bool horizontal, CancellationToken ct)
    {

        var direction = horizontal
            ? (dx < 0 ? GIActions.MoveLeft : GIActions.MoveRight)
            : (dy >= 0 || probe ? GIActions.MoveForward : GIActions.MoveBackward);
        var distance = horizontal ? Math.Abs(dx) : Math.Abs(dy) * 1.6;
        var duration = probe ? 50 : Math.Clamp((int)(distance * 0.30), 50, 155);
        await WalkByDirection(ct, direction, duration);
    }
    /// <summary>
    /// Detects pickable items in the current view
    /// </summary>
    /// <returns>A tuple containing whether items were found and the list of pickable items</returns>
    private (bool hasItems, List<Rect> pickItems, bool prompt) DetectPickableItems(BgiYoloPredictor predictor)
    {
        using var ra = _runtime.CaptureToRectArea();
        var resultDic = predictor.Detect(ra);
        // 过滤出可拾取物品
        var pickItems = resultDic.Where(x => x.Key is "drops" or "ore")
            .SelectMany(x => x.Value).Where(IsWorldTarget).ToList();
        using var key = ra.Find(AutoPickAssets.Get(ra, _config.AutoPickConfig.PickKey).PickRo);
        return (pickItems.Count > 0, pickItems, !key.IsEmpty());
    }

    /// <summary>排除光柱底端落在小地图、顶部菜单、队伍头像及底部血条内的误检。</summary>
    private bool IsWorldTarget(Rect rect)
    {
        var scale = _realCaptureRect.Width / 1920.0;
        var x = CenterX(rect) / scale;
        var y = rect.Bottom / scale;
        var hud = (x < 305 && y < 275) || (x > 1300 && y < 116) ||
                  (x > 1760 && y is > 248 and < 600) ||
                  (x is > 725 and < 1195 && y > 1000);
        if (hud) Logger.LogDebug("忽略界面候选 x={X} bottom={Y}", x, y);
        return !hud;
    }

    /// <summary>记录移动方向，在短按结束或取消时确保松键。</summary>
    private async Task WalkByDirection(CancellationToken ct, GIActions act, int ms = 1000)
    {
        Logger.LogDebug("拾取移动 {Direction} {Duration}ms", act, ms);
        InputHub.Foreground.SimulateAction(act, KeyType.KeyDown);
        try { await Task.Delay(ms, ct); }
        finally { InputHub.Foreground.SimulateAction(act, KeyType.KeyUp); }
    }

    // 回正 并下移视角
    private async Task ResetCamera(CancellationToken ct)
    {
        InputHub.Foreground.Mouse.MiddleButtonClick();
        await _runtime.Delay(500, ct);
        InputHub.Foreground.Mouse.MoveMouseBy(0, (int)(500 * _dpi));
        await _runtime.Delay(100, ct);
    }
}
