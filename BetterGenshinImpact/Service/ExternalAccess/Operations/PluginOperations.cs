using BetterGenshinImpact.Core.Plugins.Hosting;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Operations;

/// <summary>启用或停用插件的参数。</summary>
/// <param name="Id">插件 ID。</param>
/// <param name="Enabled">是否启用。</param>
public sealed record UpdatePluginRequest([property: Description("插件 ID，取自 plugins.list")] string Id,
    [property: Description("是否启用")] bool Enabled);

/// <summary>一个已安装的插件。</summary>
/// <param name="Id">插件 ID。</param>
/// <param name="Name">名称。</param>
/// <param name="Version">版本。</param>
/// <param name="Description">说明。</param>
/// <param name="State">状态。</param>
/// <param name="Error">不可用的原因。</param>
/// <param name="PendingVersion">重启后替换的新版本。</param>
/// <param name="Patch">是否为补丁插件，启用和停用在重启后生效。</param>
/// <param name="RestartRequired">补丁插件的启用或停用是否要重启后才生效；此时状态仍是重启前的。</param>
public sealed record PluginDto(string Id, string Name, string Version, string Description, PluginState State, string? Error, string? PendingVersion,
    bool Patch, bool RestartRequired);

/// <summary>已安装插件的查询和启停。安装和卸载会改变程序代码，只在界面操作。</summary>
public sealed class PluginOperations(PluginManager plugins) : IExternalOperations
{
    /// <summary>列出已安装的插件。</summary>
    [ExternalOperation("plugins.list", ExternalAccessLevel.Read, "列出已安装的插件和状态", Exposure = ExternalExposure.FirstParty)]
    public Task<PluginDto[]> ListAsync() => ExternalDispatch.OnUiAsync(() => plugins.Plugins.Select(ToDto).ToArray());

    /// <summary>启用或停用插件。</summary>
    [ExternalOperation("plugins.update", ExternalAccessLevel.Manage, "启用或停用一个已安装的插件；补丁插件在重启后生效", Exposure = ExternalExposure.FirstParty)]
    public async Task<PluginDto> UpdateAsync(UpdatePluginRequest request)
    {
        PluginDto? result = null;
        await ExternalDispatch.OnUiAsync(async () =>
        {
            var plugin = plugins.Find(request.Id) ?? throw new KeyNotFoundException($"没有安装插件 {request.Id}。");
            if (!request.Enabled)
            {
                await plugins.DisableAsync(plugin);
            }
            else if (!plugins.Enable(plugin))
            {
                throw new InvalidOperationException(plugin.Error ?? "插件当前不能启用。");
            }

            result = ToDto(plugin);
        }).ConfigureAwait(false);
        return result!;
    }

    /// <summary>转换为对外数据。</summary>
    private static PluginDto ToDto(PluginEntry plugin) => new(plugin.Manifest.Id, plugin.Manifest.Name, plugin.Manifest.Version,
        plugin.Manifest.Description, plugin.State, plugin.Error, plugin.PendingVersion, plugin.Manifest.Patch, IsRestartRequired(plugin));

    /// <summary>补丁插件的启用列表与正在运行的状态是否不一致。加载失败、安全模式等情况由状态本身说明。</summary>
    private static bool IsRestartRequired(PluginEntry plugin) => plugin.Manifest.Patch
        && plugin.State is (PluginState.Enabled or PluginState.Disabled)
        && plugin.IsEnabledInConfig != (plugin.State == PluginState.Enabled);
}
