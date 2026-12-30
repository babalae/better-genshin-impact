using BetterGenshinImpact.Service.Interface;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Plugins.Hosting;
using BetterGenshinImpact.Core.Script;
using BetterGenshinImpact.Core.Script.Repositories;
using BetterGenshinImpact.GameTask.Music.Service;
using BetterGenshinImpact.Infrastructure.Network.Download;
using BetterGenshinImpact.Pulonia.Services;
using Microsoft.Extensions.Logging;
using System;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Events;

/// <summary>监听软件各处的数据变化，记录到 <see cref="ExternalDataChanges"/>。不区分变化来自界面、接口还是后台进程。</summary>
public sealed class ExternalDataChangeWatcher(
    ExternalDataChanges changes,
    IConfigService config,
    PuloniaTaskStore plans,
    ScriptRepositoryStore repositories,
    IDownloadMonitor downloads,
    PluginManager plugins,
    IMusicPlaybackService music,
    ILogger<ExternalDataChangeWatcher> logger)
{
    /// <summary>检查计划和仓库文件的间隔；它们可能由后台进程修改，不能只依靠进程内的通知。</summary>
    private static readonly TimeSpan FileCheckInterval = TimeSpan.FromSeconds(1);

    /// <summary>开始监听，直到取消。</summary>
    public void Start(CancellationToken ct)
    {
        // 1. 有通知的数据
        config.Changed += () => changes.Mark(ExternalDataKind.Settings);
        ScriptRepoUpdater.Instance.RepositoryContentChanged += (_, _) => changes.Mark(ExternalDataKind.Repositories);
        ScriptRepoUpdater.Instance.AutoUpdateStateChanged += (_, _) => changes.Mark(ExternalDataKind.Repositories);
        downloads.Changed += (_, _) => changes.Mark(ExternalDataKind.Downloads);
        WatchMusic();
        WatchPlugins();

        // 2. 只能检查文件的数据
        _ = WatchFilesAsync(ct);
    }

    /// <summary>监听演奏；演奏时会不断通知进度，只关心状态和曲目。</summary>
    private void WatchMusic()
    {
        var last = (music.Snapshot.State, music.Snapshot.TrackName, music.Snapshot.QueueIndex, music.Snapshot.Speed);
        music.SnapshotChanged += (_, snapshot) =>
        {
            var current = (snapshot.State, snapshot.TrackName, snapshot.QueueIndex, snapshot.Speed);
            if (current != last)
            {
                last = current;
                changes.Mark(ExternalDataKind.Music);
            }
        };
    }

    /// <summary>监听插件的增减和每个插件的状态。</summary>
    private void WatchPlugins()
    {
        PropertyChangedEventHandler onPluginChanged = (_, _) => changes.Mark(ExternalDataKind.Plugins);
        foreach (var plugin in plugins.Plugins.ToArray())
        {
            plugin.PropertyChanged += onPluginChanged;
        }

        plugins.Plugins.CollectionChanged += (_, args) =>
        {
            // 重新读取插件目录时会清空列表，被移除的条目不再变化，不需要取消监听
            foreach (var plugin in args.NewItems?.OfType<PluginEntry>() ?? [])
            {
                plugin.PropertyChanged += onPluginChanged;
            }

            changes.Mark(ExternalDataKind.Plugins);
        };
    }

    /// <summary>定时检查计划文件和仓库登记文件的修改时间，变化时记录。</summary>
    private async Task WatchFilesAsync(CancellationToken ct)
    {
        string? planStamp = null;
        DateTime? repositoryStamp = null;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var currentPlans = plans.GetPlanFilesStamp();
                if (planStamp is not null && currentPlans != planStamp)
                {
                    changes.Mark(ExternalDataKind.Plans);
                }

                planStamp = currentPlans;
                var currentRepositories = repositories.GetRegistryWriteTimeUtc();
                if (repositoryStamp is not null && currentRepositories != repositoryStamp)
                {
                    changes.Mark(ExternalDataKind.Repositories);
                }

                repositoryStamp = currentRepositories;
                await Task.Delay(FileCheckInterval, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // 服务停止
            }
            catch (Exception exception)
            {
                // 文件正在替换，稍后重试
                logger.LogDebug(exception, "检查计划和脚本仓库的变化失败");
                await Task.Delay(FileCheckInterval, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }
}
