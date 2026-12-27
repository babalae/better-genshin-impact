namespace BetterGenshinImpact.Service.SettingSearch;

/// <summary>搜索条目的类别，决定选中后怎样打开。</summary>
public enum SettingSearchEntryKind
{
    /// <summary>整个页面。</summary>
    Page,

    /// <summary>一张设置卡片，展开后可能还有更多设置。</summary>
    Card,

    /// <summary>卡片里的一行设置。</summary>
    Row,

    /// <summary>快捷键页中的一个功能。</summary>
    HotKey
}
