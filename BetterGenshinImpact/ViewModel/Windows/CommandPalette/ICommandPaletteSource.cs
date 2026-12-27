using System.Collections.Generic;
using System.Threading.Tasks;

namespace BetterGenshinImpact.ViewModel.Windows.CommandPalette;

/// <summary>
/// “快速查找”的一种内容，例如设置项。增加新内容时实现本接口并在 App.xaml.cs 中注册，窗口不需要修改。
/// 多种内容按注册的先后排列。
/// </summary>
public interface ICommandPaletteSource
{
    /// <summary>搜索，在界面线程调用；耗时的准备工作应放到后台。</summary>
    /// <param name="query">用户输入，已去掉首尾空格；为空时返回推荐的条目</param>
    /// <param name="maxCount">最多返回多少条</param>
    Task<IReadOnlyList<CommandPaletteItem>> SearchAsync(string query, int maxCount);
}
