using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using BetterGenshinImpact.View.Pages;

namespace BetterGenshinImpact.Service.SettingSearch;

/// <summary>
/// 可以搜索的页面和设置项。设置项从程序内嵌的页面 XAML 中读取，不需要创建页面，见 Docs/design/command-palette.md。
/// </summary>
public static class SettingSearchIndex
{
    /// <summary>内嵌 XAML 的资源名前缀，与项目文件中的 LogicalName 一致。</summary>
    private const string ResourcePrefix = "SettingSearch.";

    /// <summary>快捷键页的名称。</summary>
    public const string HotKeyPageTitle = "快捷键";

    /// <summary>
    /// 含设置项的页面，按导航栏的先后排列。
    /// 一条龙和调度器配置组的设置属于某一个具体配置，搜到后无法确定打开哪一个，因此不收录。
    /// </summary>
    private static readonly (Type PageType, string Title)[] SettingPages =
    [
        (typeof(HomePage), "启动"),
        (typeof(TriggerSettingsPage), "实时触发"),
        (typeof(TaskSettingsPage), "独立任务"),
        (typeof(MacroSettingsPage), "辅助操控"),
        (typeof(GuideWindowSettingsPage), "悬浮小窗"),
        (typeof(NotificationSettingsPage), "通知"),
        (typeof(CommonSettingsPage), "设置")
    ];

    /// <summary>只能按名称打开的页面。</summary>
    private static readonly (Type PageType, string Title)[] OtherPages =
    [
        (typeof(AgentPage), "AI 助手"),
        (typeof(QuickRunPage), "快速运行"),
        (typeof(PuloniaTaskPlanPage), "任务计划"),
        (typeof(PuloniaOneDragonPage), "新一条龙"),
        (typeof(OneDragonFlowPage), "一条龙"),
        (typeof(ScriptControlPage), "调度器"),
        (typeof(JsListPage), "JS 脚本"),
        (typeof(MapPathingPage), "地图追踪"),
        (typeof(KeyMouseRecordPage), "录制回放"),
        (typeof(KeyMacroPage), "按键宏"),
        (typeof(MusicPage), "自动演奏"),
        (typeof(HotKeyPage), HotKeyPageTitle),
        (typeof(PluginsPage), "插件")
    ];

    /// <summary>
    /// 读取全部页面和设置项。只解析文本，可以在后台线程调用。
    /// </summary>
    public static IReadOnlyList<SettingSearchEntry> Load()
    {
        // 页面本身，再加上页面里的设置项
        var entries = SettingPages.Concat(OtherPages).Select(page => CreatePageEntry(page.PageType, page.Title)).ToList();
        entries.AddRange(ReadItems().Select(entry => new SettingSearchEntry(
            entry.Item.IsCard ? SettingSearchEntryKind.Card : SettingSearchEntryKind.Row,
            entry.PageType, entry.PageTitle, entry.Item.Path, entry.Item.Description, entry.Item.Keywords)));
        return entries;
    }

    /// <summary>
    /// 按绑定的属性路径索引设置项，用于取得某个配置属性在界面上的名称和说明。只解析文本，可以在后台线程调用。
    /// </summary>
    /// <returns>键为相对 AllConfig 的路径，例如 <c>AutoPickConfig.PickKey</c>；值为所在的设置项和绑定它的控件。</returns>
    public static IReadOnlyDictionary<string, (SettingXamlItem Item, SettingXamlBinding Binding)> LoadBindings()
    {
        const string configPrefix = "Config.";
        var result = new Dictionary<string, (SettingXamlItem, SettingXamlBinding)>(StringComparer.Ordinal);
        // 行比卡片具体，优先使用
        foreach (var item in ReadItems().Select(entry => entry.Item).OrderBy(item => item.IsCard))
        {
            foreach (var binding in item.Bindings.Where(binding => binding.Path.StartsWith(configPrefix, StringComparison.Ordinal)))
            {
                result.TryAdd(binding.Path[configPrefix.Length..], (item, binding));
            }
        }
        return result;
    }

    /// <summary>读取全部设置页中的设置项。</summary>
    private static IEnumerable<(Type PageType, string PageTitle, SettingXamlItem Item)> ReadItems()
    {
        // 页面中引用的内嵌视图按类名查找
        var assembly = Assembly.GetExecutingAssembly();
        var views = assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(ResourcePrefix, StringComparison.Ordinal))
            .ToDictionary(name => Path.GetFileNameWithoutExtension(name[ResourcePrefix.Length..]), name => LoadXaml(assembly, name));
        return SettingPages.SelectMany(page => SettingXamlReader.Read(views[page.PageType.Name], name => views.GetValueOrDefault(name))
            .Select(item => (page.PageType, page.Title, item)));
    }

    /// <summary>为快捷键页的一个功能创建条目。快捷键由代码添加，不在 XAML 中。</summary>
    /// <param name="functionName">功能名称原文</param>
    public static SettingSearchEntry CreateHotKeyEntry(string functionName)
        => new(SettingSearchEntryKind.HotKey, typeof(HotKeyPage), HotKeyPageTitle, [functionName], string.Empty, []);

    /// <summary>创建整个页面的条目。</summary>
    private static SettingSearchEntry CreatePageEntry(Type pageType, string title)
        => new(SettingSearchEntryKind.Page, pageType, title, [], string.Empty, []);

    /// <summary>读取一个内嵌 XAML 的根元素。</summary>
    private static XElement LoadXaml(Assembly assembly, string resourceName)
    {
        using var stream = assembly.GetManifestResourceStream(resourceName)!;
        return XDocument.Load(stream).Root!;
    }
}
