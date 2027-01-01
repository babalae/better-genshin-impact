using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BetterGenshinImpact.Service.Agent;
using BetterGenshinImpact.Service.SettingSearch;
using BetterGenshinImpact.ViewModel.Windows.CommandPalette;

namespace BetterGenshinImpact.ViewModel.Pages.Agent;

/// <inheritdoc cref="IAgentNavigator" />
/// <param name="finder">查找和打开页面、设置。</param>
/// <param name="panel">右侧的对话。</param>
public sealed class AgentNavigator(SettingFinder finder, AgentSidePanel panel) : IAgentNavigator
{
    /// <summary>设置的属性路径对应的设置项，第一次使用时读取。</summary>
    private Task<IReadOnlyDictionary<string, SettingBinding>>? _bindings;

    /// <inheritdoc />
    public async Task<IReadOnlyList<SettingSearchEntry>> SearchAsync(string text, int maxCount)
        => (await finder.SearchAsync(text, maxCount)).Select(match => match.Entry).ToArray();

    /// <inheritdoc />
    public Task<SettingNavigationResult> OpenAsync(SettingSearchEntry entry)
    {
        panel.KeepConversation(entry.PageType);
        return finder.OpenAsync(entry);
    }

    /// <summary>找到绑定某个设置的设置项。</summary>
    /// <param name="path">相对全部配置的属性路径，例如 <c>AutoPickConfig.pickKey</c>，不区分大小写。</param>
    /// <returns>设置项；不在设置页上时为 null。</returns>
    public async Task<SettingSearchEntry?> FindSettingAsync(string path)
        => (await (_bindings ??= Task.Run(SettingSearchIndex.LoadBindings))).GetValueOrDefault(path)?.Entry;
}
