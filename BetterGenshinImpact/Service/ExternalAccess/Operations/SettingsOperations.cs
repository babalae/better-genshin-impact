using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.Interface;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Operations;

/// <summary>指定一个设置分类。</summary>
/// <param name="Section">分类 ID。</param>
public sealed record SettingsRequest([property: Description("分类 ID，取自 settings.list")] string Section);

/// <summary>修改设置的参数。</summary>
/// <param name="Section">分类 ID。</param>
/// <param name="Values">要修改的设置。</param>
public sealed record UpdateSettingsRequest([property: Description("分类 ID，取自 settings.list")] string Section,
    [property: Description("只写要修改的设置，名称与 settings.get 返回的一致")] JsonObject Values);

/// <summary>一个设置分类。</summary>
/// <param name="Id">分类 ID。</param>
/// <param name="Name">名称。</param>
public sealed record SettingsSectionDto(string Id, string Name);

/// <summary>
/// 软件设置。只开放登记过的分类；含密钥、可执行代码或外部访问开关的分类不登记，例如通知、网络和 HTTP 接口本身。
/// </summary>
public sealed class SettingsOperations(AllConfig config, IConfigService configService) : IExternalOperations
{
    /// <summary>开放的分类。</summary>
    private readonly Section[] _sections =
    [
        new("auto_pick", "自动拾取", () => config.AutoPickConfig),
        new("auto_skip", "自动剧情", () => config.AutoSkipConfig),
        new("quick_teleport", "快速传送", () => config.QuickTeleportConfig),
        new("auto_fishing", "钓鱼", () => config.AutoFishingConfig),
        new("auto_eat", "自动吃药", () => config.AutoEatConfig),
        new("map_mask", "地图遮罩", () => config.MapMaskConfig),
        new("skill_cd", "技能冷却提示", () => config.SkillCdConfig),
        new("auto_fight", "自动战斗", () => config.AutoFightConfig),
        new("auto_domain", "自动秘境", () => config.AutoDomainConfig),
        new("auto_boss", "自动首领讨伐", () => config.AutoBossConfig),
        new("auto_stygian_onslaught", "自动幽境危战", () => config.AutoStygianOnslaughtConfig),
        new("auto_ley_line", "自动地脉花", () => config.AutoLeyLineOutcropConfig),
        new("auto_genius_invokation", "自动七圣召唤", () => config.AutoGeniusInvokationConfig),
        new("auto_wood", "自动伐木", () => config.AutoWoodConfig),
        new("auto_cook", "自动烹饪", () => config.AutoCookConfig),
        new("auto_music_game", "自动音游", () => config.AutoMusicGameConfig),
        new("macro", "辅助操控", () => config.MacroConfig),
        new("teleport", "传送", () => config.TpConfig)
    ];

    /// <summary>列出分类。</summary>
    [ExternalOperation("settings.list", ExternalAccessLevel.Read, "列出可以读取和修改的设置分类")]
    public IReadOnlyList<SettingsSectionDto> List() => _sections.Select(section => new SettingsSectionDto(section.Id, section.Name)).ToArray();

    /// <summary>读取一个分类。</summary>
    [ExternalOperation("settings.get", ExternalAccessLevel.Read, "读取一个分类的全部设置")]
    public Task<JsonNode?> GetAsync(SettingsRequest request)
    {
        var section = Find(request.Section);
        return ExternalDispatch.OnUiAsync(() => Read(section.GetValue()));
    }

    /// <summary>修改一个分类中的设置。</summary>
    [ExternalOperation("settings.update", ExternalAccessLevel.Manage, "修改一个分类中的若干设置，返回修改后的全部设置；其他正在运行的实例重启后生效")]
    public Task<JsonNode?> UpdateAsync(UpdateSettingsRequest request)
    {
        var section = Find(request.Section);
        return ExternalDispatch.OnUiAsync(() =>
        {
            var target = section.GetValue();
            // 先校验全部内容再修改，避免只改了一部分
            foreach (var apply in request.Values.Select(item => PrepareChange(target, item.Key, item.Value)).ToArray())
            {
                apply();
            }

            configService.Save();
            return Read(target);
        });
    }

    /// <summary>查找分类。</summary>
    private Section Find(string id) => _sections.FirstOrDefault(section => section.Id == id)
        ?? throw new KeyNotFoundException($"没有可以访问的设置分类 {id}。");

    /// <summary>按配置文件的格式输出。</summary>
    private static JsonNode? Read(object value) => JsonSerializer.SerializeToNode(value, value.GetType(), ConfigService.JsonOptions);

    /// <summary>校验一项修改，返回执行修改的方法。</summary>
    private static Action PrepareChange(object target, string name, JsonNode? value)
    {
        var property = ConfigService.JsonOptions.GetTypeInfo(target.GetType()).Properties
                           .FirstOrDefault(item => item.Name == name && item.Set is not null)
                       ?? throw new ArgumentException($"没有可以修改的设置 {name}。");
        try
        {
            var converted = value.Deserialize(property.PropertyType, ConfigService.JsonOptions);
            if (converted is null && !property.IsSetNullable)
            {
                throw new ArgumentException($"设置 {name} 不能为 null。");
            }

            return () => property.Set!(target, converted);
        }
        catch (JsonException exception)
        {
            throw new ArgumentException($"设置 {name} 的值不正确：{exception.Message}", exception);
        }
    }

    /// <summary>一个开放的分类。</summary>
    private sealed record Section(string Id, string Name, Func<object> GetValue);
}
