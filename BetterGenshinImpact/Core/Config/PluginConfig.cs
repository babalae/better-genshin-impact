using System;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BetterGenshinImpact.Core.Config;

/// <summary>
/// 插件与可插拔能力配置。插件自己的设置不放在这里。
/// 集合与条目都可观察，ConfigChangeTracker 跟踪增删和修改后自动保存。
/// </summary>
[Serializable]
public partial class PluginConfig : ObservableObject
{
    /// <summary>
    /// 已启用的插件标识，启动时按此列表启用插件。
    /// </summary>
    public ObservableCollection<string> EnabledPlugins { get; set; } = [];

    /// <summary>
    /// 各可插拔能力选中的实现，没有记录的可插拔能力使用默认实现。
    /// </summary>
    public ObservableCollection<PluggableSelection> Selections { get; set; } = [];

    /// <summary>
    /// 用户添加的插件商店源。内置源写在代码中，不保存在这里，见 Docs/design/plugin-store.md 第 4 节。
    /// </summary>
    public ObservableCollection<PluginStoreSourceConfig> CustomStoreSources { get; set; } = [];

    /// <summary>
    /// 当前选中的商店源标识；为空或找不到时按界面语言选择内置源。
    /// </summary>
    [ObservableProperty]
    private string _selectedStoreSourceId = string.Empty;

    /// <summary>
    /// 用户是否已关闭插件页的权限提示条。
    /// </summary>
    [ObservableProperty]
    private bool _permissionTipDismissed;
}

/// <summary>
/// 用户添加的插件商店源。
/// </summary>
[Serializable]
public partial class PluginStoreSourceConfig : ObservableObject
{
    /// <summary>
    /// 源标识，添加时生成（custom_ 加短 GUID）。
    /// </summary>
    [ObservableProperty]
    private string _id = string.Empty;

    /// <summary>
    /// 显示名称。
    /// </summary>
    [ObservableProperty]
    private string _name = string.Empty;

    /// <summary>
    /// 索引 store.json 的地址。
    /// </summary>
    [ObservableProperty]
    private string _url = string.Empty;
}

/// <summary>
/// 一项可插拔能力的选择。
/// </summary>
[Serializable]
public partial class PluggableSelection : ObservableObject
{
    /// <summary>
    /// 可插拔能力标识，如 ocr。
    /// </summary>
    [ObservableProperty]
    private string _pluggableId = string.Empty;

    /// <summary>
    /// 实现标识，如 ppocr_v5.model。
    /// </summary>
    [ObservableProperty]
    private string _implementationId = string.Empty;
}
