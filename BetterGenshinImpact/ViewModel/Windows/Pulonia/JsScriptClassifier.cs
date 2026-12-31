using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace BetterGenshinImpact.ViewModel.Windows.Pulonia;

/// <summary>
/// 按脚本的显示名称和标签识别用途与封面图标。只影响添加窗口的分类和封面，识别不准不影响脚本运行。
/// </summary>
public static class JsScriptClassifier
{
    /// <summary>
    /// 识别规则，按顺序匹配，先具体后宽泛。
    /// </summary>
    private static readonly (JsScriptCategory Category, JsScriptIcon Icon, Regex Pattern)[] Rules =
    [
        Rule(JsScriptCategory.Friendship, JsScriptIcon.Heart, "好感"),
        Rule(JsScriptCategory.Minigame, JsScriptIcon.Music, "原琴|琴谱|演奏"),
        Rule(JsScriptCategory.Minigame, JsScriptIcon.Cards, "七圣|牌|千星|奇域|猜角色"),
        Rule(JsScriptCategory.Crafting, JsScriptIcon.Hammer, "锻造|铁匠"),
        Rule(JsScriptCategory.Crafting, JsScriptIcon.Pot, "烹饪|料理|食材|爱可菲|自助餐|合成|饵料"),
        Rule(JsScriptCategory.Artifact, JsScriptIcon.Star, "圣遗物.*(评分|辅助|统计|强化|锁定)"),
        Rule(JsScriptCategory.Artifact, JsScriptIcon.Gem, "圣遗物|狗粮|教官|大瓶|Artifacts"),
        Rule(JsScriptCategory.Gathering, JsScriptIcon.Fish, "钓鱼"),
        Rule(JsScriptCategory.Gathering, JsScriptIcon.Tree, "伐木"),
        Rule(JsScriptCategory.Gathering, JsScriptIcon.Pick, "矿"),
        Rule(JsScriptCategory.Gathering, JsScriptIcon.Leaf, "采集|晶蝶|禽肉|兽肉|薄荷|宝箱|扫描仪|收集"),
        Rule(JsScriptCategory.Combat, JsScriptIcon.Gate, "秘境"),
        Rule(JsScriptCategory.Combat, JsScriptIcon.Sword,
            "战斗|锄地|讨伐|周本|首领|BOSS|地脉|幽境|传奇|怪物|野伏|暗杀|寻路|大招|充能"),
        Rule(JsScriptCategory.Daily, JsScriptIcon.Home, "尘歌壶"),
        Rule(JsScriptCategory.Daily, JsScriptIcon.Cart, "购买|兑换"),
        Rule(JsScriptCategory.Daily, JsScriptIcon.Like, "点赞|恰咯"),
        Rule(JsScriptCategory.Daily, JsScriptIcon.Calendar, "周一|周常|纪行|每月|月卡|包月|活动"),
        Rule(JsScriptCategory.Daily, JsScriptIcon.Clipboard, "委托|历练|领奖|领取|成就|体力|一条龙|计划|剧情"),
        Rule(JsScriptCategory.Tool, JsScriptIcon.Clock, "时间|倒计时|等待"),
        Rule(JsScriptCategory.Tool, JsScriptIcon.Swap, "切换|换队|队伍|账号|选择"),
        Rule(JsScriptCategory.Tool, JsScriptIcon.Chart, "统计|识别|读取|分析|计算|日志|记事本|测试|检测|坐标|区域|识图"),
        Rule(JsScriptCategory.Tool, JsScriptIcon.Sliders,
            "设置|画质|权限|语言|键位|退出|电源|关机|重连|小道具|宠物|联机|好友|清理|消除|传送|加载|追踪|cd管理|工具|保护|妙妙屋")
    ];

    /// <summary>
    /// 识别一个脚本的用途。名称比标签准确，名称匹配不到时才看标签。
    /// </summary>
    /// <param name="name">脚本的显示名称。</param>
    /// <param name="tags">作者填写的标签。</param>
    /// <returns>用途分类与封面图标；都匹配不到时归入“其他”。</returns>
    public static (JsScriptCategory Category, JsScriptIcon Icon) Classify(string name, IReadOnlyList<string> tags)
        => Match(name) ?? Match(string.Join(' ', tags)) ?? (JsScriptCategory.Other, JsScriptIcon.Code);

    /// <summary>按顺序匹配一段文字，没有命中时为空。</summary>
    private static (JsScriptCategory, JsScriptIcon)? Match(string text)
    {
        foreach (var rule in Rules)
        {
            if (rule.Pattern.IsMatch(text))
                return (rule.Category, rule.Icon);
        }
        return null;
    }

    /// <summary>建立一条不区分大小写的识别规则。</summary>
    private static (JsScriptCategory, JsScriptIcon, Regex) Rule(JsScriptCategory category, JsScriptIcon icon, string pattern)
        => (category, icon, new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
}
