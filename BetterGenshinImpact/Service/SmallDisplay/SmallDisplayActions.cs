using System;
using System.Linq;

namespace BetterGenshinImpact.Service.SmallDisplay;

/// <summary>把 BetterGI 的稳定任务标识和任务名映射到 SD2 的动画索引。</summary>
internal static class SmallDisplayActions
{
    /// <summary>每行依次包含固件动作标识、中文名及现有任务入口的别名。</summary>
    private static readonly string[][] Entries =
    [
        ["gather", "自动采集", "采集路线", "材料采集", "采集"],
        ["pickup", "自动拾取", "自动捡取"],
        ["mine", "自动挖矿", "挖矿", "矿物采集"],
        ["wood", "自动伐木", "自动砍树", "伐木", "砍树", "auto_wood"],
        ["mob-clearing", "自动锄地", "锄地", "清怪"],
        ["pathing", "地图追踪", "Pathing"],
        ["teleport", "快速传送"],
        ["map-overlay", "地图遮罩"],
        ["fight", "自动战斗", "自动战斗任务", "auto_fight"],
        ["domain", "自动秘境", "auto_domain"],
        ["boss", "自动首领讨伐", "自动讨伐首领", "自动首领", "auto_boss"],
        ["stygian-onslaught", "自动幽境危战", "幽境危战", "auto_stygian_onslaught"],
        ["leyline", "自动地脉花", "地脉之花", "地脉花", "auto_ley_line_outcrop"],
        ["tcg", "自动七圣召唤", "七圣召唤", "auto_genius_invokation"],
        ["semi-auto-fishing", "半自动钓鱼"],
        ["auto-fishing", "全自动钓鱼", "自动钓鱼", "auto_fishing"],
        ["rhythm-game", "自动音游", "自动演奏", "自动合奏", "自动曲谱", "auto_music_game", "auto_album"],
        ["cook", "自动烹饪", "auto_cook"],
        ["artifact-salvage", "分解圣遗物", "圣遗物分解", "auto_artifact_salvage"],
        ["eat", "自动吃药"],
        ["auto-story", "自动剧情", "自动过剧情"],
        ["hangout", "自动邀约", "邀约事件"],
        ["daily-commission-reward", "领取每日委托奖励", "领取冒险历练奖励", "每日委托奖励", "领取每日奖励", "claim_daily_rewards", "claim_encounter_points"],
        ["dispatch-expedition", "自动重新派遣", "重新派遣", "探索派遣"],
        ["claim-mail", "领取邮件", "收取邮件", "claim_mail"],
        ["craft-condensed-resin", "合成浓缩树脂", "浓缩树脂", "craft_condensed_resin"],
        ["teapot-reward", "领取尘歌壶奖励", "领取壶币", "serenitea_pot_rewards"],
        ["battle-pass-reward", "领取纪行奖励", "claim_battle_pass"],
        ["one-dragon", "一条龙", "one_dragon"],
        ["scheduler", "调度器", "Shell"],
        ["javascript", "JavaScript脚本", "Javascript"],
        ["input-recording", "键鼠录制"],
        ["input-playback", "键鼠回放", "键鼠脚本", "KeyMouse"],
        ["script-repo-update", "脚本仓库更新", "更新脚本仓库"],
        ["macro", "一键宏", "角色宏"],
        ["neuvillette-spin", "那维莱特转圈", "长按旋转视角"],
        ["artifact-enhance", "快速圣遗物强化", "圣遗物强化"],
        ["buy", "一键购买", "快速购买"],
        ["teapot-enter-exit", "一键进出尘歌壶", "进出尘歌壶"],
        ["skill-cooldown", "技能冷却提示"],
        ["space-repeat", "空格连发"],
        ["f-repeat", "F连发"],
    ];

    /// <summary>优先匹配稳定标识或完整任务名，再找标题中的专用动作，最后按调度器项目类型归类。</summary>
    public static string? Find(string? taskId, string title, string? category = null, string? resourcePath = null)
    {
        var id = taskId?.StartsWith("solo.", StringComparison.Ordinal) == true ? taskId[5..] : taskId;
        var exact = MatchExact(id) ?? MatchExact(title);
        if (exact is not null) return exact;

        var searchableName = string.IsNullOrEmpty(resourcePath) ? title : title + " " + resourcePath;
        var named = Entries.SelectMany(entry => entry.Skip(1)
                .Where(alias => alias[0] > 127 || alias == "F连发")
                .Where(alias => searchableName.Contains(alias, StringComparison.OrdinalIgnoreCase))
                .Select(alias => (Action: entry[0], Length: alias.Length)))
            .OrderByDescending(match => match.Length).FirstOrDefault();

        return named.Action ?? MatchExact(category);
    }

    /// <summary>查找一个完整的任务标识或显示名称。</summary>
    private static string? MatchExact(string? value) => string.IsNullOrWhiteSpace(value)
        ? null
        : Entries.FirstOrDefault(entry => entry.Contains(value.Trim(), StringComparer.OrdinalIgnoreCase))?[0];
}
