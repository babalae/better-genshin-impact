using BetterGenshinImpact.GameTask.Operator;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Operations;

/// <summary>操作键鼠的参数。</summary>
/// <param name="Steps">依次执行的动作。</param>
/// <param name="Background">是否为后台操作。</param>
public sealed record PerformInputRequest(
    [property: Description("依次执行的动作，最多 100 个，共不超过 60 秒；相邻动作之间自动间隔 50 毫秒")] IReadOnlyList<GameInputStep> Steps,
    [property: Description("后台操作，不把游戏切到前台。只支持按键、左右键点击和等待；带坐标的点击会短暂移动鼠标，部分界面在后台没有反应")] bool Background = false);

/// <summary>操作游戏的窗口和键鼠。</summary>
public sealed class InputOperations(GameRuntimeService runtimeService, GameInputPerformer performer, ActivityReader activityReader) : IExternalOperations
{
    /// <summary>把游戏切到前台。</summary>
    [ExternalOperation("runtime.activateWindow", ExternalAccessLevel.Control, "把游戏窗口切到前台，最小化时先还原。云原神网页版在后台也能操作，不会切换窗口")]
    public Task ActivateWindowAsync(CancellationToken ct) => GameInputPerformer.ActivateAsync(runtimeService.RequireCurrent(), ct);

    /// <summary>执行一组键鼠动作。</summary>
    [ExternalOperation("input.perform", ExternalAccessLevel.Control,
        "操作游戏的键盘和鼠标：依次执行一组动作，全部做完才返回。坐标以 1920×1080 的画面为准，左上角为 (0, 0)，与识别文字、找图返回的坐标相同。"
        + "游戏不在前台时先切到前台；做完或中途停下时，按住没有松开的键会自动松开，所以需要连续完成的动作要放在同一次。有任务在运行时返回 busy，先暂停任务才能操作")]
    public async Task PerformAsync(PerformInputRequest request, CancellationToken ct)
    {
        var runtime = runtimeService.RequireCurrent();
        await activityReader.RequireNotRunningAsync(ct).ConfigureAwait(false);
        await performer.PerformAsync(runtime, request.Steps, request.Background, ct).ConfigureAwait(false);
    }
}
