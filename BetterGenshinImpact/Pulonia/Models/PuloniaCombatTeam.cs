using BetterGenshinImpact.GameTask.Common.Combat;

namespace BetterGenshinImpact.Pulonia.Models;

/// <summary>
/// 战斗队伍：给一份战斗设置（游戏内队伍、战斗策略和打法）起名并保存，供秘境、首领、幽境危战和地脉花选用。
/// 只保存在目录中，运行准备时展开为具体的 <see cref="CombatSetup"/>，任务本身不认识它。
/// </summary>
public sealed class PuloniaCombatTeam
{
    /// <summary>目录初始自带队伍的名称；改名后它与普通队伍没有区别。</summary>
    public const string InitialName = "默认队伍";

    /// <summary>供计划和任务引用的稳定身份，形如 <c>cbt_</c> + 16 位短 ID。</summary>
    public string Id { get; set; } = PuloniaId.NewCombatTeamId();

    /// <summary>用户可读名称，必填且目录内不重复。</summary>
    public string Name { get; set; } = "新战斗队伍";

    /// <summary>队伍、策略和打法；默认使用当前队伍并根据队伍自动选择策略。</summary>
    public CombatSetup Setup { get; set; } = new();
}
