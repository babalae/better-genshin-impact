using BetterGenshinImpact.Core.Input;
using BetterGenshinImpact.GameTask.Common;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Service;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.GameTask.Operator;

/// <summary>
/// 替 AI 助手和对外接口操作游戏：把游戏切到前台、执行一组键鼠动作。
/// 前台输入会发给当前前台窗口，因此执行前和执行中都确认游戏在前台，不在时立即停下
/// </summary>
public sealed class GameInputPerformer(TaskStopService taskStopService, ILogger<GameInputPerformer> logger)
{
    /// <summary>
    /// 一次最多执行的动作数量
    /// </summary>
    public const int MaxSteps = 100;

    /// <summary>
    /// 一次最长的执行时间，只计算填写的持续时间
    /// </summary>
    private const int MaxTotalMs = 60_000;

    /// <summary>
    /// 每次尝试切到前台后等待多久
    /// </summary>
    private const int ActivationTimeoutMs = 800;

    /// <summary>
    /// 检查游戏是否已到前台的间隔
    /// </summary>
    private const int ActivationPollMs = 50;

    /// <summary>
    /// 切到前台后留给游戏恢复响应的时间
    /// </summary>
    private const int ActivationSettleMs = 200;

    /// <summary>
    /// 键鼠只有一套，同时收到的多组动作依次执行
    /// </summary>
    private readonly SemaphoreSlim _lock = new(1, 1);

    /// <summary>
    /// 把游戏窗口切到前台，最小化时先还原；已经在前台，或输入不依赖前台（网页版）时直接返回
    /// </summary>
    /// <param name="runtime">运行环境</param>
    /// <param name="ct">取消令牌</param>
    /// <exception cref="InvalidOperationException">多次尝试后仍不在前台</exception>
    public static async Task ActivateAsync(GameRuntime runtime, CancellationToken ct)
    {
        var window = runtime.Window;
        if (!window.RequiresForeground)
        {
            return;
        }

        // 从温和到强硬。最后一种会先最小化全部窗口，系统不允许本程序切换前台窗口时才用得到
        Action[] attempts =
        [
            window.Activate,
            () => SystemControl.FocusWindow(window.Handle),
            () => SystemControl.MinimizeAndActivateWindow(window.Handle)
        ];
        foreach (var activate in attempts)
        {
            if (window.IsForeground)
            {
                return;
            }

            activate();
            for (var waited = 0; waited < ActivationTimeoutMs && !window.IsForeground; waited += ActivationPollMs)
            {
                await Task.Delay(ActivationPollMs, ct).ConfigureAwait(false);
            }

            await Task.Delay(ActivationSettleMs, ct).ConfigureAwait(false);
        }

        if (!window.IsForeground)
        {
            throw new InvalidOperationException("没能把游戏切到前台，请手动点一下游戏窗口再试。");
        }
    }

    /// <summary>
    /// 依次执行一组动作，全部做完后返回。停止快捷键、任务开始运行或游戏离开前台时中途停下，并松开按住的键。
    /// 停止对已经提交的每一组都有效，包括还在排队的；之后再提交的不受影响
    /// </summary>
    /// <param name="runtime">运行环境</param>
    /// <param name="steps">动作</param>
    /// <param name="isBackground">不切换窗口，直接把输入发给游戏窗口</param>
    /// <param name="ct">取消令牌</param>
    /// <exception cref="ArgumentException">动作不能执行</exception>
    /// <exception cref="InvalidOperationException">没有开始就停止，或中途停下</exception>
    public async Task PerformAsync(GameRuntime runtime, IReadOnlyList<GameInputStep> steps, bool isBackground, CancellationToken ct)
    {
        // 1. 网页版的输入不经过系统，始终不需要前台，也没有后台通道的限制
        var window = runtime.Window;
        var isWeb = !window.RequiresForeground;
        isBackground &= !isWeb;
        Validate(steps, GameScreenFrame.GetCoordinateSize(runtime.SystemInfo), isBackground, canInputText: !isWeb);

        // 2. 从提交时起接受停止请求，排队和切换窗口期间收到的也算
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(runtime.Stopping);
        using var registration = taskStopService.Register(_ => stopping.Cancel());
        using var preparing = CancellationTokenSource.CreateLinkedTokenSource(ct, stopping.Token);
        var isEntered = false;
        try
        {
            // 3. 排队并准备窗口
            await _lock.WaitAsync(preparing.Token).ConfigureAwait(false);
            isEntered = true;
            if (!isWeb && !isBackground)
            {
                await ActivateAsync(runtime, preparing.Token).ConfigureAwait(false);
            }
            else if (window.IsMinimized)
            {
                throw new InvalidOperationException("游戏窗口已最小化，不会响应操作，请先还原窗口。");
            }

            // 4. 执行。坐标由运行环境按当前的窗口位置和分辨率换算，窗口中途移动也不影响
            var sequence = new GameInputSequence(steps, (x, y) => runtime.GameRegion1080PPosMove(x, y), runtime.SystemInfo.DpiScale,
                () => isBackground ? InputHub.Background : InputHub.Foreground, isBackground, FindInterruption, ct);
            await Task.Run(() => sequence.Run(exception => logger.LogDebug(exception, "松开按键失败")), CancellationToken.None).ConfigureAwait(false);

            // 按影响范围从大到小判断，只说明一个原因
            string? FindInterruption() => runtime.IsStopping ? "截图器已停止"
                : stopping.IsCancellationRequested ? "收到停止请求"
                : IsTaskRunning() ? "有任务正在运行"
                : !isWeb && !isBackground && !window.IsForeground ? "游戏不在前台"
                : null;
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new InvalidOperationException($"{(runtime.IsStopping ? "截图器已停止" : "收到停止请求")}，这些动作没有执行。");
        }
        finally
        {
            if (isEntered)
            {
                _lock.Release();
            }
        }
    }

    /// <summary>
    /// 检查全部动作，错误说明中写明是第几个
    /// </summary>
    private static void Validate(IReadOnlyList<GameInputStep> steps, (int Width, int Height) size, bool isBackground, bool canInputText)
    {
        if (steps.Count is 0 or > MaxSteps)
        {
            throw new ArgumentException($"动作的数量要在 1～{MaxSteps} 之间。");
        }

        if (steps.Sum(step => (long)(step.DurationMs ?? 0)) > MaxTotalMs)
        {
            throw new ArgumentException($"一次最多执行 {MaxTotalMs / 1000} 秒，请分成几次。");
        }

        foreach (var (index, step) in steps.Index())
        {
            try
            {
                step.Validate(size.Width, size.Height, isBackground);
                if (step.Type == GameInputStepType.Text && !canInputText)
                {
                    // 写入本机剪贴板对云端无效，见 GlobalMethod.InputText
                    throw new ArgumentException("网页版云原神暂不支持输入文字。");
                }
            }
            catch (ArgumentException exception)
            {
                throw new ArgumentException($"第 {index + 1} 个动作：{exception.Message}", exception);
            }
        }
    }

    /// <summary>
    /// 是否有任务正在操作游戏；已暂停的任务不算，暂停后可以帮它处理卡住的地方
    /// </summary>
    private static bool IsTaskRunning() => TaskControl.TaskSemaphore.CurrentCount == 0 && !RunnerContext.Instance.IsSuspend;
}
