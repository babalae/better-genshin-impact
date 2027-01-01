using System;
using System.Collections.Generic;

namespace BetterGenshinImpact.Service.SettingSearch;

/// <summary>
/// 一个可以搜索的条目。文字均为简体中文原文，即多语言的 Key，显示时再翻译。
/// </summary>
/// <param name="Kind">条目类别</param>
/// <param name="PageType">所在页面的类型，用于导航</param>
/// <param name="PageTitle">所在页面在导航栏中的名称</param>
/// <param name="Path">页面内从外到内的各级名称，最后一项是本条目；整个页面时为空</param>
/// <param name="Description">界面上的说明文字，没有时为空</param>
/// <param name="Keywords">常用说法，例如“砍树”</param>
public sealed record SettingSearchEntry(
    SettingSearchEntryKind Kind,
    Type PageType,
    string PageTitle,
    IReadOnlyList<string> Path,
    string Description,
    IReadOnlyList<string> Keywords)
{
    /// <summary>条目名称。</summary>
    public string Title => Path.Count > 0 ? Path[^1] : PageTitle;
}
