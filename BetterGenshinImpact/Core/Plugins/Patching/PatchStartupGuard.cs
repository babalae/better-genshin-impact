using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Infrastructure.Storage;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.Core.Plugins.Patching;

/// <summary>
/// 启动标记的状态。
/// </summary>
internal enum PatchStartupState
{
    /// <summary>
    /// 没有标记：上次启动正常，或没有加载补丁插件。
    /// </summary>
    None,

    /// <summary>
    /// 已应用补丁，尚未确认启动成功。下次启动时仍是这个状态，说明上次没有启动成功。
    /// </summary>
    Starting,

    /// <summary>
    /// 安全模式：不加载补丁插件，直到用户选择重新加载或停用。
    /// </summary>
    SafeMode,
}

/// <summary>
/// 读写启动标记 Data/patch-startup.json，用来发现“应用补丁后没能启动成功”。只有主实例写入，其他实例只读。
/// 见 Docs/design/patch-plugin.md 第 9 节。
/// </summary>
/// <param name="filePath">标记文件路径。</param>
/// <param name="logger">日志。</param>
internal sealed class PatchStartupGuard(string filePath, ILogger logger)
{
    /// <summary>
    /// <see cref="PatchStartupState.Starting"/> 在文件中的写法。
    /// </summary>
    private const string StartingValue = "starting";

    /// <summary>
    /// <see cref="PatchStartupState.SafeMode"/> 在文件中的写法。
    /// </summary>
    private const string SafeModeValue = "safe_mode";

    /// <summary>
    /// 读取标记。文件存在但无法读取时按上次没有启动成功处理。
    /// </summary>
    public PatchStartupState Read()
    {
        if (!File.Exists(filePath))
        {
            return PatchStartupState.None;
        }

        try
        {
            var record = JsonSerializer.Deserialize<StartupRecord>(File.ReadAllText(filePath), Global.ManifestJsonOptions);
            return record?.State == SafeModeValue ? PatchStartupState.SafeMode : PatchStartupState.Starting;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogWarning(e, "读取补丁插件启动标记失败，按上次没有启动成功处理");
            return PatchStartupState.Starting;
        }
    }

    /// <summary>
    /// 写入标记。写入失败只记录日志：程序目录不可写时其他功能同样无法正常工作，这里不另外阻止启动。
    /// </summary>
    /// <param name="state">状态，不能是 <see cref="PatchStartupState.None"/>。</param>
    /// <param name="plugins">涉及的补丁插件。</param>
    public void Write(PatchStartupState state, IEnumerable<PluginManifest> plugins)
    {
        var record = new StartupRecord
        {
            State = state == PatchStartupState.SafeMode ? SafeModeValue : StartingValue,
            Plugins = plugins.Select(p => $"{p.Id} {p.Version}").ToList(),
            StartedAt = DateTimeOffset.Now,
        };
        try
        {
            AtomicFile.WriteAllText(filePath, JsonSerializer.Serialize(record, Global.ManifestJsonOptions));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(e, "写入补丁插件启动标记失败，本次启动失败时不会自动进入安全模式");
        }
    }

    /// <summary>
    /// 确认本次启动成功：删除“正在启动”的标记。安全模式的标记保留，由用户决定何时结束。
    /// </summary>
    public void ConfirmStarted()
    {
        if (Read() == PatchStartupState.Starting)
        {
            Clear();
        }
    }

    /// <summary>
    /// 删除标记，下次启动照常加载补丁插件。
    /// </summary>
    public void Clear()
    {
        try
        {
            File.Delete(filePath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // 目录不存在时抛出 DirectoryNotFoundException，等同于没有标记
            if (File.Exists(filePath))
            {
                logger.LogWarning(e, "删除补丁插件启动标记失败，下次启动会进入安全模式");
            }
        }
    }

    /// <summary>
    /// 标记文件的内容。除状态外的字段只用于人工排查。
    /// </summary>
    private sealed class StartupRecord
    {
        /// <summary>
        /// 状态：starting 或 safe_mode。
        /// </summary>
        public string State { get; set; } = string.Empty;

        /// <summary>
        /// 涉及的补丁插件，格式为“标识 版本”。
        /// </summary>
        public List<string> Plugins { get; set; } = [];

        /// <summary>
        /// 写入时间。
        /// </summary>
        public DateTimeOffset StartedAt { get; set; }
    }
}
