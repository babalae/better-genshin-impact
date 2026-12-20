using System;
using System.Globalization;
using BetterGenshinImpact.Pulonia.QuickRun;

namespace BetterGenshinImpact.ViewModel.Pages.QuickRun;

/// <summary>快速运行页的界面文字：条目来源、开放日和时间。</summary>
public static class QuickRunText
{
    /// <summary>说明条目从哪里来，例如“秘境 苍白的遗荣 · 周一、四、日开放”“枫丹特产”。</summary>
    /// <param name="item">条目。</param>
    /// <returns>来源说明。</returns>
    public static string DescribeSource(QuickRunItem item) => item.Kind switch
    {
        QuickRunItemKind.Talent or QuickRunItemKind.WeaponMaterial => $"秘境 {item.Source} · {DescribeOpenDays(item)}",
        QuickRunItemKind.Artifact => item.Name == item.Source ? "圣遗物秘境" : $"圣遗物秘境 {item.Source}",
        QuickRunItemKind.Boss => item.Source == "首领" ? "首领" : $"首领 · {item.Source}",
        QuickRunItemKind.Specialty => item.Source == "地方特产" ? "地方特产" : $"{item.Source}特产",
        QuickRunItemKind.Monster => item.Source == "怪物" ? "怪物掉落" : $"怪物 {item.Source}",
        QuickRunItemKind.Script => item.Source == "脚本" ? "JS 脚本" : $"JS 脚本 · {item.Source}",
        _ => item.Source
    };

    /// <summary>条目色块的种类键，决定颜色。</summary>
    /// <param name="kind">条目种类。</param>
    /// <returns>种类键。</returns>
    public static string GetTileKind(QuickRunItemKind kind) => kind switch
    {
        QuickRunItemKind.Talent or QuickRunItemKind.WeaponMaterial or QuickRunItemKind.Artifact => "domain",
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
    public static string DescribeToday(DateTimeOffset serverTime) => "今天 " + GetWeekday(serverTime.AddHours(-4).DayOfWeek);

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
            <= 0 => "今天",
            1 => "昨天",
            < 7 => GetWeekday(local.DayOfWeek),
            _ => $"{local:M 月 d 日}"
        };
        return $"{day} {local:HH:mm} 运行过";
    }

    /// <summary>轮换秘境的开放日。</summary>
    private static string DescribeOpenDays(QuickRunItem item) => item.DropGroup?.Group switch
    {
        1 => "周一、四、日开放",
        2 => "周二、五、日开放",
        3 => "周三、六、日开放",
        _ => "每天开放"
    };

    /// <summary>星期的中文写法。</summary>
    private static string GetWeekday(DayOfWeek day) => "周" + "日一二三四五六"[(int)day];
}
