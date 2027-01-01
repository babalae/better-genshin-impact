using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BetterGenshinImpact.Infrastructure.Storage;
using BetterGenshinImpact.Pulonia.Services;

namespace BetterGenshinImpact.Service.GameHosting;

/// <summary>
/// 把每个账号的网页版云原神网页缓存登记为存储区域：只清理缓存，保留登录状态；网页版云原神正在运行时不能清理。
/// </summary>
/// <param name="accountStore">账号目录，提供账号名称</param>
public sealed class CloudGameStorageAreaProvider(PuloniaTaskStore accountStore) : IStorageAreaProvider
{
    /// <inheritdoc />
    public IEnumerable<StorageArea> GetAreas()
    {
        var accountIds = CloudGameDataStore.List();
        if (accountIds.Count == 0)
        {
            return [];
        }

        // 存储内部的等待都不回到调用线程，在界面线程上同步等待不会死锁
        var names = accountStore.LoadAccountSettingsAsync().GetAwaiter().GetResult().Accounts
            .ToDictionary(account => account.Id, account => account.Name);
        return accountIds.Select(accountId => CreateArea(accountId, names.GetValueOrDefault(accountId, "已删除的账号")));
    }

    /// <summary>
    /// 一个账号的网页缓存。
    /// </summary>
    private static StorageArea CreateArea(string accountId, string name)
        => new($"webview:cloud-game:{accountId}", $"网页版云原神 · {name}", StorageGroup.WebData, CloudGameDataStore.GetCacheFolders(accountId))
        {
            Description = "网页缓存，保留登录状态",
            CleanupEffect = "下次打开时重新加载页面资源",
            IncludedInQuickCleanup = false,
            GetBusyReason = () => CloudGameDataStore.IsRunning(accountId) ? "网页版云原神正在运行，请先关闭游戏" : null,
            CleanupAsync = ct => Task.Run(() => CloudGameDataStore.ClearCache(accountId), ct),
        };
}
