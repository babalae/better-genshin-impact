using HarmonyLib;

namespace BetterGenshinImpact.Core.Plugins;

/// <summary>
/// 补丁插件的可选入口，一个程序集最多实现一个。只有 [HarmonyPatch] 补丁类的插件不需要它。
/// 需要日志、设置，或者要用代码决定打哪些补丁时实现。见 Docs/design/patch-plugin.md 第 6.5 节。
/// </summary>
public interface IPatchPlugin
{
    /// <summary>
    /// 在应用 [HarmonyPatch] 补丁之前调用。抛出异常时整个插件加载失败，已打的补丁全部撤销。
    /// </summary>
    /// <remarks>
    /// 此时 WPF 应用、配置和依赖注入容器都还没有创建，只能使用参数提供的内容。
    /// </remarks>
    /// <param name="context">插件上下文：目录、日志、设置。</param>
    /// <param name="harmony">该插件专用的 Harmony 实例，用来手动打补丁。</param>
    void OnPatching(IPluginContext context, Harmony harmony);
}
