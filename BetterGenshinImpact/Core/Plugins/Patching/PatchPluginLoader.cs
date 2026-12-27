using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using BetterGenshinImpact.Core.Plugins.Hosting;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.Core.Plugins.Patching;

/// <summary>
/// 在启动最早期加载已启用的补丁插件。必须早于业务代码运行：频繁调用的小方法一旦被内联，再打补丁就不生效了。
/// 此时配置、日志和依赖注入容器都还没有创建。设计见 Docs/design/patch-plugin.md 第 7、9 节。
/// </summary>
/// <param name="pluginsDirectory">插件目录。</param>
/// <param name="configPath">配置文件 config.json 的路径，只从中读取启用列表。</param>
/// <param name="guard">启动标记。</param>
/// <param name="loggers">延后输出的日志。</param>
internal sealed class PatchPluginLoader(string pluginsDirectory, string configPath, PatchStartupGuard guard,
    DeferredLoggerFactory loggers)
{
    /// <summary>
    /// 日志。
    /// </summary>
    private readonly ILogger _logger = loggers.CreateLogger(typeof(PatchPluginLoader).FullName!);

    /// <summary>
    /// 加载已启用的补丁插件。不抛出异常：加载流程本身出错时按没有补丁插件继续启动。
    /// </summary>
    /// <param name="isRoot">是否为主实例。只有主实例替换升级文件、写入启动标记。</param>
    /// <param name="safeModeRequested">命令行是否要求安全模式。</param>
    public PatchSession Run(bool isRoot, bool safeModeRequested)
    {
        var ownedGuard = isRoot ? guard : null;
        try
        {
            var plugins = FindEnabledPlugins(isRoot);
            if (plugins.Count == 0)
            {
                // 补丁插件已全部停用或卸载，上次留下的标记不再有意义
                ownedGuard?.Clear();
                return new PatchSession(ownedGuard, loggers, []);
            }

            var manifests = plugins.Select(p => p.Manifest).ToList();
            var safeMode = GetSafeMode(isRoot, safeModeRequested, manifests);
            if (safeMode != PatchSafeModeReason.None)
            {
                _logger.LogWarning("安全模式（{Reason}），本次不加载补丁插件：{Plugins}", safeMode, manifests.Select(m => $"{m.Id} {m.Version}"));
                return new PatchSession(ownedGuard, loggers, [], safeMode, manifests);
            }

            // 标记在应用补丁之前写入：补丁导致进程直接崩溃时，下次启动能发现
            ownedGuard?.Write(PatchStartupState.Starting, manifests);
            return new PatchSession(ownedGuard, loggers, Load(plugins));
        }
        catch (Exception e)
        {
            _logger.LogError(e, "加载补丁插件的流程出错，已跳过");
            return new PatchSession(ownedGuard, loggers, []);
        }
    }

    /// <summary>
    /// 找到已启用且兼容的补丁插件，按标识排列，保证每次启动的加载顺序相同。
    /// </summary>
    private List<(string Directory, PluginManifest Manifest)> FindEnabledPlugins(bool isRoot)
    {
        var enabled = ReadEnabledPlugins();
        if (enabled.Count == 0)
        {
            return [];
        }

        if (isRoot)
        {
            // 必须在加载之前替换升级文件，否则旧版本一直被占用。
            // 只处理已启用的插件，其余由 PluginManager 稍后处理：已卸载的插件要先清理旧文件，顺序不能颠倒
            PluginDirectory.ApplyPending(pluginsDirectory, _logger, enabled.Contains);
        }

        return PluginDirectory.Enumerate(pluginsDirectory)
            .Select(directory => (Directory: directory, Result: PluginDirectory.ReadManifest(directory)))
            .Where(p => p.Result.Error is null)
            // 标识重复时取第一个，与 PluginManager.Refresh 一致
            .DistinctBy(p => p.Result.Manifest.Id, StringComparer.Ordinal)
            .Where(p => p.Result.Manifest.Patch && enabled.Contains(p.Result.Manifest.Id))
            .OrderBy(p => p.Result.Manifest.Id, StringComparer.Ordinal)
            .Select(p => (p.Directory, p.Result.Manifest))
            .ToList();
    }

    /// <summary>
    /// 从 config.json 读取 pluginConfig.enabledPlugins。此时不能创建 ConfigService：补丁要能修改读取配置的过程。
    /// 文件不存在或无法解析时按没有启用处理。
    /// </summary>
    private HashSet<string> ReadEnabledPlugins()
    {
        try
        {
            if (!File.Exists(configPath))
            {
                return [];
            }

            using var document = JsonDocument.Parse(File.ReadAllText(configPath));
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("pluginConfig", out var pluginConfig)
                || pluginConfig.ValueKind != JsonValueKind.Object
                || !pluginConfig.TryGetProperty("enabledPlugins", out var enabledPlugins)
                || enabledPlugins.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            return enabledPlugins.EnumerateArray()
                .Where(id => id.ValueKind == JsonValueKind.String)
                .Select(id => id.GetString()!)
                .ToHashSet(StringComparer.Ordinal);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.LogWarning(e, "读取插件启用列表失败，本次不加载补丁插件");
            return [];
        }
    }

    /// <summary>
    /// 判断本次是否为安全模式。主实例发现上次没有启动成功时，把标记改为安全模式，直到用户处理。
    /// </summary>
    private PatchSafeModeReason GetSafeMode(bool isRoot, bool safeModeRequested, IReadOnlyList<PluginManifest> plugins)
    {
        if (safeModeRequested)
        {
            return PatchSafeModeReason.CommandLine;
        }

        switch (guard.Read())
        {
            case PatchStartupState.SafeMode:
                return PatchSafeModeReason.StartupFailed;
            // 其他实例启动时主实例可能刚好还在启动，不算失败
            case PatchStartupState.Starting when isRoot:
                guard.Write(PatchStartupState.SafeMode, plugins);
                return PatchSafeModeReason.StartupFailed;
            default:
                return PatchSafeModeReason.None;
        }
    }

    /// <summary>
    /// 逐个加载插件并应用补丁，单个插件失败不影响其他插件；最后统一重新生成被修改的方法，记录修改的方法和冲突。
    /// </summary>
    private List<PatchPluginLoad> Load(IReadOnlyList<(string Directory, PluginManifest Manifest)> plugins)
    {
        var hostAssemblies = new HostAssemblyResolver();
        var loads = plugins
            .Select(p => PatchApplier.Apply(p.Manifest, p.Directory, hostAssemblies,
                loggers.CreateLogger(PluginContext.GetLogCategory(p.Manifest.Id)), _logger))
            .ToList();
        PatchApplier.RegeneratePatchedMethods(_logger);
        PatchApplier.CollectPatchedMethods(loads);

        foreach (var load in loads.Where(l => l.Error is null))
        {
            _logger.LogInformation("已应用补丁插件 {Id} {Version}，修改了 {Count} 个方法：{Methods}",
                load.Manifest.Id, load.Manifest.Version, load.PatchedMethods.Count, load.PatchedMethods.Select(m => m.Name));
            // 同一个方法只由标识最小的插件记录一次
            foreach (var method in load.PatchedMethods.Where(m => m.OtherPlugins.Count > 0
                         && m.OtherPlugins.All(o => string.CompareOrdinal(load.Manifest.Id, o) < 0)))
            {
                _logger.LogWarning("方法 {Method} 同时被 {Id} 和 {Others} 修改", method.Name, load.Manifest.Id, method.OtherPlugins);
            }
        }

        return loads;
    }
}
