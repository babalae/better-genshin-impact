using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.AutoLeyLineOutcrop;
using BetterGenshinImpact.Pulonia.Executors;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.Interface;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Operations;

/// <summary>指定一个设置分类。</summary>
/// <param name="Section">分类 ID。</param>
public sealed record SettingsRequest([property: Description("分类 ID，取自 settings.list")] string Section);

/// <summary>修改设置的参数。</summary>
/// <param name="Section">分类 ID。</param>
/// <param name="Values">要修改的设置。</param>
public sealed record UpdateSettingsRequest([property: Description("分类 ID，取自 settings.list")] string Section,
    [property: Description("只写要修改的设置，名称与 settings.get 返回的一致；含有下级设置的项目也只写要修改的下级设置")] JsonObject Values);

/// <summary>一个设置分类。</summary>
/// <param name="Id">分类 ID。</param>
/// <param name="Name">名称。</param>
public sealed record SettingsSectionDto(string Id, string Name);

/// <summary>
/// 软件设置。只开放登记过的分类；含密钥、可执行代码或外部访问开关的分类不登记，例如通知、网络和 HTTP 接口本身。
/// </summary>
public sealed class SettingsOperations(IAccountConfigService configs, IConfigService files) : IExternalOperations
{
    /// <summary>开放的分类。</summary>
    private static readonly Section[] Sections =
    [
        new("auto_pick", "自动拾取", nameof(AllConfig.AutoPickConfig)),
        new("auto_skip", "自动剧情", nameof(AllConfig.AutoSkipConfig)),
        new("quick_teleport", "快速传送", nameof(AllConfig.QuickTeleportConfig)),
        new("auto_fishing", "钓鱼", nameof(AllConfig.AutoFishingConfig)),
        new("auto_eat", "自动吃药", nameof(AllConfig.AutoEatConfig)),
        new("map_mask", "地图遮罩", nameof(AllConfig.MapMaskConfig)),
        new("skill_cd", "技能冷却提示", nameof(AllConfig.SkillCdConfig)),
        new("auto_fight", "自动战斗", nameof(AllConfig.AutoFightConfig)),
        new("auto_domain", "自动秘境", nameof(AllConfig.AutoDomainConfig)),
        new("auto_boss", "自动首领讨伐", nameof(AllConfig.AutoBossConfig)),
        new("auto_stygian_onslaught", "自动幽境危战", nameof(AllConfig.AutoStygianOnslaughtConfig)),
        new("auto_ley_line", "自动地脉花", nameof(AllConfig.AutoLeyLineOutcropConfig), AutoLeyLineOutcropTask.TaskId),
        new("auto_genius_invokation", "自动七圣召唤", nameof(AllConfig.AutoGeniusInvokationConfig)),
        new("auto_wood", "自动伐木", nameof(AllConfig.AutoWoodConfig)),
        new("auto_cook", "自动烹饪", nameof(AllConfig.AutoCookConfig)),
        new("auto_music_game", "自动音游", nameof(AllConfig.AutoMusicGameConfig)),
        new("macro", "辅助操控", nameof(AllConfig.MacroConfig)),
        new("teleport", "传送", nameof(AllConfig.TpConfig))
    ];

    /// <summary>列出分类。</summary>
    [ExternalOperation("settings.list", ExternalPermission.Read, "列出可以读取和修改的设置分类", Exposure = ExternalExposure.FirstParty)]
    public IReadOnlyList<SettingsSectionDto> List() => Sections.Select(section => new SettingsSectionDto(section.Id, section.Name)).ToArray();

    /// <summary>读取一个分类。</summary>
    [ExternalOperation("settings.get", ExternalPermission.Read, "读取账号在一个分类中的全部设置", Exposure = ExternalExposure.FirstParty)]
    public Task<JsonNode?> GetAsync(SettingsRequest request, ExternalAccount account)
    {
        var section = Find(request.Section);
        return ExternalDispatch.OnUiAsync(() => Read(GetValue(section, account)));
    }

    /// <summary>取得一个分类的说明。</summary>
    [ExternalOperation("settings.describe", ExternalPermission.Read, "取得一个分类的全部设置说明，格式为 JSON Schema，包括类型、默认值、可选内容，以及软件设置页上的名称和说明",
        Exposure = ExternalExposure.FirstParty)]
    public async Task<JsonNode?> DescribeAsync(SettingsRequest request, CancellationToken ct)
    {
        var section = Find(request.Section);
        var taskType = PuloniaSoloTaskExecutor.ToTaskType(section.TaskId ?? section.Id);
        var strategies = await TaskParameterDescriber.ListStrategiesAsync(PuloniaTaskParameterGuide.GetStrategyKinds(taskType), ct).ConfigureAwait(false);
        return new SettingsDescriber(taskType, strategies).Describe(section.Property.PropertyType, section.PropertyName);
    }

    /// <summary>修改一个分类中的设置。</summary>
    [ExternalOperation("settings.update", ExternalPermission.Manage, "修改账号在一个分类中的若干设置，立即生效，返回修改后的全部设置；每个账号各有一份设置", Exposure = ExternalExposure.FirstParty)]
    public Task<JsonNode?> UpdateAsync(UpdateSettingsRequest request, ExternalAccount account)
    {
        var section = Find(request.Section);
        return ExternalDispatch.OnUiAsync(() =>
        {
            var target = GetValue(section, account);
            // 先校验全部内容再修改，避免只改了一部分
            foreach (var apply in PrepareChanges(target, request.Values).ToArray())
            {
                apply();
            }

            files.Save();
            return Read(target);
        });
    }

    /// <summary>分类在 <see cref="AllConfig"/> 中的属性名；没有这个分类时为 null。</summary>
    /// <param name="id">分类 ID。</param>
    public static string? FindConfigName(string id) => Sections.FirstOrDefault(section => section.Id == id)?.PropertyName;

    /// <summary>查找分类。</summary>
    private static Section Find(string id) => Sections.FirstOrDefault(section => section.Id == id)
        ?? throw new KeyNotFoundException($"没有可以访问的设置分类 {id}。");

    /// <summary>按配置文件的格式输出。</summary>
    private static JsonNode? Read(object value) => JsonSerializer.SerializeToNode(value, value.GetType(), ConfigService.JsonOptions);

    /// <summary>校验一个配置对象的若干修改，返回执行修改的方法。</summary>
    private static IEnumerable<Action> PrepareChanges(object target, JsonObject values)
        => values.SelectMany(item => PrepareChange(target, item.Key, item.Value));

    /// <summary>校验一项修改；下级设置逐项修改，没有写的保持不变，也不替换原来的对象。</summary>
    private static IEnumerable<Action> PrepareChange(object target, string name, JsonNode? value)
    {
        var property = ConfigService.JsonOptions.GetTypeInfo(target.GetType()).Properties
                           .FirstOrDefault(item => item.Name == name && item.Set is not null)
                       ?? throw new ArgumentException($"没有可以修改的设置 {name}。");
        if (value is JsonObject nested && property.Get?.Invoke(target) is { } section && SettingsDescriber.IsSection(section.GetType()))
        {
            return PrepareChanges(section, nested).ToArray();
        }

        try
        {
            var converted = value.Deserialize(property.PropertyType, ConfigService.JsonOptions);
            if (converted is null && !property.IsSetNullable)
            {
                throw new ArgumentException($"设置 {name} 不能为 null。");
            }

            return [() => property.Set!(target, converted)];
        }
        catch (JsonException exception)
        {
            throw new ArgumentException($"设置 {name} 的值不正确：{exception.Message}", exception);
        }
    }

    /// <summary>取得分类对应的配置对象。</summary>
    private object GetValue(Section section, ExternalAccount account) => section.Property.GetValue(configs.GetFor(account.Id))!;

    /// <summary>一个开放的分类。</summary>
    /// <param name="Id">分类 ID。</param>
    /// <param name="Name">名称。</param>
    /// <param name="PropertyName">在 <see cref="AllConfig"/> 中的属性名。</param>
    /// <param name="TaskId">对应的独立任务，用于取得秘境、首领等可选内容；没有时为 null。</param>
    private sealed record Section(string Id, string Name, string PropertyName, string? TaskId = null)
    {
        /// <summary>在 <see cref="AllConfig"/> 中的属性。</summary>
        public PropertyInfo Property { get; } = typeof(AllConfig).GetProperty(PropertyName)!;
    }
}
