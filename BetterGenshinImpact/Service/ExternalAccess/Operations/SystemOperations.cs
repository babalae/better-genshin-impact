using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Infrastructure.Network.Download;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.Instance;
using BetterGenshinImpact.Service.Interface;
using BetterGenshinImpact.ViewModel;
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
/// <param name="ProcessId">进程标识。</param>
/// <param name="StartedAt">启动时间。</param>
/// <param name="UptimeSeconds">已运行的秒数。</param>
public sealed record HealthDto(string Status, int ProcessId, DateTimeOffset StartedAt, long UptimeSeconds);

/// <summary>版本信息。</summary>
/// <param name="Product">产品名称。</param>
/// <param name="Version">软件版本。</param>
/// <param name="ApiVersion">接口版本。</param>
public sealed record VersionDto(string Product, string Version, string ApiVersion);

/// <summary>更新检查结果。</summary>
/// <param name="CurrentVersion">当前版本。</param>
/// <param name="LatestVersion">最新稳定版本，没有查询到时为 null。</param>
/// <param name="HasUpdate">是否有新版本。</param>
public sealed record UpdateDto(string CurrentVersion, string? LatestVersion, bool HasUpdate);

/// <summary>退出软件的参数。</summary>
/// <param name="Confirmed">是否已确认放弃未完成的内容。</param>
public sealed record ShutdownRequest([property: Description("还有任务在运行、有未完成的下载或未保存的设置时，传 true 仍然退出")] bool Confirmed = false);

/// <summary>软件的版本、更新和退出。</summary>
public sealed class SystemOperations(
    InstanceBootstrap bootstrap,
    IUpdateService updateService,
    IDownloadMonitor downloads,
    Lazy<ApplicationExit> exit,
    QuestVoiceSettingsViewModel questVoiceSettings,
    ILogger<SystemOperations> logger) : IExternalOperations
{
    /// <summary>退出前留给响应返回调用方的时间。</summary>
    private static readonly TimeSpan ResponseDelay = TimeSpan.FromMilliseconds(500);

    /// <summary>取得健康状态。</summary>
    [ExternalOperation("system.health", ExternalAccessLevel.Read, "检查 BetterGI 是否正常运行，返回进程标识和运行时长", Exposure = ExternalExposure.Public)]
    public HealthDto GetHealth()
    {
        var context = bootstrap.Context;
        return new HealthDto("healthy", context.ProcessId, context.StartedAt.ToLocalTime(),
            (long)(DateTimeOffset.UtcNow - context.StartedAt).TotalSeconds);
    }

    /// <summary>取得版本。</summary>
    [ExternalOperation("system.version", ExternalAccessLevel.Read, "取得 BetterGI 版本和接口版本", Exposure = ExternalExposure.Public)]
    public VersionDto GetVersion() => new("BetterGI", Global.Version, "v1");

    /// <summary>检查更新，只查询不安装。</summary>
    [ExternalOperation("system.checkUpdate", ExternalAccessLevel.Read, "检查 BetterGI 是否有新的稳定版本，只查询，不会更新", Exposure = ExternalExposure.FirstParty)]
    public async Task<UpdateDto> CheckUpdateAsync()
    {
        var latest = await updateService.GetLatestStableVersionAsync().ConfigureAwait(false);
        return latest.Length == 0
            ? new UpdateDto(Global.Version, null, false)
            : new UpdateDto(Global.Version, latest, Global.IsNewVersion(latest));
    }

    /// <summary>退出软件。</summary>
    [ExternalOperation("system.shutdown", ExternalAccessLevel.Control, "退出 BetterGI，全部账号正在运行的任务也会停止，云原神和桌面分身会一并关闭",
        Exposure = ExternalExposure.Public, StartsBackgroundWork = true)]
    public async Task ShutdownAsync(ShutdownRequest request, CancellationToken ct)
    {
        // 1. 会丢失的内容需要确认
        if (!request.Confirmed)
        {
            await CheckUnfinishedWorkAsync().ConfigureAwait(false);
        }

        // 2. 响应返回后再退出
        ExternalDispatch.RunInBackground(logger, "退出软件", async () =>
        {
            await Task.Delay(ResponseDelay, CancellationToken.None).ConfigureAwait(false);
            await ExternalDispatch.OnUiAsync(() => exit.Value.ExitNowAsync()).ConfigureAwait(false);
        });
    }

    /// <summary>还有任务在运行、有未完成的下载或未保存的设置时要求确认。</summary>
    private async Task CheckUnfinishedWorkAsync()
    {
        var message = await ExternalDispatch.OnUiAsync(() => exit.Value.DescribeRunningAsync()).Unwrap().ConfigureAwait(false) is { } running
            ? running + "，退出后会停止。"
            : null;
        message ??= await ExternalDispatch.OnUiAsync(() => downloads.Tasks.Any(task => !task.Progress.IsFinished)).ConfigureAwait(false)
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
}
