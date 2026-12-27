using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.AutoArtifactSalvage;
using BetterGenshinImpact.GameTask.AutoBoss;
using BetterGenshinImpact.GameTask.AutoDomain;
using BetterGenshinImpact.GameTask.AutoFight;
using BetterGenshinImpact.GameTask.AutoFight.Strategy;
using BetterGenshinImpact.GameTask.AutoFishing;
using BetterGenshinImpact.GameTask.AutoGeniusInvokation;
using BetterGenshinImpact.GameTask.AutoStygianOnslaught;
using BetterGenshinImpact.GameTask.AutoWood;
using BetterGenshinImpact.GameTask.GetGridIcons;
using BetterGenshinImpact.GameTask.OneDragon;
using BetterGenshinImpact.GameTask.UseRedeemCode;
using System;
using System.IO;

namespace BetterGenshinImpact.GameTask.SoloTask;

/// <summary>独立任务页面上不写入配置的临时输入；对外接口使用默认值，与刚打开软件时的页面一致。</summary>
/// <param name="WoodRounds">伐木循环次数，0 表示不限。</param>
/// <param name="WoodDailyMaxCount">每日伐木上限。</param>
/// <param name="DomainRounds">秘境次数，0 表示按树脂用尽。</param>
/// <param name="SaveScreenshotOnKeyTick">钓鱼时是否保存截图。</param>
/// <param name="InventoryTarget">数量 OCR 对比的目标。</param>
public sealed record SoloTaskPageInputs(int WoodRounds = 0, int WoodDailyMaxCount = 2000, int DomainRounds = 0,
    bool SaveScreenshotOnKeyTick = false,
    InventoryCountComparisonTarget InventoryTarget = InventoryCountComparisonTarget.CharacterDevelopmentItems);

/// <summary>按当前设置还不能生成任务参数，需要用户补充内容。</summary>
/// <param name="message">可以直接展示的说明。</param>
/// <param name="parameterName">缺少的参数名；不能通过参数补充时为 null。</param>
public sealed class SoloTaskInputRequiredException(string message, string? parameterName = null) : InvalidOperationException(message)
{
    /// <summary>缺少的参数名，与任务参数 JSON 的字段名一致。</summary>
    public string? ParameterName { get; } = parameterName;
}

/// <summary>按软件中的当前设置生成独立任务参数，独立任务页面与对外接口共用；不涉及界面。</summary>
/// <param name="config">配置根。</param>
/// <param name="registry">独立任务注册表。</param>
public sealed class SoloTaskParamFactory(AllConfig config, SoloTaskRegistry registry)
{
    /// <summary>生成任务参数。</summary>
    /// <param name="taskId">任务标识。</param>
    /// <param name="inputs">页面上的临时输入；为 null 时使用默认值。</param>
    /// <returns>参数对象。</returns>
    /// <exception cref="SoloTaskInputRequiredException">还缺少用户的选择或输入。</exception>
    public object Create(string taskId, SoloTaskPageInputs? inputs = null)
    {
        inputs ??= new SoloTaskPageInputs();
        switch (taskId)
        {
            case AutoGeniusInvokationTask.TaskId:
                return new GeniusInvokationTaskParam(ReadTcgStrategy());
            case AutoWoodTask.TaskId:
                return new WoodTaskParam(inputs.WoodRounds, inputs.WoodDailyMaxCount);
            case AutoFightEntryTask.TaskId:
                return new AutoFightParam(GetFightStrategyPath(config.AutoFightConfig.StrategyName), config.AutoFightConfig);
            case AutoDomainTask.TaskId:
                return new AutoDomainParam(inputs.DomainRounds, GetFightStrategyPath(config.AutoFightConfig.StrategyName));
            case AutoBossTask.TaskId:
                return new AutoBossParam(GetFightStrategyPath(config.AutoBossConfig.StrategyName));
            case AutoStygianOnslaughtTask.TaskId:
                // 无参构造读取全局幽境危战配置，再用当前选中的策略路径覆盖
                return new AutoStygianOnslaughtParam(GetFightStrategyPath(config.AutoStygianOnslaughtConfig.StrategyName));
            case AutoFishingTask.TaskId:
                return AutoFishingTaskParam.BuildFromConfig(config.AutoFishingConfig, inputs.SaveScreenshotOnKeyTick);
            case AutoArtifactSalvageTask.TaskId:
                var salvageConfig = config.AutoArtifactSalvageConfig;
                return new AutoArtifactSalvageTaskParam(
                    int.Parse(salvageConfig.MaxArtifactStar),
                    salvageConfig.JavaScript,
                    salvageConfig.ArtifactSetFilter,
                    salvageConfig.MaxNumToCheck,
                    salvageConfig.RecognitionFailurePolicy);
            case UseRedemptionCodeTask.TaskId:
                // 兑换码没有对应的设置，只能由调用方提供
                throw new SoloTaskInputRequiredException("请提供兑换码。", "codes");
            case GetGridIconsTask.TaskId:
                return new GetGridIconsParam
                {
                    GridName = config.GetGridIconsConfig.GridName,
                    StarAsSuffix = config.GetGridIconsConfig.StarAsSuffix,
                    MaxNumToGet = config.GetGridIconsConfig.MaxNumToGet
                };
            case GridIconsAccuracyTestTask.TaskId:
                return new GridIconsAccuracyTestParam
                {
                    GridName = config.GetGridIconsConfig.GridName,
                    MaxNumToTest = config.GetGridIconsConfig.MaxNumToGet
                };
            case InventoryCountComparisonTask.TaskId:
                return new InventoryCountComparisonParam { Target = inputs.InventoryTarget };
            case OneDragonTask.TaskId:
                // 一条龙的配置和“从此执行”标记由一条龙页面维护
                throw new SoloTaskInputRequiredException("一条龙需要在一条龙页面启动。");
            default:
                // 地脉花、音游、烹饪等任务的无参构造已按全局配置给出参数
                return registry.Get(taskId).CreateDefaultParam();
        }
    }

    /// <summary>读取当前选中的七圣召唤策略。</summary>
    /// <exception cref="SoloTaskInputRequiredException">没有选择策略，或策略文件不存在。</exception>
    public string ReadTcgStrategy()
    {
        var name = config.AutoGeniusInvokationConfig.StrategyName;
        if (string.IsNullOrEmpty(name))
        {
            throw new SoloTaskInputRequiredException("请先选择策略", "strategy_content");
        }

        var path = Global.Absolute(@"User\AutoGeniusInvokation\" + name + ".txt");
        return File.Exists(path)
            ? File.ReadAllText(path)
            : throw new SoloTaskInputRequiredException("策略文件不存在", "strategy_content");
    }

    /// <summary>取得战斗策略的路径。</summary>
    /// <param name="strategyName">策略名称。</param>
    /// <exception cref="SoloTaskInputRequiredException">没有选择策略，或策略文件不存在。</exception>
    public static string GetFightStrategyPath(string? strategyName)
    {
        if (string.IsNullOrEmpty(strategyName))
        {
            throw new SoloTaskInputRequiredException("请先在下拉列表配置中选择战斗策略！");
        }

        // 固定策略不对应文件；所有名称、前缀和路径统一由解析器检查。
        var strategy = CombatStrategyResolver.Parse(strategyName);
        return strategy.Exists
            ? strategy.Path
            : throw new SoloTaskInputRequiredException("当前选择的自动战斗策略文件不存在");
    }
}
