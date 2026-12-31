using BetterGenshinImpact.Core.Script.Group;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.GameHosting;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Operations;

/// <summary>运行配置组的参数。</summary>
/// <param name="Name">配置组名称。</param>
public sealed record RunScriptGroupRequest([property: Description("配置组名称，取自 scriptGroups.list")] string Name);

/// <summary>一个配置组。</summary>
/// <param name="Name">名称。</param>
/// <param name="Projects">其中的脚本。</param>
public sealed record ScriptGroupDto(string Name, IReadOnlyList<ScriptGroupProjectDto> Projects);

/// <summary>配置组中的一个脚本。</summary>
/// <param name="Name">名称。</param>
/// <param name="Type">脚本类型。</param>
/// <param name="Enabled">是否启用。</param>
public sealed record ScriptGroupProjectDto(string Name, string Type, bool Enabled);

/// <summary>旧调度器的配置组。运行没有 ID，用 accounts.list 查看是否在运行，用 activity.stop 停止。</summary>
public sealed class ScriptGroupOperations(ScriptGroupRunner runner, ActivityReader activityReader, Lazy<AccountGameService> games,
    ILogger<ScriptGroupOperations> logger)
    : IExternalOperations
{
    /// <summary>列出配置组。</summary>
    [ExternalOperation("scriptGroups.list", ExternalAccessLevel.Read, "列出旧调度器的配置组")]
    public IReadOnlyList<ScriptGroupDto> List() => runner.ReadAll().Select(group => new ScriptGroupDto(group.Name,
        group.Projects.Select(project => new ScriptGroupProjectDto(project.Name, project.Type, project.Status == "Enabled")).ToArray())).ToArray();

    /// <summary>运行配置组。</summary>
    [ExternalOperation("scriptGroups.run", ExternalAccessLevel.Control, "为账号运行旧调度器的一个配置组，游戏没有打开时自动打开；没有运行 ID，用 accounts.list 查看状态，用 activity.stop 停止",
        StartsBackgroundWork = true)]
    public Task RunAsync(RunScriptGroupRequest request, ExternalAccount account, CancellationToken ct) => StartAsync([request.Name], account, ct);

    /// <summary>开始依次运行几个配置组，不等待运行完；命令行也使用。</summary>
    /// <param name="names">配置组名称，按顺序运行。</param>
    /// <param name="account">为哪个账号运行。</param>
    /// <param name="ct">取消令牌。</param>
    public async Task StartAsync(IReadOnlyList<string> names, ExternalAccount account, CancellationToken ct = default)
    {
        // 1. 立即能知道的问题直接告诉调用方：没有这个配置组、账号正开在别处、本机有任务在运行
        var all = runner.ReadAll();
        var groups = names.Select(name => all.FirstOrDefault(item => item.Name == name)
                                          ?? throw new KeyNotFoundException($"没有配置组“{name}”。")).ToList();
        var isLocal = await games.Value.PrepareAsync(account.Id, ct).ConfigureAwait(false) == GamePlace.Local;
        if (isLocal)
        {
            await activityReader.RequireIdleAsync(ct).ConfigureAwait(false);
        }

        // 2. 打开游戏和运行都需要很久
        ExternalDispatch.RunInBackground(logger, $"运行配置组 {string.Join("、", names)}", async () =>
        {
            await games.Value.PrepareToStartAsync(account.Id).ConfigureAwait(false);
            await (isLocal
                ? runner.RunAsync(groups)
                : games.Value.StartScriptGroupsAsync(account.Id, new ScriptGroupRunRequest(names, false))).ConfigureAwait(false);
        });
    }
}
