using System.Reflection;
using System.Text.Json;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.AutoBoss;
using BetterGenshinImpact.GameTask.AutoDomain;
using BetterGenshinImpact.GameTask.AutoFight;
using BetterGenshinImpact.GameTask.AutoFight.Strategy;
using BetterGenshinImpact.GameTask.AutoLeyLineOutcrop;
using BetterGenshinImpact.GameTask.AutoStygianOnslaught;
using BetterGenshinImpact.GameTask.Common.Combat;
using BetterGenshinImpact.GameTask.SoloTask;
using BetterGenshinImpact.Service;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.CombatTests;

/// <summary>参数类的构造要读取全局配置；本集合临时提供一份，因此不与其他测试并行。</summary>
[CollectionDefinition("GlobalConfig", DisableParallelization = true)]
public sealed class GlobalConfigCollection;

/// <summary>验证战斗设置的默认值与校验、JS 旧属性兼容，以及自动战斗参数的统一生成。</summary>
[Collection("GlobalConfig")]
public sealed class CombatSetupTests : IDisposable
{
    /// <summary>测试期间的全局配置，带有可以辨认的自动战斗打法。</summary>
    private readonly AllConfig _config = new();

    /// <summary>测试前的全局配置，结束时还原。</summary>
    private readonly AllConfig? _previous = ConfigService.Config;

    /// <summary>设置全局配置。</summary>
    public CombatSetupTests()
    {
        _config.AutoFightConfig.StrategyName = "全局策略";
        _config.AutoFightConfig.GuardianAvatar = "4";
        _config.AutoFightConfig.ActionSchedulerByCd = "白术";
        _config.AutoFightConfig.FightFinishDetectEnabled = true;
        _config.AutoFightConfig.PickDropsAfterFightEnabled = true;
        _config.AutoFightConfig.FinishDetectConfig.FastCheckEnabled = true;
        _config.AutoFightConfig.FinishDetectConfig.RotateFindEnemyEnabled = true;
        _config.AutoFightConfig.FinishDetectConfig.CheckBeforeBurst = true;
        SetGlobalConfig(_config);
    }

    /// <summary>空值归一为“当前队伍、自动选择策略”，并按任务能力报告不支持的策略和无效盾奶位。</summary>
    [Fact]
    public void Setup_NormalizesEmptyValuesAndValidates()
    {
        var setup = JsonSerializer.Deserialize<CombatSetup>("""{ "party_name": null, "strategy": " ", "guardian_avatar": null }""", SoloTaskJson.Options)!;
        Assert.Equal(new CombatSetup(), setup);
        Assert.Equal("队伍：当前队伍 · 策略：按队伍匹配", CombatSetupText.Summary(setup));
        Assert.Null(setup.Validate(CombatCapabilities.LeyLineOutcrop));
        var combo = setup with { Strategy = AutoFightParam.ComboStrategyName };
        Assert.Null(combo.Validate(CombatCapabilities.Domain));
        Assert.Equal("自动首领讨伐不支持自动连招策略。", combo.Validate(CombatCapabilities.Boss));
        Assert.Contains("盾奶位", (setup with { GuardianAvatar = "5" }).Validate(CombatCapabilities.Boss));
    }

    /// <summary>旧的队伍与策略属性都读写同一份战斗设置，且不进入参数 JSON。</summary>
    [Fact]
    public void LegacyProperties_ReadAndWriteCombat()
    {
        var domain = new AutoDomainParam { PartyName = "队伍", CombatStrategyPath = "策略" };
        var boss = new AutoBossParam { TeamName = "队伍", StrategyName = "策略" };
        var stygian = new AutoStygianOnslaughtParam { FightTeamName = "队伍", StrategyName = "策略" };
        var ley = new AutoLeyLineOutcropParam { Team = "队伍" };
        Assert.All(new[] { domain.Combat, boss.Combat, stygian.Combat }, combat => Assert.Equal(("队伍", "策略"), (combat.PartyName, combat.Strategy)));
        Assert.Equal("队伍", ley.Combat.PartyName);
        // 打法与队伍绑定，没有战斗队伍的入口取全局自动战斗配置
        Assert.All(new[] { domain.Combat, boss.Combat, stygian.Combat, ley.Combat }, combat => Assert.Equal(("4", "白术"), (combat.GuardianAvatar, combat.ActionSchedulerByCd)));
        foreach (var json in new[] { SoloTaskJson.Serialize(domain), SoloTaskJson.Serialize(boss), SoloTaskJson.Serialize(stygian), SoloTaskJson.Serialize(ley) })
        {
            using var document = JsonDocument.Parse(json);
            Assert.Equal("队伍", document.RootElement.GetProperty("combat").GetProperty("party_name").GetString());
            Assert.All(new[] { "party_name", "team_name", "team", "fight_team_name", "strategy_name", "combat_strategy_path", "combat_script_bag_path", "fight_config" },
                name => Assert.False(document.RootElement.TryGetProperty(name, out _), name));
        }
    }

    /// <summary>首领和危战的策略路径非空时优先于名称，写入顺序不影响结果；清空路径后改回名称。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LegacyStrategyPath_WinsRegardlessOfOrder(bool pathFirst)
    {
        var boss = new AutoBossParam();
        var stygian = new AutoStygianOnslaughtParam();
        if (pathFirst) (boss.CombatStrategyPath, stygian.CombatScriptBagPath) = (@"C:\路径.txt", @"C:\路径.txt");
        (boss.StrategyName, stygian.StrategyName) = ("名称", "名称");
        if (!pathFirst) (boss.CombatStrategyPath, stygian.CombatScriptBagPath) = (@"C:\路径.txt", @"C:\路径.txt");
        Assert.Equal((@"C:\路径.txt", @"C:\路径.txt"), (boss.Combat.Strategy, stygian.Combat.Strategy));
        Assert.Equal(("名称", "名称"), (boss.StrategyName, stygian.StrategyName));
        (boss.CombatStrategyPath, stygian.CombatScriptBagPath) = ("", "");
        Assert.Equal(("名称", "名称"), (boss.Combat.Strategy, stygian.Combat.Strategy));
    }

    /// <summary>脚本改写首领的 FightConfig 时打法以它为准，队伍和策略仍由各自属性决定；没有赋值时使用战斗设置。</summary>
    [Fact]
    public void BossFightConfig_OverridesPlayStyleOnly()
    {
        var boss = new AutoBossParam { TeamName = "队伍", StrategyName = "策略" };
        Assert.Equal(boss.Combat, boss.ResolveCombat());
        boss.FightConfig = new AutoFightConfig { StrategyName = "不使用", GuardianAvatar = "2" };
        Assert.Equal(("队伍", "策略", "2"), (boss.ResolveCombat().PartyName, boss.ResolveCombat().Strategy, boss.ResolveCombat().GuardianAvatar));
    }

    /// <summary>地脉花的 FightConfig 首次读取得到独立副本，修改后在任务入口合并；不改写全局配置。</summary>
    [Fact]
    public void LeyLineFightConfig_IsMergedOnceUsed()
    {
        var ley = new AutoLeyLineOutcropParam { Team = "队伍", Timeout = 100 };
        ley.FightConfig.StrategyName = "地脉花策略";
        ley.FightConfig.GuardianAvatar = "1";
        ley.FightConfig.SeekEnemyEnabled = true;
        ley.FightConfig.Timeout = 200;
        ley.ResolveFightConfig();
        ley.ResolveFightConfig();
        Assert.Equal(("队伍", "地脉花策略", "1"), (ley.Combat.PartyName, ley.Combat.Strategy, ley.Combat.GuardianAvatar));
        Assert.Equal((200, true), (ley.Timeout, ley.SeekEnemyEnabled));
        // 之后再写任务自己的超时，以最后一次写入为准
        ley.Timeout = 150;
        ley.ResolveFightConfig();
        Assert.Equal(150, ley.Timeout);
        Assert.Equal(string.Empty, _config.AutoLeyLineOutcropConfig.FightConfig.StrategyName);

        // 策略为空表示沿用自动战斗：策略和打法取全局配置，超时保留任务的值
        var follow = new AutoLeyLineOutcropParam { Timeout = 90, FightConfig = new AutoLeyLineOutcropFightConfig { StrategyName = "", GuardianAvatar = "1", Timeout = 30 } };
        follow.ResolveFightConfig();
        Assert.Equal(("全局策略", "4", 90), (follow.Combat.Strategy, follow.Combat.GuardianAvatar, follow.Timeout));
    }

    /// <summary>打法取自战斗设置、其余取自全局配置，战后拾取一律关闭；两种结束方式只差结束检测，全局配置不被修改。</summary>
    [Theory]
    [InlineData(CombatFinishMode.SelfDetect)]
    [InlineData(CombatFinishMode.External)]
    public void Factory_BuildsFightParam(CombatFinishMode finish)
    {
        var before = JsonSerializer.Serialize(_config.AutoFightConfig, ConfigService.JsonOptions);
        var setup = new CombatSetup { Strategy = AutoFightParam.ComboStrategyName, GuardianAvatar = "2", GuardianAvatarHold = true, GuardianCombatSkip = true, GuardianBurstEnabled = true, ActionSchedulerByCd = "钟离,12" };
        var param = AutoFightParamFactory.Create(setup, _config.AutoFightConfig, finish, 77);

        Assert.Equal((AutoFightParam.ComboStrategyName, 77), (param.CombatStrategyPath, param.Timeout));
        Assert.Equal(("2", true, true, true, "钟离,12"), (param.GuardianAvatar, param.GuardianAvatarHold, param.GuardianCombatSkip, param.BurstEnabled, param.ActionSchedulerByCd));
        Assert.Equal((false, false, false, false), (param.PickDropsAfterFightEnabled, param.KazuhaPickupEnabled, param.QinDoublePickUp, param.ExpBasedPickupEnabled));
        var detect = finish == CombatFinishMode.SelfDetect;
        Assert.Equal((detect, detect, detect, detect), (param.FightFinishDetectEnabled, param.CheckBeforeBurst,
            param.FinishDetectConfig.FastCheckEnabled, param.FinishDetectConfig.RotateFindEnemyEnabled));
        Assert.Equal(before, JsonSerializer.Serialize(_config.AutoFightConfig, ConfigService.JsonOptions));
    }

    /// <summary>自动选择、文本与 JSON 策略写入解析后的路径，键鼠录制保留可识别的类型。</summary>
    [Fact]
    public void Factory_ResolvesEveryStrategyKind()
    {
        foreach (var kind in new[] { ("根据队伍自动选择", CombatStrategyKind.AutoSelect), (AutoFightParam.ComboStrategyName, CombatStrategyKind.Combo), ("keymouse:录制", CombatStrategyKind.KeyMouse), ("不存在.txt", CombatStrategyKind.Txt), ("不存在.json", CombatStrategyKind.Json) })
        {
            var expected = CombatStrategyResolver.Parse(kind.Item1);
            Assert.Equal(kind.Item2, expected.Kind);
            var param = AutoFightParamFactory.Create(new CombatSetup { Strategy = kind.Item1 }, _config.AutoFightConfig, CombatFinishMode.External, 600);
            Assert.Equal(expected.Path, param.CombatStrategyPath);
            Assert.Equal(expected.Kind, CombatStrategyResolver.Parse(param.CombatStrategyPath).Kind);
        }
    }

    /// <summary>还原测试前的全局配置。</summary>
    public void Dispose() => SetGlobalConfig(_previous);

    /// <summary>全局配置只能由配置服务写入，测试通过反射替换。</summary>
    private static void SetGlobalConfig(AllConfig? config)
        => typeof(ConfigService).GetProperty(nameof(ConfigService.Config), BindingFlags.Public | BindingFlags.Static)!.SetValue(null, config);
}
