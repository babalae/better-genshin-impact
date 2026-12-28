namespace BetterGenshinImpact.Pulonia.QuickRun;

/// <summary>
/// 快速运行中队伍选择的用途，供外部访问区分要修改哪一项队伍。
/// </summary>
public enum QuickRunTeamSlot
{
    /// <summary>打秘境和首领，即全局默认战斗队伍。</summary>
    Combat,

    /// <summary>途中要战斗的路线。</summary>
    RouteCombat,

    /// <summary>采集路线。</summary>
    Collect,

    /// <summary>需要特定角色的路线。</summary>
    Characters
}
