using BetterGenshinImpact.Service.I18n;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BetterGenshinImpact.Pulonia.QuickRun;

namespace BetterGenshinImpact.ViewModel.Pages.QuickRun;

/// <summary>快速运行页的界面文字：条目来源、开放日和时间。</summary>
public static class QuickRunText
{
    /// <summary>说明中最多列出的角色数。</summary>
    private const int MaxUserCount = 6;

    /// <summary>卡片标题下方的一行小字：秘境、首领或怪物名称；没有具体来源的只写种类。</summary>
    /// <param name="item">条目。</param>
    /// <returns>小字。</returns>
    public static string GetCaption(QuickRunItem item) => item.Kind switch
    {
        QuickRunItemKind.Talent or QuickRunItemKind.WeaponMaterial or QuickRunItemKind.Artifact
            => string.Format(I18nService.Instance.Translate("秘境·{0}"), item.Source),
        QuickRunItemKind.Boss => item.Name == item.Title ? I18nService.Instance.Translate("首领") : item.Name,
        QuickRunItemKind.Specialty => I18nService.Instance.Translate("地方特产"),
        QuickRunItemKind.Monster => item.Source == "怪物" ? I18nService.Instance.Translate("怪物掉落") : item.Source,
        QuickRunItemKind.Mineral => I18nService.Instance.Translate("矿物"),
        QuickRunItemKind.Food => I18nService.Instance.Translate("食材与炼金"),
        _ => item.Source
    };

    /// <summary>说明哪些角色需要一个材料，例如“谁需要它：那维莱特、芙宁娜 等 9 名角色”。</summary>
    /// <param name="users">角色名称。</param>
    /// <returns>说明；没有角色需要时为空字符串。</returns>
    public static string DescribeUsers(IReadOnlyList<string> users) => users.Count == 0 ? string.Empty
        : I18nService.Instance.Translate("谁需要它：") + string.Join("、", users.Take(MaxUserCount))
          + (users.Count > MaxUserCount ? " " + string.Format(I18nService.Instance.Translate("等 {0} 名角色"), users.Count) : string.Empty);

    /// <summary>说明条目从哪里来，例如“秘境 苍白的遗荣 · 周一、四、日开放”“枫丹特产”。</summary>
    /// <param name="item">条目。</param>
    /// <returns>来源说明。</returns>
    public static string DescribeSource(QuickRunItem item) => item.Kind switch
    {
        QuickRunItemKind.Talent or QuickRunItemKind.WeaponMaterial => string.Format(I18nService.Instance.Translate("秘境 {0} · {1}"), item.Source, DescribeOpenDays(item)),
        QuickRunItemKind.Artifact => item.Name == item.Source ? I18nService.Instance.Translate("圣遗物秘境") : string.Format(I18nService.Instance.Translate("圣遗物秘境 {0}"), item.Source),
        QuickRunItemKind.Boss => item.Source == "首领" ? I18nService.Instance.Translate("首领") : string.Format(I18nService.Instance.Translate("首领 · {0}"), item.Source),
        QuickRunItemKind.WeeklyBoss => item.Source == "周本" ? I18nService.Instance.Translate("周本") : string.Format(I18nService.Instance.Translate("周本 {0}"), item.Source),
        QuickRunItemKind.LeyLine => string.Format(I18nService.Instance.Translate("地脉花 · {0}"), item.Source),
        QuickRunItemKind.Specialty => item.Source == "地方特产" ? I18nService.Instance.Translate("地方特产") : string.Format(I18nService.Instance.Translate("{0}特产"), item.Source),
        QuickRunItemKind.Monster => item.Source == "怪物" ? I18nService.Instance.Translate("怪物掉落") : string.Format(I18nService.Instance.Translate("怪物 {0}"), item.Source),
        QuickRunItemKind.Script => item.Source == "脚本" ? I18nService.Instance.Translate("JS 脚本") : string.Format(I18nService.Instance.Translate("JS 脚本 · {0}"), item.Source),
        _ => item.Source
    };

    /// <summary>条目色块的种类键，决定颜色。</summary>
    /// <param name="kind">条目种类。</param>
    /// <returns>种类键。</returns>
    public static string GetTileKind(QuickRunItemKind kind) => kind switch
    {
        QuickRunItemKind.Talent or QuickRunItemKind.WeaponMaterial or QuickRunItemKind.Artifact or QuickRunItemKind.LeyLine => "domain",
        QuickRunItemKind.Boss => "boss",
        QuickRunItemKind.Monster => "monster",
        QuickRunItemKind.Specialty or QuickRunItemKind.Mineral or QuickRunItemKind.Food => "route",
        QuickRunItemKind.Script => "script",
        _ => "other"
    };

    /// <summary>色块中的文字：名称的第一个字，跳过引号等标点。</summary>
    /// <param name="name">名称。</param>
    /// <returns>一个字。</returns>
    public static string GetTileText(string name)
    {
        // 按文字单元取，避免拆开脚本名开头的表情符号
        var elements = StringInfo.GetTextElementEnumerator(name);
        while (elements.MoveNext())
            if (!char.IsPunctuation(name, elements.ElementIndex) && !char.IsWhiteSpace(name, elements.ElementIndex))
                return elements.GetTextElement();
        return "?";
    }

    /// <summary>服务器时间对应的游戏日期，例如“今天 周四”；每天凌晨 4 点换日。</summary>
    /// <param name="serverTime">服务器时间。</param>
    /// <returns>日期说明。</returns>
    public static string DescribeToday(DateTimeOffset serverTime) => I18nService.Instance.Translate("今天 ") + GetWeekday(serverTime.AddHours(-4).DayOfWeek);

    /// <summary>上次运行时间，例如“昨天 19:40 运行过”。</summary>
    /// <param name="time">上次运行时间。</param>
    /// <param name="now">当前时刻。</param>
    /// <returns>时间说明。</returns>
    public static string DescribeLastRun(DateTimeOffset time, DateTimeOffset now)
    {
        var local = time.ToLocalTime();
        var days = (now.ToLocalTime().Date - local.Date).Days;
        var day = days switch
        {
            <= 0 => I18nService.Instance.Translate("今天"),
            1 => I18nService.Instance.Translate("昨天"),
            < 7 => GetWeekday(local.DayOfWeek),
            _ => string.Format(I18nService.Instance.Translate("{0} 月 {1} 日"), local.Month, local.Day)
        };
        return string.Format(I18nService.Instance.Translate("{0} {1:HH:mm} 运行过"), day, local);
    }

    /// <summary>轮换秘境的开放日。</summary>
    private static string DescribeOpenDays(QuickRunItem item) => item.DropGroup?.Group switch
    {
        1 => I18nService.Instance.Translate("周一、四、日开放"),
        2 => I18nService.Instance.Translate("周二、五、日开放"),
        3 => I18nService.Instance.Translate("周三、六、日开放"),
        _ => I18nService.Instance.Translate("每天开放")
    };

    /// <summary>星期的本地化简称。</summary>
    private static string GetWeekday(DayOfWeek day) => day switch
    {
        DayOfWeek.Sunday => I18nService.Instance.Translate("周日"),
        DayOfWeek.Monday => I18nService.Instance.Translate("周一"),
        DayOfWeek.Tuesday => I18nService.Instance.Translate("周二"),
        DayOfWeek.Wednesday => I18nService.Instance.Translate("周三"),
        DayOfWeek.Thursday => I18nService.Instance.Translate("周四"),
        DayOfWeek.Friday => I18nService.Instance.Translate("周五"),
        DayOfWeek.Saturday => I18nService.Instance.Translate("周六"),
        _ => day.ToString()
    };
}
