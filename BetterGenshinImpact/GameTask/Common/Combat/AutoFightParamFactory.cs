using BetterGenshinImpact.GameTask.AutoFight;
using BetterGenshinImpact.GameTask.AutoFight.Strategy;

namespace BetterGenshinImpact.GameTask.Common.Combat;

/// <summary>把任务的战斗设置换算为自动战斗参数，四个战斗任务共用这一处规则。</summary>
public static class AutoFightParamFactory
{
    /// <summary>
    /// 生成自动战斗参数：队伍打法取自战斗设置，结束检测、敌人识别等与队伍无关的设置取自自动战斗配置。
    /// 各任务都有自己的领奖流程，因此战后拾取一律关闭。不修改任何传入对象。
    /// </summary>
    /// <param name="setup">本次挑战的策略和打法；切换队伍由任务自己完成。</param>
    /// <param name="config">自动战斗配置。</param>
    /// <param name="finish">战斗由谁判定结束。</param>
    /// <param name="timeoutSeconds">战斗超时，单位秒。</param>
    /// <returns>可直接交给 <see cref="AutoFightEntryTask"/> 的参数。</returns>
    public static AutoFightParam Create(CombatSetup setup, AutoFightConfig config, CombatFinishMode finish, int timeoutSeconds)
    {
        // 1. 先取全局设置，再写入本次战斗设置的策略与打法
        var param = new AutoFightParam(CombatStrategyResolver.Parse(setup.Strategy).Path, config)
        {
            ActionSchedulerByCd = setup.ActionSchedulerByCd,
            GuardianAvatar = setup.GuardianAvatar,
            GuardianAvatarHold = setup.GuardianAvatarHold,
            GuardianCombatSkip = setup.GuardianCombatSkip,
            BurstEnabled = setup.GuardianBurstEnabled,
            Timeout = timeoutSeconds,
            FightFinishDetectEnabled = finish == CombatFinishMode.SelfDetect,

            // 2. 关闭全部战后拾取，奖励由任务自己的流程领取
            PickDropsAfterFightEnabled = false,
            KazuhaPickupEnabled = false,
            QinDoublePickUp = false,
            ExpBasedPickupEnabled = false,
            KazuhaPartyName = string.Empty,
            BattleThresholdForLoot = -1,
            OnlyPickEliteDropsMode = "DisableAutoPickupForNonElite"
        };

        // 3. 任务负责判定结束时，依附于结束检测的快速检查、旋转寻敌和爆发前检查都不能再运行
        if (finish == CombatFinishMode.External)
        {
            param.CheckBeforeBurst = false;
            param.FinishDetectConfig.FastCheckEnabled = false;
            param.FinishDetectConfig.RotateFindEnemyEnabled = false;
        }
        return param;
    }
}
