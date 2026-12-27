using System;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.SettingSearch;

/// <summary>打开页面并定位到设置项；由界面层实现。</summary>
public interface ISettingNavigator
{
    /// <summary>只打开页面。</summary>
    /// <param name="pageType">页面类型</param>
    void OpenPage(Type pageType);

    /// <summary>打开页面，展开所在卡片，滚动到设置项并高亮。</summary>
    /// <param name="entry">卡片或行</param>
    Task<SettingNavigationResult> NavigateAsync(SettingSearchEntry entry);
}
