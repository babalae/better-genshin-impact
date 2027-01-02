using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using BetterGenshinImpact.Infrastructure.Storage;
using BetterGenshinImpact.Infrastructure.WebView;
using BetterGenshinImpact.Service.Instance;

namespace BetterGenshinImpact.Service.GameHosting;

/// <summary>
/// 各账号的网页版云原神浏览器数据：登录状态和网页缓存，每个账号一个目录，以账号 ID 命名。
/// </summary>
public static class CloudGameDataStore
{
    /// <summary>
    /// 有网页版云原神数据的账号 ID。
    /// </summary>
    public static IReadOnlyList<string> List()
        => Directory.Exists(AppPaths.WebViewCloudGame)
            ? Directory.EnumerateDirectories(AppPaths.WebViewCloudGame).Select(path => Path.GetFileName(path)).ToArray()
            : [];

    /// <summary>
    /// 这个账号的网页版云原神是否正在运行：后台进程启动后一直持有互斥体。
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    public static bool IsRunning(string accountId)
    {
        if (!Mutex.TryOpenExisting(InstanceBootstrap.GetMutexName(BetterGiInstanceType.WebView, accountId), out var mutex))
        {
            return false;
        }

        mutex.Dispose();
        return true;
    }

    /// <summary>
    /// 是否有登录过的数据。
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    public static bool HasData(string accountId) => Directory.Exists(WebViewDataFolders.GetCloudGameProfileFolder(accountId));

    /// <summary>
    /// 网页缓存目录，不含登录状态和网页存储。
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    public static IReadOnlyList<string> GetCacheFolders(string accountId)
        => WebViewDataFolders.GetCacheFolders(WebViewDataFolders.GetCloudGameProfileFolder(accountId));

    /// <summary>
    /// 清理网页缓存，保留登录状态。
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    /// <returns>释放的字节数和因被占用而跳过的文件数</returns>
    /// <exception cref="InvalidOperationException">网页版云原神正在运行</exception>
    public static StorageCleanupResult ClearCache(string accountId)
    {
        RequireNotRunning(accountId);
        return GetCacheFolders(accountId).Aggregate(StorageCleanupResult.Empty,
            (total, folder) => total.Add(StorageFileOperations.Clear(folder)));
    }

    /// <summary>
    /// 删除全部数据，下次打开时需要重新登录。
    /// </summary>
    /// <param name="accountId">账号 ID</param>
    /// <exception cref="InvalidOperationException">网页版云原神正在运行</exception>
    public static void Delete(string accountId)
    {
        RequireNotRunning(accountId);
        var folder = WebViewDataFolders.GetCloudGameFolder(accountId);
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// 数据目录被浏览器占用时不能修改。
    /// </summary>
    private static void RequireNotRunning(string accountId)
    {
        if (IsRunning(accountId))
        {
            throw new InvalidOperationException("这个账号的网页版云原神正在运行，请先关闭游戏。");
        }
    }
}
