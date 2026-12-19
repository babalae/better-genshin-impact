namespace BetterGenshinImpact.GameTask.Common.Combat;

/// <summary>战斗由谁判定结束。</summary>
public enum CombatFinishMode
{
    /// <summary>自动战斗自己检测战斗结束，用于首领讨伐。</summary>
    SelfDetect,

    /// <summary>由发起战斗的任务识别结束画面后取消战斗，用于秘境、幽境危战和地脉花。</summary>
    External
}
