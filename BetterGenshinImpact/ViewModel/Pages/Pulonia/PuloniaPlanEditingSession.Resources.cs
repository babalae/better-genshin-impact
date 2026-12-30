using BetterGenshinImpact.Service.I18n;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.View.Windows;
using CommunityToolkit.Mvvm.Input;

namespace BetterGenshinImpact.ViewModel.Pages.Pulonia;

/// <summary>同步计划用到的资源仓库；任务直接读取本机仓库的当前内容，同步完成后下一次读取即生效，不需要逐项更新计划。</summary>
public partial class PuloniaPlanEditingSession
{
    /// <summary>任务计划页复用的仓库同步服务；老配置组的订阅与安装流程不经过此服务。</summary>
    private readonly PuloniaRepositoryManagementService _repositoryManagementService;

    /// <summary>计划加载完成且没有其他操作时可以同步。</summary>
    private bool CanSyncUsedRepositories() => !IsBusy && IsInitialized;

    /// <summary>
    /// 逐个同步全部计划（含一条龙）实际引用的远程仓库；单个仓库失败不影响其余仓库，失败的仓库继续使用本机已有内容。
    /// 本地仓库由用户自己维护，运行时直接读取，无需同步。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSyncUsedRepositories))]
    private async Task SyncUsedRepositoriesAsync()
    {
        IsBusy = true;
        try
        {
            // 1. 收集计划引用的远程仓库；已经移除注册的仓库不在列表中，由运行时报告
            var usedIds = AllDocuments.SelectMany(document => document.EnumerateNodes())
                .Select(node => (node.Model.Resource ?? node.Model.Source?.Resource)?.RepositoryId)
                .ToHashSet(StringComparer.Ordinal);
            var repositories = (await ResourceCatalog.Repositories.GetRepositoriesAsync())
                .Where(repository => repository.IsRemote && usedIds.Contains(repository.Id)).ToArray();
            if (repositories.Length == 0)
            {
                ReportStatus("当前计划没有引用远程仓库，无需同步。");
                return;
            }

            // 2. 逐个同步并收集失败原因
            var failures = new List<string>();
            for (var index = 0; index < repositories.Length; index++)
            {
                var repository = repositories[index];
                ReportStatus($"正在同步仓库（{index + 1}/{repositories.Length}）：{repository.Name}");
                try
                {
                    await _repositoryManagementService.UpdateAsync(repository.Id, null);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                               or ArgumentException or LibGit2Sharp.LibGit2SharpException)
                {
                    failures.Add($"{repository.Name}：{ex.Message}");
                }
            }

            // 3. 汇总结果
            if (failures.Count == 0)
            {
                ReportStatus($"已同步 {repositories.Length} 个仓库，之后执行的任务使用新内容。");
                return;
            }
            var summary = $"已同步 {repositories.Length - failures.Count} 个仓库，{failures.Count} 个失败；失败的仓库继续使用本机已有内容。";
            ReportStatus(summary);
            await ThemedMessageBox.WarningAsync(summary + "\n\n"
                + string.Join("\n", failures.Select(item => "• " + item)), I18nService.Instance.Translate("部分仓库未同步"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Newtonsoft.Json.JsonException)
        {
            var message = "同步仓库失败：" + ex.Message;
            ReportStatus(message);
            await ThemedMessageBox.ErrorAsync(message, I18nService.Instance.Translate("无法同步仓库"));
        }
        finally
        {
            IsBusy = false;
        }
    }
}
