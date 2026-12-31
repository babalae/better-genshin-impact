using System;
using System.Linq;
using System.Threading;

namespace BetterGenshinImpact.Core.Script.Repositories;

/// <summary>
/// JS 宿主内部资源读取上下文：脚本查询路线时读取同一仓库的当前内容。
/// 每次查询单独打开来源并立即释放，脚本执行期间不占用来源锁，同步和浏览仓库不受影响；
/// 执行中同步了仓库时，后面的查询会读到新内容。
/// </summary>
/// <param name="store">仓库存储</param>
/// <param name="repositoryId">脚本所在仓库 ID</param>
/// <param name="ct">脚本执行的取消令牌，用于中断等待来源锁</param>
public sealed class ScriptRepositoryResourceContext(ScriptRepositoryStore store, string repositoryId, CancellationToken ct)
{
    /// <summary>串行化脚本并行发起的读取，避免同一进程内争用来源锁。</summary>
    private readonly object _gate = new();

    /// <summary>打开仓库当前内容执行一次读取；脚本接口是同步方法，这里同步等待。</summary>
    private T Read<T>(Func<ScriptRepositorySnapshot, T> read)
    {
        lock (_gate)
        {
            using var snapshot = store.OpenCurrentAsync(repositoryId, ct).GetAwaiter().GetResult();
            return read(snapshot);
        }
    }

    /// <summary>将旧 User/AutoPathing 相对路径映射到仓库中的 pathing/ 目录。</summary>
    private static string Resolve(string path)
    {
        var relative = ScriptRepositorySnapshot.NormalizePath(path);
        return "repo/pathing" + (relative.Length == 0 ? "" : "/" + relative);
    }

    /// <summary>读取路线正文，缺失时明确失败。</summary>
    public string ReadPathingText(string path) => Read(snapshot => snapshot.ReadText(Resolve(path)));
    /// <summary>检查路线文件是否存在。</summary>
    public bool IsPathingFile(string path) => Read(snapshot => snapshot.FileExists(Resolve(path)));
    /// <summary>检查路线目录是否存在。</summary>
    public bool IsPathingDirectory(string path) => Read(snapshot => snapshot.DirectoryExists(Resolve(path)));
    /// <summary>查询目录的一级文件和目录，返回相对 pathing/ 根目录的位置。</summary>
    public string[] ReadPathingDirectory(string path) => Read(snapshot =>
    {
        var root = Resolve(path);
        return snapshot.EnumerateFiles(root).Select(entry =>
        {
            var suffix = entry.Path[(root.Length + 1)..];
            var slash = suffix.IndexOf('/');
            return (root + "/" + (slash < 0 ? suffix : suffix[..slash]))["repo/pathing/".Length..];
        }).Distinct(StringComparer.Ordinal).OrderBy(p => p, StringComparer.Ordinal).ToArray();
    });
}
