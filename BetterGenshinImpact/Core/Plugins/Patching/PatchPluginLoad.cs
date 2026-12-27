using System.Collections.Generic;
using System.Reflection;
using BetterGenshinImpact.Core.Plugins.Hosting;

namespace BetterGenshinImpact.Core.Plugins.Patching;

/// <summary>
/// 一个补丁插件在启动最早期的加载结果，之后由 <see cref="PluginManager"/> 继续使用同一个程序集和上下文。
/// </summary>
/// <param name="manifest">插件清单。</param>
/// <param name="directory">插件目录。</param>
/// <param name="context">提供给插件的上下文。</param>
internal sealed class PatchPluginLoad(PluginManifest manifest, string directory, PluginContext context)
{
    /// <summary>
    /// 插件清单。
    /// </summary>
    public PluginManifest Manifest { get; } = manifest;

    /// <summary>
    /// 插件目录。
    /// </summary>
    public string Directory { get; } = directory;

    /// <summary>
    /// 提供给插件的上下文。
    /// </summary>
    public PluginContext Context { get; } = context;

    /// <summary>
    /// 程序集加载上下文，加载失败时可能为 null。
    /// </summary>
    public PluginLoadContext? LoadContext { get; set; }

    /// <summary>
    /// 入口程序集，加载失败时可能为 null。
    /// </summary>
    public Assembly? Assembly { get; set; }

    /// <summary>
    /// 失败原因，成功时为 null。失败时该插件的补丁已全部撤销。
    /// </summary>
    public string? Error { get; set; }

    /// <summary>
    /// 已修改的方法，按名称排列；失败时为空。
    /// </summary>
    public IReadOnlyList<PatchedMethod> PatchedMethods { get; set; } = [];
}

/// <summary>
/// 补丁插件修改的一个方法。
/// </summary>
/// <param name="Name">显示名称，如“AutoLeyLineOutcropTask.ContainsFightText”。</param>
/// <param name="OtherPlugins">同样修改了这个方法的其他插件标识，没有时为空。</param>
public sealed record PatchedMethod(string Name, IReadOnlyList<string> OtherPlugins);
