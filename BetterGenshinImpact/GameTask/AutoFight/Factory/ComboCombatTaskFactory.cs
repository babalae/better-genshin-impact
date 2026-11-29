using BetterGenshinImpact.GameTask.AutoFight.Strategy;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.AutoCombo.ComboRun;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.GameTask.SoloTask;
using BetterGenshinImpact.Helpers;
using System;
using Wpf.Ui.Violeta.Controls;

namespace BetterGenshinImpact.GameTask.AutoFight.Factory;

/// <summary>
/// 自动连招（LLM 行为树）工厂 — 创建 AutoComboRunTask
/// 不对应任何策略文件：策略名为 AutoFightParam.ComboStrategyName 时路由到此。
/// 会话来源有两处：内存中刚建好的会话，或 <c>User/AutoCombo/Trees</c> 下已保存的树
/// （后者由运行任务在开打时懒加载，不依赖任何模型）
/// </summary>
public class ComboCombatTaskFactory : ICombatTaskFactory
{
    /// <summary>
    /// 创建连招行为树运行任务；既没有内存会话也没有已保存的树时提示用户并抛出异常
    /// </summary>
    /// <param name="runtime">战斗任务所在的运行环境</param>
    /// <param name="config">配置根</param>
    /// <returns>连招行为树运行任务</returns>
    /// <exception cref="Exception">既未建树也没有可加载的连招树</exception>
    public ISoloTask<AutoFightParam, NoData> CreateTask(GameRuntime runtime, AllConfig config)
    {
        var session = AutoComboRuntime.Session;
        if (session == null && string.IsNullOrWhiteSpace(AutoComboRuntime.SelectedTreeId))
        {
            // 与 TaskRunner.Init 的用户指导型错误处理一致：弹 Toast 提示 + 抛异常中断任务
            UIDispatcherHelper.Invoke(() =>
            {
                Toast.Warning("尚未构建行为树，请先运行一次自动连招任务完成建树");
            });
            throw new Exception("尚未构建行为树，请先运行一次自动连招任务完成建树");
        }

        // session 为空时由运行任务按选中的树从磁盘加载
        return new AutoComboRunTask(runtime, config, session);
    }

    /// <summary>本工厂支持的策略类型。</summary>
    public CombatStrategyKind Kinds => CombatStrategyKind.Combo;
}
