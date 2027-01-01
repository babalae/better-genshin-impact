using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Infrastructure.Storage;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.Core.Plugins.Hosting;

/// <summary>
/// 插件目录 Plugins 的读取和升级文件的替换，由启动最早期的补丁插件加载和 <see cref="PluginManager"/> 共用，
/// 两处按相同的顺序和规则发现插件。
/// </summary>
internal static class PluginDirectory
{
    /// <summary>
    /// 清单文件名。
    /// </summary>
    public const string ManifestFileName = "plugin.json";

    /// <summary>
    /// 等待下次启动替换的升级文件所在的子目录，其中每个目录以插件标识命名。
    /// </summary>
    public const string PendingDirectoryName = ".pending";

    /// <summary>
    /// 替换期间存放旧版本的子目录，替换成功后删除。
    /// </summary>
    private const string BackupDirectoryName = ".old";

    /// <summary>
    /// 插件目录的绝对路径，即程序目录下的 Plugins。
    /// </summary>
    public static string Root => Global.Absolute("Plugins");

    /// <summary>
    /// 列出插件目录：跳过以 . 开头的目录和没有清单的目录（如 OnnxRuntime）。
    /// </summary>
    /// <param name="pluginsDirectory">插件目录。</param>
    public static IReadOnlyList<string> Enumerate(string pluginsDirectory)
    {
        if (!Directory.Exists(pluginsDirectory))
        {
            return [];
        }

        return Directory.GetDirectories(pluginsDirectory)
            .Where(d => !Path.GetFileName(d).StartsWith('.'))
            .Where(d => File.Exists(Path.Combine(d, ManifestFileName)))
            .OrderBy(d => d, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// 读取并检查清单；读取失败时返回以目录名为标识的占位清单和失败原因。
    /// </summary>
    /// <param name="directory">单个插件的目录。</param>
    public static (PluginManifest Manifest, string? Error) ReadManifest(string directory)
    {
        try
        {
            var json = File.ReadAllText(Path.Combine(directory, ManifestFileName));
            var manifest = JsonSerializer.Deserialize<PluginManifest>(json, Global.ManifestJsonOptions)
                           ?? throw new InvalidDataException("清单为空");
            return (manifest, PluginCompatibility.Check(manifest, relative => File.Exists(Path.Combine(directory, relative))));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            var name = Path.GetFileName(directory);
            return (new PluginManifest { Id = name, Name = name }, $"无法读取清单：{e.Message}");
        }
    }

    /// <summary>
    /// 用准备好的新目录替换插件目录。旧目录先整体移走，新目录就位后才删除，失败时移回：
    /// 有文件被占用时移动就会失败，任何时候都不会只剩下删了一半的旧版本。
    /// </summary>
    /// <param name="pluginsDirectory">插件目录。</param>
    /// <param name="source">内容完整的新目录，与插件目录在同一磁盘。</param>
    /// <param name="target">要替换的目录，可以不存在。</param>
    /// <exception cref="IOException">旧目录被占用，或新目录不能就位；旧版本保持原样。</exception>
    public static void Replace(string pluginsDirectory, string source, string target)
    {
        var backup = Path.Combine(pluginsDirectory, BackupDirectoryName, Path.GetFileName(target));
        var hasOld = Directory.Exists(target);
        if (hasOld)
        {
            StorageFileOperations.DeletePath(backup);
            Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
            Directory.Move(target, backup);
        }

        try
        {
            Directory.Move(source, target);
        }
        catch when (hasOld)
        {
            Directory.Move(backup, target);
            throw;
        }

        // 删除不完时留到下次启动
        StorageFileOperations.DeletePath(backup);
    }

    /// <summary>
    /// 处理上次替换到一半时软件被关闭留下的旧版本：新目录没有就位的移回去，已经就位的删除。
    /// </summary>
    private static void RecoverBackups(string pluginsDirectory, ILogger logger)
    {
        var backupRoot = Path.Combine(pluginsDirectory, BackupDirectoryName);
        if (!Directory.Exists(backupRoot))
        {
            return;
        }

        foreach (var backup in Directory.GetDirectories(backupRoot))
        {
            var target = Path.Combine(pluginsDirectory, Path.GetFileName(backup));
            try
            {
                if (Directory.Exists(target))
                {
                    StorageFileOperations.DeletePath(backup);
                }
                else
                {
                    Directory.Move(backup, target);
                    logger.LogWarning("上次升级没有完成，已恢复插件 {Path}", target);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(e, "恢复插件 {Path} 失败", target);
            }
        }
    }

    /// <summary>
    /// 主实例启动时应用 Plugins/.pending 中的升级文件；目标目录被占用时保留到下次。
    /// </summary>
    /// <param name="pluginsDirectory">插件目录。</param>
    /// <param name="logger">日志。</param>
    /// <param name="filter">只处理符合条件的插件标识；为 null 时处理全部。</param>
    public static void ApplyPending(string pluginsDirectory, ILogger logger, Func<string, bool>? filter = null)
    {
        RecoverBackups(pluginsDirectory, logger);
        var pendingRoot = Path.Combine(pluginsDirectory, PendingDirectoryName);
        if (!Directory.Exists(pendingRoot))
        {
            return;
        }

        foreach (var pending in Directory.GetDirectories(pendingRoot))
        {
            var id = Path.GetFileName(pending);
            if (filter?.Invoke(id) == false)
            {
                continue;
            }

            var target = Path.Combine(pluginsDirectory, id);
            try
            {
                Replace(pluginsDirectory, pending, target);
                logger.LogInformation("已应用插件升级 {Path}", target);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // 多半是旧版本的文件被占用，继续使用旧版本
                logger.LogWarning(e, "应用插件升级 {Path} 失败，推迟到下次启动", target);
            }
        }
    }
}
