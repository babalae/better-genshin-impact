using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.Interface;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Operations;

/// <summary>一个实时触发功能。</summary>
/// <param name="Id">功能 ID。</param>
/// <param name="Name">名称。</param>
/// <param name="Enabled">是否开启。</param>
public sealed record TriggerDto(string Id, string Name, bool Enabled);

/// <summary>开关实时触发功能的参数。</summary>
/// <param name="Id">功能 ID。</param>
/// <param name="Enabled">是否开启。</param>
public sealed record UpdateTriggerRequest([property: Description("功能 ID，取自 triggers.list")] string Id,
    [property: Description("是否开启")] bool Enabled);

/// <summary>实时触发功能的开关。每个账号各有一份，修改后立即生效。</summary>
/// <param name="configs">各账号的设置。</param>
public sealed class TriggerOperations(IAccountConfigService configs) : IExternalOperations
{
    /// <summary>可以开关的功能。</summary>
    private static readonly Trigger[] Triggers =
    [
        new("auto_pick", "自动拾取", config => config.AutoPickConfig.Enabled, (config, value) => config.AutoPickConfig.Enabled = value),
        new("auto_skip", "自动剧情", config => config.AutoSkipConfig.Enabled, (config, value) => config.AutoSkipConfig.Enabled = value),
        new("quick_teleport", "快速传送", config => config.QuickTeleportConfig.Enabled, (config, value) => config.QuickTeleportConfig.Enabled = value),
        new("auto_fishing", "半自动钓鱼", config => config.AutoFishingConfig.Enabled, (config, value) => config.AutoFishingConfig.Enabled = value),
        new("auto_eat", "自动吃药", config => config.AutoEatConfig.Enabled, (config, value) => config.AutoEatConfig.Enabled = value),
        new("map_mask", "地图遮罩", config => config.MapMaskConfig.Enabled, (config, value) => config.MapMaskConfig.Enabled = value),
        new("skill_cd", "技能冷却提示", config => config.SkillCdConfig.Enabled, (config, value) => config.SkillCdConfig.Enabled = value)
    ];

    /// <summary>列出全部功能。</summary>
    [ExternalOperation("triggers.list", ExternalEffect.Read, "列出自动拾取、自动剧情等实时触发功能及其开关", Permission = ExternalPermission.Settings)]
    public IReadOnlyList<TriggerDto> List(ExternalAccount account)
    {
        var config = configs.GetFor(account.Id);
        return Triggers.Select(trigger => trigger.ToDto(config)).ToArray();
    }

    /// <summary>开关一个功能。</summary>
    [ExternalOperation("triggers.update", ExternalEffect.Control, "开启或关闭一个实时触发功能", Permission = ExternalPermission.Settings)]
    public async Task<TriggerDto> UpdateAsync(UpdateTriggerRequest request, ExternalAccount account)
    {
        var trigger = Triggers.FirstOrDefault(item => item.Id == request.Id)
                      ?? throw new KeyNotFoundException($"没有实时触发功能 {request.Id}。");
        // 修改配置会触发界面绑定
        var config = configs.GetFor(account.Id);
        await ExternalDispatch.OnUiAsync(() => trigger.Set(config, request.Enabled)).ConfigureAwait(false);
        return trigger.ToDto(config);
    }

    /// <summary>一个功能及其配置开关。</summary>
    private sealed record Trigger(string Id, string Name, Func<AllConfig, bool> Get, Action<AllConfig, bool> Set)
    {
        /// <summary>转换为对外数据。</summary>
        public TriggerDto ToDto(AllConfig config) => new(Id, Name, Get(config));
    }
}
