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
    /// 主实例启动时应用 Plugins/.pending 中的升级文件；目标目录被占用时保留到下次。
    /// </summary>
    /// <param name="pluginsDirectory">插件目录。</param>
    /// <param name="logger">日志。</param>
    /// <param name="filter">只处理符合条件的插件标识；为 null 时处理全部。</param>
    public static void ApplyPending(string pluginsDirectory, ILogger logger, Func<string, bool>? filter = null)
    {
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
                if (StorageFileOperations.DeletePath(target).SkippedFiles > 0)
                {
                    logger.LogWarning("插件目录 {Path} 被占用，升级推迟到下次启动", target);
                    continue;
                }

                Directory.Move(pending, target);
                logger.LogInformation("已应用插件升级 {Path}", target);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(e, "应用插件升级 {Path} 失败，推迟到下次启动", target);
            }
        }
    }
}
