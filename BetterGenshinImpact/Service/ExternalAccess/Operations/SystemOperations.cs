using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Infrastructure.Network.Download;
using BetterGenshinImpact.Service.ChildSession;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.ExternalAccess.Instances;
using BetterGenshinImpact.Service.Instance;
using BetterGenshinImpact.Service.Interface;
using BetterGenshinImpact.ViewModel.Pages;
using Microsoft.Extensions.Logging;
using System;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace BetterGenshinImpact.Service.ExternalAccess.Operations;

/// <summary>服务健康状态。</summary>
/// <param name="Status">固定为 <c>healthy</c>。</param>
/// <param name="InstanceId">实例 ID。</param>
/// <param name="ProcessId">进程标识。</param>
/// <param name="StartedAt">实例启动时间。</param>
/// <param name="UptimeSeconds">已运行的秒数。</param>
public sealed record HealthDto(string Status, string InstanceId, int ProcessId, DateTimeOffset StartedAt, long UptimeSeconds);

/// <summary>版本信息。</summary>
/// <param name="Product">产品名称。</param>
/// <param name="Version">软件版本。</param>
/// <param name="ApiVersion">接口版本。</param>
public sealed record VersionDto(string Product, string Version, string ApiVersion);

/// <summary>实例身份。</summary>
/// <param name="Id">实例 ID。</param>
/// <param name="Key">软件内部的实例键。</param>
/// <param name="Name">名称。</param>
/// <param name="Type">实例类型。</param>
public sealed record InstanceIdentityDto(string Id, string Key, string Name, BetterGiInstanceType Type);

/// <summary>实例的当前状态。</summary>
/// <param name="Instance">实例身份。</param>
/// <param name="Runtime">截图器状态。</param>
/// <param name="Activity">正在运行的任务，空闲时为 null。</param>
/// <param name="QueuedRuns">排队的计划数量。</param>
public sealed record StatusDto(InstanceIdentityDto Instance, RuntimeDto Runtime, ActivityDto? Activity, int QueuedRuns);

/// <summary>更新检查结果。</summary>
/// <param name="CurrentVersion">当前版本。</param>
/// <param name="LatestVersion">最新稳定版本，没有查询到时为 null。</param>
/// <param name="HasUpdate">是否有新版本。</param>
public sealed record UpdateDto(string CurrentVersion, string? LatestVersion, bool HasUpdate);

/// <summary>退出实例的参数。</summary>
/// <param name="Confirmed">是否已确认放弃未完成的内容。</param>
public sealed record ShutdownRequest([property: Description("有未完成的下载或未保存的设置时，传 true 仍然退出")] bool Confirmed = false);

/// <summary>实例自身的状态、版本和退出。</summary>
public sealed class SystemOperations(
    InstanceService instanceService,
    ExternalInstanceIdentity identity,
    GameRuntimeService runtimeService,
    ActivityReader activityReader,
    IUpdateService updateService,
    IDownloadMonitor downloads,
    ChildSessionService childSession,
    ExternalInstanceManager instances,
    QuestVoiceSettingsViewModel questVoiceSettings,
    ILogger<SystemOperations> logger) : IExternalOperations
{
    /// <summary>退出前留给响应返回调用方的时间。</summary>
    private static readonly TimeSpan ResponseDelay = TimeSpan.FromMilliseconds(500);

    /// <summary>取得健康状态。</summary>
    [ExternalOperation("system.health", ExternalAccessLevel.Read, "检查实例是否正常运行，返回进程标识和运行时长")]
    public HealthDto GetHealth()
    {
        var context = instanceService.Context;
        return new HealthDto("healthy", identity.Id, context.ProcessId, context.StartedAt.ToLocalTime(),
            (long)(DateTimeOffset.UtcNow - context.StartedAt).TotalSeconds);
    }

    /// <summary>取得版本。</summary>
    [ExternalOperation("system.version", ExternalAccessLevel.Read, "取得 BetterGI 版本和接口版本")]
    public VersionDto GetVersion() => new("BetterGI", Global.Version, "v1");

    /// <summary>取得实例的当前状态。</summary>
    [ExternalOperation("system.status", ExternalAccessLevel.Read, "取得实例的当前状态：截图器是否启动、正在运行什么任务、有多少计划在排队")]
    public async Task<StatusDto> GetStatusAsync(CancellationToken ct)
    {
        var (activity, queuedRuns) = await activityReader.ReadAsync(ct).ConfigureAwait(false);
        return new StatusDto(new InstanceIdentityDto(identity.Id, identity.Key, identity.Name, identity.Type),
            RuntimeDto.From(runtimeService), activity, queuedRuns);
    }

    /// <summary>检查更新，只查询不安装。</summary>
    [ExternalOperation("system.checkUpdate", ExternalAccessLevel.Read, "检查 BetterGI 是否有新的稳定版本，只查询，不会更新")]
    public async Task<UpdateDto> CheckUpdateAsync()
    {
        var latest = await updateService.GetLatestStableVersionAsync().ConfigureAwait(false);
        return latest.Length == 0
            ? new UpdateDto(Global.Version, null, false)
            : new UpdateDto(Global.Version, latest, Global.IsNewVersion(latest));
    }

    /// <summary>退出当前实例。</summary>
    [ExternalOperation("system.shutdown", ExternalAccessLevel.Control, "退出当前实例，正在运行的任务也会停止；桌面分身会一并注销会话。主实例在有子实例运行时拒绝退出",
        StartsBackgroundWork = true)]
    public async Task ShutdownAsync(ShutdownRequest request, CancellationToken ct)
    {
        // 1. 子实例依赖主实例，主实例必须最后退出
        if (identity.Type == BetterGiInstanceType.Primary && await instances.HasRunningChildAsync(ct).ConfigureAwait(false))
        {
            throw new ExternalAccessException(ExternalErrorCodes.InstanceRunning, "还有云原神实例或桌面分身在运行，请先关闭它们。");
        }

        // 2. 会丢失的内容需要确认
        if (!request.Confirmed)
        {
            await CheckUnfinishedWorkAsync().ConfigureAwait(false);
        }

        // 3. 响应返回后再退出
        ExternalDispatch.RunInBackground(logger, "退出实例", async () =>
        {
            await Task.Delay(ResponseDelay, CancellationToken.None).ConfigureAwait(false);
            await ExternalDispatch.OnUiAsync(CloseAsync).ConfigureAwait(false);
        });
    }

    /// <summary>有未完成的下载或未保存的设置时要求确认。</summary>
    private async Task CheckUnfinishedWorkAsync()
    {
        var message = await ExternalDispatch.OnUiAsync(() => downloads.Tasks.Any(task => !task.Progress.IsFinished)).ConfigureAwait(false)
            ? "有下载正在进行，退出后会中断。"
            : null;
        await ExternalDispatch.OnUiAsync(async () =>
        {
            if (!await questVoiceSettings.FlushSettingsAsync())
            {
                message ??= "自动配音设置有未保存的草稿，退出后会丢失。";
            }
        }).ConfigureAwait(false);
        if (message is not null)
        {
            throw new ExternalAccessException(ExternalErrorCodes.NeedsConfirm, message + "确认后请带 confirmed=true 重试。");
        }
    }

    /// <summary>退出当前实例；桌面分身请求主实例注销会话，没有连接主实例时只退出自己。</summary>
    private async Task CloseAsync()
    {
        if (identity.Type == BetterGiInstanceType.ChildSession)
        {
            try
            {
                await childSession.CloseAsync();
                return;
            }
            catch (InvalidOperationException exception)
            {
                logger.LogWarning(exception, "请求主实例关闭桌面分身失败，只退出分身中的 BetterGI");
            }
        }

        Application.Current.Shutdown();
    }
}
