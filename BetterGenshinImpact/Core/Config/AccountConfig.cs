using BetterGenshinImpact.GameTask.AutoArtifactSalvage;
using BetterGenshinImpact.GameTask.AutoBoss;
using BetterGenshinImpact.GameTask.AutoCook;
using BetterGenshinImpact.GameTask.AutoDomain;
using BetterGenshinImpact.GameTask.AutoEat;
using BetterGenshinImpact.GameTask.AutoFight;
using BetterGenshinImpact.GameTask.AutoFishing;
using BetterGenshinImpact.GameTask.AutoGeniusInvokation;
using BetterGenshinImpact.GameTask.AutoLeyLineOutcrop;
using BetterGenshinImpact.GameTask.AutoMusicGame;
using BetterGenshinImpact.GameTask.AutoPick;
using BetterGenshinImpact.GameTask.AutoSkip;
using BetterGenshinImpact.GameTask.AutoStygianOnslaught;
using BetterGenshinImpact.GameTask.AutoTrackPath;
using BetterGenshinImpact.GameTask.AutoWood;
using BetterGenshinImpact.GameTask.GetGridIcons;
using BetterGenshinImpact.GameTask.MapMask;
using BetterGenshinImpact.GameTask.QuickTeleport;
using BetterGenshinImpact.GameTask.SkillCd;
using BetterGenshinImpact.Service;
using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.IO;
using System.Text.Json.Serialization;

namespace BetterGenshinImpact.Core.Config;

/// <summary>
/// 一个账号的设置，保存在 <c>User/Pulonia/accounts/&lt;账号 ID&gt;/settings.json</c>，每个账号独立一份。
/// 判断标准：换一个账号，这项设置可能需要不同，就放在这里；其他放在 <see cref="SoftwareConfig"/>
/// </summary>
[Serializable]
public partial class AccountConfig : ObservableObject
{
    /// <summary>
    /// 一条龙选中使用的配置
    /// </summary>
    [ObservableProperty]
    private string _selectedOneDragonFlowConfigName = string.Empty;

    /// <summary>
    /// 不属于具体功能的账号设置
    /// </summary>
    public AccountGeneralConfig AccountGeneralConfig { get; set; } = new();

    /// <summary>
    ///     自动拾取配置
    /// </summary>
    public AutoPickConfig AutoPickConfig { get; set; } = new();

    /// <summary>
    ///     自动剧情配置
    /// </summary>
    public AutoSkipConfig AutoSkipConfig { get; set; } = new();

    /// <summary>
    ///     自动钓鱼配置
    /// </summary>
    public AutoFishingConfig AutoFishingConfig { get; set; } = new();

    /// <summary>
    ///     快速传送配置
    /// </summary>
    public QuickTeleportConfig QuickTeleportConfig { get; set; } = new();

    /// <summary>
    ///     自动打牌配置
    /// </summary>
    public AutoGeniusInvokationConfig AutoGeniusInvokationConfig { get; set; } = new();

    /// <summary>
    ///     自动伐木配置
    /// </summary>
    public AutoWoodConfig AutoWoodConfig { get; set; } = new();

    /// <summary>
    ///     自动战斗配置
    /// </summary>
    public AutoFightConfig AutoFightConfig { get; set; } = new();

    /// <summary>
    ///     自动乐曲配置 - 千音雅集
    /// </summary>
    public AutoMusicGameConfig AutoMusicGameConfig { get; set; } = new();

    /// <summary>
    ///     自动秘境配置
    /// </summary>
    public AutoDomainConfig AutoDomainConfig { get; set; } = new();

    /// <summary>
    ///     自动首领讨伐配置
    /// </summary>
    public AutoBossConfig AutoBossConfig { get; set; } = new();

    /// <summary>
    ///     自动幽境危战配置
    /// </summary>
    public AutoStygianOnslaughtConfig AutoStygianOnslaughtConfig { get; set; } = new();

    /// <summary>
    ///     自动分解圣遗物配置
    /// </summary>
    public AutoArtifactSalvageConfig AutoArtifactSalvageConfig { get; set; } = new();

    /// <summary>
    ///     自动吃药配置
    /// </summary>
    public AutoEatConfig AutoEatConfig { get; set; } = new();

    /// <summary>
    ///     自动地脉花配置
    /// </summary>
    public AutoLeyLineOutcropConfig AutoLeyLineOutcropConfig { get; set; } = new();

    /// <summary>
    ///     自动烹饪配置
    /// </summary>
    public AutoCookConfig AutoCookConfig { get; set; } = new();

    /// <summary>
    ///   地图遮罩
    /// </summary>
    public MapMaskConfig MapMaskConfig { get; set; } = new();

    /// <summary>
    /// 技能 CD 提示
    /// </summary>
    public SkillCdConfig SkillCdConfig { get; set; } = new();

    /// <summary>
    ///     截取物品图标配置
    /// </summary>
    public GetGridIconsConfig GetGridIconsConfig { get; set; } = new();

    /// <summary>
    /// 地图追踪配置
    /// </summary>
    public PathingConditionConfig PathingConditionConfig { get; set; } = PathingConditionConfig.Default;

    /// <summary>
    /// 传送相关配置
    /// </summary>
    public TpConfig TpConfig { get; set; } = new();

    /// <summary>
    /// 账号所在服务器的时区偏移。来自账号资料（<c>accounts.json</c>），载入设置时写入，不在这里保存
    /// </summary>
    [JsonIgnore]
    public TimeSpan ServerTimeZoneOffset { get; set; } = TimeSpan.FromHours(8);

    /// <summary>
    /// 账号的数据目录 <c>User/Pulonia/accounts/&lt;账号 ID&gt;</c>；为空表示没有对应的账号，只在测试和临时配置中出现
    /// </summary>
    [JsonIgnore]
    public string DirectoryPath { get; set; } = string.Empty;

    /// <summary>
    /// 随账号保存的名单文件的完整路径；没有对应的账号时位于 User 目录
    /// </summary>
    /// <param name="fileName">文件名，取自 <see cref="ConfigService.ListFileNames"/></param>
    public string GetListPath(string fileName) => DirectoryPath.Length == 0
        ? Global.Absolute(Path.Combine("User", fileName))
        : Path.Combine(DirectoryPath, ConfigService.ListDirectoryName, fileName);
}
