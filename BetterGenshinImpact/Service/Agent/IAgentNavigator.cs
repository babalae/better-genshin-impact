using BetterGenshinImpact.Service.SettingSearch;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.Agent;

/// <summary>助手带用户打开页面和设置，对话留在右侧继续；由界面层实现，在界面线程调用。</summary>
public interface IAgentNavigator
{
    /// <summary>查找页面、设置和快捷键，按匹配程度排列。</summary>
    /// <param name="text">名称或用户的说法。</param>
    /// <param name="maxCount">最多返回多少个。</param>
    Task<IReadOnlyList<SettingSearchEntry>> SearchAsync(string text, int maxCount);

    /// <summary>打开所在的页面；设置会滚动到它并高亮。</summary>
    /// <param name="entry">页面、设置或快捷键。</param>
    Task<SettingNavigationResult> OpenAsync(SettingSearchEntry entry);
}
