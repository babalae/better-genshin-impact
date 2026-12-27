using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Service.ExternalAccess.Core;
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

/// <summary>实时触发功能的开关。开关保存在共享配置中，对其他正在运行的实例不会立即生效。</summary>
public sealed class TriggerOperations(AllConfig config) : IExternalOperations
{
    /// <summary>可以开关的功能。</summary>
    private readonly Trigger[] _triggers =
    [
        new("auto_pick", "自动拾取", () => config.AutoPickConfig.Enabled, value => config.AutoPickConfig.Enabled = value),
        new("auto_skip", "自动剧情", () => config.AutoSkipConfig.Enabled, value => config.AutoSkipConfig.Enabled = value),
        new("quick_teleport", "快速传送", () => config.QuickTeleportConfig.Enabled, value => config.QuickTeleportConfig.Enabled = value),
        new("auto_fishing", "半自动钓鱼", () => config.AutoFishingConfig.Enabled, value => config.AutoFishingConfig.Enabled = value),
        new("auto_eat", "自动吃药", () => config.AutoEatConfig.Enabled, value => config.AutoEatConfig.Enabled = value),
        new("map_mask", "地图遮罩", () => config.MapMaskConfig.Enabled, value => config.MapMaskConfig.Enabled = value),
        new("skill_cd", "技能冷却提示", () => config.SkillCdConfig.Enabled, value => config.SkillCdConfig.Enabled = value)
    ];

    /// <summary>列出全部功能。</summary>
    [ExternalOperation("triggers.list", ExternalAccessLevel.Read, "列出自动拾取、自动剧情等实时触发功能及其开关")]
    public IReadOnlyList<TriggerDto> List() => _triggers.Select(trigger => trigger.ToDto()).ToArray();

    /// <summary>开关一个功能。</summary>
    [ExternalOperation("triggers.update", ExternalAccessLevel.Control, "开启或关闭一个实时触发功能")]
    public async Task<TriggerDto> UpdateAsync(UpdateTriggerRequest request)
    {
        var trigger = _triggers.FirstOrDefault(item => item.Id == request.Id)
                      ?? throw new KeyNotFoundException($"没有实时触发功能 {request.Id}。");
        // 修改配置会触发界面绑定
        await ExternalDispatch.OnUiAsync(() => trigger.Set(request.Enabled)).ConfigureAwait(false);
        return trigger.ToDto();
    }

    /// <summary>一个功能及其配置开关。</summary>
    private sealed record Trigger(string Id, string Name, Func<bool> Get, Action<bool> Set)
    {
        /// <summary>转换为对外数据。</summary>
        public TriggerDto ToDto() => new(Id, Name, Get());
    }
}
