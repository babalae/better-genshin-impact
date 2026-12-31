using System.Collections.Generic;
using BetterGenshinImpact.GameTask.AutoFight.Strategy;

namespace BetterGenshinImpact.GameTask.Common.Combat;

/// <summary>战斗设置摘要的统一纯文本格式化，不依赖界面。</summary>
public static class CombatSetupText
{
    /// <summary>未填写游戏内队伍名时的显示文本。</summary>
    public const string CurrentParty = "当前队伍";

    /// <summary>队伍显示名：未填写时表示使用当前队伍。</summary>
    /// <param name="setup">战斗设置。</param>
    /// <returns>队伍名或“当前队伍”。</returns>
    public static string PartyName(CombatSetup setup)
        => string.IsNullOrWhiteSpace(setup.PartyName) ? CurrentParty : setup.PartyName;

    /// <summary>不带标签的简短摘要：队伍与策略，供宽度有限的列表使用。</summary>
    /// <param name="setup">战斗设置。</param>
    /// <returns>例如“主力 · 按队伍匹配”。</returns>
    public static string Brief(CombatSetup setup)
        => PartyName(setup) + " · " + CombatStrategyResolver.Parse(setup.Strategy).DisplayName;

    /// <summary>一行摘要：队伍、策略，以及实际设置过的打法。</summary>
    /// <param name="setup">战斗设置。</param>
    /// <returns>摘要文本。</returns>
    public static string Summary(CombatSetup setup)
    {
        var parts = new List<string>
        {
            "队伍：" + PartyName(setup),
            "策略：" + CombatStrategyResolver.Parse(setup.Strategy).DisplayName
        };
        if (!string.IsNullOrWhiteSpace(setup.GuardianAvatar)) parts.Add($"盾奶位：{setup.GuardianAvatar} 号");
        if (!string.IsNullOrWhiteSpace(setup.ActionSchedulerByCd)) parts.Add("按 CD 跳过出招");
        return string.Join(" · ", parts);
    }

    /// <summary>策略类型的中文名称。</summary>
    /// <param name="kind">单个策略类型。</param>
    /// <returns>中文名称。</returns>
    public static string StrategyKindName(CombatStrategyKind kind) => kind switch
    {
        CombatStrategyKind.AutoSelect => "自动选择",
        CombatStrategyKind.Txt => "文本",
        CombatStrategyKind.Json => "JSON",
        CombatStrategyKind.Combo => "自动连招",
        CombatStrategyKind.KeyMouse => "键鼠录制",
        _ => "此类"
    };
}
