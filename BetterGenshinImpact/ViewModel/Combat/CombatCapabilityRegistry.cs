using BetterGenshinImpact.GameTask.AutoBoss;
using BetterGenshinImpact.GameTask.AutoDomain;
using BetterGenshinImpact.GameTask.AutoLeyLineOutcrop;
using BetterGenshinImpact.GameTask.AutoStygianOnslaught;
using BetterGenshinImpact.GameTask.Common.Combat;

namespace BetterGenshinImpact.ViewModel.Combat;

/// <summary>按任务类型查找战斗设置能力，供按 Schema 生成的通用设置卡片使用。</summary>
public static class CombatCapabilityRegistry
{
    /// <summary>根据独立任务标识或 Pulonia 任务类型返回任务声明的能力。</summary>
    /// <param name="taskType">任务标识或任务类型。</param>
    /// <returns>战斗设置能力；不使用战斗队伍的任务为 null。</returns>
    public static CombatSetupCapability? Find(string? taskType) => taskType switch
    {
        "auto_domain" or "solo.auto_domain" => AutoDomainTask.CombatCapability,
        "auto_stygian_onslaught" or "solo.auto_stygian_onslaught" => AutoStygianOnslaughtTask.CombatCapability,
        "auto_boss" or "solo.auto_boss" => AutoBossTask.CombatCapability,
        "auto_ley_line_outcrop" or "solo.auto_ley_line_outcrop" => AutoLeyLineOutcropTask.CombatCapability,
        _ => null
    };
}
