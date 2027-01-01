using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BetterGenshinImpact.Service.I18n;
using BetterGenshinImpact.Service.Instance;
using BetterGenshinImpact.Service.SettingSearch;
using BetterGenshinImpact.View.Pages;
using BetterGenshinImpact.ViewModel.Pages;

namespace BetterGenshinImpact.ViewModel.Windows.CommandPalette;

/// <summary>查找和打开页面、设置项和快捷键，“快速查找”和 AI 助手共用。只在界面线程使用。</summary>
/// <param name="navigator">打开页面并定位设置项</param>
/// <param name="hotKeyPage">取得快捷键页，用到时才创建，因为它创建时会注册热键</param>
public sealed class SettingFinder(ISettingNavigator navigator, Func<HotKeyPageViewModel> hotKeyPage)
{
    /// <summary>读取设置项的任务，第一次使用时开始，只执行一次。</summary>
    private Task<IReadOnlyList<SettingSearchEntry>>? _loadTask;

    /// <summary>当前界面语言的匹配器，以及创建它时的语言版本；切换语言后重新创建。</summary>
    private SettingSearchMatcher? _matcher;
    private long _matcherRevision;

    /// <summary>全部页面和设置项，不含快捷键。</summary>
    public Task<IReadOnlyList<SettingSearchEntry>> LoadAsync() => _loadTask ??= Task.Run<IReadOnlyList<SettingSearchEntry>>(LoadEntries);

    /// <summary>搜索页面、设置项和快捷键。</summary>
    /// <param name="query">用户输入</param>
    /// <param name="maxCount">最多返回多少条</param>
    public async Task<IReadOnlyList<SettingSearchMatch>> SearchAsync(string query, int maxCount)
    {
        // 按当前语言整理；快捷键由代码添加，不在 XAML 中，在界面线程读取
        var entries = await LoadAsync();
        var revision = I18nService.Instance.Revision;
        if (_matcher is null || _matcherRevision != revision)
        {
            var hotKeys = HotKeyPageViewModel.GetAllNonDirectoryHotkey(hotKeyPage().HotKeySettingModels)
                .Select(model => SettingSearchIndex.CreateHotKeyEntry(model.FunctionName));
            _matcher = new SettingSearchMatcher(entries.Concat(hotKeys), I18nService.Instance.Translate);
            _matcherRevision = revision;
        }

        return _matcher.Search(query, maxCount);
    }

    /// <summary>打开条目所在的页面；设置项会定位并高亮。</summary>
    /// <param name="entry">页面、设置项或快捷键</param>
    public async Task<SettingNavigationResult> OpenAsync(SettingSearchEntry entry)
    {
        switch (entry.Kind)
        {
            case SettingSearchEntryKind.Page:
                navigator.OpenPage(entry.PageType);
                return SettingNavigationResult.Located;
            case SettingSearchEntryKind.HotKey:
                // 快捷键页自带筛选，直接填入功能名
                hotKeyPage().FilterText = I18nService.Instance.Translate(entry.Title);
                navigator.OpenPage(entry.PageType);
                return SettingNavigationResult.Located;
            default:
                return await navigator.NavigateAsync(entry);
        }
    }

    /// <summary>读取页面和设置项；AI 助手只在主实例提供，与导航栏一致。</summary>
    private static IReadOnlyList<SettingSearchEntry> LoadEntries()
        => SettingSearchIndex.Load().Where(entry => entry.PageType != typeof(AgentPage) || InstanceBootstrap.Current is not { Context.IsRoot: false }).ToArray();
}
