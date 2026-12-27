namespace BetterGenshinImpact.Service.SettingSearch;

/// <summary>跳转到设置项的结果。</summary>
public enum SettingNavigationResult
{
    /// <summary>已显示并高亮。</summary>
    Located,

    /// <summary>设置项因其他选项的取值没有显示，已高亮它所在的卡片。</summary>
    Hidden,

    /// <summary>页面已打开，但没有找到设置项。</summary>
    NotFound,

    /// <summary>用户已经跳转到别处，本次不再继续。</summary>
    Canceled
}
