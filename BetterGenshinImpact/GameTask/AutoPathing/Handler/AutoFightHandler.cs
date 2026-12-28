using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.AutoFight;
using BetterGenshinImpact.GameTask.AutoFight.Factory;
using BetterGenshinImpact.GameTask.Common;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask.AutoPathing.Model;
using BetterGenshinImpact.GameTask.Runtime;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.GameTask.AutoPathing.Handler;

/// <summary>
/// 自动战斗
/// </summary>
/// <param name="runtime">本次运行使用的运行环境（创建战斗任务需要）</param>
/// <param name="config">配置根</param>
internal class AutoFightHandler(GameRuntime runtime, AllConfig config) : IActionHandler
{
    /// <summary>
    /// 本次运行使用的运行环境
    /// </summary>
    private readonly GameRuntime _runtime = runtime;

    /// <summary>
    /// 配置根
    /// </summary>
    private readonly AllConfig _config = config;

    private readonly ILogger<AutoFightHandler> _logger = App.GetLogger<AutoFightHandler>();
    public async Task RunAsyncByScript(CancellationToken ct, WaypointForTrack? waypointForTrack = null, object? config = null)
    {
        await StartFight(ct, config);
    }

    public async Task RunAsync(CancellationToken ct, WaypointForTrack? waypointForTrack = null, object? config = null)
    {
        await StartFight(ct, config);
    }

    private async Task StartFight(CancellationToken ct, object? config = null)
    {
        TaskControl.Logger.LogInformation("执行 {Text}", "自动战斗");
        // 爷们要战斗
        AutoFightParam taskParams = null;
        if (config is PathingPartyConfig { Enabled: true, AutoFightEnabled: true } partyConfig)
        {
            //替换配置为地图追踪

            taskParams = GetFightAutoFightParam(partyConfig.AutoFightConfig);
        }
        else
        {
            taskParams = new AutoFightParam(_config.AutoFightConfig.StrategyName, _config.AutoFightConfig);
        }

        // 直接调用 RunAsync（而非 ExecuteAsync），保持战斗任务提前结束时异常向外传播的原有语义。
        await RunFightAsync(taskParams, ct);
    }

    /// <summary>通过统一入口运行战斗，失败时向地图追踪传播异常。</summary>
    private async Task RunFightAsync(AutoFightParam param, CancellationToken ct)
    {
        var result = await new AutoFightEntryTask(_runtime, _config).RunAsync(param, ct);
        if (result.Kind == BetterGenshinImpact.GameTask.SoloTask.SoloTaskResultKind.Failed)
            throw new InvalidOperationException(result.Message);
    }

    /// <summary>使用地图追踪的独立配置创建战斗参数；固定策略的校验与路由由统一入口负责。</summary>
    private AutoFightParam GetFightAutoFightParam(AutoFightConfig config)
        => new(config.StrategyName, config);
}
