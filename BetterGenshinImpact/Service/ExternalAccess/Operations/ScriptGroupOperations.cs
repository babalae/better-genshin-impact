using BetterGenshinImpact.Core.Script.Group;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using Microsoft.Extensions.Logging;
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

/// <summary>旧调度器的配置组。运行没有 ID，用 system.status 查看是否在运行，用 activity.stop 停止。</summary>
public sealed class ScriptGroupOperations(ScriptGroupRunner runner, ActivityReader activityReader, ILogger<ScriptGroupOperations> logger)
    : IExternalOperations
{
    /// <summary>列出配置组。</summary>
    [ExternalOperation("scriptGroups.list", ExternalAccessLevel.Read, "列出旧调度器的配置组")]
    public IReadOnlyList<ScriptGroupDto> List() => runner.ReadAll().Select(group => new ScriptGroupDto(group.Name,
        group.Projects.Select(project => new ScriptGroupProjectDto(project.Name, project.Type, project.Status == "Enabled")).ToArray())).ToArray();

    /// <summary>运行配置组。</summary>
    [ExternalOperation("scriptGroups.run", ExternalAccessLevel.Control, "运行旧调度器的一个配置组；没有运行 ID，用 system.status 查看状态，用 activity.stop 停止",
        StartsBackgroundWork = true)]
    public async Task RunAsync(RunScriptGroupRequest request, CancellationToken ct)
    {
        var group = runner.ReadAll().FirstOrDefault(item => item.Name == request.Name)
                    ?? throw new KeyNotFoundException($"没有配置组“{request.Name}”。");
        await activityReader.RequireIdleAsync(ct).ConfigureAwait(false);
        ExternalDispatch.RunInBackground(logger, $"运行配置组 {group.Name}", () => runner.RunAsync([group]));
    }
}
