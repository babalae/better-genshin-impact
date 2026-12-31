using BetterGenshinImpact.GameTask.KeyMacro;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.KeyMacro;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Operations;

/// <summary>指定一个按键宏。</summary>
/// <param name="Name">宏名称。</param>
public sealed record KeyMacroRequest([property: Description("宏名称，取自 keyMacros.list")] string Name);

/// <summary>新建按键宏的参数。</summary>
/// <param name="Name">名称。</param>
/// <param name="Script">脚本。</param>
/// <param name="TriggerMode">触发方式。</param>
public sealed record CreateKeyMacroRequest([property: Description("名称，重名时自动加序号")] string Name,
    [property: Description("宏脚本，写法见软件的按键宏页面")] string Script,
    [property: Description("快捷键触发方式，默认单次")] KeyMacroTriggerMode TriggerMode = KeyMacroTriggerMode.Once);

/// <summary>修改按键宏的参数，不填的保持不变。</summary>
/// <param name="Name">宏名称。</param>
/// <param name="NewName">新名称。</param>
/// <param name="Script">脚本。</param>
/// <param name="TriggerMode">触发方式。</param>
/// <param name="Enabled">是否启用快捷键。</param>
public sealed record UpdateKeyMacroRequest([property: Description("宏名称")] string Name,
    [property: Description("新名称")] string? NewName = null,
    [property: Description("宏脚本")] string? Script = null,
    [property: Description("快捷键触发方式")] KeyMacroTriggerMode? TriggerMode = null,
    [property: Description("是否启用快捷键")] bool? Enabled = null);

/// <summary>一个按键宏。</summary>
/// <param name="Name">名称。</param>
/// <param name="Enabled">是否启用快捷键。</param>
/// <param name="Hotkey">快捷键，没有设置时为空字符串。</param>
/// <param name="TriggerMode">快捷键触发方式。</param>
/// <param name="IsRunning">是否正在运行。</param>
/// <param name="Script">脚本，列表中不返回。</param>
public sealed record KeyMacroDto(string Name, bool Enabled, string Hotkey, KeyMacroTriggerMode TriggerMode, bool IsRunning, string? Script);

/// <summary>按键宏的查询、编辑和运行。宏的内容由界面线程维护，所有操作都切换到界面线程。</summary>
public sealed class KeyMacroOperations(KeyMacroStore store, KeyMacroHotkeyHost host) : IExternalOperations
{
    /// <summary>列出按键宏。</summary>
    [ExternalOperation("keyMacros.list", ExternalAccessLevel.Read, "列出按键宏", Exposure = ExternalExposure.Public)]
    public Task<KeyMacroDto[]> ListAsync() => ExternalDispatch.OnUiAsync(() =>
    {
        store.EnsureLoaded();
        return store.Macros.Select(macro => ToDto(macro) with { Script = null }).ToArray();
    });

    /// <summary>取得按键宏。</summary>
    [ExternalOperation("keyMacros.get", ExternalAccessLevel.Read, "取得一个按键宏，包括脚本", Exposure = ExternalExposure.FirstParty)]
    public Task<KeyMacroDto> GetAsync(KeyMacroRequest request) => ExternalDispatch.OnUiAsync(() => ToDto(Find(request.Name)));

    /// <summary>新建按键宏。</summary>
    [ExternalOperation("keyMacros.create", ExternalAccessLevel.Manage, "新建按键宏，不设置快捷键", Exposure = ExternalExposure.FirstParty)]
    public Task<KeyMacroDto> CreateAsync(CreateKeyMacroRequest request) => ExternalDispatch.OnUiAsync(() =>
    {
        store.EnsureLoaded();
        return ToDto(store.Create(request.Name, request.TriggerMode, request.Script));
    });

    /// <summary>修改按键宏。</summary>
    [ExternalOperation("keyMacros.update", ExternalAccessLevel.Manage, "修改按键宏的名称、脚本、触发方式或是否启用", Exposure = ExternalExposure.FirstParty)]
    public Task<KeyMacroDto> UpdateAsync(UpdateKeyMacroRequest request) => ExternalDispatch.OnUiAsync(() =>
    {
        var macro = Find(request.Name);
        if (request.NewName is { } newName && !store.TryRename(macro, newName, out var error))
        {
            throw new ArgumentException(error);
        }

        macro.Script = request.Script ?? macro.Script;
        macro.TriggerMode = request.TriggerMode ?? macro.TriggerMode;
        macro.Enabled = request.Enabled ?? macro.Enabled;
        return ToDto(macro);
    });

    /// <summary>删除按键宏。</summary>
    [ExternalOperation("keyMacros.delete", ExternalAccessLevel.Manage, "删除按键宏，文件移到回收站", Exposure = ExternalExposure.FirstParty)]
    public Task DeleteAsync(KeyMacroRequest request) => ExternalDispatch.OnUiAsync(() => store.Delete(Find(request.Name)));

    /// <summary>运行一次按键宏。</summary>
    [ExternalOperation("keyMacros.run", ExternalAccessLevel.Control, "把按键宏执行一遍，不论它的触发方式；要求游戏窗口在前台，用 activity.stop 中止",
        Exposure = ExternalExposure.Public, StartsBackgroundWork = true, RunsInGame = true)]
    public Task RunAsync(KeyMacroRequest request) => ExternalDispatch.OnUiAsync(() => host.RunOnce(Find(request.Name)));

    /// <summary>按名称查找。</summary>
    private KeyMacroDefinition Find(string name)
    {
        store.EnsureLoaded();
        return store.Macros.FirstOrDefault(macro => string.Equals(macro.Name, name, StringComparison.OrdinalIgnoreCase))
               ?? throw new KeyNotFoundException($"没有按键宏“{name}”。");
    }

    /// <summary>转换为对外数据。</summary>
    private KeyMacroDto ToDto(KeyMacroDefinition macro)
        => new(macro.Name, macro.Enabled, macro.Hotkey, macro.TriggerMode, host.IsRunning(macro), macro.Script);
}
